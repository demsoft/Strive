/// <reference types="vitest/config" />
import react from '@vitejs/plugin-react';
import { fileURLToPath } from 'url';
import { defineConfig, Plugin } from 'vite';

// The ASP.NET host (UseReactDevelopmentServer) starts `yarn start` and waits for the
// create-react-app startup line before it begins proxying to the dev server.
const announceForAspNetHost = (): Plugin => ({
   name: 'announce-for-aspnet-host',
   configureServer(server) {
      server.httpServer?.once('listening', () => console.log('Starting the development server...'));
   },
});

// warm.html names every file a call opened from another application needs. That application loads it in a hidden
// frame ahead of a call, so the files are already on the device when somebody rings.
const callWarmPage = (): Plugin => ({
   name: 'call-warm-page',
   generateBundle(_, bundle) {
      const chunks = Object.values(bundle).filter((x): x is Extract<typeof x, { type: 'chunk' }> => x.type === 'chunk');
      const wanted = new Set<string>();
      const add = (file: string) => {
         if (wanted.has(file)) return;
         wanted.add(file);
         chunks.find((c) => c.fileName === file)?.imports.forEach(add);
      };
      chunks.filter((c) => c.isEntry || /HrmMeetingRoute/.test(c.name)).forEach((c) => add(c.fileName));
      const links = [...wanted].map((f) => `<link rel="modulepreload" crossorigin href="/${f}">`).join('');
      this.emitFile({
         type: 'asset',
         fileName: 'warm.html',
         source: `<!doctype html><html lang="en"><head><meta charset="utf-8"><title>Call</title>${links}</head><body></body></html>`,
      });
   },
});

export default defineConfig({
   plugins: [react(), announceForAspNetHost(), callWarmPage()],
   resolve: {
      alias: [
         { find: 'src', replacement: fileURLToPath(new URL('./src', import.meta.url)) },
         { find: /^howler$/, replacement: fileURLToPath(new URL('./src/compat/howler.js', import.meta.url)) },
      ],
   },
   server: { port: 3000, strictPort: true },
   build: {
      // ASP.NET serves the SPA from Client/build (see Startup.cs and WebSPA.csproj)
      outDir: 'build',
      sourcemap: false,
      chunkSizeWarningLimit: 4000,
   },
   test: {
      environment: 'jsdom',
      globals: true,
      include: ['src/**/*.test.ts?(x)'],
      setupFiles: ['./src/setupTests.ts'],
   },
});
