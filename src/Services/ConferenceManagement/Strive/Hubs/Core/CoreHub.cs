using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Autofac;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.JsonPatch;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using Strive.Core;
using Strive.Core.Errors;
using Strive.Core.Extensions;
using Strive.Core.Interfaces;
using Strive.Core.Services;
using Strive.Core.Services.BreakoutRooms;
using Strive.Core.Services.BreakoutRooms.Requests;
using Strive.Core.Services.Chat;
using Strive.Core.Services.Chat.Requests;
using Strive.Core.Services.ConferenceControl;
using Strive.Core.Services.ConferenceControl.Gateways;
using Strive.Core.Services.ConferenceControl.Notifications;
using Strive.Core.Services.ConferenceControl.Requests;
using Strive.Core.Services.Equipment.Requests;
using Strive.Core.Services.DeviceRecording.Requests;
using Strive.Core.Services.HandRaise.Requests;
using Strive.Core.Services.Latency;
using Strive.Core.Services.Latency.Requests;
using Strive.Core.Services.LessonMode.Requests;
using Strive.Core.Services.Metronome.Requests;
using Strive.Core.Services.WatchTogether.Requests;
using Strive.Core.Services.Lobby.Requests;
using Strive.Core.Services.Media;
using Strive.Core.Services.Media.Requests;
using Strive.Core.Services.Permissions;
using Strive.Core.Services.Permissions.Requests;
using Strive.Core.Services.Permissions.Responses;
using Strive.Core.Services.Poll.Requests;
using Strive.Core.Services.Reactions.Requests;
using Strive.Core.Services.Payments.Requests;
using Strive.Core.Services.Recording;
using Strive.Core.Services.Recording.Requests;
using Strive.Infrastructure.Recording;
using Strive.Core.Services.Rooms;
using Strive.Core.Services.Rooms.Requests;
using Strive.Core.Services.Scenes;
using Strive.Core.Services.Scenes.Providers.TalkingStick.Requests;
using Strive.Core.Services.Scenes.Requests;
using Strive.Core.Services.Synchronization.Extensions;
using Strive.Core.Services.WhiteboardService;
using Strive.Core.Services.WhiteboardService.Requests;
using Strive.Core.Services.WhiteboardService.Responses;
using Strive.Core.Utilities;
using Strive.Extensions;
using Strive.Hubs.Core.Dtos;
using Strive.Hubs.Core.Responses;
using Strive.Hubs.Core.Services;
using Strive.Hubs.Core.Services.Middlewares;
using Strive.Hubs.Core.Validators.Extensions;
using Strive.Infrastructure.Extensions;
using Strive.Messaging.SFU.Dto;

namespace Strive.Hubs.Core
{
    [Authorize]
    public class CoreHub : ScopedHub, ISfuConnectionHub
    {
        private readonly ICoreHubConnections _connections;
        private readonly ILogger<CoreHub> _logger;
        private readonly IMediator _mediator;

        public CoreHub(ILifetimeScope scope) : base(scope)
        {
            _mediator = HubScope.Resolve<IMediator>();
            _connections = HubScope.Resolve<ICoreHubConnections>();
            _logger = HubScope.Resolve<ILogger<CoreHub>>();
        }

        private IServiceInvoker GetInvoker()
        {
            var participant = GetContextParticipant();
            return new ServiceInvoker(_mediator, new ServiceInvokerContext(this, HubScope, participant));
        }

        public override async Task OnConnectedAsync()
        {
            using (_logger.BeginMethodScope(new Dictionary<string, object> {{"connectionId", Context.ConnectionId}}))
            {
                _logger.LogDebug("Client {connectionId} tries to connect", Context.ConnectionId);

                try
                {
                    await HandleJoin();
                }
                catch (Exception e)
                {
                    var error = e.ToError();
                    _logger.LogWarning("Client join was not successful: {@error}", error);

                    await Clients.Caller.SendAsync(CoreHubMessages.OnConnectionError, error);
                    Context.Abort();
                }
            }
        }

