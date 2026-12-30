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
        private readonly IRecordingAccessPolicyRepo policies;
        private readonly TimeProvider time;

        public HrmRecordingsController(HrmMeetingBridge bridge, IRecordingRepo recordings, IRecordingStorage storage,
            IConferenceRepo conferences, IMediator mediator, IOptions<RecordingOptions> options,
            IRecordingAccessPolicyRepo policies, TimeProvider? time = null)
        {
            this.bridge = bridge; this.recordings = recordings; this.storage = storage; this.conferences = conferences;
            this.mediator = mediator; this.options = options.Value; this.policies = policies; this.time = time ?? TimeProvider.System;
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
                    // The people of a meeting see who else asked to open its recording, unless the approver held that back.
                    access = (recording.AccessRequests ?? new List<RecordingAccessRequest>())
                        .Where(r => !r.Confidential && (!r.Escalated || r.Status != RecordingAccessStatus.Pending) && r.RequestedBy != person)
                        .Select(r => Row(r)),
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
            var viewer = HrmMeetingBridge.ParticipantId(scope.Organization, scope.Employee);
            if (!MaySee(recording, meeting, viewer, scope.Everything)) return NotFound();
            if (recording is not {Status: RecordingStatus.Ready, StorageKey: not null})
                return Conflict(new { message = "This recording is not ready yet." });
            var store = recording.Storage == null ? storage : storage.For(recording.Storage);
            // Saved under the meeting's name and day, so several downloads can be told apart.
            var name = (meeting?.Configuration.Name ?? "Recording") + " " + recording.StartedAt.UtcDateTime.ToString("yyyy-MM-dd HH.mm");
            return Ok(new { url = (download ? store.GetDownloadUrl(recording.StorageKey, options.PlaybackUrlValidFor, name)
                    : store.GetPlaybackUrl(recording.StorageKey, options.PlaybackUrlValidFor)).ToString(),
                expiresAt = DateTimeOffset.UtcNow.Add(options.PlaybackUrlValidFor),
                // Opened by somebody who was not on it, under an approved request: the application writes that down.
                viaRequest = !scope.Everything && !WasOn(recording, meeting, viewer) });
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

        // Somebody sees a recording when they were invited to that meeting or call, or started the recording, or their
        // request to open it was approved and that approval has not run out.
        private bool MaySee(ConferenceRecording recording, Conference? meeting, string person, bool everything) =>
            everything || WasOn(recording, meeting, person) ||
            recording.AccessRequests?.Any(r => r.Opens(person, time.GetUtcNow())) == true;
        private static bool WasOn(ConferenceRecording recording, Conference? meeting, string person) =>
            recording.StartedBy == person || meeting?.HrmMeeting?.Participants.Contains(person) == true;

        // ---- Opening a recording you were not on: ask, with a reason; somebody else decides; it is open for a while. ----

        private const int MaxRequests = 60;
        private static object Row(RecordingAccessRequest r) => new
        {
            id = r.RequestId, requestedBy = r.RequestedByEmployee, reason = r.Reason, requestedAt = r.RequestedAt, status = r.Status,
            escalated = r.Escalated, escalationReason = r.EscalationReason, escalatedAt = r.EscalatedAt, recorderDeclined = r.RecorderDeclined,
            confidential = r.Confidential, own = r.Own, decidedBy = r.DecidedByEmployee, decidedAt = r.DecidedAt, accessUntil = r.AccessUntil,
        };
        private static object Row(ConferenceRecording recording, Conference? meeting) => new
        {
            id = recording.RecordingId, conferenceId = recording.ConferenceId, title = meeting?.Configuration.Name,
            call = meeting?.HrmMeeting?.Instant == true, startedAt = recording.StartedAt, durationSeconds = recording.DurationSeconds,
            sizeBytes = (recording.SizeBytes ?? 0) + (recording.TracksSizeBytes ?? 0), expiresAt = recording.ExpiresAt,
            ready = recording is {Status: RecordingStatus.Ready, StorageKey: not null},
            startedBy = recording.StartedBy, participants = (IEnumerable<string>?) meeting?.HrmMeeting?.Participants ?? Array.Empty<string>(),
        };
        private static string Clean(string? text) => string.Join(" ", (text ?? "").Split((char[]?) null, StringSplitOptions.RemoveEmptyEntries));

        public sealed class AccessScope
        {
            [Required, MaxLength(128)] public string Organization { get; set; } = "";
            [Required, MaxLength(100)] public string Employee { get; set; } = "";
            /// <summary>The application confirmed that this employee is allowed to ask for recordings they were not on.</summary>
            public bool Reviewer { get; set; }
        }

        /// <summary>
        ///     Everything one person needs about access: the organization's approver, the requests waiting for their
        ///     decision, their own requests, and (for somebody allowed to ask) which recordings exist. Never an address.
        /// </summary>
        [HttpGet("access")]
        public async Task<IActionResult> Access([FromQuery] AccessScope scope)
        {
            var caller = Caller;
            if (caller == null) return Unauthorized(new { message = "Meeting service authentication required." });
            var owner = caller + ":" + scope.Organization;
            var person = HrmMeetingBridge.ParticipantId(scope.Organization, scope.Employee);
            var approver = (await policies.Find(owner))?.ApproverEmployee;
            var decides = approver != null && approver == scope.Employee;
            var now = time.GetUtcNow();
            var meetings = new Dictionary<string, Conference?>();
            var catalogue = new List<object>(); var waiting = new List<object>(); var mine = new List<object>();
            foreach (var recording in await recordings.FindOfHrmOwner(owner, 200))
            {
                var requests = recording.AccessRequests ?? new List<RecordingAccessRequest>();
                var own = requests.LastOrDefault(r => r.RequestedBy == person);
                var toDecide = requests.Where(r => r.Status == RecordingAccessStatus.Pending && r.RequestedBy != person &&
                    (r.Escalated ? decides : recording.StartedBy == person)).ToList();
                if (!scope.Reviewer && !decides && own == null && toDecide.Count == 0) continue;
                if (!meetings.TryGetValue(recording.ConferenceId, out var meeting))
                    meetings[recording.ConferenceId] = meeting = await conferences.FindById(recording.ConferenceId);
                var row = Row(recording, meeting);
                foreach (var request in toDecide) waiting.Add(new { recording = row, request = Row(request) });
                if (own != null) mine.Add(new { recording = row, request = Row(own), open = own.Opens(person, now) });
                if (scope.Reviewer || decides)
                    catalogue.Add(new { recording = row, wasOn = WasOn(recording, meeting, person), request = own == null ? null : Row(own),
                        open = own?.Opens(person, now) == true });
            }
            return Ok(new { approver, decides, catalogue, waiting, mine });
        }

        public sealed class AccessAsk
        {
            [Required, MaxLength(128)] public string Organization { get; set; } = "";
            [Required, MaxLength(100)] public string Employee { get; set; } = "";
            [Required, MinLength(10), MaxLength(500)] public string Reason { get; set; } = "";
            /// <summary>For the approver opening a recording themself: how long, in days.</summary>
            [Range(1, 30)] public int Days { get; set; } = 7;
        }

        /// <summary>
        ///     Asks to open a recording. From the organization's approver it opens at once, on the reason alone: nobody
        ///     stands above them, so what they wrote is the record. From anybody else it waits for a decision.
        /// </summary>
        [HttpPost("{id}/access")]
        public async Task<IActionResult> Ask(string id, [FromBody] AccessAsk ask)
        {
            var caller = Caller;
            if (caller == null) return Unauthorized(new { message = "Meeting service authentication required." });
            var owner = caller + ":" + ask.Organization;
            var recording = await recordings.FindById(id);
            if (recording?.HrmOwner != owner) return NotFound();
            var reason = Clean(ask.Reason);
            if (reason.Length < 10) return BadRequest(new { message = "Give a reason of at least 10 characters." });
            var person = HrmMeetingBridge.ParticipantId(ask.Organization, ask.Employee);
            var meeting = await conferences.FindById(recording.ConferenceId);
            if (WasOn(recording, meeting, person)) return Conflict(new { message = "You were on this one: it is already open to you." });
            var now = time.GetUtcNow();
            var requests = recording.AccessRequests ?? new List<RecordingAccessRequest>();
            if (requests.Any(r => r.RequestedBy == person && (r.Status == RecordingAccessStatus.Pending || r.Opens(person, now))))
                return Conflict(new { message = "You already have a request for this recording." });
            if (requests.Count >= MaxRequests) return Conflict(new { message = "This recording has too many requests." });
            var own = (await policies.Find(owner))?.ApproverEmployee == ask.Employee;
            var request = new RecordingAccessRequest
            {
                RequestId = Guid.NewGuid().ToString("N"), RequestedBy = person, RequestedByEmployee = ask.Employee, Reason = reason, RequestedAt = now,
            };
            if (own)
            {
                request.Own = true; request.Status = RecordingAccessStatus.Approved; request.DecidedByEmployee = ask.Employee;
                request.DecidedAt = now; request.AccessUntil = now.AddDays(ask.Days);
            }
            await recordings.AddAccessRequest(recording.RecordingId, request);
            return Ok(new { recording = Row(recording, meeting), request = Row(request) });
        }

        public sealed class AccessDecision
        {
            [Required, MaxLength(128)] public string Organization { get; set; } = "";
            [Required, MaxLength(100)] public string Employee { get; set; } = "";
            public bool Approve { get; set; }
            [Range(1, 30)] public int Days { get; set; } = 7;
            /// <summary>Only the approver, on an escalated request: the people on the meeting are not told.</summary>
            public bool Confidential { get; set; }
        }

        /// <summary>
        ///     The person who recorded it decides a request; once it is escalated only the approver does. Nobody decides
        ///     their own request.
        /// </summary>
        [HttpPost("{id}/access/{request}/decision")]
        public async Task<IActionResult> Decide(string id, string request, [FromBody] AccessDecision decision)
        {
            var caller = Caller;
            if (caller == null) return Unauthorized(new { message = "Meeting service authentication required." });
            var owner = caller + ":" + decision.Organization;
            var recording = await recordings.FindById(id);
            if (recording?.HrmOwner != owner) return NotFound();
            var found = recording.AccessRequests?.FirstOrDefault(r => r.RequestId == request);
            if (found == null) return NotFound();
            var person = HrmMeetingBridge.ParticipantId(decision.Organization, decision.Employee);
            if (found.RequestedBy == person) return NotFound();
            var allowed = found.Escalated
                ? (await policies.Find(owner))?.ApproverEmployee == decision.Employee
                : recording.StartedBy == person;
            if (!allowed) return NotFound();
            if (found.Status != RecordingAccessStatus.Pending) return Conflict(new { message = "This request was already decided." });
            var now = time.GetUtcNow();
            found.Status = decision.Approve ? RecordingAccessStatus.Approved : RecordingAccessStatus.Declined;
            found.DecidedByEmployee = decision.Employee; found.DecidedAt = now;
            found.AccessUntil = decision.Approve ? now.AddDays(decision.Days) : null;
            found.Confidential = found.Escalated && decision.Confidential;
            if (!await recordings.ReplaceAccessRequest(recording.RecordingId, found, RecordingAccessStatus.Pending))
                return Conflict(new { message = "This request was already decided." });
            return Ok(new { recording = Row(recording, await conferences.FindById(recording.ConferenceId)), request = Row(found) });
        }

        public sealed class AccessEscalation
        {
            [Required, MaxLength(128)] public string Organization { get; set; } = "";
            [Required, MaxLength(100)] public string Employee { get; set; } = "";
            [Required, MinLength(10), MaxLength(500)] public string Reason { get; set; } = "";
        }

        /// <summary>
        ///     Whoever asked takes the request past the person who recorded it, to the approver, saying why: they
        ///     declined, left, did not answer, or the matter is about them.
        /// </summary>
        [HttpPost("{id}/access/{request}/escalation")]
        public async Task<IActionResult> Escalate(string id, string request, [FromBody] AccessEscalation escalation)
        {
            var caller = Caller;
            if (caller == null) return Unauthorized(new { message = "Meeting service authentication required." });
            var owner = caller + ":" + escalation.Organization;
            var recording = await recordings.FindById(id);
            if (recording?.HrmOwner != owner) return NotFound();
            var found = recording.AccessRequests?.FirstOrDefault(r => r.RequestId == request);
            var person = HrmMeetingBridge.ParticipantId(escalation.Organization, escalation.Employee);
            if (found == null || found.RequestedBy != person) return NotFound();
            var reason = Clean(escalation.Reason);
            if (reason.Length < 10) return BadRequest(new { message = "Give a reason of at least 10 characters." });
            if (found.Escalated || found.Own || found.Status == RecordingAccessStatus.Approved)
                return Conflict(new { message = "This request cannot be escalated." });
            var approver = (await policies.Find(owner))?.ApproverEmployee;
            if (string.IsNullOrEmpty(approver)) return Conflict(new { message = "No approver has been named for recordings yet." });
            if (approver == escalation.Employee) return Conflict(new { message = "You are the approver: open it yourself, with a reason." });
            var was = found.Status;
            found.RecorderDeclined = was == RecordingAccessStatus.Declined;
            found.Escalated = true; found.EscalationReason = reason; found.EscalatedAt = time.GetUtcNow();
            found.Status = RecordingAccessStatus.Pending; found.DecidedByEmployee = null; found.DecidedAt = null; found.AccessUntil = null;
            if (!await recordings.ReplaceAccessRequest(recording.RecordingId, found, was))
                return Conflict(new { message = "This request changed. Look again." });
            return Ok(new { recording = Row(recording, await conferences.FindById(recording.ConferenceId)), request = Row(found), approver });
        }

        public sealed class ApproverChoice
        {
            [Required, MaxLength(128)] public string Organization { get; set; } = "";
            /// <summary>Who makes the change. The application has already checked that they may.</summary>
            [Required, MaxLength(100)] public string Employee { get; set; } = "";
            /// <summary>The one approver. Empty: nobody, and requests cannot be escalated.</summary>
            [MaxLength(100)] public string? Approver { get; set; }
        }

        [HttpGet("access/approver")]
        public async Task<IActionResult> Approver([FromQuery, Required, MaxLength(128)] string organization)
        {
            var caller = Caller;
            if (caller == null) return Unauthorized(new { message = "Meeting service authentication required." });
            return Ok(new { approver = (await policies.Find(caller + ":" + organization))?.ApproverEmployee });
        }

        [HttpPut("access/approver")]
        public async Task<IActionResult> SetApprover([FromBody] ApproverChoice choice)
        {
            var caller = Caller;
            if (caller == null) return Unauthorized(new { message = "Meeting service authentication required." });
            var approver = string.IsNullOrWhiteSpace(choice.Approver) ? null : choice.Approver.Trim();
            await policies.Save(new RecordingAccessPolicy
            {
                Id = caller + ":" + choice.Organization, ApproverEmployee = approver, SetByEmployee = choice.Employee, SetAt = time.GetUtcNow(),
            });
            return Ok(new { approver });
        }
    }
}
