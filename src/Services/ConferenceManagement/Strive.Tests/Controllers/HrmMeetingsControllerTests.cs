using System;
using System.Threading.Tasks;
using System.Linq;
using System.Threading;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Moq;
using Strive.Controllers;
using Strive.Core.Domain.Entities;
using Strive.Core.Interfaces.Gateways;
using Strive.Core.Services.ConferenceControl.Gateways;
using Strive.Core.Services.ConferenceManagement.Gateways;
using Strive.Core.Services.ConferenceManagement.Notifications;
using Strive.Core.Services.Permissions;
using Strive.Core.Services.Permissions.Options;
using Strive.Core.Services.Recording;
using Strive.Hrm;
using Xunit;

namespace Strive.Tests.Controllers
{
    public class HrmMeetingsControllerTests
    {
        private Conference? saved;
        private readonly Mock<IConferenceRepo> repo = new();
        private readonly Mock<IMediator> mediator = new();
        private readonly Mock<IOpenConferenceRepository> openConferences = new();
        private readonly HrmMeetingsController controller;
        private readonly HrmMeetingOptions settings = new() { Enabled = true, ServiceSecret = new string('a', 64), SessionSecret = new string('b', 64), PortalOrigin = "https://hrm.example.test", MeetingOrigin = "https://meet.example.test" };
        public HrmMeetingsControllerTests()
        {
            repo.Setup(r => r.FindById(It.IsAny<string>())).ReturnsAsync(() => saved);
            repo.Setup(r => r.Create(It.IsAny<Conference>())).Callback<Conference>(c => saved = c).Returns(Task.CompletedTask);
            controller = new HrmMeetingsController(new HrmMeetingBridge(settings), settings, repo.Object, Options.Create(new DefaultPermissionOptions()), mediator.Object, openConferences.Object);
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
            controller.Request.Headers["X-GOS-HRM-Service"] = settings.ServiceSecret;
        }
        private HrmMeetingsController.Provision Draft() => new() { Organization = "org-a", ExternalId = "external-a", Organizer = "staff-a", Title = "Team check-in", StartsAt = DateTimeOffset.UtcNow.AddMinutes(1), EndsAt = DateTimeOffset.UtcNow.AddHours(1), Participants = new[] { "staff-a", "staff-b" } };
        [Fact] public async Task ProvisioningRequiresServiceAuthentication()
        { controller.Request.Headers.Remove("X-GOS-HRM-Service"); Assert.IsType<UnauthorizedObjectResult>(await controller.Create(Draft())); Assert.Null(saved); }
        [Fact] public async Task DisabledBridgeRejectsTheConfiguredCredentialWithoutCreatingAMeeting()
        {
            settings.Enabled = false;
            var bootstrap = Assert.IsType<OkObjectResult>(controller.Bootstrap());
            Assert.Contains("\"enabled\":false", System.Text.Json.JsonSerializer.Serialize(bootstrap.Value));
            Assert.IsType<UnauthorizedObjectResult>(await controller.Create(Draft()));
            repo.Verify(r => r.FindById(It.IsAny<string>()), Times.Never);
            repo.Verify(r => r.Create(It.IsAny<Conference>()), Times.Never);
        }
        [Fact] public async Task DeploymentProbeChecksAuthenticationBeforeDatesAndNeverTouchesConferences()
        {
            var draft = Draft();
            draft.StartsAt = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
            draft.EndsAt = draft.StartsAt.AddHours(1);
            Assert.IsType<BadRequestResult>(await controller.Create(draft));
            controller.Request.Headers["X-GOS-HRM-Service"] = new string('x', 64);
            Assert.IsType<UnauthorizedObjectResult>(await controller.Create(draft));
            repo.Verify(r => r.FindById(It.IsAny<string>()), Times.Never);
            repo.Verify(r => r.Create(It.IsAny<Conference>()), Times.Never);
        }
        [Fact] public async Task CreateReturnsAStableRoomAndSealsAttendeeScope()
        {
            var draft = Draft(); Assert.IsType<OkObjectResult>(await controller.Create(draft));
            Assert.Equal("org-a", saved!.HrmMeeting!.Organization); Assert.Equal(2, saved.HrmMeeting.Participants.Length);
            Assert.Single(saved.Configuration.Moderators);
            foreach (var group in saved.Permissions.Values) { Assert.False(group.ContainsKey(DefinedPermissions.Recording.CanManage.Key)); Assert.False(group.ContainsKey(DefinedPermissions.Permissions.CanGiveTemporaryPermission.Key)); }
            Assert.IsType<OkObjectResult>(await controller.Create(draft));
            repo.Verify(r => r.Create(It.IsAny<Conference>()), Times.Once);
            draft.Title = "Changed"; Assert.IsType<ConflictObjectResult>(await controller.Create(draft));
        }
        [Theory, InlineData(false), InlineData(true)] public async Task RecordingIsAvailableOnlyWhenTheSetupAllowsIt(bool allow)
        {
            var draft = Draft(); draft.AllowRecording = allow;
            Assert.IsType<OkObjectResult>(await controller.Create(draft));
            Assert.Equal(allow, saved!.Configuration.Recording.IsEnabled);
        }
        [Fact] public async Task RepeatedSetupSwitchesRecordingOffOnOlderRooms()
        {
            var draft = Draft(); await controller.Create(draft); saved!.Configuration.Recording.IsEnabled = true;
            repo.Setup(r => r.Update(It.IsAny<Conference>())).ReturnsAsync(OptimisticUpdateResult.Ok);
            Assert.IsType<OkObjectResult>(await controller.Create(draft));
            Assert.False(saved.Configuration.Recording.IsEnabled);
            mediator.Verify(m => m.Publish(It.IsAny<ConferencePatchedNotification>(), It.IsAny<CancellationToken>()), Times.Once);
            Assert.IsType<OkObjectResult>(await controller.Create(draft));
            repo.Verify(r => r.Update(It.IsAny<Conference>()), Times.Once);
        }
        [Fact] public void NewMeetingsStartWithRecordingOff() => Assert.False(new ConferenceConfiguration().Recording.IsEnabled);
        [Theory] [InlineData("org-b", "staff-a")] [InlineData("org-a", "uninvited")]
        public async Task OtherOrganizationsAndUninvitedEmployeesCannotGetTickets(string org, string employee)
        {
            await controller.Create(Draft());
            Assert.IsType<NotFoundResult>(await controller.Ticket(saved!.ConferenceId, new HrmMeetingsController.Join { Organization = org, Employee = employee, Name = "Test", AuthorizedUntil = DateTimeOffset.UtcNow.AddHours(1) }));
        }
        [Fact] public async Task CandidateTicketKeepsItsPortalAndRejectsUnlistedOrigins()
        {
            settings.CandidatePortalOrigin="https://careers.example.test";
            var draft=Draft();draft.Participants=new[]{"staff-a","candidate:12"};await controller.Create(draft);
            var request=new HrmMeetingsController.Join{Organization="org-a",Employee="candidate:12",Name="Candidate",AuthorizedUntil=DateTimeOffset.UtcNow.AddMinutes(30),ParentOrigin=settings.CandidatePortalOrigin};
            var result=Assert.IsType<OkObjectResult>(await controller.Ticket(saved!.ConferenceId,request));
            var json=System.Text.Json.JsonSerializer.Serialize(result.Value);Assert.Contains(settings.CandidatePortalOrigin,json);
            request.ParentOrigin="https://evil.test";Assert.IsType<BadRequestResult>(await controller.Ticket(saved.ConferenceId,request));
            Assert.IsType<BadRequestResult>(await controller.BootstrapMeeting(saved.ConferenceId,"https://evil.test"));
        }
        [Fact] public async Task OnlyOutsideGuestsWaitToBeLetIn()
        {
            var draft = Draft(); draft.Guests = new[] { "staff-b" };
            await controller.Create(draft);
            Assert.True(saved!.Configuration.Lobby.IsEnabled);
            Assert.Equal(new[] { HrmMeetingBridge.ParticipantId("org-a", "staff-b") }, saved.HrmMeeting!.Guests);
            saved = null;
            await controller.Create(Draft());
            Assert.False(saved!.Configuration.Lobby.IsEnabled);
            saved = null;
            draft.Guests = new[] { "stranger" };
            Assert.IsType<BadRequestResult>(await controller.Create(draft));
            draft.Guests = new[] { "staff-a" };
            Assert.IsType<BadRequestResult>(await controller.Create(draft));
        }
        [Fact] public async Task CallsOpenForTheFirstPersonAndPlannedMeetingsStillWaitForTheirHost()
        {
            HrmMeetingsController.Join As(string employee) => new() { Organization = "org-a", Employee = employee, Name = "Test", AuthorizedUntil = DateTimeOffset.UtcNow.AddMinutes(30) };
            await controller.Create(Draft());
            Assert.IsType<OkObjectResult>(await controller.Ticket(saved!.ConferenceId, As("staff-b")));
            mediator.Verify(m => m.Send(It.IsAny<Strive.Core.Services.ConferenceControl.Requests.OpenConferenceRequest>(), It.IsAny<CancellationToken>()), Times.Never);
            saved = null;
            var call = Draft(); call.Instant = true;
            await controller.Create(call);
            Assert.True(saved!.HrmMeeting!.Instant);
            // The answerer may arrive before the caller.
            var ticket = Assert.IsType<OkObjectResult>(await controller.Ticket(saved.ConferenceId, As("staff-b")));
            mediator.Verify(m => m.Send(It.Is<Strive.Core.Services.ConferenceControl.Requests.OpenConferenceRequest>(r => r.ConferenceId == saved.ConferenceId), It.IsAny<CancellationToken>()), Times.Once);
            openConferences.Setup(o => o.IsOpen(saved.ConferenceId)).ReturnsAsync(true);
            Assert.IsType<OkObjectResult>(await controller.Ticket(saved.ConferenceId, As("staff-a")));
            mediator.Verify(m => m.Send(It.IsAny<Strive.Core.Services.ConferenceControl.Requests.OpenConferenceRequest>(), It.IsAny<CancellationToken>()), Times.Once);
            var value = System.Text.Json.JsonSerializer.Serialize(ticket.Value);
            var redeemed = Assert.IsType<OkObjectResult>(await controller.Redeem(saved.ConferenceId, new HrmMeetingsController.Redemption { Ticket = System.Text.Json.JsonDocument.Parse(value).RootElement.GetProperty("ticket").GetString()! }));
            var answered = System.Text.Json.JsonSerializer.Serialize(redeemed.Value);
            Assert.Contains("\"instant\":true", answered);
            Assert.Contains("\"caller\":false", answered);
            var own = System.Text.Json.JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(await controller.Ticket(saved.ConferenceId, As("staff-a"))).Value);
            var started = Assert.IsType<OkObjectResult>(await controller.Redeem(saved.ConferenceId, new HrmMeetingsController.Redemption { Ticket = System.Text.Json.JsonDocument.Parse(own).RootElement.GetProperty("ticket").GetString()! }));
            Assert.Contains("\"caller\":true", System.Text.Json.JsonSerializer.Serialize(started.Value));
        }
        [Fact] public async Task ConfirmedHostsCanOpenExistingRoomsAndOthersStayParticipants()
        {
            await controller.Create(Draft());
            var results = new System.Collections.Generic.Queue<OptimisticUpdateResult>(new[] { OptimisticUpdateResult.ConcurrencyException, OptimisticUpdateResult.Ok });
            repo.Setup(r => r.Update(It.IsAny<Conference>())).ReturnsAsync(() => {
                var result = results.Dequeue();
                if (result != OptimisticUpdateResult.Ok) saved!.Configuration.Moderators = saved.Configuration.Moderators.Take(1).ToList();
                return result; });
            HrmMeetingsController.Join Request(string employee, bool host) => new() { Organization = "org-a", Employee = employee, Name = "Test", AuthorizedUntil = DateTimeOffset.UtcNow.AddMinutes(30), Host = host };
            Assert.IsType<OkObjectResult>(await controller.Ticket(saved!.ConferenceId, Request("staff-b", false)));
            Assert.Single(saved.Configuration.Moderators);
            Assert.IsType<NotFoundResult>(await controller.Ticket(saved.ConferenceId, Request("uninvited", true)));
            Assert.Single(saved.Configuration.Moderators);
            Assert.IsType<OkObjectResult>(await controller.Ticket(saved.ConferenceId, Request("staff-b", true)));
            Assert.IsType<OkObjectResult>(await controller.Ticket(saved.ConferenceId, Request("staff-b", true)));
            Assert.Equal(new[] { HrmMeetingBridge.ParticipantId("org-a", "staff-a"), HrmMeetingBridge.ParticipantId("org-a", "staff-b") }, saved.Configuration.Moderators);
            repo.Verify(r => r.Update(It.IsAny<Conference>()), Times.Exactly(2));
            mediator.Verify(m => m.Publish(It.IsAny<ConferencePatchedNotification>(), It.IsAny<CancellationToken>()), Times.Once);
            Assert.IsType<OkObjectResult>(await controller.Create(Draftlike(saved)));
        }
        [Theory, InlineData(true, 1), InlineData(false, 2)] public async Task BackupHostsAreAddedOnlyWhileNobodyHasStarted(bool started, int hosts)
        {
            await controller.Create(Draft());
            repo.Setup(r => r.Update(It.IsAny<Conference>())).ReturnsAsync(OptimisticUpdateResult.Ok);
            openConferences.Setup(o => o.IsOpen(saved!.ConferenceId)).ReturnsAsync(started);
            Assert.IsType<OkObjectResult>(await controller.Ticket(saved!.ConferenceId, new HrmMeetingsController.Join { Organization = "org-a", Employee = "staff-b", Name = "Test",
                AuthorizedUntil = DateTimeOffset.UtcNow.AddMinutes(30), Host = true, OnlyIfNotStarted = true }));
            Assert.Equal(hosts, saved.Configuration.Moderators.Count);
        }
        private static HrmMeetingsController.Provision Draftlike(Conference meeting) => new() { Organization = "org-a", ExternalId = "external-a", Organizer = "staff-a", Title = meeting.Configuration.Name!,
            StartsAt = meeting.Configuration.StartTime!.Value, EndsAt = meeting.HrmMeeting!.EndsAt, Participants = new[] { "staff-a", "staff-b" } };
        private static MeetingPartner WellPalm() => new() { Key = "well-palm", Name = "Well Palm", ServiceSecret = new string('f', 64), PortalOrigin = "https://care.example.test" };
        private void CallAs(string secret) => controller.Request.Headers["X-GOS-HRM-Service"] = secret;
        private static HrmMeetingsController.Join JoinAs(string employee) => new() { Organization = "org-a", Employee = employee, Name = "Test", AuthorizedUntil = DateTimeOffset.UtcNow.AddMinutes(30) };
        [Fact] public async Task PartnersAndHrmCannotReachEachOthersMeetings()
        {
            var partner = WellPalm(); settings.Partners = new[] { partner };
            await controller.Create(Draft()); var hrms = saved!;
            Assert.Null(hrms.HrmMeeting!.Partner);
            CallAs(partner.ServiceSecret);
            Assert.IsType<NotFoundResult>(await controller.Ticket(hrms.ConferenceId, JoinAs("staff-a")));
            saved = null; Assert.IsType<OkObjectResult>(await controller.Create(Draft()));
            Assert.Equal("well-palm", saved!.HrmMeeting!.Partner); Assert.NotEqual(hrms.ConferenceId, saved.ConferenceId);
            Assert.IsType<OkObjectResult>(await controller.Ticket(saved.ConferenceId, JoinAs("staff-a")));
            CallAs(settings.ServiceSecret);
            Assert.IsType<NotFoundResult>(await controller.Ticket(saved.ConferenceId, JoinAs("staff-a")));
        }
        [Fact] public async Task PartnerMeetingsOpenOnlyInsideTheirOwnPortal()
        {
            var partner = WellPalm(); settings.Partners = new[] { partner }; CallAs(partner.ServiceSecret); await controller.Create(Draft());
            string Json(IActionResult result) => System.Text.Json.JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(result).Value);
            var bootstrap = Json(await controller.BootstrapMeeting(saved!.ConferenceId));
            Assert.Contains(partner.PortalOrigin, bootstrap); Assert.Contains("Well Palm", bootstrap); Assert.Contains("\"partner\":true", bootstrap);
            Assert.Contains("\"portalLogo\":null", bootstrap);
            partner.LogoUrl = "https://cdn.test/well-palm.png";
            Assert.Contains("\"portalLogo\":\"https://cdn.test/well-palm.png\"", Json(await controller.BootstrapMeeting(saved.ConferenceId)));
            partner.LogoUrl = "http://cdn.test/well-palm.png"; // never a plain http picture inside the meeting
            Assert.Contains("\"portalLogo\":null", Json(await controller.BootstrapMeeting(saved.ConferenceId)));
            partner.LogoUrl = "";
            Assert.IsType<BadRequestResult>(await controller.BootstrapMeeting(saved.ConferenceId, settings.PortalOrigin));
            var join = JoinAs("staff-a"); join.ParentOrigin = settings.PortalOrigin;
            Assert.IsType<BadRequestResult>(await controller.Ticket(saved.ConferenceId, join));
            Assert.Contains(partner.PortalOrigin, Json(await controller.Ticket(saved.ConferenceId, JoinAs("staff-a"))));
            CallAs(settings.ServiceSecret); saved = null; await controller.Create(Draft());
            Assert.IsType<BadRequestResult>(await controller.BootstrapMeeting(saved!.ConferenceId, partner.PortalOrigin));
            // Removing the partner closes its meetings.
            CallAs(partner.ServiceSecret); saved = null; await controller.Create(Draft()); settings.Partners = Array.Empty<MeetingPartner>();
            Assert.IsType<NotFoundResult>(await controller.BootstrapMeeting(saved!.ConferenceId));
            Assert.IsType<UnauthorizedObjectResult>(await controller.Ticket(saved.ConferenceId, JoinAs("staff-a")));
        }
        [Theory] [InlineData("", "https://care.example.test")] [InlineData("short", "https://care.example.test")] [InlineData("same", "https://care.example.test")] [InlineData("good", "http://care.example.test")] [InlineData("good", "")]
        public async Task HalfConfiguredPartnersAreIgnored(string secret, string origin)
        {
            var partner = WellPalm(); partner.PortalOrigin = origin;
            partner.ServiceSecret = secret == "good" ? partner.ServiceSecret : secret == "same" ? settings.ServiceSecret : secret;
            settings.Partners = new[] { partner }; CallAs(partner.ServiceSecret);
            var result = await controller.Create(Draft());
            if (secret == "same") { Assert.IsType<OkObjectResult>(result); Assert.Null(saved!.HrmMeeting!.Partner); }
            else { Assert.IsType<UnauthorizedObjectResult>(result); Assert.Null(saved); }
        }
        [Fact] public async Task JoinWindowIsEnforced()
        {
            var draft = Draft(); draft.StartsAt = DateTimeOffset.UtcNow.AddDays(1); draft.EndsAt = draft.StartsAt.AddHours(1); await controller.Create(draft);
            Assert.IsType<ConflictObjectResult>(await controller.Ticket(saved!.ConferenceId, new HrmMeetingsController.Join { Organization = "org-a", Employee = "staff-b", Name = "Test", AuthorizedUntil = DateTimeOffset.UtcNow.AddHours(1) }));
        }
    }
}
