using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Moq;
using Strive.Controllers;
using Strive.Core.Domain.Entities;
using Strive.Core.Services.ConferenceManagement.Gateways;
using Strive.Core.Services.Recording;
using Strive.Core.Services.Recording.Gateways;
using Strive.Hrm;
using Xunit;

namespace Strive.Tests.Controllers
{
    /// <summary>Somebody who was not on a call opens its recording only through a reasoned, decided, time-limited request.</summary>
    public class HrmRecordingAccessTests
    {
        private const string Org = "org-a";
        private sealed class Clock : TimeProvider
        {
            public DateTimeOffset Now = new(2026, 12, 30, 9, 0, 0, TimeSpan.Zero);
            public override DateTimeOffset GetUtcNow() => Now;
        }
        private readonly Clock clock = new();
        private readonly ConferenceRecording recording;
        private readonly Conference meeting;
        private RecordingAccessPolicy? policy;
        private readonly HrmRecordingsController controller;
        private readonly HrmMeetingOptions settings = new() { Enabled = true, ServiceSecret = new string('a', 64), SessionSecret = new string('b', 64), PortalOrigin = "https://hrm.example.test", MeetingOrigin = "https://meet.example.test" };
        private static string Person(string employee) => HrmMeetingBridge.ParticipantId(Org, employee);

        public HrmRecordingAccessTests()
        {
            meeting = new Conference("conf-1") { HrmMeeting = new HrmMeetingOwnership { Organization = Org, ExternalId = "x", Instant = true, Participants = new[] { Person("caller"), Person("answerer") } } };
            recording = new ConferenceRecording("rec-00001", "conf-1", Person("caller"), clock.Now.AddHours(-1), clock.Now.AddDays(30), "share")
                { HrmOwner = ":" + Org, Status = RecordingStatus.Ready, StorageKey = "recordings/conf-1/rec-00001.mp4" };
            var recordings = new Mock<IRecordingRepo>();
            recordings.Setup(r => r.FindById("rec-00001")).ReturnsAsync(recording);
            recordings.Setup(r => r.FindOfHrmOwner(":" + Org, It.IsAny<int>())).ReturnsAsync(new[] { recording });
            recordings.Setup(r => r.AddAccessRequest("rec-00001", It.IsAny<RecordingAccessRequest>()))
                .Callback<string, RecordingAccessRequest>((_, r) => (recording.AccessRequests ??= new List<RecordingAccessRequest>()).Add(r)).Returns(Task.CompletedTask);
            recordings.Setup(r => r.ReplaceAccessRequest("rec-00001", It.IsAny<RecordingAccessRequest>(), It.IsAny<string>())).ReturnsAsync(true);
            var conferences = new Mock<IConferenceRepo>();
            conferences.Setup(c => c.FindById("conf-1")).ReturnsAsync(meeting);
            var policies = new Mock<IRecordingAccessPolicyRepo>();
            policies.Setup(p => p.Find(":" + Org)).ReturnsAsync(() => policy);
            policies.Setup(p => p.Save(It.IsAny<RecordingAccessPolicy>())).Callback<RecordingAccessPolicy>(p => policy = p).Returns(Task.CompletedTask);
            var storage = new Mock<IRecordingStorage>();
            storage.Setup(s => s.GetPlaybackUrl(It.IsAny<string>(), It.IsAny<TimeSpan>())).Returns(new Uri("https://storage.test/play"));
            controller = new HrmRecordingsController(new HrmMeetingBridge(settings), recordings.Object, storage.Object, conferences.Object,
                new Mock<IMediator>().Object, Options.Create(new RecordingOptions { Enabled = true }), policies.Object, clock);
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
            controller.Request.Headers["X-GOS-HRM-Service"] = settings.ServiceSecret;
        }

        private Task<IActionResult> Play(string employee) =>
            controller.Playback("rec-00001", new HrmRecordingsController.Scope { Organization = Org, Employee = employee });
        private Task<IActionResult> Ask(string employee, string reason = "Complaint raised about this call") =>
            controller.Ask("rec-00001", new HrmRecordingsController.AccessAsk { Organization = Org, Employee = employee, Reason = reason });
        private Task<IActionResult> Decide(string employee, bool approve, bool confidential = false) =>
            controller.Decide("rec-00001", recording.AccessRequests!.Last().RequestId,
                new HrmRecordingsController.AccessDecision { Organization = Org, Employee = employee, Approve = approve, Confidential = confidential });
        private Task<IActionResult> Escalate(string employee) =>
            controller.Escalate("rec-00001", recording.AccessRequests!.Last().RequestId,
                new HrmRecordingsController.AccessEscalation { Organization = Org, Employee = employee, Reason = "The matter is about the caller" });
        private Task Name(string? approver) =>
            controller.SetApprover(new HrmRecordingsController.ApproverChoice { Organization = Org, Employee = "admin", Approver = approver });

