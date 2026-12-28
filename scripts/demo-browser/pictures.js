// Shared by the scripts that take the site's own pictures from a local demo (first-page-pictures.js, features-pictures.js).
// It makes the accounts they need, one role each, as the demo administrator on the Users screen and with a password anybody
// can read below, so it runs on a local instance only, started with Authentication__RequireMfa=false. The pictures are light,
// whatever the machine's theme, unless a picture asks for the dark one (Help shows each in the reader's theme), and hold only
// the demo's made-up people.
const fs = require('fs');
const path = require('path');
const { start, BASE } = require('./lib');

const ADMIN = { email: 'admin@demo.authorityrecords.dev', password: process.env.DEMO_ADMIN_PASSWORD || 'Orchard-Signal-Basalt-3' };
const OWN_PASSWORD = 'Copper-Lantern-Harbor-8';

/** A records clerk and a patrol officer, each with that role alone. */
async function clerkAndOfficer() {
  if (!['127.0.0.1', 'localhost'].includes(new URL(BASE).hostname)) throw new Error(`Runs on a local instance only, not ${BASE}`);
  const admin = await start({ login: ADMIN });
  try {
    return {
      clerk: await makeAccount(admin.page, { firstName: 'Avery', lastName: 'Quinn', role: 'Records clerk' }),
      officer: await makeAccount(admin.page, { firstName: 'Sam', lastName: 'Delgado', role: 'Patrol officer' }),
    };
  } finally {
    await admin.browser.close();
  }
}

/** Makes an account with one role, and sets its own password at its first sign-in. */
async function makeAccount(page, { firstName, lastName, role }) {
  const email = `${firstName}.${lastName}.${Date.now()}@demo.authorityrecords.dev`.toLowerCase();
  await page.goto(`${BASE}/app/admin/users`);
  await page.getByRole('button', { name: /New user/ }).click();
  const dialog = page.getByRole('dialog', { name: 'New user' });
  await dialog.getByRole('textbox', { name: /^First name/ }).fill(firstName);
  await dialog.getByRole('textbox', { name: /^Last name/ }).fill(lastName);
  await dialog.getByRole('textbox', { name: /^Email/ }).fill(email);
  await dialog.getByRole('button', { name: /Primary agency/ }).click();
  await page.getByRole('option', { name: 'Demo Police Department', exact: true }).click();
  await dialog.getByRole('checkbox', { name: role, exact: true }).focus();
  await page.keyboard.press('Space');
  await dialog.getByRole('button', { name: 'Save', exact: true }).click();
  const shown = page.getByRole('region', { name: `Temporary password for ${firstName} ${lastName}` });
  const temporary = (await shown.getByLabel('Temporary password').innerText()).trim();
  await shown.getByRole('button', { name: 'Done' }).click();

  const first = await start({ login: { email, password: temporary } });
  try {
    await first.page.fill('input[name="Input.CurrentPassword"]', temporary);
    await first.page.fill('input[name="Input.NewPassword"]', OWN_PASSWORD);
    await first.page.fill('input[name="Input.ConfirmPassword"]', OWN_PASSWORD);
    await first.page.getByRole('button', { name: 'Set password and continue' }).click();
    await first.page.waitForURL((u) => !u.pathname.toLowerCase().startsWith('/account/set-password'));
  } finally {
    await first.browser.close();
  }
  return { email, password: OWN_PASSWORD };
}

/** Playwright writes PNG and JPEG only; the browser itself writes WebP. */
async function saveWebp(page, png, file, quality) {
  const base64 = await page.evaluate(async ([data, q]) => {
    const image = await createImageBitmap(await (await fetch(`data:image/png;base64,${data}`)).blob());
    const canvas = new OffscreenCanvas(image.width, image.height);
    canvas.getContext('2d').drawImage(image, 0, 0);
    const bytes = new Uint8Array(await (await canvas.convertToBlob({ type: 'image/webp', quality: q })).arrayBuffer());
    return btoa(Array.from(bytes, (b) => String.fromCharCode(b)).join(''));
  }, [png.toString('base64'), quality]);
  fs.mkdirSync(path.dirname(file), { recursive: true });
  fs.writeFileSync(file, Buffer.from(base64, 'base64'));
  console.log(path.basename(file), `${Math.round(fs.statSync(file).size / 1024)} KB`);
}

/** Waits until the page and each of its parts have what they show: a part still reading says "Loading". */
async function loaded(page) {
  await page.waitForLoadState('networkidle');
  await page.waitForFunction(() => !/Loading/.test(document.querySelector('main')?.innerText ?? 'Loading'));
}

/**
 * Opens an address as an account and saves what the screen shows as WebP.
 * @param {object} o
 * @param {'demo'|{email:string,password:string}} [o.account='demo']  a demo visitor, or one of `clerkAndOfficer`
 * @param {string} o.file  the file to write
 * @param {string} o.route  the address to open
 * @param {number} o.scale  the picture's pixels for each of the screen's
 * @param {(page: import('playwright').Page) => Promise<import('playwright').Locator | void>} [o.prepare]  what to do on the page
 *   first; an element it returns is the picture, instead of the whole screen, and so is a part of the page it returns as `{ clip }`
 * @param {'light'|'dark'} [o.colorScheme='light']  the theme, for an account that follows the machine's
 */
async function picture({ account = 'demo', file, route, width, height, scale, hasTouch = false, quality = 0.82, colorScheme = 'light', prepare }) {
  const t = await start({ width, height, hasTouch, login: account });
  try {
    // A page of its own at the picture's sharpness, in the same session.
    const context = await t.browser.newContext({
      viewport: { width, height }, deviceScaleFactor: scale, hasTouch, colorScheme, storageState: await t.ctx.storageState(),
    });
    const page = await context.newPage();
    await page.goto(t.BASE + route, { waitUntil: 'load' });
    await page.getByRole('heading', { level: 1 }).waitFor();
    await loaded(page);
    const part = await prepare?.(page);
    await page.evaluate(() => document.activeElement?.blur()); // the page's heading takes the focus when it opens
    const png = part?.clip ? await page.screenshot({ clip: part.clip, fullPage: true }) : await (part ?? page).screenshot();
    await saveWebp(page, png, file, quality);
  } finally {
    await t.browser.close();
  }
}

module.exports = { clerkAndOfficer, loaded, picture };
