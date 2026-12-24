import { Operation } from 'fast-json-patch';
import appSettings from './config';
import {
   CreatePollDto,
   DeletePollDto,
   FetchChatMessagesDto,
   KickParticipantRequestDto,
   LobbyParticipantDto,
   LowerParticipantsHandDto,
   OpenBreakoutRoomsDto,
   RoomCreationInfo,
   SendChatMessageDto,
   SendEquipmentCommandDto,
   SendReactionDto,
   SetTemporaryPermissionDto,
   SetUserIsTypingDto,
   SubmitPollAnswerDto,
   SwitchRoomDto,
   UpdatePollStateDto,
   DeletePollAnswerDto,
} from './core-hub.types';
import { Scene } from './features/scenes/types';
import { WhiteboardPushActionDto, WhiteboardUpdateSettingsDto } from './features/whiteboard/types';
import { connectSignal, invoke, onInvokeReturn } from './store/signal/actions';
import { ChangeProducerSourceRequest } from './store/webrtc/types';

export const joinConference = (conferenceId: string, defaultEvents: string[], accessToken: string) =>
   connectSignal(appSettings.signalrHubUrl, { conferenceId, access_token: accessToken }, defaultEvents, {
      conferenceId,
   });

export const openConference = createHubFn('OpenConference');
export const closeConference = createHubFn('CloseConference');
export const kickParticipant = createHubFn<KickParticipantRequestDto>('KickParticipant');

export const createRooms = createHubFn<RoomCreationInfo[]>('CreateRooms');
export const removeRooms = createHubFn<string[]>('RemoveRooms');
export const switchRoom = createHubFn<SwitchRoomDto>('SwitchRoom');

export const openBreakoutRooms = createHubFn<OpenBreakoutRoomsDto>('OpenBreakoutRooms');
export const closeBreakoutRooms = createHubFn('CloseBreakoutRooms');
export const changeBreakoutRooms = createHubFn<Operation[] /** for BreakoutRoomsOptions */>('ChangeBreakoutRooms');

export const fetchChatMessages = createHubFn<FetchChatMessagesDto>('FetchChatMessages');
export const sendChatMessage = createHubFn<SendChatMessageDto>('SendChatMessage');
export const setUserTyping = createHubFn<SetUserIsTypingDto>('SetUserIsTyping');

export const getEquipmentToken = createHubFn('GetEquipmentToken');

export const sendEquipmentCommand = createHubFn<SendEquipmentCommandDto>('SendEquipmentCommand');

export const changeProducerSource = createHubFn<ChangeProducerSourceRequest>('ChangeParticipantProducer');

export const startWatchTogether = createHubFn<{ url: string }>('StartWatchTogether');
export const controlWatchTogether = createHubFn<{
   action: 'play' | 'pause' | 'seek' | 'setRate';
   positionSeconds?: number;
   rate?: number;
}>('ControlWatchTogether');
export const stopWatchTogether = createHubFn('StopWatchTogether');

export const reportLatency = createHubFn<{ rttMs: number; jitterBufferMs: number; outputMs: number }>('ReportLatency');

export const startMetronome = createHubFn<{ bpm: number; beatsPerBar: number }>('StartMetronome');
export const stopMetronome = createHubFn('StopMetronome');

export const setLessonMode = createHubFn<{ active: boolean }>('SetLessonMode');

export const startRecording = createHubFn('StartRecording');
export const startRehearsalRecording = createHubFn('StartRehearsalRecording');
export const stopRecording = createHubFn('StopRecording');

export const admitParticipant = createHubFn<LobbyParticipantDto>('AdmitParticipant');
export const denyParticipant = createHubFn<LobbyParticipantDto>('DenyParticipant');
export const admitAllParticipants = createHubFn('AdmitAllParticipants');

export const raiseHand = createHubFn('RaiseHand');
export const lowerHand = createHubFn('LowerHand');
export const startDeviceRecording = createHubFn('StartDeviceRecording');
export const stopDeviceRecording = createHubFn('StopDeviceRecording');
export const lowerParticipantsHand = createHubFn<LowerParticipantsHandDto>('LowerParticipantsHand');

export const sendReaction = createHubFn<SendReactionDto>('SendReaction');

export const fetchPermissions = createHubFn<string | null>('FetchPermissions');
export const setTemporaryPermission = createHubFn<SetTemporaryPermissionDto>('SetTemporaryPermission');

export const setScene = createHubFn<Scene>('SetScene');
export const setOverwrittenScene = createHubFn<Scene | null>('SetOverwrittenScene');
export const talkingStickEnqueue = createHubFn('TalkingStickEnqueue');
export const talkingStickDequeue = createHubFn('TalkingStickDequeue');
export const talkingStickTake = createHubFn('TalkingStickTake');
export const talkingStickReturn = createHubFn('TalkingStickReturn');
export const talkingStickPass = createHubFn<string>('TalkingStickPass');

export const createPoll = createHubFn<CreatePollDto>('CreatePoll');
export const submitPollAnswer = createHubFn<SubmitPollAnswerDto>('SubmitPollAnswer');
export const updatePollState = createHubFn<UpdatePollStateDto>('UpdatePollState');
export const deletePoll = createHubFn<DeletePollDto>('DeletePoll');
export const deletePollAnswer = createHubFn<DeletePollAnswerDto>('DeletePollAnswer');

export const createWhiteboard = createHubFn('CreateWhiteboard');
export const whiteboardPushAction = createHubFn<WhiteboardPushActionDto>('WhiteboardPushAction');
export const whiteboardUndo = createHubFn<string>('WhiteboardUndo');
export const whiteboardRedo = createHubFn<string>('WhiteboardRedo');
export const whiteboardDelete = createHubFn<string>('WhiteboardDelete');
export const whiteboardUpdateSettings = createHubFn<WhiteboardUpdateSettingsDto>('WhiteboardUpdateSettings');

export function createHubFn<TArg = void>(name: string) {
   const actionCreator = function (arg: TArg) {
      return invoke(name)(arg);
   };

   actionCreator.hubName = name;
   actionCreator.action = invoke(name).type;
   actionCreator.returnAction = onInvokeReturn(name).type;
   return actionCreator;
}

export const events = {
   onConnectionError: 'OnConnectionError',
   onSynchronizeObjectState: 'OnSynchronizeObjectState',
   onSynchronizedObjectUpdated: 'OnSynchronizedObjectUpdated',
   chatMessage: 'ChatMessage',
   onRequestDisconnect: 'OnRequestDisconnect',
   onEquipmentError: 'OnEquipmentError',
   onReaction: 'OnReaction',
   onLobbyStatus: 'OnLobbyStatus',
};
