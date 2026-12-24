import { createSlice } from '@reduxjs/toolkit';
import {
   DEVICE_RECORDINGS,
   SynchronizedDeviceRecordings,
} from 'src/store/signal/synchronization/synchronized-object-ids';
import { synchronizeObjectState } from 'src/store/signal/synchronized-object';

export type DeviceRecordingState = {
   synchronized: SynchronizedDeviceRecordings | null;
};

const initialState: DeviceRecordingState = {
   synchronized: null,
};

const deviceRecordingSlice = createSlice({
   name: 'deviceRecording',
   initialState,
   reducers: {},
   extraReducers: {
      ...synchronizeObjectState([{ type: 'single', baseId: DEVICE_RECORDINGS, propertyName: 'synchronized' }]),
   },
});

export default deviceRecordingSlice.reducer;
