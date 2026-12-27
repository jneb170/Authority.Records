// Takes the two pictures on the site's first page (Modules.Records.UI/Pages/Account/Login.cshtml): the seeded burglary report,
// open as a records clerk at a desk and as a patrol officer on a phone. Run it again when the report's page or the menu changes,
// then look at the first page and commit the files.
//
//   Authentication__RequireMfa=false scripts/run-local-demo.sh --fresh
//   node scripts/demo-browser/first-page-pictures.js
//
// It makes the two accounts itself, as the demo administrator on the Users screen, one holding only the Records clerk role and one
// only the Patrol officer role, with a password anybody can read below, so it runs on a local instance only. The pictures are light, whatever the machine's theme, and hold only the
// demo's made-up people.
const fs = require('fs');
const path = require('path');
const { start, BASE } = require('./lib');

const REPORT = process.env.PICTURE_REPORT || '/app/incidents/by-number/10000';
const OUT = path.join(__dirname, '../../Modules.Records.UI/wwwroot/images/first-page');

const ADMIN = { email: 'admin@demo.authorityrecords.dev', password: process.env.DEMO_ADMIN_PASSWORD || 'Orchard-Signal-Basalt-3' };
const OWN_PASSWORD = 'Copper-Lantern-Harbor-8';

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
  fs.mkdirSync(OUT, { recursive: true });
  fs.writeFileSync(path.join(OUT, file), Buffer.from(base64, 'base64'));
  console.log(file, `${Math.round(fs.statSync(path.join(OUT, file)).size / 1024)} KB`);
}

async function picture({ account, file, width, height, scale, hasTouch = false, quality = 0.82 }) {
  const t = await start({ width, height, hasTouch, login: account });
  try {
    // A page of its own at the picture's sharpness, in the same session.
    const context = await t.browser.newContext({
      viewport: { width, height }, deviceScaleFactor: scale, hasTouch, colorScheme: 'light', storageState: await t.ctx.storageState(),
    });
    const page = await context.newPage();
    await page.goto(t.BASE + REPORT, { waitUntil: 'load' });
    await page.getByRole('heading', { level: 1 }).waitFor();
    await page.waitForLoadState('networkidle');
    await page.evaluate(() => document.activeElement?.blur()); // the page's heading takes the focus when it opens
    await saveWebp(page, await page.screenshot(), file, quality);
  } finally {
    await t.browser.close();
  }
}

(async () => {
  if (!['127.0.0.1', 'localhost'].includes(new URL(BASE).hostname)) throw new Error(`Runs on a local instance only, not ${BASE}`);
  const admin = await start({ login: ADMIN });
  let clerk, officer;
  try {
    clerk = await makeAccount(admin.page, { firstName: 'Avery', lastName: 'Quinn', role: 'Records clerk' });
    officer = await makeAccount(admin.page, { firstName: 'Sam', lastName: 'Delgado', role: 'Patrol officer' });
  } finally {
    await admin.browser.close();
  }
  // Sizes: Login.cshtml's width and height attributes are these, times the scale.
  await picture({ account: clerk, file: 'report-desk.webp', width: 1280, height: 800, scale: 1.125 });
  await picture({ account: officer, file: 'report-phone.webp', width: 390, height: 780, scale: 2, hasTouch: true });
})().catch((e) => {
  console.error(e.message);
  process.exit(1);
});
