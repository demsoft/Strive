using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using Strive.Core.Services.Recording;
using Strive.Core.Services.Recording.Gateways;

namespace Strive.Infrastructure.Data.Repos
{
    public class RecordingAccessPolicyRepo : MongoRepo<RecordingAccessPolicy>, IRecordingAccessPolicyRepo
    {
        public RecordingAccessPolicyRepo(IOptions<MongoDbOptions> options) : base(options)
        {
        }

        public Task<RecordingAccessPolicy?> Find(string owner)
        {
            return Collection.Find(x => x.Id == owner).FirstOrDefaultAsync()!;
        }

        public Task Save(RecordingAccessPolicy policy)
        {
            return Collection.ReplaceOneAsync(x => x.Id == policy.Id, policy, new ReplaceOptions {IsUpsert = true});
        }
    }
}