        private async Task HandleJoin()
        {
            var participant = GetContextParticipant();
            var metadata = GetMetadata();
            var connectionId = Context.ConnectionId;

            await EnsureRecorderMayJoin(participant);
            await EnsureMayJoinPaidSession(participant);

            if (await _mediator.Send(new ShouldWaitInLobbyRequest(participant), Context.ConnectionAborted))
            {
                _logger.LogDebug("Participant {participant} has to wait in the lobby", participant);

                // notify the client first, a moderator may admit the participant immediately after entering
                await Clients.Caller.LobbyStatus(new LobbyStatusDto(LobbyStatus.Waiting), Context.ConnectionAborted);
                await _mediator.Send(new EnterLobbyRequest(participant, connectionId, metadata.DisplayName),
                    Context.ConnectionAborted);
                return;
            }

            await _mediator.Send(new JoinConferenceRequest(participant, connectionId, metadata),
                Context.ConnectionAborted);

            _connections.SetParticipant(participant.Id,
                new ParticipantConnection(participant.ConferenceId, Context.ConnectionId));
        }

        /// <summary>
        ///     A paid session can only be joined by its host and by people with a ticket. Recorders are checked
        ///     separately (they join with the token of a recording).
        /// </summary>
        private async Task EnsureMayJoinPaidSession(Participant participant)
        {
            if (GetHttpContext().User.IsInRole(RecorderOptions.RoleClaimValue)) return;

            var access = await _mediator.Send(new CheckSessionAccessRequest(participant), Context.ConnectionAborted);
            if (!access.Success) throw access.Error!.ToException();
        }

        /// <summary>
        ///     A recorder may only join the conference and the recording its token was created for, and only while that
        ///     recording runs.
        /// </summary>
        private async Task EnsureRecorderMayJoin(Participant participant)
        {
            var user = GetHttpContext().User;
            var isRecorder = user.IsInRole(RecorderOptions.RoleClaimValue);

            // nobody else may use the reserved ids of recorders
            if (!isRecorder)
            {
                if (RecorderParticipants.IsRecorder(participant.Id))
                    throw RecordingError.NotRecording.ToException();
                return;
            }

            var recordingId = user.FindFirst(JwtRecorderJoinTokenFactory.RecordingIdClaim)?.Value;
            var conferenceId = user.FindFirst(JwtRecorderJoinTokenFactory.ConferenceIdClaim)?.Value;

            if (recordingId == null || conferenceId != participant.ConferenceId ||
                !await _mediator.Send(new CheckRecorderMayJoinRequest(participant, recordingId),
                    Context.ConnectionAborted))
                throw RecordingError.NotRecording.ToException();
        }

        private Participant GetContextParticipant()
        {
            var httpContext = GetHttpContext();

            var conferenceId = httpContext.Request.Query["conferenceId"].ToString();
            if (!Strive.Hrm.HrmMeetingScope.AllowsRoom(httpContext.User, conferenceId))
                throw new HubException("This session belongs to another meeting.");
            var participantId = httpContext.User.GetUserId();

            return new Participant(conferenceId, participantId);
        }

        private async ValueTask<string?> GetParticipantRoomId(Participant participant)
        {
            var rooms = await _mediator.FetchSynchronizedObject<SynchronizedRooms>(participant.ConferenceId,
                SynchronizedRooms.SyncObjId);
            rooms.Participants.TryGetValue(participant.Id, out var roomId);
            return roomId;
        }

        private ParticipantMetadata GetMetadata()
        {
            var httpContext = GetHttpContext();
            var name = httpContext.User.Claims.FirstOrDefault(x => x.Type == "name")?.Value ?? string.Empty;

            return new ParticipantMetadata(name);
        }

        private HttpContext GetHttpContext()
        {
            var httpContext = Context.GetHttpContext();
            if (httpContext == null)
                throw ConferenceError.UnexpectedError("An unexpected error occurred: HttpContext is null")
                    .ToException();

            return httpContext;
        }

        public override async Task OnDisconnectedAsync(Exception? exception)
        {
            _logger.LogDebug(exception, "Connection {connectionId} disconnected", Context.ConnectionId);

            var participant = GetContextParticipant();
            var connectionId = Context.ConnectionId;

            var repo = HubScope.Resolve<IJoinedParticipantsRepository>();

            await using var @lock = await repo.LockParticipantJoin(participant);

            // the connection may have been waiting in the lobby, then it never joined
            await _mediator.Send(new LeaveLobbyRequest(participant, connectionId));

            if (_connections.TryRemoveParticipant(participant.Id,
                new ParticipantConnection(participant.ConferenceId, connectionId)))
            {
                _logger.LogDebug("Participant connection exists, publish ParticipantLeftNotification");
                await _mediator.Publish(new ParticipantLeftNotification(participant, connectionId),
                    @lock.HandleLostToken);
            }
            else
            {
                _logger.LogDebug("OnDisconnectedAsync() | Connection does not exist, dont publish notification");
            }
        }

