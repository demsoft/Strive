/**
 * The microphone track this person sends into the call, shared with the on-device recorder so their own voice is in
 * the file. Opening the microphone a second time is avoided on purpose: on phones it can silence the call.
 */
let track: MediaStreamTrack | null = null;

export function setOwnVoice(value: MediaStreamTrack | null) {
   track = value;
}

export function getOwnVoice(): MediaStreamTrack | null {
   return track && track.readyState === 'live' ? track : null;
}
