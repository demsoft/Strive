import { Button, IconButton, Snackbar, SnackbarContent, Tooltip } from '@mui/material';
import SaveAltIcon from '@mui/icons-material/SaveAlt';
import StopCircleOutlinedIcon from '@mui/icons-material/StopCircleOutlined';
import React, { useContext, useEffect, useRef, useState } from 'react';
import toast from 'react-hot-toast';
import { useDispatch, useSelector } from 'react-redux';
import * as coreHub from 'src/core-hub';
import { MeetingPortalContext } from 'src/features/hrm-call/MeetingPortalContext';
import useIsMobile from 'src/hooks/useIsMobile';
import { selectMyParticipantId } from 'src/features/auth/selectors';
import { selectParticipants } from 'src/features/conference/selectors';
import { RootState } from 'src/store';
import { canRecordOnDevice, DeviceRecording, RecordingSink, startDeviceRecording } from '../device-recorder';

/**
 * Saves the call on this person's own device, for a copy of their own or when the company's storage is full. The
 * file stays with them; everybody in the call is told while it runs.
 */
export default function DeviceRecordingButton() {
   const dispatch = useDispatch();
   const portal = useContext(MeetingPortalContext);
   const isMobile = useIsMobile();
   const name = useSelector((state: RootState) => state.conference.conferenceState?.name);
   const [active, setActive] = useState<DeviceRecording>();
   const [busy, setBusy] = useState(false);
   const current = useRef<DeviceRecording>();
   current.current = active;

   // When somebody else begins saving the call, everybody else is asked once whether they want a copy too.
   const saving = useSelector((state: RootState) => state.deviceRecording.synchronized?.saving);
   const participants = useSelector(selectParticipants);
   const me = useSelector(selectMyParticipantId);
   const asked = useRef(new Set<string>());
   const [offer, setOffer] = useState<string>();
   const others = Object.keys(saving ?? {})
      .filter((id) => id !== me)
      .join(',');
   useEffect(() => {
      const ids = others ? others.split(',') : [];
      const fresh = ids.find((id) => !asked.current.has(id));
      ids.forEach((id) => asked.current.add(id));
      // somebody who stops and starts again later asks again
      asked.current.forEach((id) => {
         if (!ids.includes(id)) asked.current.delete(id);
      });
      if (fresh && !current.current) setOffer(participants[fresh]?.displayName ?? 'Someone');
      if (ids.length === 0) setOffer(undefined);
   }, [others]);

   // leaving the call ends the file instead of losing it
   useEffect(
      () => () => {
         void current.current?.stop();
      },
      [],
   );

   // Inside the owning application's phone app a browser download has nowhere to go: the app says it will keep the
   // file itself, and the pieces are handed to it. A phone browser without such an app is not offered the button.
   const [appKeepsFile, setAppKeepsFile] = useState(false);
   useEffect(() => {
      if (!portal || window.parent === window) return;
      const heard = (event: MessageEvent) => {
         if (
            event.source === window.parent &&
            event.origin === portal &&
            event.data?.type === 'goshrm.meeting.recording.host'
         )
            setAppKeepsFile(true);
      };
      window.addEventListener('message', heard);
      window.parent.postMessage({ type: 'goshrm.meeting.recording.query' }, portal);
      return () => window.removeEventListener('message', heard);
   }, [portal]);

   if (!portal || (isMobile && !appKeepsFile) || !canRecordOnDevice()) return null;

   const appSink = (): RecordingSink => {
      const id = crypto.randomUUID();
      const hand = (phase: string, more: object = {}, transfer: Transferable[] = []) =>
         window.parent.postMessage({ type: 'goshrm.meeting.recording', phase, id, ...more }, portal, transfer);
      return {
         start: (fileName, type) => hand('start', { name: fileName, mime: type }),
         piece: (data) => hand('piece', { data }, [data]),
         end: () => hand('end'),
      };
   };

   const stamp = () => new Date().toISOString().slice(0, 16).replace('T', ' ').replace(':', '.');
   const start = async () => {
      setBusy(true);
      try {
         const safe =
            (name ?? 'Call')
               .replace(/[^\p{L}\p{N} _-]+/gu, ' ')
               .trim()
               .slice(0, 60) || 'Call';
         const recording = await startDeviceRecording(
            `${safe} ${stamp()}`,
            () => {
               setActive(undefined);
               dispatch(coreHub.stopDeviceRecording());
            },
            appKeepsFile ? { sink: appSink(), small: isMobile } : {},
         );
         setActive(recording);
         dispatch(coreHub.startDeviceRecording());
         toast('Saving this call to your device. Everyone on the call can see that you are saving it.');
      } catch {
         toast.error('This call could not be saved on this device.');
      } finally {
         setBusy(false);
      }
   };
   const stop = async () => {
      setBusy(true);
      try {
         await active?.stop();
         if (!appKeepsFile) toast.success('Saved. Look in your Downloads folder.');
      } finally {
         setBusy(false);
      }
   };

   const title = active ? 'Stop and save to this device' : 'Save this call to my device';
   return (
      <>
         <Snackbar
            open={Boolean(offer) && !active}
            anchorOrigin={{ vertical: 'top', horizontal: 'center' }}
            onClose={(_event, reason) => {
               if (reason !== 'clickaway') setOffer(undefined);
            }}
            autoHideDuration={30000}
         >
            <SnackbarContent
               id="device-recording-offer"
               sx={{
                  maxWidth: 440,
                  flexWrap: 'wrap',
                  '& .MuiSnackbarContent-message': { flex: '1 1 220px', minWidth: 0 },
               }}
               message={`${offer} is saving this call. Do you want a copy on your device too?`}
               action={
                  <>
                     <Button size="small" color="inherit" onClick={() => setOffer(undefined)}>
                        No
                     </Button>
                     <Button
                        size="small"
                        variant="contained"
                        disabled={busy}
                        onClick={() => {
                           setOffer(undefined);
                           void start();
                        }}
                     >
                        Yes, save it
                     </Button>
                  </>
               }
            />
         </Snackbar>
         <Tooltip title={title}>
            <span>
               <IconButton
                  id="device-recording-button"
                  aria-label={title}
                  color={active ? 'warning' : 'inherit'}
                  disabled={busy}
                  onClick={active ? stop : start}
               >
                  {active ? <StopCircleOutlinedIcon /> : <SaveAltIcon />}
               </IconButton>
            </span>
         </Tooltip>
      </>
   );
}