        public Task<SuccessOrError<Unit>> OpenConference()
        {
            var (conferenceId, _) = GetContextParticipant();
            return GetInvoker().Create(new OpenConferenceRequest(conferenceId))
                .RequirePermissions(DefinedPermissions.Conference.CanOpenAndClose).Send();
        }

        public Task<SuccessOrError<Unit>> CloseConference()
        {
            var (conferenceId, _) = GetContextParticipant();
            return GetInvoker().Create(new CloseConferenceRequest(conferenceId))
                .RequirePermissions(DefinedPermissions.Conference.CanOpenAndClose).ConferenceMustBeOpen().Send();
        }

        public Task<SuccessOrError<Unit>> KickParticipant(KickParticipantRequestDto message)
        {
            var (conferenceId, _) = GetContextParticipant();
            return GetInvoker().Create(new KickParticipantRequest(new Participant(conferenceId, message.ParticipantId)))
                .ValidateObject(message).RequirePermissions(DefinedPermissions.Conference.CanKickParticipant)
                .ConferenceMustBeOpen().Send();
        }

        public Task<SuccessOrError<Unit>> StartRecording()
        {
            return GetInvoker().Create(new StartRecordingRequest(GetContextParticipant()))
                .RequirePermissions(DefinedPermissions.Recording.CanManage).ConferenceMustBeOpen().Send();
        }

        /// <summary>A rehearsal: sound only, in high quality, with a track for every voice and instrument</summary>
        public Task<SuccessOrError<Unit>> StartRehearsalRecording()
        {
            return GetInvoker().Create(new StartRecordingRequest(GetContextParticipant(), RecordingKind.Rehearsal))
                .RequirePermissions(DefinedPermissions.Recording.CanManage).ConferenceMustBeOpen().Send();
        }

        public Task<SuccessOrError<Unit>> StopRecording()
        {
            var (conferenceId, _) = GetContextParticipant();
            return GetInvoker().Create(new StopRecordingRequest(conferenceId))
                .RequirePermissions(DefinedPermissions.Recording.CanManage).Send();
        }

        public Task<SuccessOrError<Unit>> StartWatchTogether(StartWatchTogetherDto dto)
        {
            return GetInvoker().Create(new StartWatchTogetherRequest(GetContextParticipant(), dto.Url))
                .ValidateObject(dto).RequirePermissions(DefinedPermissions.WatchTogether.CanControl)
                .ConferenceMustBeOpen().Send();
        }

        public Task<SuccessOrError<Unit>> ControlWatchTogether(ControlWatchTogetherDto dto)
        {
            var (conferenceId, _) = GetContextParticipant();
            return GetInvoker()
                .Create(new ControlWatchTogetherRequest(conferenceId, dto.Action, dto.PositionSeconds, dto.Rate))
                .ValidateObject(dto).RequirePermissions(DefinedPermissions.WatchTogether.CanControl)
                .ConferenceMustBeOpen().Send();
        }

        public Task<SuccessOrError<Unit>> StopWatchTogether()
        {
            var (conferenceId, _) = GetContextParticipant();
            return GetInvoker().Create(new StopWatchTogetherRequest(conferenceId))
                .RequirePermissions(DefinedPermissions.WatchTogether.CanControl).Send();
        }

        /// <summary>A participant tells how good their connection is, to estimate the delay between musicians</summary>
        public Task<SuccessOrError<Unit>> ReportLatency(ReportLatencyDto dto)
        {
            return GetInvoker()
                .Create(new ReportLatencyRequest(GetContextParticipant(),
                    new LatencyReport(dto.RttMs, dto.JitterBufferMs, dto.OutputMs)))
                .ConferenceMustBeOpen().Send();
        }

        public Task<SuccessOrError<Unit>> StartMetronome(StartMetronomeDto dto)
        {
            return GetInvoker().Create(new StartMetronomeRequest(GetContextParticipant(), dto.Bpm, dto.BeatsPerBar))
                .ValidateObject(dto).RequirePermissions(DefinedPermissions.Metronome.CanControl)
                .ConferenceMustBeOpen().Send();
        }

