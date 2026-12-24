/**
 * Saves the call on this person's own device: nothing is uploaded and nothing counts against a company's storage.
 * The picture is the video tiles on screen drawn side by side; the sound is everybody's voice plus this person's own.
 * The file is handed to the browser as a download when it stops.
 */
import { getOwnVoice } from './own-voice';

/**
 * Where the file goes when the browser cannot keep it: inside another application's phone app the pieces are handed
 * over as they are made, and the app writes them to the phone's storage. Nothing is held in memory.
 */
export type RecordingSink = {
   start: (fileName: string, type: string) => void;
   piece: (data: ArrayBuffer) => void;
   end: () => void;
};

export type RecordingOptions = { sink?: RecordingSink; small?: boolean };

export function canRecordOnDevice(): boolean {
   return (
      typeof MediaRecorder !== 'undefined' &&
      typeof HTMLCanvasElement !== 'undefined' &&
      typeof HTMLCanvasElement.prototype.captureStream === 'function' &&
      typeof (window.AudioContext ?? (window as any).webkitAudioContext) === 'function'
   );
}

function pickType(): string {
   const wanted = [
      'video/mp4;codecs=avc1,mp4a',
      'video/webm;codecs=vp9,opus',
      'video/webm;codecs=vp8,opus',
      'video/webm',
   ];
   return wanted.find((type) => MediaRecorder.isTypeSupported(type)) ?? '';
}

export type DeviceRecording = { stop: () => Promise<void>; startedAt: number };

export async function startDeviceRecording(
   fileName: string,
   onEnded: () => void,
   { sink, small }: RecordingOptions = {},
): Promise<DeviceRecording> {
   // a phone draws a smaller, upright picture so the call itself stays smooth
   const WIDTH = small ? 540 : 1280;
   const HEIGHT = small ? 960 : 720;
   const FRAMES_PER_SECOND = small ? 12 : 15;
   const canvas = document.createElement('canvas');
   canvas.width = WIDTH;
   canvas.height = HEIGHT;
   const paint = canvas.getContext('2d');
   if (!paint) throw new Error('This browser cannot draw the call.');

   const AudioContextType: typeof AudioContext = window.AudioContext ?? (window as any).webkitAudioContext;
   const audio = new AudioContextType();
   const mix = audio.createMediaStreamDestination();
   // keeps the sound track alive while nobody speaks
   const silence = audio.createGain();
   silence.gain.value = 0;
   const hum = audio.createOscillator();
   hum.connect(silence).connect(mix);
   hum.start();

   const heard = new Map<string, MediaStreamAudioSourceNode>();
   const draw = () => {
      paint.fillStyle = '#0C0E16';
      paint.fillRect(0, 0, WIDTH, HEIGHT);
      const tiles = Array.from(document.querySelectorAll('video')).filter(
         (video) => video.videoWidth > 0 && video.readyState >= 2 && video.offsetParent !== null,
      );
      const columns = Math.ceil(Math.sqrt(tiles.length || 1));
      const rows = Math.ceil((tiles.length || 1) / columns);
      const cellWidth = WIDTH / columns;
      const cellHeight = HEIGHT / rows;
      tiles.forEach((video, index) => {
         const scale = Math.min(cellWidth / video.videoWidth, cellHeight / video.videoHeight);
         const width = video.videoWidth * scale;
         const height = video.videoHeight * scale;
         const x = (index % columns) * cellWidth + (cellWidth - width) / 2;
         const y = Math.floor(index / columns) * cellHeight + (cellHeight - height) / 2;
         try {
            paint.drawImage(video, x, y, width, height);
         } catch {
            // a tile that is being replaced is skipped for this frame
         }
      });

      // this person's own voice, whenever their microphone is on
      const own = getOwnVoice();
      if (own && !heard.has(own.id)) {
         const source = audio.createMediaStreamSource(new MediaStream([own]));
         source.connect(mix);
         heard.set(own.id, source);
         own.addEventListener('ended', () => {
            source.disconnect();
            heard.delete(own.id);
         });
      }

      // voices that joined since the last frame; the ones that left end by themselves
      document.querySelectorAll<HTMLMediaElement>('audio, video').forEach((element) => {
         const stream = element.srcObject;
         if (!(stream instanceof MediaStream)) return;
         for (const track of stream.getAudioTracks()) {
            if (heard.has(track.id) || track.readyState !== 'live') continue;
            const source = audio.createMediaStreamSource(new MediaStream([track]));
            source.connect(mix);
            heard.set(track.id, source);
            track.addEventListener('ended', () => {
               source.disconnect();
               heard.delete(track.id);
            });
         }
      });
   };
   draw();
   // a timer, not animation frames: the call keeps being saved while another tab is in front
   const timer = window.setInterval(draw, 1000 / FRAMES_PER_SECOND);

   const picture = canvas.captureStream(FRAMES_PER_SECOND);
   const type = pickType();
   const recorder = new MediaRecorder(
      new MediaStream([...picture.getVideoTracks(), ...mix.stream.getAudioTracks()]),
      type
         ? { mimeType: type, videoBitsPerSecond: small ? 700_000 : 1_200_000, audioBitsPerSecond: 96_000 }
         : undefined,
   );
   const parts: Blob[] = [];
   // pieces are handed over strictly in the order they were made
   let handed: Promise<void> = Promise.resolve();
   recorder.ondataavailable = (event) => {
      if (event.data.size === 0) return;
      if (!sink) parts.push(event.data);
      else
         handed = handed
            .then(() => event.data.arrayBuffer())
            .then((data) => sink.piece(data))
            .catch(() => undefined);
   };

   let finished: Promise<void> | undefined;
   const finish = () =>
      (finished ??= new Promise<void>((resolve) => {
         const save = () => {
            window.clearInterval(timer);
            picture.getTracks().forEach((track) => track.stop());
            void audio.close();
            if (sink) void handed.then(() => sink.end());
            else if (parts.length > 0) {
               const blob = new Blob(parts, { type: recorder.mimeType || 'video/webm' });
               const link = document.createElement('a');
               link.href = URL.createObjectURL(blob);
               link.download = fileName + (blob.type.includes('mp4') ? '.mp4' : '.webm');
               document.body.appendChild(link);
               link.click();
               link.remove();
               window.setTimeout(() => URL.revokeObjectURL(link.href), 60_000);
            }
            onEnded();
            resolve();
         };
         if (recorder.state === 'inactive') save();
         else {
            recorder.onstop = save;
            recorder.stop();
         }
      }));
   recorder.onerror = () => void finish();
   sink?.start(fileName, recorder.mimeType || type || 'video/webm');
   recorder.start(1000);

   return { stop: finish, startedAt: Date.now() };
}
