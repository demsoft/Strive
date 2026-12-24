/**
 * Saves the call on this person's own device: nothing is uploaded and nothing counts against a company's storage.
 * The picture is the video tiles on screen drawn side by side; the sound is everybody's voice plus this person's own.
 * The file is handed to the browser as a download when it stops.
 */
const WIDTH = 1280;
const HEIGHT = 720;
const FRAMES_PER_SECOND = 15;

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

export async function startDeviceRecording(fileName: string, onEnded: () => void): Promise<DeviceRecording> {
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
   let ownVoice: MediaStream | undefined;
   try {
      ownVoice = await navigator.mediaDevices.getUserMedia({ audio: true });
      audio.createMediaStreamSource(ownVoice).connect(mix);
   } catch {
      // without a microphone the others are still saved
   }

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
      type ? { mimeType: type, videoBitsPerSecond: 1_200_000, audioBitsPerSecond: 96_000 } : undefined,
   );
   const parts: Blob[] = [];
   recorder.ondataavailable = (event) => {
      if (event.data.size > 0) parts.push(event.data);
   };

   let finished: Promise<void> | undefined;
   const finish = () =>
      (finished ??= new Promise<void>((resolve) => {
         const save = () => {
            window.clearInterval(timer);
            picture.getTracks().forEach((track) => track.stop());
            ownVoice?.getTracks().forEach((track) => track.stop());
            void audio.close();
            if (parts.length > 0) {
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
   recorder.start(1000);

   return { stop: finish, startedAt: Date.now() };
}