        public Task<SuccessOrError<Unit>> StopMetronome()
        {
            var (conferenceId, _) = GetContextParticipant();
            return GetInvoker().Create(new StopMetronomeRequest(conferenceId))
                .RequirePermissions(DefinedPermissions.Metronome.CanControl).Send();
        }

        public Task<SuccessOrError<Unit>> SetLessonMode(SetLessonModeDto dto)
        {
            var (conferenceId, _) = GetContextParticipant();
            return GetInvoker().Create(new SetLessonModeRequest(conferenceId, dto.Active))
                .RequirePermissions(DefinedPermissions.LessonMode.CanControl).ConferenceMustBeOpen().Send();
        }

        public Task<SuccessOrError<Unit>> AdmitParticipant(LobbyParticipantDto dto)
        {
            var (conferenceId, _) = GetContextParticipant();
            return GetInvoker().Create(new AdmitParticipantRequest(new Participant(conferenceId, dto.ParticipantId)))
                .ValidateObject(dto).RequirePermissions(DefinedPermissions.Lobby.CanAdmit).ConferenceMustBeOpen().Send();
        }

        public Task<SuccessOrError<Unit>> DenyParticipant(LobbyParticipantDto dto)
        {
            var (conferenceId, _) = GetContextParticipant();
            return GetInvoker().Create(new DenyParticipantRequest(new Participant(conferenceId, dto.ParticipantId)))
                .ValidateObject(dto).RequirePermissions(DefinedPermissions.Lobby.CanAdmit).ConferenceMustBeOpen().Send();
        }

        public Task<SuccessOrError<Unit>> AdmitAllParticipants()
        {
            var (conferenceId, _) = GetContextParticipant();
            return GetInvoker().Create(new AdmitAllParticipantsRequest(conferenceId))
                .RequirePermissions(DefinedPermissions.Lobby.CanAdmit).ConferenceMustBeOpen().Send();
        }

        public Task<SuccessOrError<Unit>> RaiseHand()
        {
            return GetInvoker().Create(new RaiseHandRequest(GetContextParticipant()))
                .RequirePermissions(DefinedPermissions.HandRaise.CanRaise).ConferenceMustBeOpen().Send();
        }

        // Saving the call on one's own device: private to that person, announced to everybody in the call.
        public Task<SuccessOrError<Unit>> StartDeviceRecording()
        {
            return GetInvoker().Create(new StartDeviceRecordingRequest(GetContextParticipant())).ConferenceMustBeOpen().Send();
        }

        public Task<SuccessOrError<Unit>> StopDeviceRecording()
        {
            return GetInvoker().Create(new StopDeviceRecordingRequest(GetContextParticipant())).Send();
        }

        public Task<SuccessOrError<Unit>> LowerHand()
        {
            return GetInvoker().Create(new LowerHandRequest(GetContextParticipant())).Send();
        }

        public Task<SuccessOrError<Unit>> SendReaction(SendReactionDto dto)
        {
            var participant = GetContextParticipant();
            return GetInvoker().Create(new SendReactionRequest(participant, dto.Emoji)).ValidateObject(dto)
                .RequirePermissions(DefinedPermissions.Reactions.CanSend).ConferenceMustBeOpen().Send();
        }

        public Task<SuccessOrError<Unit>> LowerParticipantsHand(LowerParticipantsHandDto dto)
        {
            var (conferenceId, _) = GetContextParticipant();
            return GetInvoker().Create(new LowerHandRequest(new Participant(conferenceId, dto.ParticipantId)))
                .ValidateObject(dto).RequirePermissions(DefinedPermissions.HandRaise.CanLowerOthers).Send();
        }

        public Task<SuccessOrError<ParticipantPermissionResponse>> FetchPermissions(string? targetParticipantId)
        {
            var (conferenceId, myParticipantId) = GetContextParticipant();
            var fetchPermissionsOfParticipantId = targetParticipantId ?? myParticipantId;

            var requiredPermissions = new List<PermissionDescriptor<bool>>();
            if (fetchPermissionsOfParticipantId != myParticipantId)
                requiredPermissions.Add(DefinedPermissions.Permissions.CanSeeAnyParticipantsPermissions);

            return GetInvoker()
                .Create(new FetchPermissionsRequest(new Participant(conferenceId, fetchPermissionsOfParticipantId)))
                .ConferenceMustBeOpen().RequirePermissions(requiredPermissions).Send();
        }

