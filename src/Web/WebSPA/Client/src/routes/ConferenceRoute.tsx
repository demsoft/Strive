import { AuthContext } from 'react-oidc-context';
import { InstantCallContext, MeetingPortalContext } from 'src/features/hrm-call/MeetingPortalContext';
import useUser from 'src/features/auth/useUser';
import { Link } from '@mui/material';
import React, { useContext, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useDispatch, useSelector } from 'react-redux';
import { RouteComponentProps } from 'react-router-dom';
import FullscreenError from 'src/components/FullscreenError';
import * as coreHub from 'src/core-hub';
import ConferenceIndex from 'src/features/conference/components';
import ConferenceConnecting from 'src/features/conference/components/ConferenceConnecting';
import CreateConferenceDialog from 'src/features/create-conference/components/CreateConferenceDialog';
import DiagnosticsWindow from 'src/features/diagnostics/components/DiagnosticsWindow';
import SettingsDialog from 'src/features/settings/components/SettingsDialog';
import { fetchDevices } from 'src/features/settings/thunks';
import usePageTitle from 'src/hooks/usePageTitle';
import { RootState } from 'src/store';
import { close } from 'src/store/signal/actions';
import { WebRtcContext } from 'src/store/webrtc/WebRtcContext';
import { WebRtcManager } from 'src/store/webrtc/WebRtcManager';
import { formatErrorMessage } from 'src/utils/error-utils';
import to from 'src/utils/to';
import PreJoinView from 'src/features/pre-join/components/PreJoinView';
import LobbyWaitingView from 'src/features/lobby/components/LobbyWaitingView';
import { selectLobbyStatus } from 'src/features/lobby/selectors';
import { ConferenceRouteParams } from './types';

const defaultEvents: string[] = [
   coreHub.events.onSynchronizeObjectState,
   coreHub.events.onSynchronizedObjectUpdated,
   coreHub.events.onRequestDisconnect,
   coreHub.events.onEquipmentError,
   coreHub.events.onReaction,
   coreHub.events.onLobbyStatus,
];

type Props = RouteComponentProps<ConferenceRouteParams>;

function ConferenceRoute({
   match: {
      params: { id },
   },
}: Props) {
   const meetingPortal = useContext(MeetingPortalContext);
   const auth = useContext(AuthContext);
   const error = useSelector((state: RootState) => state.conference.connectionError);
   const lobbyStatus = useSelector(selectLobbyStatus);
   const conferenceState = useSelector((state: RootState) => state.conference.conferenceState);
   const { isConnected, isReconnecting } = useSelector((state: RootState) => state.signalr);
   const webRtc = useRef(new WebRtcManager({ sendMedia: true, receiveMedia: true })).current;
   const { t } = useTranslation();

   const oidcUser = useUser();
   // the conference connection is only created after the pre-join step, so nobody sees a participant who is still
   // checking their devices. A call placed from HRM skips that step.
   const instantCall = useContext(InstantCallContext);
   const [preJoinDone, setPreJoinDone] = useState(instantCall);

   const dispatch = useDispatch();

   useEffect(() => {
      dispatch(fetchDevices());
   }, []);

   useEffect(() => {
      if (!preJoinDone) return;

      dispatch(coreHub.joinConference(id, defaultEvents, oidcUser.access_token));
      return () => {
         dispatch(close());
      };
   }, [id, close, dispatch, oidcUser, preJoinDone]);

   useEffect(() => {
      webRtc.beginConnecting();
      return () => webRtc.close();
   }, [webRtc]);

   usePageTitle(conferenceState?.name);

   if (!preJoinDone) {
      return <PreJoinView onJoin={() => setPreJoinDone(true)} />;
   }

   if (error) {
      return (
         <FullscreenError message={formatErrorMessage(error)}>
            {meetingPortal ? <Link component="button" onClick={() => void auth?.signoutRedirect()}>Leave meeting</Link> : <Link {...to('/')}>{t('common:back_to_start')}</Link>}
         </FullscreenError>
      );
   }

   if (lobbyStatus === 'waiting' || lobbyStatus === 'denied') {
      return <LobbyWaitingView denied={lobbyStatus === 'denied'} />;
   }

   if (!conferenceState || !isConnected) {
      return <ConferenceConnecting isReconnecting={isReconnecting} />;
   }

   return (
      <WebRtcContext.Provider value={webRtc}>
         <ConferenceIndex conference={conferenceState} />
         <SettingsDialog />
         <DiagnosticsWindow />
         <CreateConferenceDialog />
      </WebRtcContext.Provider>
   );
}

export default ConferenceRoute;
