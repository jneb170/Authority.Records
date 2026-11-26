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
    build: {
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
      globals: true,
      setupFiles: ['./src/test/setup.ts'],
      include: ['src/**/*.test.{ts,tsx}'],
      css: { modules: { classNameStrategy: 'non-scoped' } },
    },
  };
});