        public Task<SuccessOrError<Unit>> SetTemporaryPermission(SetTemporaryPermissionDto dto)
        {
            if (dto.Value?.Type == JTokenType.Null)
                dto = dto with {Value = null};

            var (conferenceId, _) = GetContextParticipant();

            return GetInvoker()
                .Create(new SetTemporaryPermissionRequest(new Participant(conferenceId, dto.ParticipantId),
                    dto.PermissionKey, dto.Value))
                .RequirePermissions(DefinedPermissions.Permissions.CanGiveTemporaryPermission).ValidateObject(dto)
                .ConferenceMustBeOpen().Send();
        }

        public Task<SuccessOrError<IReadOnlyList<Room>>> CreateRooms(IReadOnlyList<RoomCreationInfo> dto)
        {
            var (conferenceId, _) = GetContextParticipant();

            return GetInvoker().Create(new CreateRoomsRequest(conferenceId, dto))
                .RequirePermissions(DefinedPermissions.Rooms.CanCreateAndRemove).ValidateObject(dto)
                .ConferenceMustBeOpen().Send();
        }

        public Task<SuccessOrError<Unit>> RemoveRooms(IReadOnlyList<string> dto)
        {
            var (conferenceId, _) = GetContextParticipant();

            return GetInvoker().Create(new RemoveRoomsRequest(conferenceId, dto))
                .RequirePermissions(DefinedPermissions.Rooms.CanCreateAndRemove).ConferenceMustBeOpen().Send();
        }

        public Task<SuccessOrError<Unit>> SwitchRoom(SwitchRoomDto dto)
        {
            var participant = GetContextParticipant();

            return GetInvoker().Create(SetParticipantRoomRequest.MoveParticipant(participant, dto.RoomId))
                .RequirePermissions(DefinedPermissions.Rooms.CanSwitchRoom).ValidateObject(dto).ConferenceMustBeOpen()
                .Send();
        }

        public Task<SuccessOrError<Unit>> OpenBreakoutRooms(OpenBreakoutRoomsDto request)
        {
            var (conferenceId, _) = GetContextParticipant();

            return GetInvoker()
                .Create(new OpenBreakoutRoomsRequest(request.Amount, request.Deadline, request.Description,
                    request.AssignedRooms, conferenceId))
                .RequirePermissions(DefinedPermissions.Rooms.CanCreateAndRemove).ConferenceMustBeOpen().Send();
        }

        public Task<SuccessOrError<Unit>> CloseBreakoutRooms()
        {
            var (conferenceId, _) = GetContextParticipant();

            return GetInvoker().Create(new CloseBreakoutRoomsRequest(conferenceId))
                .RequirePermissions(DefinedPermissions.Rooms.CanCreateAndRemove).ConferenceMustBeOpen().Send();
        }

        public Task<SuccessOrError<Unit>> ChangeBreakoutRooms(JsonPatchDocument<BreakoutRoomsConfig> dto)
        {
            var (conferenceId, _) = GetContextParticipant();

            return GetInvoker().Create(new ChangeBreakoutRoomsRequest(conferenceId, dto))
                .RequirePermissions(DefinedPermissions.Rooms.CanCreateAndRemove).ConferenceMustBeOpen().Send();
        }

        public async Task<SuccessOrError<Unit>> SendChatMessage(SendChatMessageDto dto)
        {
            if (!ChatValidationExtensions.TryParseChatChannel(dto.Channel, out var channel))
                return new FieldValidationError(nameof(FetchChatMessagesDto.Channel), "Could not parse chat channel");

            var participant = GetContextParticipant();
            var builder = GetInvoker()
                .Create(new SendChatMessageRequest(participant, dto.Message, channel, dto.Options))
                .VerifyCanSendToChatChannel(channel).VerifyMessageConformsOptions(dto).ValidateObject(dto)
                .ConferenceMustBeOpen();

            return await builder.Send();
        }

