import {
   Button,
   Dialog,
   DialogActions,
   DialogContent,
   DialogContentText,
   DialogTitle,
   IconButton,
   Tooltip,
} from '@mui/material';
import FiberManualRecordIcon from '@mui/icons-material/FiberManualRecord';
import StopIcon from '@mui/icons-material/Stop';
import React, { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useDispatch, useSelector } from 'react-redux';
import * as coreHub from 'src/core-hub';
import { selectMusicMode } from 'src/features/settings/selectors';
import useIsMobile from 'src/hooks/useIsMobile';
import usePermission from 'src/hooks/usePermission';
import { RECORDING_CAN_MANAGE } from 'src/permissions';
import { openRecordings } from '../reducer';
import { selectActiveRecording, selectIsRecordingAvailable } from '../selectors';

/**
 * Starts and stops the recording. Recording is always a deliberate choice: it asks for confirmation and tells the
 * moderator that everybody will be notified. A rehearsal (sound and tracks) is offered only in Music mode.
 */
export default function RecordButton() {
   const { t } = useTranslation();
   const dispatch = useDispatch();

   const isMobile = useIsMobile();
   const canManage = usePermission(RECORDING_CAN_MANAGE);
   const available = useSelector(selectIsRecordingAvailable);
   const active = useSelector(selectActiveRecording);
   const musicMode = useSelector(selectMusicMode);
   const [confirmOpen, setConfirmOpen] = useState(false);

   // a recording was finished (saved or failed): show the link now, not only when somebody opens the list
   const previousRecordingId = useRef<string | null>(active?.recordingId ?? null);
   useEffect(() => {
      const current = active?.recordingId ?? null;
      if (previousRecordingId.current && !current && canManage) dispatch(openRecordings({ justFinished: true }));
      previousRecordingId.current = current;
   }, [active?.recordingId]);

   if (!canManage || !available) return null;

   const isRecording = Boolean(active);
   const finalizing = active?.status === 'finalizing';

   const handleClick = () => {
      if (isRecording) dispatch(coreHub.stopRecording());
      else setConfirmOpen(true);
   };

   const handleConfirm = (kind: 'meeting' | 'rehearsal') => {
      setConfirmOpen(false);
      dispatch(kind === 'rehearsal' ? coreHub.startRehearsalRecording() : coreHub.startRecording());
   };

   const label = isRecording ? t('conference.recording.stop') : t('conference.recording.start');

   return (
      <>
         {isMobile ? (
            <Tooltip title={label}>
               <span>
                  <IconButton
                     id="recording-toggle"
                     aria-label={label}
                     onClick={handleClick}
                     disabled={finalizing}
                     size="large"
                  >
                     {isRecording ? <StopIcon color="error" /> : <FiberManualRecordIcon color="error" />}
                  </IconButton>
               </span>
            </Tooltip>
         ) : (
            <Tooltip title={isRecording ? '' : t('conference.recording.start_hint')}>
               <span>
                  <Button
                     id="recording-toggle"
                     color="error"
                     variant={isRecording ? 'contained' : 'outlined'}
                     size="small"
                     aria-label={label}
                     onClick={handleClick}
                     disabled={finalizing}
                     startIcon={isRecording ? <StopIcon /> : <FiberManualRecordIcon />}
                     sx={{ borderRadius: 10, whiteSpace: 'nowrap', mr: 0.5 }}
                  >
                     {isRecording ? t('conference.recording.stop_short') : t('conference.recording.record_short')}
                  </Button>
               </span>
            </Tooltip>
         )}
         <Dialog open={confirmOpen} onClose={() => setConfirmOpen(false)} id="recording-confirm">
            <DialogTitle>{t('conference.recording.confirm_title')}</DialogTitle>
            <DialogContent>
               <DialogContentText>{t('conference.recording.confirm_text')}</DialogContentText>
               {musicMode && (
                  <DialogContentText sx={{ mt: 2 }} id="recording-rehearsal-text">
                     {t('conference.recording.rehearsal_text')}
                  </DialogContentText>
               )}
            </DialogContent>
            <DialogActions sx={{ flexWrap: 'wrap', gap: 1 }}>
               <Button onClick={() => setConfirmOpen(false)}>{t('common:cancel')}</Button>
               {musicMode && (
                  <Button
                     variant="outlined"
                     onClick={() => handleConfirm('rehearsal')}
                     id="recording-confirm-start-rehearsal"
                  >
                     {t('conference.recording.confirm_start_rehearsal')}
                  </Button>
               )}
               <Button variant="contained" onClick={() => handleConfirm('meeting')} id="recording-confirm-start">
                  {t('conference.recording.confirm_start')}
               </Button>
            </DialogActions>
         </Dialog>
      </>
   );
}
