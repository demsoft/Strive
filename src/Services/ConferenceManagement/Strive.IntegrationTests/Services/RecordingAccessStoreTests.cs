using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using Strive.Core.Services.Recording;
using Strive.Infrastructure.Data;
using Strive.Infrastructure.Data.Repos;
using Xunit;

namespace Strive.IntegrationTests.Services
{
    /// <summary>Access requests against a real database: added in place, replaced only from the status that was read.</summary>
    public class RecordingAccessStoreTests : IClassFixture<MongoDbFixture>
    {
        private readonly IOptions<MongoDbOptions> options;

        public RecordingAccessStoreTests(MongoDbFixture mongo)
        {
            options = Options.Create(new MongoDbOptions
            {
                ConnectionString = mongo.Runner.ConnectionString, DatabaseName = "access-" + Guid.NewGuid().ToString("N"),
                // a settings file from before the approver store existed
                CollectionNames = new Dictionary<string, string> {{"ConferenceRecording", "Recording"}},
            });
        }

        private static RecordingAccessRequest Request(string id) => new()
        {
            RequestId = id, RequestedBy = "hrm-a", RequestedByEmployee = "digest-a", Reason = "A complaint was raised",
            RequestedAt = new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.Zero),
        };

        [Fact]
        public async Task RequestsAreAddedInPlace_SurviveAnUpdateOfTheRecording_AndAreDecidedOnce()
        {
            var repo = new RecordingRepo(options);
            var recording = new ConferenceRecording("rec-00001", "conf-1", "hrm-caller", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(30), "share-1");
            Assert.True(await repo.TryCreate(recording));
            // the recorder finishing rewrites the whole recording while it has no requests yet
            recording.Status = RecordingStatus.Ready; recording.StorageKey = "k";
            await repo.Update(recording);

            await repo.AddAccessRequest("rec-00001", Request("one"));
            await repo.AddAccessRequest("rec-00001", Request("two"));
            var read = (await repo.FindById("rec-00001"))!;
            Assert.Equal(new[] {"one", "two"}, read.AccessRequests!.Select(r => r.RequestId));
            Assert.Equal(RecordingStatus.Ready, read.Status);
            Assert.Equal(new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.Zero), read.AccessRequests![0].RequestedAt);

            var decided = read.AccessRequests![1];
            decided.Status = RecordingAccessStatus.Approved; decided.DecidedByEmployee = "digest-caller";
            decided.AccessUntil = DateTimeOffset.UtcNow.AddDays(7);
            Assert.True(await repo.ReplaceAccessRequest("rec-00001", decided, RecordingAccessStatus.Pending));
            // somebody else deciding from the same stale read loses
            Assert.False(await repo.ReplaceAccessRequest("rec-00001", decided, RecordingAccessStatus.Pending));

            read = (await repo.FindById("rec-00001"))!;
            Assert.Equal(RecordingAccessStatus.Pending, read.AccessRequests![0].Status);
            Assert.Equal(RecordingAccessStatus.Approved, read.AccessRequests![1].Status);
            Assert.True(read.AccessRequests![1].Opens("hrm-a", DateTimeOffset.UtcNow));
            // rewriting the recording keeps the requests
            read.DurationSeconds = 12; await repo.Update(read);
            Assert.Equal(2, (await repo.FindById("rec-00001"))!.AccessRequests!.Count);
        }

        [Fact]
        public async Task TheApproverIsOnePersonPerOrganization_AndNamingAgainReplacesThem()
        {
            var repo = new RecordingAccessPolicyRepo(options);
            Assert.Null(await repo.Find("hrm:org-a"));
            await repo.Save(new RecordingAccessPolicy {Id = "hrm:org-a", ApproverEmployee = "digest-boss", SetByEmployee = "digest-admin", SetAt = DateTimeOffset.UtcNow});
            await repo.Save(new RecordingAccessPolicy {Id = "hrm:org-b", ApproverEmployee = "digest-other", SetAt = DateTimeOffset.UtcNow});
            await repo.Save(new RecordingAccessPolicy {Id = "hrm:org-a", ApproverEmployee = "digest-new", SetAt = DateTimeOffset.UtcNow});
            Assert.Equal("digest-new", (await repo.Find("hrm:org-a"))!.ApproverEmployee);
            Assert.Equal("digest-other", (await repo.Find("hrm:org-b"))!.ApproverEmployee);
        }
    }
}