        public async Task<SuccessOrError<IReadOnlyList<ChatMessageDto>>> FetchChatMessages(FetchChatMessagesDto dto)
        {
            if (!ChatValidationExtensions.TryParseChatChannel(dto.Channel, out var channel))
                return new FieldValidationError(nameof(FetchChatMessagesDto.Channel), "Could not parse chat channel");

            var participant = GetContextParticipant();
            var result = await GetInvoker()
                .Create(new FetchMessagesRequest(participant.ConferenceId, channel, dto.Start, dto.End))
                .VerifyCanSendToChatChannel(channel).Send();

            if (!result.Success) return result.Error;

            var (messages, totalMessages) = result.Response;
            var (start, _) = IndexUtils.TranslateStartEndIndex(dto.Start, dto.End, totalMessages);

            var messageDtos = new List<ChatMessageDto>(messages.Count);
            var currentId = start;
            foreach (var chatMessage in messages)
            {
                ChatMessageSender? sender = null;
                if (!chatMessage.Options.IsAnonymous)
                    sender = chatMessage.Sender;

                messageDtos.Add(new ChatMessageDto(currentId++, dto.Channel, sender, chatMessage.Message,
                    chatMessage.Timestamp, chatMessage.Options));
            }

            return messageDtos;
        }

        public async Task<SuccessOrError<Unit>> SetUserIsTyping(SetUserTypingDto dto)
        {
            if (!ChatValidationExtensions.TryParseChatChannel(dto.Channel, out var channel))
                return new FieldValidationError(nameof(FetchChatMessagesDto.Channel), "Could not parse chat channel");

            var participant = GetContextParticipant();
            return await GetInvoker().Create(new SetParticipantTypingRequest(participant, channel, dto.IsTyping))
                .VerifyCanSendToChatChannel(channel).ConferenceMustBeOpen().Send();
        }

        public async Task<SuccessOrError<SfuConnectionInfo>> FetchSfuConnectionInfo()
        {
            var participant = GetContextParticipant();
            return await GetInvoker().Create(new FetchSfuConnectionInfoRequest(participant, Context.ConnectionId))
                .Send();
        }

        public async Task<SuccessOrError<Unit>> ChangeParticipantProducer(ChangeParticipantProducerDto dto)
        {
            var (conferenceId, _) = GetContextParticipant();

            return await GetInvoker()
                .Create(new ChangeParticipantProducerRequest(new Participant(conferenceId, dto.ParticipantId),
                    dto.Source, dto.Action))
                .RequirePermissions(DefinedPermissions.Media.CanChangeOtherParticipantsProducers).Send();
        }

        public async Task<SuccessOrError<string>> GetEquipmentToken()
        {
            var participant = GetContextParticipant();
            return await GetInvoker().Create(new FetchEquipmentTokenRequest(participant)).Send();
        }

        public async Task<SuccessOrError<Unit>> SendEquipmentCommand(SendEquipmentCommandDto dto)
        {
            var participant = GetContextParticipant();
            return await GetInvoker()
                .Create(new SendEquipmentCommandRequest(participant, dto.ConnectionId, dto.Source, dto.DeviceId,
                    dto.Action)).ValidateObject(dto).Send();
        }

        public async Task<SuccessOrError<Unit>> SetScene(IScene? scene)
        {
            if (scene == null)
                return SuccessOrError<Unit>.Failed(new FieldValidationError("scene", "Scene must not be null"));

            var participant = GetContextParticipant();
            var roomId = await GetParticipantRoomId(participant);
            if (roomId == null)
                return ConferenceError.RoomNotFound;

            return await GetInvoker().Create(new SetSceneRequest(participant.ConferenceId, roomId, scene))
                .RequirePermissions(DefinedPermissions.Scenes.CanSetScene).Send();
        }

        public async Task<SuccessOrError<Unit>> SetOverwrittenScene(IScene? scene)
        {
            var participant = GetContextParticipant();
            var roomId = await GetParticipantRoomId(participant);
            if (roomId == null)
                return ConferenceError.RoomNotFound;

            return await GetInvoker()
                .Create(new SetOverwrittenContentSceneRequest(participant.ConferenceId, roomId, scene))
                .RequirePermissions(DefinedPermissions.Scenes.CanOverwriteContentScene).Send();
        }

        public async Task<SuccessOrError<Unit>> TalkingStickEnqueue()
        {
            var participant = GetContextParticipant();

            return await GetInvoker().Create(new TalkingStickEnqueueRequest(participant, false))
                .RequirePermissions(DefinedPermissions.Scenes.CanQueueForTalkingStick).Send();
        }

