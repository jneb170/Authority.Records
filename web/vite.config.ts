import { resolve } from 'node:path';
import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

// The app is served by Modules.Records.UI at /app/ (Documents/specs/frontend-shell.md, "Serving").
// The theme prototypes (prototypes.html) are a second entry for the dev and preview servers only.
// `vite build --mode prototypes` builds them alone into dist-prototypes/ (CI checks they still build).
export default defineConfig(({ mode }) => {
  const prototypes = mode === 'prototypes';
  return {
    base: '/app/',
    plugins: [react()],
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
