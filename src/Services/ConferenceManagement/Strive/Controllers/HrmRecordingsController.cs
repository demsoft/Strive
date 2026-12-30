using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Strive.Core.Domain.Entities;
using Strive.Core.Services.ConferenceManagement.Gateways;
using Strive.Core.Services.Recording;
using Strive.Core.Services.Recording.Gateways;
using Strive.Core.Services.Recording.Requests;
using Strive.Hrm;

namespace Strive.Controllers
{
    /// <summary>
    ///     The recordings of an organization of GOS HRM (or a partner), for that application's own server. People never
    ///     call this: HRM decides who may see what and asks here on their behalf, naming the employee.
    /// </summary>
    [ApiController]
    [AllowAnonymous]
    [Route("v1/hrm/recordings")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public sealed class HrmRecordingsController : ControllerBase
    {
        private readonly HrmMeetingBridge bridge;
        private readonly IRecordingRepo recordings;
        private readonly IRecordingStorage storage;
        private readonly IConferenceRepo conferences;
        private readonly IMediator mediator;
        private readonly RecordingOptions options;

        public HrmRecordingsController(HrmMeetingBridge bridge, IRecordingRepo recordings, IRecordingStorage storage,
            IConferenceRepo conferences, IMediator mediator, IOptions<RecordingOptions> options)
        {
            this.bridge = bridge; this.recordings = recordings; this.storage = storage; this.conferences = conferences;
            this.mediator = mediator; this.options = options.Value;
        }

        private string? Caller => bridge.Caller(Request.Headers["X-GOS-HRM-Service"].ToString());

        public sealed class Scope
        {
            [Required, MaxLength(128)] public string Organization { get; set; } = "";
            [Required, MaxLength(100)] public string Employee { get; set; } = "";
            /// <summary>HRM confirmed that this employee administers the organization's recordings.</summary>
            public bool Everything { get; set; }
        }

        [HttpGet]
        public async Task<IActionResult> List([FromQuery] Scope scope)
        {
            var caller = Caller;
            if (caller == null) return Unauthorized(new { message = "Meeting service authentication required." });
            var owner = caller + ":" + scope.Organization;
            var person = HrmMeetingBridge.ParticipantId(scope.Organization, scope.Employee);
            var meetings = new Dictionary<string, Conference?>();
            var rows = new List<object>();
            foreach (var recording in await recordings.FindOfHrmOwner(owner, 200))
            {
                if (!meetings.TryGetValue(recording.ConferenceId, out var meeting))
                    meetings[recording.ConferenceId] = meeting = await conferences.FindById(recording.ConferenceId);
                if (!MaySee(recording, meeting, person, scope.Everything)) continue;
                rows.Add(new
                {
                    id = recording.RecordingId, conferenceId = recording.ConferenceId, title = meeting?.Configuration.Name,
                    call = meeting?.HrmMeeting?.Instant == true, status = recording.Status.ToString(),
                    startedAt = recording.StartedAt, endedAt = recording.EndedAt, durationSeconds = recording.DurationSeconds,
                    sizeBytes = (recording.SizeBytes ?? 0) + (recording.TracksSizeBytes ?? 0), expiresAt = recording.ExpiresAt,
                    mine = recording.StartedBy == person,
                    playable = recording is {Status: RecordingStatus.Ready, StorageKey: not null},
                });
            }
            return Ok(new { enabled = options.Enabled, usedBytes = await recordings.SumSizeOfHrmOwner(owner), recordings = rows });
        }

        [HttpGet("{id}/playback")]
        public async Task<IActionResult> Playback(string id, [FromQuery] Scope scope, [FromQuery] bool download = false)
        {
            var caller = Caller;
            if (caller == null) return Unauthorized(new { message = "Meeting service authentication required." });
            var recording = await recordings.FindById(id);
            if (recording?.HrmOwner != caller + ":" + scope.Organization) return NotFound();
            var meeting = await conferences.FindById(recording.ConferenceId);
            if (!MaySee(recording, meeting, HrmMeetingBridge.ParticipantId(scope.Organization, scope.Employee), scope.Everything)) return NotFound();
            if (recording is not {Status: RecordingStatus.Ready, StorageKey: not null})
                return Conflict(new { message = "This recording is not ready yet." });
            var store = recording.Storage == null ? storage : storage.For(recording.Storage);
            // Saved under the meeting's name and day, so several downloads can be told apart.
            var name = (meeting?.Configuration.Name ?? "Recording") + " " + recording.StartedAt.UtcDateTime.ToString("yyyy-MM-dd HH.mm");
            return Ok(new { url = (download ? store.GetDownloadUrl(recording.StorageKey, options.PlaybackUrlValidFor, name)
                    : store.GetPlaybackUrl(recording.StorageKey, options.PlaybackUrlValidFor)).ToString(),
                expiresAt = DateTimeOffset.UtcNow.Add(options.PlaybackUrlValidFor) });
        }

        [HttpDelete("{id}")]
        public async Task<IActionResult> Delete(string id, [FromQuery] Scope scope)
        {
            var caller = Caller;
            if (caller == null) return Unauthorized(new { message = "Meeting service authentication required." });
            var recording = await recordings.FindById(id);
            if (recording?.HrmOwner != caller + ":" + scope.Organization) return NotFound();
            // Only the person who recorded it, or somebody HRM names as administering recordings, removes it.
            if (!scope.Everything && recording.StartedBy != HrmMeetingBridge.ParticipantId(scope.Organization, scope.Employee)) return NotFound();
            if (recording.IsActive) return Conflict(new { message = "Stop the recording before deleting it." });
            var result = await mediator.Send(new DeleteRecordingRequest(recording.RecordingId));
            return result.Success ? NoContent() : StatusCode(503, new { message = "The recording could not be deleted. Try again." });
        }

        // Somebody sees a recording when they were invited to that meeting or call, or started the recording.
        private static bool MaySee(ConferenceRecording recording, Conference? meeting, string person, bool everything) =>
            everything || recording.StartedBy == person || meeting?.HrmMeeting?.Participants.Contains(person) == true;
    }
}