        public async Task<SuccessOrError<Unit>> TalkingStickDequeue()
        {
            var participant = GetContextParticipant();

            return await GetInvoker().Create(new TalkingStickEnqueueRequest(participant, true)).Send();
        }

        public async Task<SuccessOrError<Unit>> TalkingStickTake()
        {
            var participant = GetContextParticipant();
            var roomId = await GetParticipantRoomId(participant);
            if (roomId == null)
                return ConferenceError.RoomNotFound;

            return await GetInvoker().Create(new TalkingStickPassRequest(participant, roomId, false))
                .RequirePermissions(DefinedPermissions.Scenes.CanTakeTalkingStick).Send();
        }

        public async Task<SuccessOrError<Unit>> TalkingStickPass(string? participantId)
        {
            if (participantId == null)
                return SuccessOrError<Unit>.Failed(new FieldValidationError(nameof(participantId),
                    "Participant id not be null"));

            var participant = GetContextParticipant();
            var roomId = await GetParticipantRoomId(participant);
            if (roomId == null)
                return ConferenceError.RoomNotFound;

            return await GetInvoker()
                .Create(new TalkingStickPassRequest(new Participant(participant.ConferenceId, participantId), roomId,
                    false)).RequirePermissions(DefinedPermissions.Scenes.CanPassTalkingStick).Send();
        }

        public async Task<SuccessOrError<Unit>> TalkingStickReturn()
        {
            var participant = GetContextParticipant();
            return await GetInvoker().Create(new TalkingStickReturnRequest(participant)).Send();
        }

        public async Task<SuccessOrError<string>> CreatePoll(CreatePollDto dto)
        {
            var participant = GetContextParticipant();
            return await GetInvoker().Create(new CreatePollRequest(participant.ConferenceId, dto.Instruction,
                    dto.Config, dto.InitialState, dto.RoomId)).RequirePermissions(DefinedPermissions.Poll.CanOpenPoll)
                .ValidateObject(dto).Send();
        }

        public async Task<SuccessOrError<Unit>> SubmitPollAnswer(SubmitPollAnswerDto dto)
        {
            var participant = GetContextParticipant();
            return await GetInvoker().Create(new SubmitAnswerRequest(participant, dto.PollId, dto.Answer))
                .ValidateObject(dto).Send();
        }

        public async Task<SuccessOrError<Unit>> UpdatePollState(UpdatePollStateDto dto)
        {
            var participant = GetContextParticipant();
            return await GetInvoker()
                .Create(new UpdatePollStateRequest(participant.ConferenceId, dto.PollId, dto.State))
                .RequirePermissions(DefinedPermissions.Poll.CanOpenPoll).ValidateObject(dto).Send();
        }

        public async Task<SuccessOrError<Unit>> DeletePoll(DeletePollDto dto)
        {
            var participant = GetContextParticipant();
            return await GetInvoker().Create(new DeletePollRequest(participant.ConferenceId, dto.PollId))
                .RequirePermissions(DefinedPermissions.Poll.CanOpenPoll).ValidateObject(dto).Send();
        }

        public async Task<SuccessOrError<Unit>> DeletePollAnswer(DeletePollAnswerDto dto)
        {
            var participant = GetContextParticipant();
            return await GetInvoker().Create(new SubmitAnswerRequest(participant, dto.PollId, null)).ValidateObject(dto)
                .Send();
        }

        public async Task<SuccessOrError<string>> CreateWhiteboard()
        {
            var participant = GetContextParticipant();
            var roomId = await GetParticipantRoomId(participant);
            if (roomId == null) return ConferenceError.RoomNotFound;

            return await GetInvoker().Create(new CreateWhiteboardRequest(participant.ConferenceId, roomId))
                .RequirePermissions(DefinedPermissions.Whiteboard.CanCreate).Send();
        }

        private async Task<SuccessOrError<(string roomId, bool anyoneCanEdit)>>
            GetRoomIdAndCheckIfUserCanModifyWhiteboard(string whiteboardId)
        {
            var participant = GetContextParticipant();
            var roomId = await GetParticipantRoomId(participant);
            if (roomId == null) return ConferenceError.RoomNotFound;

            var syncWhiteboards =
                await _mediator.FetchSynchronizedObject<SynchronizedWhiteboards>(participant.ConferenceId,
                    SynchronizedWhiteboards.SyncObjId(roomId));
            if (!syncWhiteboards.Whiteboards.TryGetValue(whiteboardId, out var whiteboardInfo))
                return WhiteboardError.WhiteboardNotFound;

            return (roomId, whiteboardInfo.AnyoneCanEdit);
        }

