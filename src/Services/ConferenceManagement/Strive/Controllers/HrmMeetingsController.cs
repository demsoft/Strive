using Strive.Core.Services.Recording;
using System;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using MongoDB.Driver;
using Strive.Core.Domain.Entities;
using Strive.Core.Interfaces.Gateways;
using Strive.Core.Services.ConferenceControl.Gateways;
using Strive.Core.Services.ConferenceControl.Requests;
using Strive.Core.Services.ConferenceManagement.Gateways;
using Strive.Core.Services.ConferenceManagement.Notifications;
using Strive.Core.Services.Permissions;
using Strive.Core.Services.Permissions.Options;
using Strive.Hrm;

namespace Strive.Controllers
{
    [ApiController]
    [Route("v1/hrm/meetings")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public sealed class HrmMeetingsController : ControllerBase
    {
        private readonly HrmMeetingBridge bridge;
        private readonly HrmMeetingOptions options;
        private readonly IConferenceRepo conferences;
        private readonly DefaultPermissionOptions permissions;
        private readonly IMediator mediator;
        private readonly IOpenConferenceRepository openConferences;
        public HrmMeetingsController(HrmMeetingBridge bridge, HrmMeetingOptions options, IConferenceRepo conferences, IOptions<DefaultPermissionOptions> permissions, IMediator mediator, IOpenConferenceRepository openConferences)
        { this.bridge = bridge; this.options = options; this.conferences = conferences; this.permissions = permissions.Value; this.mediator = mediator; this.openConferences = openConferences; }
        // Null: not a known service. "" is HRM; anything else is the key of a partner.
        private string? Caller => bridge.Caller(Request.Headers["X-GOS-HRM-Service"].ToString());
        public sealed class Provision
        {
            [Required, MaxLength(128)] public string Organization { get; set; } = "";
            [Required, MaxLength(64)] public string ExternalId { get; set; } = "";
            [Required, MaxLength(100)] public string Organizer { get; set; } = "";
            [Required, MaxLength(150)] public string Title { get; set; } = "";
            public DateTimeOffset StartsAt { get; set; }
            public DateTimeOffset EndsAt { get; set; }
            [Required, MinLength(1), MaxLength(50)] public string[] Participants { get; set; } = Array.Empty<string>();
            // Hosts may record only when the system that set up the meeting allowed it.
            public bool AllowRecording { get; set; }
            /// <summary>The recording allowance of the organization in bytes; recording stops being offered once its recordings reach it.</summary>
            [Range(0, long.MaxValue)] public long? RecordingLimitBytes { get; set; }
            /// <summary>A call placed now rather than a meeting planned for later.</summary>
            public bool Instant { get; set; }
            /// <summary>Participants from outside the organization: a host lets each of them in. Everybody else goes straight in.</summary>
            [MaxLength(50)] public string[] Guests { get; set; } = Array.Empty<string>();
        }
        public sealed class Join
        {
            [Required, MaxLength(128)] public string Organization { get; set; } = "";
            [Required, MaxLength(100)] public string Employee { get; set; } = "";
            [Required, MaxLength(150)] public string Name { get; set; } = "";
            public DateTimeOffset AuthorizedUntil { get; set; }
            [MaxLength(250)] public string? ParentOrigin { get; set; }
            /// <summary>HRM confirmed that this participant may open and moderate the meeting.</summary>
            public bool Host { get; set; }
            /// <summary>Backup host: ignored once somebody has started the meeting.</summary>
            public bool OnlyIfNotStarted { get; set; }
        }
        public sealed class Redemption { [Required, MaxLength(64)] public string Ticket { get; set; } = ""; }
        [HttpGet("bootstrap")]
        public IActionResult Bootstrap() => Ok(new { enabled = bridge.Ready,
            parentOrigin = bridge.Ready ? options.PortalOrigin : "", meetingOrigin = bridge.Ready ? options.MeetingOrigin : "" });
        [HttpGet("{id}/bootstrap")]
        public async Task<IActionResult> BootstrapMeeting(string id, [FromQuery] string? parentOrigin = null)
        {
            if (!bridge.Ready) return NotFound();
            var meeting = await conferences.FindById(id);
            if (meeting?.HrmMeeting == null) return NotFound();
            var partner = meeting.HrmMeeting.Partner;
            parentOrigin ??= bridge.Portal(partner);
            if (parentOrigin == null) return NotFound();
            if (!bridge.AllowsParent(parentOrigin, partner)) return BadRequest();
            return Ok(new { enabled = true, parentOrigin, organizationId = meeting.HrmMeeting.Organization, portalName = bridge.PortalName(partner),
                portalLogo = bridge.PortalLogo(partner), partner = !string.IsNullOrEmpty(partner) });
        }
        [HttpPost]
        public async Task<IActionResult> Create(Provision request)
        {
            var caller = Caller;
            if (caller == null) return Unauthorized(new { message = "Meeting service authentication required." });
            if (request.StartsAt < DateTimeOffset.UtcNow.AddMinutes(-5) || request.EndsAt <= request.StartsAt ||
                request.EndsAt > request.StartsAt.AddHours(7) || request.StartsAt > DateTimeOffset.UtcNow.AddYears(1) ||
                request.Participants.Any(p => string.IsNullOrWhiteSpace(p) || p.Length > 100) ||
                !request.Participants.Contains(request.Organizer) || request.Guests.Any(g => g == request.Organizer || !request.Participants.Contains(g))) return BadRequest();
            var id = bridge.ConferenceId(request.Organization, request.ExternalId, caller);
            var existing = await conferences.FindById(id);
            if (existing != null && (!OwnedBy(existing, caller) || existing.HrmMeeting?.Organization != request.Organization || existing.HrmMeeting.ExternalId != request.ExternalId)) return Conflict();
            if (existing != null && (existing.Configuration.Name != request.Title || existing.Configuration.StartTime != request.StartsAt ||
                existing.HrmMeeting!.EndsAt != request.EndsAt || !existing.Configuration.Moderators.Contains(HrmMeetingBridge.ParticipantId(request.Organization, request.Organizer)) ||
                !existing.HrmMeeting.Participants.OrderBy(p => p).SequenceEqual(request.Participants.Distinct().Select(p => HrmMeetingBridge.ParticipantId(request.Organization, p)).OrderBy(p => p))))
                return Conflict(new { message = "The meeting request already exists with different details." });
            // Rooms set up before recording had to be allowed still carry "allowed": the repeated setup switches it off.
            if (existing != null && existing.Configuration.Recording.IsEnabled && !request.AllowRecording && !await StopRecordingAllowed(existing))
                return StatusCode(503, new { message = "The meeting could not be prepared. Try again." });
            if (existing == null)
            {
                var conference = new Conference(id) {
                    HrmMeeting = new HrmMeetingOwnership { Partner = caller == "" ? null : caller, Organization = request.Organization, ExternalId = request.ExternalId, EndsAt = request.EndsAt, RecordingLimitBytes = request.AllowRecording ? request.RecordingLimitBytes : null, Instant = request.Instant,
                        Guests = request.Guests.Distinct().Select(p => HrmMeetingBridge.ParticipantId(request.Organization, p)).ToArray(),
                        Participants = request.Participants.Distinct().Select(p => HrmMeetingBridge.ParticipantId(request.Organization, p)).ToArray() },
                    Configuration = new ConferenceConfiguration { Name = request.Title, StartTime = request.StartsAt,
                        Moderators = new[] { HrmMeetingBridge.ParticipantId(request.Organization, request.Organizer) },
                        Recording = new ConferenceRecordingOptions { IsEnabled = request.AllowRecording },
                        Lobby = new Strive.Core.Services.Lobby.LobbyOptions { IsEnabled = request.Guests.Length > 0 } },
                    Permissions = permissions.Default.ToDictionary(x => x.Key, x => x.Value.ToDictionary(v => v.Key, v => v.Value))
                };
                // Only hosts can record, and only when the meeting was set up with AllowRecording.
                foreach (var group in conference.Permissions.Values)
                {
                    group.Remove(DefinedPermissions.Recording.CanManage.Key);
                    group.Remove(DefinedPermissions.Permissions.CanGiveTemporaryPermission.Key);
                    group.Remove(DefinedPermissions.Chat.CanSendAnonymously.Key);
                }
                try { await conferences.Create(conference); }
                catch (MongoWriteException exception) when (exception.WriteError.Category == ServerErrorCategory.DuplicateKey)
                { return Conflict(new { message = "This meeting is being created. Retry the same request." }); }
            }
            return Ok(new { conferenceId = id, url = options.MeetingOrigin + "/hrm/" + id });
        }
        [HttpPost("{id}/tickets")]
        public async Task<IActionResult> Ticket(string id, Join request)
        {
            var caller = Caller;
            if (caller == null) return Unauthorized(new { message = "Meeting service authentication required." });
            var meeting = await conferences.FindById(id);
            var now = DateTimeOffset.UtcNow;
            if (meeting?.HrmMeeting?.Organization != request.Organization || !OwnedBy(meeting, caller)) return NotFound();
            if (!meeting.HrmMeeting.Participants.Contains(HrmMeetingBridge.ParticipantId(request.Organization, request.Employee))) return NotFound();
            if (now < meeting.Configuration.StartTime?.AddMinutes(-15) || now >= meeting.HrmMeeting.EndsAt.AddMinutes(15)) return Conflict(new { message = "This meeting is outside its join window." });
            var until = request.AuthorizedUntil < meeting.HrmMeeting.EndsAt.AddMinutes(15) ? request.AuthorizedUntil : meeting.HrmMeeting.EndsAt.AddMinutes(15);
            if (until <= now || until > now.AddHours(8)) return BadRequest();
            var parent = request.ParentOrigin ?? bridge.Portal(caller);
            if (parent == null || !bridge.AllowsParent(parent, caller)) return BadRequest();
            if (request.Host && !(request.OnlyIfNotStarted && await openConferences.IsOpen(id)) &&
                !await AddHost(meeting, HrmMeetingBridge.ParticipantId(request.Organization, request.Employee)))
                return StatusCode(503, new { message = "The meeting could not be prepared. Try again." });
            // A call has no host who starts it: it is open for whoever arrives first, caller or answerer.
            if (meeting.HrmMeeting.Instant && !await openConferences.IsOpen(id)) await mediator.Send(new OpenConferenceRequest(id));
            var ticket = bridge.Issue(request.Organization, id, request.Employee, request.Name, until, now, parent, caller);
            return Ok(new { ticket, expiresIn = 60, frameUrl = options.MeetingOrigin + "/hrm/embed/" + id, parentOrigin = parent });
        }
        public sealed class Addition
        {
            [Required, MaxLength(128)] public string Organization { get; set; } = "";
            [Required, MinLength(1), MaxLength(49)] public string[] Participants { get; set; } = Array.Empty<string>();
        }
        /// <summary>People brought into a call that is already under way. Nobody is removed, and planned meetings keep their list.</summary>
        [HttpPost("{id}/participants")]
        public async Task<IActionResult> AddParticipants(string id, Addition request)
        {
            var caller = Caller;
            if (caller == null) return Unauthorized(new { message = "Meeting service authentication required." });
            if (request.Participants.Any(p => string.IsNullOrWhiteSpace(p) || p.Length > 100)) return BadRequest();
            var wanted = request.Participants.Distinct().Select(p => HrmMeetingBridge.ParticipantId(request.Organization, p)).ToArray();
            for (var attempt = 0; attempt < 5; attempt++)
            {
                var meeting = await conferences.FindById(id);
                if (meeting?.HrmMeeting?.Organization != request.Organization || !OwnedBy(meeting, caller)) return NotFound();
                if (!meeting.HrmMeeting.Instant || DateTimeOffset.UtcNow >= meeting.HrmMeeting.EndsAt) return Conflict(new { message = "People can be added only to a call that is under way." });
                var everyone = meeting.HrmMeeting.Participants.Union(wanted).ToArray();
                if (everyone.Length > 50) return BadRequest(new { message = "A call can hold up to 50 people." });
                if (everyone.Length == meeting.HrmMeeting.Participants.Count()) return Ok(new { participants = everyone.Length });
                meeting.HrmMeeting.Participants = everyone;
                if (await conferences.Update(meeting) == OptimisticUpdateResult.Ok) return Ok(new { participants = everyone.Length });
            }
            return StatusCode(503, new { message = "The call could not be updated. Try again." });
        }
        private static bool OwnedBy(Conference meeting, string caller) => (meeting.HrmMeeting?.Partner ?? "") == caller;
        // Saved on the meeting, so rooms created before several hosts were supported work as well.
        private async Task<bool> AddHost(Conference meeting, string participant)
        {
            Conference? current = meeting;
            for (var attempt = 0; attempt < 5 && current != null; attempt++)
            {
                if (current.Configuration.Moderators.Contains(participant)) return true;
                current.Configuration.Moderators = current.Configuration.Moderators.Append(participant).ToList();
                if (await conferences.Update(current) == OptimisticUpdateResult.Ok)
                {
                    await mediator.Publish(new ConferencePatchedNotification(current.ConferenceId));
                    return true;
                }
                current = await conferences.FindById(current.ConferenceId);
            }
            return false;
        }
        private async Task<bool> StopRecordingAllowed(Conference meeting)
        {
            Conference? current = meeting;
            for (var attempt = 0; attempt < 5 && current != null; attempt++)
            {
                if (!current.Configuration.Recording.IsEnabled) return true;
                current.Configuration.Recording.IsEnabled = false;
                if (await conferences.Update(current) == OptimisticUpdateResult.Ok)
                {
                    await mediator.Publish(new ConferencePatchedNotification(current.ConferenceId));
                    return true;
                }
                current = await conferences.FindById(current.ConferenceId);
            }
            return false;
        }
        [HttpPost("{id}/redeem")]
        public async Task<IActionResult> Redeem(string id, Redemption request)
        {
            if (!bridge.Ready) return NotFound();
            try {
                var result = bridge.Redeem(request.Ticket, id, DateTimeOffset.UtcNow);
                var meeting = await conferences.FindById(id);
                var instant = meeting?.HrmMeeting?.Instant == true;
                // The caller chose a video call, so their camera starts on. The person answering switches theirs on if they want to be seen.
                var caller = instant && meeting!.Configuration.Moderators.Contains(result.Subject);
                return Ok(new { accessToken = result.Token, subject = result.Subject, name = result.Name, expiresAt = result.Expires, parentOrigin = result.ParentOrigin, instant, caller });
            }
            catch (SecurityTokenException) { return Unauthorized(new { message = "Open this meeting again from where you started." }); }
        }
    }
}
