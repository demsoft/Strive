using System;
using System.Threading;
using System.Threading.Tasks;
using MediatR;
using Strive.Core.Services.ConferenceControl.Gateways;
using Strive.Core.Services.DeviceRecording.Gateways;
using Strive.Core.Services.DeviceRecording.Requests;
using Strive.Core.Services.Synchronization.Requests;

namespace Strive.Core.Services.DeviceRecording.UseCases
{
    public class StartDeviceRecordingUseCase : IRequestHandler<StartDeviceRecordingRequest>
    {
        private readonly IDeviceRecordingRepository _repository;
        private readonly IJoinedParticipantsRepository _joinedParticipantsRepository;
        private readonly IMediator _mediator;
        private readonly TimeProvider _timeProvider;

        public StartDeviceRecordingUseCase(IDeviceRecordingRepository repository,
            IJoinedParticipantsRepository joinedParticipantsRepository, IMediator mediator, TimeProvider timeProvider)
        {
            _repository = repository;
            _joinedParticipantsRepository = joinedParticipantsRepository;
            _mediator = mediator;
            _timeProvider = timeProvider;
        }

        public async Task Handle(StartDeviceRecordingRequest request, CancellationToken cancellationToken)
        {
            var participant = request.Participant;

            bool started;

            // The participant left notification, which removes the started hand, is published under this lock. Without
            // it, a request that is processed while the participant leaves would put the participant back in the list.
            await using (await _joinedParticipantsRepository.LockParticipantJoin(participant))
            {
                if (!await _joinedParticipantsRepository.IsParticipantJoined(participant)) return;

                started = await _repository.Start(participant, _timeProvider.GetUtcNow());
            }

            if (started)
                await _mediator.Send(new UpdateSynchronizedObjectRequest(participant.ConferenceId,
                    SynchronizedDeviceRecordings.SyncObjId), cancellationToken);
        }
    }
}
