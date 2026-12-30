using System;
using System.Threading;
using System.Threading.Tasks;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Strive.Core.Interfaces;
using Strive.Core.Services.ConferenceManagement.Requests;
using Strive.Core.Services.Recording.Gateways;
using Strive.Core.Services.Recording.Requests;
using Strive.Core.Services.Synchronization.Requests;

namespace Strive.Core.Services.Recording.UseCases
{
    public class StartRecordingUseCase : IRequestHandler<StartRecordingRequest, SuccessOrError<Unit>>
    {
        private readonly IMediator _mediator;
        private readonly IRecordingRepo _repository;
        private readonly IRecorderClient _recorder;
        private readonly IRecorderJoinTokenFactory _tokenFactory;
        private readonly RecordingOptions _options;
        private readonly TimeProvider _timeProvider;
        private readonly ILogger<StartRecordingUseCase> _logger;
        private readonly IRecordingStorage _storage;

        public StartRecordingUseCase(IMediator mediator, IRecordingRepo repository, IRecorderClient recorder,
            IRecorderJoinTokenFactory tokenFactory, IOptions<RecordingOptions> options, TimeProvider timeProvider,
            ILogger<StartRecordingUseCase> logger, IRecordingStorage storage)
        {
            _mediator = mediator;
            _repository = repository;
            _recorder = recorder;
            _tokenFactory = tokenFactory;
            _options = options.Value;
            _timeProvider = timeProvider;
            _logger = logger;
            _storage = storage;
        }

        public async Task<SuccessOrError<Unit>> Handle(StartRecordingRequest request,
            CancellationToken cancellationToken)
        {
            var (conferenceId, participantId) = request.Participant;

            var conference = await _mediator.Send(new FindConferenceByIdRequest(conferenceId), cancellationToken);
            if (!_options.Enabled || !conference.Configuration.Recording.IsEnabled) return RecordingError.NotEnabled;

            // A meeting of another application records into its organization's allowance: nothing starts once it is used up.
            var hrm = conference.HrmMeeting;
            if (hrm?.RecordingLimitBytes is { } limit &&
                await _repository.SumSizeOfHrmOwner(hrm.RecordingOwner) >= limit) return RecordingError.StorageFull;

            var now = _timeProvider.GetUtcNow();
            var recordingId = RecordingTokens.CreateRecordingId();
            var recording = new ConferenceRecording(recordingId, conferenceId, participantId, now,
                now.AddDays(_options.RetentionDays), RecordingTokens.CreateShareToken())
                {
                    Kind = request.Kind, HrmOwner = hrm?.RecordingOwner,
                    // A meeting of another application is kept in that application's own storage, when it has one.
                    Storage = hrm == null ? null : _storage.StoreFor(hrm.Partner ?? "hrm"),
                };

            // the repository refuses a second unfinished recording of the same conference, this also covers two
            // moderators pressing the button at the same time
            if (!await _repository.TryCreate(recording)) return RecordingError.AlreadyRecording;

            await UpdateSyncObject(conferenceId, cancellationToken);

            var storageKey = RecordingTokens.BuildStorageKey(conferenceId, recordingId, request.Kind);
            var tracksStorageKey = request.Kind == RecordingKind.Rehearsal
                ? RecordingTokens.BuildTracksStorageKey(conferenceId, recordingId)
                : null;
            var maxDuration = TimeSpan.FromMinutes(_options.MaxDurationMinutes);
            var token = _tokenFactory.Create(recordingId, conferenceId, maxDuration + TimeSpan.FromMinutes(15));

            try
            {
                await _recorder.Start(
                    new RecorderStartCommand(recordingId, conferenceId, token, storageKey,
                        _options.MaxDurationMinutes, request.Kind, tracksStorageKey, recording.Storage),
                    cancellationToken);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "The recorder could not be started for recording {recordingId}", recordingId);

                recording.Status = RecordingStatus.Failed;
                recording.FailureReason = "The recorder could not be started.";
                recording.EndedAt = _timeProvider.GetUtcNow();
                await _repository.Update(recording);
                await UpdateSyncObject(conferenceId, cancellationToken);

                return RecordingError.StartFailed;
            }

            return Unit.Value;
        }

        private async Task UpdateSyncObject(string conferenceId, CancellationToken cancellationToken)
        {
            await _mediator.Send(new UpdateSynchronizedObjectRequest(conferenceId, SynchronizedRecording.SyncObjId),
                cancellationToken);
        }
    }
}