        public async Task<SuccessOrError<WhiteboardUpdatedResponse>> WhiteboardPushAction(WhiteboardPushActionDto dto)
        {
            var participant = GetContextParticipant();

            var roomCheckResult = await GetRoomIdAndCheckIfUserCanModifyWhiteboard(dto.WhiteboardId);
            if (!roomCheckResult.Success) return roomCheckResult.Error;

            var (roomId, anyoneCanEdit) = roomCheckResult.Response;
            var actionInvoke = GetInvoker().Create(new PushActionRequest(participant.ConferenceId, roomId,
                dto.WhiteboardId, participant.Id, dto.Action));
            if (!anyoneCanEdit)
                actionInvoke = actionInvoke.RequirePermissions(DefinedPermissions.Whiteboard.CanCreate);

            return await actionInvoke.Send();
        }

        public async Task<SuccessOrError<Unit>> WhiteboardLiveAction(WhiteboardLiveActionDto dto)
        {
            var participant = GetContextParticipant();

            var result = await GetRoomIdAndCheckIfUserCanModifyWhiteboard(dto.WhiteboardId);
            if (!result.Success) return result.Error;

            var (roomId, anyoneCanEdit) = result.Response;
            var actionInvoke = GetInvoker().Create(new PushLiveActionRequest(participant.ConferenceId, roomId,
                participant.Id, dto.WhiteboardId, dto.Action));
            if (!anyoneCanEdit)
                actionInvoke = actionInvoke.RequirePermissions(DefinedPermissions.Whiteboard.CanCreate);

            return await actionInvoke.Send();
        }

        public async Task<SuccessOrError<Unit>> WhiteboardUndo(string whiteboardId)
        {
            var participant = GetContextParticipant();

            var result = await GetRoomIdAndCheckIfUserCanModifyWhiteboard(whiteboardId);
            if (!result.Success) return result.Error;

            var (roomId, anyoneCanEdit) = result.Response;
            var actionInvoke = GetInvoker().Create(new UndoRequest(participant.ConferenceId, roomId,
                whiteboardId, participant.Id));
            if (!anyoneCanEdit)
                actionInvoke = actionInvoke.RequirePermissions(DefinedPermissions.Whiteboard.CanCreate);

            return await actionInvoke.Send();
        }

        public async Task<SuccessOrError<Unit>> WhiteboardRedo(string whiteboardId)
        {
            var participant = GetContextParticipant();

            var result = await GetRoomIdAndCheckIfUserCanModifyWhiteboard(whiteboardId);
            if (!result.Success) return result.Error;

            var (roomId, anyoneCanEdit) = result.Response;
            var actionInvoke = GetInvoker().Create(new RedoRequest(participant.ConferenceId, roomId,
                whiteboardId, participant.Id));
            if (!anyoneCanEdit)
                actionInvoke = actionInvoke.RequirePermissions(DefinedPermissions.Whiteboard.CanCreate);

            return await actionInvoke.Send();
        }

        public async Task<SuccessOrError<Unit>> WhiteboardUpdateSettings(WhiteboardUpdateSettingsDto dto)
        {
            var participant = GetContextParticipant();
            var roomId = await GetParticipantRoomId(participant);
            if (roomId == null) return ConferenceError.RoomNotFound;

            return await GetInvoker()
                .Create(new UpdateWhiteboardSettingsRequest(participant.ConferenceId, roomId, dto.WhiteboardId,
                    dto.Settings)).RequirePermissions(DefinedPermissions.Whiteboard.CanCreate).Send();
        }

        public async Task<SuccessOrError<Unit>> WhiteboardDelete(string whiteboardId)
        {
            var participant = GetContextParticipant();
            var roomId = await GetParticipantRoomId(participant);
            if (roomId == null) return ConferenceError.RoomNotFound;

            return await GetInvoker()
                .Create(new DeleteWhiteboardRequest(participant.ConferenceId, roomId, whiteboardId))
                .RequirePermissions(DefinedPermissions.Whiteboard.CanCreate).Send();
        }
    }
}