        [Fact]
        public async Task AskingOpensNothingUntilThePersonWhoRecordedApproves_AndItRunsOut()
        {
            Assert.IsType<NotFoundResult>(await Play("hr"));
            Assert.IsType<OkObjectResult>(await Ask("hr"));
            Assert.IsType<NotFoundResult>(await Play("hr"));
            Assert.IsType<OkObjectResult>(await Decide("caller", true));
            Assert.IsType<OkObjectResult>(await Play("hr"));
            clock.Now = clock.Now.AddDays(7).AddMinutes(1);
            Assert.IsType<NotFoundResult>(await Play("hr"));
        }

        [Fact]
        public async Task OnlyThePersonWhoRecordedDecides_NeverWhoAsked_NorSomebodyElseOnTheCall()
        {
            await Ask("hr");
            Assert.IsType<NotFoundResult>(await Decide("hr", true));
            Assert.IsType<NotFoundResult>(await Decide("answerer", true));
            await Name("boss");
            Assert.IsType<NotFoundResult>(await Decide("boss", true));
            Assert.Equal(RecordingAccessStatus.Pending, recording.AccessRequests!.Single().Status);
            Assert.IsType<OkObjectResult>(await Decide("caller", false));
            Assert.IsType<ConflictObjectResult>(await Decide("caller", true));
            Assert.IsType<NotFoundResult>(await Play("hr"));
        }

        [Fact]
        public async Task EscalationNeedsANamedApprover_ThenOnlyTheyDecide_AndMayHoldItBack()
        {
            await Ask("hr");
            Assert.IsType<ConflictObjectResult>(await Escalate("hr"));
            await Name("boss");
            Assert.IsType<NotFoundResult>(await Escalate("answerer"));
            await Decide("caller", false);
            Assert.IsType<OkObjectResult>(await Escalate("hr"));
            var request = recording.AccessRequests!.Single();
            Assert.True(request.Escalated); Assert.True(request.RecorderDeclined); Assert.Equal(RecordingAccessStatus.Pending, request.Status);
            Assert.IsType<NotFoundResult>(await Decide("caller", true));
            Assert.IsType<OkObjectResult>(await Decide("boss", true, true));
            Assert.True(request.Confidential);
            Assert.IsType<OkObjectResult>(await Play("hr"));
            // Held back: the people on the call do not see it in their list.
            var list = Assert.IsType<OkObjectResult>(await controller.List(new HrmRecordingsController.Scope { Organization = Org, Employee = "answerer" }));
            Assert.DoesNotContain("The matter is about", JsonSerializer.Serialize(list.Value));
            Assert.DoesNotContain("\"requestedBy\":\"hr\"", JsonSerializer.Serialize(list.Value));
        }

        [Fact]
        public async Task TheApproverOpensItThemself_OnAReason_AndThePeopleOnTheCallSeeThat()
        {
            await Name("boss");
            Assert.IsType<BadRequestObjectResult>(await Ask("boss", "          short   "));
            Assert.IsType<NotFoundResult>(await Play("boss"));
            Assert.IsType<OkObjectResult>(await Ask("boss"));
            var request = recording.AccessRequests!.Single();
            Assert.True(request.Own); Assert.Equal("boss", request.DecidedByEmployee);
            Assert.IsType<OkObjectResult>(await Play("boss"));
            var list = Assert.IsType<OkObjectResult>(await controller.List(new HrmRecordingsController.Scope { Organization = Org, Employee = "answerer" }));
            Assert.Contains("\"requestedBy\":\"boss\"", JsonSerializer.Serialize(list.Value));
            Assert.IsType<ConflictObjectResult>(await Ask("boss"));
        }

        [Fact]
        public async Task SomebodyWhoWasOnTheCallHasNothingToAskFor_AndARequestWaitsOnlyOnce()
        {
            Assert.IsType<ConflictObjectResult>(await Ask("answerer"));
            await Ask("hr");
            Assert.IsType<ConflictObjectResult>(await Ask("hr"));
            var access = Assert.IsType<OkObjectResult>(await controller.Access(new HrmRecordingsController.AccessScope { Organization = Org, Employee = "caller" }));
            var json = JsonSerializer.Serialize(access.Value);
            Assert.Contains("\"waiting\":[{", json); Assert.Contains("\"catalogue\":[]", json);
            var nobody = Assert.IsType<OkObjectResult>(await controller.Access(new HrmRecordingsController.AccessScope { Organization = Org, Employee = "answerer" }));
            Assert.Contains("\"waiting\":[]", JsonSerializer.Serialize(nobody.Value));
        }
    }
}
