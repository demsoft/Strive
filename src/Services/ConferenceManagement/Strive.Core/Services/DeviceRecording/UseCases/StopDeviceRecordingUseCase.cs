using System.Threading;
using System.Threading.Tasks;
using MediatR;
using Strive.Core.Services.ConferenceControl.Gateways;
using Strive.Core.Services.DeviceRecording.Gateways;
using Strive.Core.Services.DeviceRecording.Requests;
using Strive.Core.Services.Synchronization.Requests;

namespace Strive.Core.Services.DeviceRecording.UseCases
{
    public class StopDeviceRecordingUseCase : IRequestHandler<StopDeviceRecordingRequest>
    {
        private readonly IDeviceRecordingRepository _repository;
        private readonly IJoinedParticipantsRepository _joinedParticipantsRepository;
        private readonly IMediator _mediator;

        public StopDeviceRecordingUseCase(IDeviceRecordingRepository repository,
            IJoinedParticipantsRepository joinedParticipantsRepository, IMediator mediator)
        {
            _repository = repository;
            _joinedParticipantsRepository = joinedParticipantsRepository;
            _mediator = mediator;
        }

        public async Task Handle(StopDeviceRecordingRequest request, CancellationToken cancellationToken)
        {
            var participant = request.Participant;

            bool lowered;
            await using (await _joinedParticipantsRepository.LockParticipantJoin(participant))
            {
                lowered = await _repository.Stop(participant);
            }

            if (lowered)
                await _mediator.Send(new UpdateSynchronizedObjectRequest(participant.ConferenceId,
                    SynchronizedDeviceRecordings.SyncObjId), cancellationToken);
        }
    }
}
