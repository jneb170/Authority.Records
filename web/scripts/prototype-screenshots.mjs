// Screenshots of the three theme prototypes: 3 directions x 2 screens x 2 viewports x 2 themes = 24 PNG files
// in Documents/frontend-prototypes/. Usage: npm run shots:prototypes [-- --out <dir>]
import { mkdir } from 'node:fs/promises';
import { resolve } from 'node:path';
import { chromium } from '@playwright/test';
import { createServer } from 'vite';

const outArg = process.argv.indexOf('--out');
const out = resolve(outArg > 0 ? process.argv[outArg + 1] : '../Documents/frontend-prototypes');
await mkdir(out, { recursive: true });

const server = await createServer({ server: { port: 5199, strictPort: true }, logLevel: 'warn' });
await server.listen();
const base = 'http://localhost:5199/app/prototypes.html';

const browser = await chromium.launch(
  process.env.PLAYWRIGHT_CHROMIUM_PATH ? { executablePath: process.env.PLAYWRIGHT_CHROMIUM_PATH } : {},
);
const viewports = { desktop: { width: 1440, height: 900 }, phone: { width: 390, height: 844 } };
try {
  for (const direction of ['night', 'casefile', 'field']) {
    for (const screen of ['list', 'form']) {
      for (const [viewport, size] of Object.entries(viewports)) {
        for (const theme of ['light', 'dark']) {
          const page = await browser.newPage({ viewport: size, deviceScaleFactor: 1, colorScheme: theme });
          await page.goto(`${base}?direction=${direction}&screen=${screen}&theme=${theme}`);
          await page.waitForLoadState('networkidle');
          await page.evaluate(() => document.fonts.ready);
          const file = `${out}/${direction}-${screen}-${viewport}-${theme}.png`;
          await page.screenshot({ path: file, fullPage: true });
          console.log(file);
          await page.close();
        }
      }
    }
  }
} finally {
  await browser.close();
  await server.close();
}
