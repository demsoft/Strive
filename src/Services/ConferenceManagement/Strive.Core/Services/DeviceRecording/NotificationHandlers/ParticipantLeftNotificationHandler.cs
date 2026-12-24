using System.Threading;
using System.Threading.Tasks;
using MediatR;
using Strive.Core.Services.ConferenceControl.Notifications;
using Strive.Core.Services.DeviceRecording.Gateways;
using Strive.Core.Services.Synchronization.Requests;

namespace Strive.Core.Services.DeviceRecording.NotificationHandlers
{
    public class ParticipantLeftNotificationHandler : INotificationHandler<ParticipantLeftNotification>
    {
        private readonly IDeviceRecordingRepository _repository;
        private readonly IMediator _mediator;

        public ParticipantLeftNotificationHandler(IDeviceRecordingRepository repository, IMediator mediator)
        {
            _repository = repository;
            _mediator = mediator;
        }

        public async Task Handle(ParticipantLeftNotification notification, CancellationToken cancellationToken)
        {
            // published under the participant join lock
            if (await _repository.Stop(notification.Participant))
                await _mediator.Send(new UpdateSynchronizedObjectRequest(notification.Participant.ConferenceId,
                    SynchronizedDeviceRecordings.SyncObjId), cancellationToken);
        }
    }
}
