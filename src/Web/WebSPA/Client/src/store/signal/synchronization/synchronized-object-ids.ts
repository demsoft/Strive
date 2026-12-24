import { Permissions } from 'src/core-hub.types';
import { ParticipantData } from 'src/features/conference/types';
import { SceneOptions } from 'src/features/create-conference/types';
import { EquipmentConnection } from 'src/features/media/types';

export const ROOMS = 'rooms';
export const CONFERENCE = 'conference';
export const PARTICIPANTS = 'participants';
export const PARTICIPANT_PERMISSIONS = 'participantPermissions';
export const CHAT = 'chat';
export const SUBSCRIPTIONS = 'subscriptions';
export const BREAKOUT_ROOMS = 'breakoutRooms';
export const MEDIA = 'media';
export const EQUIPMENT = 'equipment';
export const SCENE = 'scene';
export const SCENE_TALKINGSTICK = 'scene_talkingStick';
export const TEMPORARY_PERMISSIONS = 'temporaryPermissions';
export const POLL = 'poll';
export const POLL_RESULT = 'poll_result';
export const POLL_ANSWERS = 'poll_answers';
export const WHITEBOARDS = 'whiteboards';
export const HAND_RAISES = 'handRaises';
export const DEVICE_RECORDINGS = 'deviceRecordings';
export const LOBBY = 'lobby';
export const RECORDING = 'recording';
export const WATCH_TOGETHER = 'watchTogether';
export const LESSON_MODE = 'lessonMode';
export const METRONOME = 'metronome';
export const LATENCY = 'latency';

/** the server serializes enums in camel case */
export type RecordingStatus = 'starting' | 'recording' | 'finalizing' | 'ready' | 'failed';
export type RecordingKind = 'meeting' | 'rehearsal';

export type SynchronizedRecording = {
   active: {
      recordingId: string;
      status: RecordingStatus;
      startedAt: string;
      startedBy: string;
      /** a rehearsal is sound only, with a track for every voice and instrument */
      kind?: RecordingKind;
   } | null;
};

/** a video that everybody watches together; the server serializes enums in camel case */
export type WatchTogetherSession = {
   provider: 'youtube';
   videoId: string;
   startedBy: string;
   startedAt: string;
   state: 'playing' | 'paused';
   /** position of the video at updatedAt, in seconds */
   positionSeconds: number;
   rate: number;
   /** server time of the last play, pause, seek or speed change (iso) */
   updatedAt: string;
};

export type SynchronizedWatchTogether = {
   session: WatchTogetherSession | null;
};

/** what the musicians measured about their connection, by participant id */
export type SynchronizedLatency = {
   reports: { [participantId: string]: { rttMs: number; jitterBufferMs: number; outputMs: number } };
};

/** the click that everybody hears at the same time; the server serializes the time as iso text */
export type SynchronizedMetronome = {
   session: { bpm: number; beatsPerBar: number; startedBy: string; firstBeatAt: string } | null;
};

/** while active only the moderators (the teachers) and the participants allowed to speak can be heard */
export type SynchronizedLessonMode = {
   active: boolean;
};

export type SynchronizedLobby = {
   participants: { [participantId: string]: { displayName: string; since: string } };
};

export type SynchronizedDeviceRecordings = {
   /** participant id -> iso timestamp of when they began saving the call on their own device */
   saving: { [participantId: string]: string };
};

export type SynchronizedHandRaises = {
   /** participant id -> iso timestamp of when the hand was raised */
   raised: { [participantId: string]: string };
};

export type SynchronizedParticipants = {
   participants: { [participantId: string]: ParticipantData };
};

export type SynchronizedConferenceInfo = {
   isOpen: boolean;
   moderators: string[];
   scheduledDate?: string | null;
   name: string | null;
   isPrivateChatEnabled: boolean;
   sceneOptions: SceneOptions;
   isLobbyEnabled: boolean;
   isRecordingEnabled: boolean;
};

export type SynchronizedParticipantsPermissions = {
   permissions: Permissions;
};

export type SynchronizedRooms = {
   rooms: Room[];
   defaultRoomId: string;
   participants: { [participanId: string]: string };
};

export type Room = {
   roomId: string;
   displayName: string;
};

export type ChatSynchronizedObject = {
   participantsTyping: { [id: string]: boolean };
};

export type SynchronizedEquipment = {
   connections: Record<string, EquipmentConnection>;
};
