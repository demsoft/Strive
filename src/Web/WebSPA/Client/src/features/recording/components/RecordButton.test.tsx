import React, { act } from 'react';
import { createRoot } from 'react-dom/client';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

const dispatch = vi.fn();
let musicMode = true;

vi.mock('react-redux', () => ({
   useDispatch: () => dispatch,
   // the selectors: recording is available and nothing is recorded right now
   useSelector: (selector: unknown) => (selector === 'available' ? true : selector === 'musicMode' ? musicMode : null),
}));
vi.mock('react-i18next', () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
vi.mock('src/hooks/usePermission', () => ({ default: () => true }));
vi.mock('src/hooks/useIsMobile', () => ({ default: () => false }));
vi.mock('src/features/settings/selectors', () => ({ selectMusicMode: 'musicMode' }));
vi.mock('../selectors', () => ({ selectIsRecordingAvailable: 'available', selectActiveRecording: 'active' }));
vi.mock('../reducer', () => ({ openRecordings: () => ({ type: 'openRecordings' }) }));
vi.mock('src/core-hub', () => ({
   startRecording: () => ({ type: 'startRecording' }),
   startRehearsalRecording: () => ({ type: 'startRehearsalRecording' }),
   stopRecording: () => ({ type: 'stopRecording' }),
}));

import RecordButton from './RecordButton';

let container: HTMLDivElement;

const openDialog = () => {
   act(() => createRoot(container).render(<RecordButton />));
   act(() => (document.querySelector('#recording-toggle') as HTMLElement).click());
};

beforeEach(() => {
   dispatch.mockReset();
   musicMode = true;
   container = document.createElement('div');
   document.body.appendChild(container);
});
afterEach(() => {
   container.remove();
   document.body.innerHTML = '';
});

const click = (selector: string) => act(() => (document.querySelector(selector) as HTMLElement).click());

test('in Music mode the dialog offers the meeting video and the rehearsal side by side', () => {
   openDialog();

   expect(document.querySelector('#recording-confirm-start')).not.toBeNull();
   expect(document.querySelector('#recording-confirm-start-rehearsal')).not.toBeNull();
   expect(dispatch).not.toHaveBeenCalled();
});

test('the meeting is recorded as before', () => {
   openDialog();
   click('#recording-confirm-start');

   expect(dispatch).toHaveBeenCalledWith({ type: 'startRecording' });
});

test('a rehearsal is recorded as sound with tracks', () => {
   openDialog();
   click('#recording-confirm-start-rehearsal');

   expect(dispatch).toHaveBeenCalledWith({ type: 'startRehearsalRecording' });
});

test('outside Music mode only the meeting can be recorded: no rehearsal and no word about tracks', () => {
   musicMode = false;
   openDialog();

   expect(document.querySelector('#recording-confirm-start')).not.toBeNull();
   expect(document.querySelector('#recording-confirm-start-rehearsal')).toBeNull();
   expect(document.querySelector('#recording-rehearsal-text')).toBeNull();
   click('#recording-confirm-start');

   expect(dispatch).toHaveBeenCalledWith({ type: 'startRecording' });
});
