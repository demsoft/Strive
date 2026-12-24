import { Chip } from '@mui/material';
import { makeStyles } from 'tss-react/mui';
import React from 'react';
import { useTranslation } from 'react-i18next';
import useWebRtcHealth, { useSfuConnectorHealth } from '../troubleshoot/troubleshoot-connection/useWebRtcHealth';

const useStyles = makeStyles()((theme) => ({
   errorChip: {
      backgroundColor: theme.palette.error.main,
      color: theme.palette.error.contrastText,
   },
   waitChip: {
      backgroundColor: 'rgba(255, 255, 255, 0.10)',
      fontWeight: 600,
   },
}));

export default function WebRtcStatusChip() {
   const { t } = useTranslation();
   const { classes } = useStyles();
   const health = useWebRtcHealth();
   const connector = useSfuConnectorHealth();

   if (health.status !== 'error') return null;

   // Still trying (a slow network, or the first seconds of a call): say so calmly. The red "not connected" is kept
   // for a connection that has really failed.
   if (connector.webRtcStatus === 'connecting') {
      return (
         <Chip
            id="appbar-status-chip-webrtc"
            className={classes.waitChip}
            style={{ marginRight: 8 }}
            label="Connecting audio and video…"
            size="small"
         />
      );
   }

   return (
      <Chip
         id="appbar-status-chip-webrtc"
         className={classes.errorChip}
         style={{ marginRight: 8 }}
         label={t('conference.appbar.webrtc_error')}
         size="small"
      />
   );
}
