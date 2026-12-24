import { IconButton, Tooltip } from '@mui/material';
import SaveAltIcon from '@mui/icons-material/SaveAlt';
import StopCircleOutlinedIcon from '@mui/icons-material/StopCircleOutlined';
import React, { useContext, useEffect, useRef, useState } from 'react';
import toast from 'react-hot-toast';
import { useDispatch, useSelector } from 'react-redux';
import * as coreHub from 'src/core-hub';
import { MeetingPortalContext } from 'src/features/hrm-call/MeetingPortalContext';
import useIsMobile from 'src/hooks/useIsMobile';
import { RootState } from 'src/store';
import { canRecordOnDevice, DeviceRecording, startDeviceRecording } from '../device-recorder';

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

   // leaving the call ends the file instead of losing it
   useEffect(
      () => () => {
         void current.current?.stop();
      },
      [],
   );

   // A phone has nowhere for a browser download to go inside another app: offered on computers for now.
   if (!portal || isMobile || !canRecordOnDevice()) return null;

   const stamp = () => new Date().toISOString().slice(0, 16).replace('T', ' ').replace(':', '.');
   const start = async () => {
      setBusy(true);
      try {
         const safe = (name ?? 'Call').replace(/[^\p{L}\p{N} _-]+/gu, ' ').trim().slice(0, 60) || 'Call';
         const recording = await startDeviceRecording(`${safe} ${stamp()}`, () => {
            setActive(undefined);
            dispatch(coreHub.stopDeviceRecording());
         });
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
         toast.success('Saved. Look in your Downloads folder.');
      } finally {
         setBusy(false);
      }
   };

   const title = active ? 'Stop and save to this device' : 'Save this call to my device';
   return (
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
   );
}
