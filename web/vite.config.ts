import { createHash } from 'node:crypto';
import { resolve } from 'node:path';
import react from '@vitejs/plugin-react';
import { build, type Plugin } from 'vite';
import { defineConfig } from 'vitest/config';
import type { WorkerBuild } from './src/offline/workerRules.ts';

/**
 * The app's service worker (src/offline/worker.ts; roadmap 3.10, D1), built after the app, because it names the app's files: one
 * classic script, `offline/worker.js`, which the host serves as /app/sw.js while offline mode's switch is on
 * (Modules.Records.UI/Endpoints/ServiceWorkerEndpoints.cs). It keeps what the app needs to run: the scripts, the styles and the
 * fonts in the format every browser with service workers reads. Not the features page's pictures, which stay with the server.
 */
function offlineWorker(base: string): Plugin {
  return {
    name: 'offline-worker',
    apply: 'build',
    async writeBundle({ dir }, bundle) {
      if (!dir) throw new Error('The app is built into a folder.');
      const output = Object.values(bundle);
      const files = output.map((file) => base + file.fileName).filter((path) => /\.(js|css|woff2)$/.test(path));
      const index = output.find((file) => file.fileName === 'index.html');
      if (index?.type !== 'asset' || files.length === 0)
        throw new Error('The app has no index.html, or no files to keep.');
      // The files' names hold a hash of what is in them, and index.html has none, so its text goes in.
      const id = createHash('sha256').update(files.sort().join('\n')).update(index.source).digest('hex').slice(0, 16);
      await build({
        configFile: false,
        logLevel: 'warn',
        root: import.meta.dirname,
        publicDir: false,
        define: { __WORKER_BUILD__: JSON.stringify({ id, files } satisfies WorkerBuild) },
        build: {
          outDir: resolve(dir, 'offline'),
          emptyOutDir: false,
          rollupOptions: {
            input: resolve(import.meta.dirname, 'src/offline/worker.ts'),
            output: { format: 'iife', entryFileNames: 'worker.js' },
          },
        },
      });
    },
  };
}

// The app is served by Modules.Records.UI at /app/ (Documents/specs/frontend-shell.md, "Serving").
// The theme prototypes (prototypes.html) are a second entry for the dev and preview servers only.
// `vite build --mode prototypes` builds them alone into dist-prototypes/ (CI checks they still build).
export default defineConfig(({ mode }) => {
  const prototypes = mode === 'prototypes';
  return {
    base: '/app/',
    plugins: [react(), ...(prototypes ? [] : [offlineWorker('/app/')])],
    // `npm run dev`: the app on :5173, everything outside /app/ (the API, the Razor account pages and their assets,
    // the classic pages) proxied to the local demo, so the cookie stays same-origin.
    server: {
      proxy: {
        '^/(?!app/).*': { target: process.env.DEMO_BASE ?? 'http://127.0.0.1:8080' },
      },
    },
    build: {
      chunkSizeWarningLimit: 900,
      outDir: prototypes ? 'dist-prototypes' : '../Modules.Records.UI/wwwroot/app',
      emptyOutDir: true,
      // font-src in the CSP has no data:, so fonts are never inlined (SecurityHeadersMiddleware).
      assetsInlineLimit: (file: string) => (/\.(woff2?|ttf|otf)$/.test(file) ? false : undefined),
      rollupOptions: {
        input: resolve(import.meta.dirname, prototypes ? 'prototypes.html' : 'index.html'),
      },
    },
    test: {
      environment: 'jsdom',
      environmentOptions: { jsdom: { url: 'http://localhost/app/' } },
      globals: true,
      setupFiles: ['./src/test/setup.ts'],
      include: ['src/**/*.test.{ts,tsx}'],
      // A guard against a test that hangs, not a limit on a slow machine: one that renders a long list takes two seconds
      // on a fast CI runner and over five, the default limit, on a slow one.
      testTimeout: 20_000,
      // fields.module.css is applied for real, so a test can read a field's computed style (fields.test.tsx).
      css: { include: [/fields\.module\.css$/], modules: { classNameStrategy: 'non-scoped' } },
    },
  };
});
