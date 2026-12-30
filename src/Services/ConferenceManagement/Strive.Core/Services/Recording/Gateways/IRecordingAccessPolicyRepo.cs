using System.Threading.Tasks;

namespace Strive.Core.Services.Recording.Gateways
{
    public interface IRecordingAccessPolicyRepo
    {
        Task<RecordingAccessPolicy?> Find(string owner);

        Task Save(RecordingAccessPolicy policy);
    }
}
