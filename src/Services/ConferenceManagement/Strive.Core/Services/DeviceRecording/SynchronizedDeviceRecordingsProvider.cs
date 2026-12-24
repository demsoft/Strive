using System.Threading.Tasks;
using Strive.Core.Services.DeviceRecording.Gateways;
using Strive.Core.Services.Synchronization;

namespace Strive.Core.Services.DeviceRecording
{
    public class SynchronizedDeviceRecordingsProvider : SynchronizedObjectProviderForAll<SynchronizedDeviceRecordings>
    {
        private readonly IDeviceRecordingRepository _repository;

        public SynchronizedDeviceRecordingsProvider(IDeviceRecordingRepository repository)
        {
            _repository = repository;
        }

        public override string Id { get; } = SynchronizedDeviceRecordings.SyncObjId.Id;

        protected override async ValueTask<SynchronizedDeviceRecordings> InternalFetchValue(string conferenceId)
        {
            return new SynchronizedDeviceRecordings(await _repository.GetAll(conferenceId));
        }
    }
}
