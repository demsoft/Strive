import { Chip } from '@mui/material';
import SaveAltIcon from '@mui/icons-material/SaveAlt';
import React from 'react';
import { useSelector } from 'react-redux';
import { selectMyParticipantId } from 'src/features/auth/selectors';
import { selectParticipants } from 'src/features/conference/selectors';
import { RootState } from 'src/store';

/** Everybody in the call sees who is saving it on their own device. Saving a call is never secret. */
export default function DeviceRecordingNotice() {
   const saving = useSelector((state: RootState) => state.deviceRecording.synchronized?.saving);
   const participants = useSelector(selectParticipants);
   const me = useSelector(selectMyParticipantId);

   const ids = Object.keys(saving ?? {});
   if (ids.length === 0) return null;

   const names = ids.map((id) => (id === me ? 'You' : participants[id]?.displayName ?? 'Someone'));
   const who = names.length > 2 ? `${names[0]} and ${names.length - 1} others` : names.join(' and ');
   const verb = names.length === 1 && names[0] !== 'You' ? 'is' : 'are';

   return (
      <Chip
         id="device-recording-notice"
         icon={<SaveAltIcon />}
         size="small"
         label={`${who} ${verb} saving this call`}
         sx={{
            maxWidth: '100%',
            minWidth: 0,
            fontWeight: 700,
            color: 'warning.light',
            border: '1px solid',
            borderColor: 'warning.main',
            backgroundColor: 'rgba(251, 191, 36, 0.14)',
            '& .MuiChip-icon': { color: 'warning.main' },
         }}
      />
   );
}
