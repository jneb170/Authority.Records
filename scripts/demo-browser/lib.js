// Playwright helper for driving a local demo instance started with scripts/run-local-demo.sh.
//
//   const { start } = require('./lib');
//   const t = await start();                 // signs in via "Explore the live demo" (lands on /app/)
//   await t.go('/app/arrests/by-number/10000'); await t.shot('arrest');
//   console.log(t.events);                   // console errors, page errors, HTTP >= 400; t.unavailable: the 503s with their problem codes
//   await t.browser.close();
//
// Handles the cloud-session quirks:
//  * Chromium is pre-installed; require('playwright') works from any directory.
//  * Outbound traffic must go through $HTTPS_PROXY (localhost bypassed).
//  * The layout scrolls an inner container, so `fullPage` screenshots stop at the viewport.
//    Use a tall viewport (default 1440x2200) to capture whole pages.
//  * Blazor Server keeps a websocket open: never wait for 'networkidle'; wait for 'load'
//    plus a short delay for the circuit to render.
const { chromium } = require('playwright');
const fs = require('fs');
const path = require('path');

const WORK = process.env.DEMO_WORK_DIR || '/tmp/authority-demo';
const BASE = process.env.DEMO_BASE_URL || `http://127.0.0.1:${process.env.DEMO_PORT || 8080}`;
const SHOTS = process.env.DEMO_SHOTS_DIR || path.join(WORK, 'shots');

/**
 * @param {object} [o]
 * @param {number} [o.width=1440]
 * @param {number} [o.height=2200]
 * @param {boolean} [o.hasTouch=false]  a touch screen: Chromium then reports `pointer: coarse` and `any-pointer: coarse`
 * @param {'demo'|{email:string,password:string}|null} [o.login='demo']  null = stay signed out
 * @param {'supervisor'|'patrol'|'records'} [o.role]  who the visitor enters the demo as; a supervisor when left out
 */
async function start({ width = 1440, height = 2200, hasTouch = false, login = 'demo', role } = {}) {
  fs.mkdirSync(SHOTS, { recursive: true });
  const proxy = process.env.HTTPS_PROXY ? { server: process.env.HTTPS_PROXY, bypass: '127.0.0.1,localhost' } : undefined;
  const executablePath = process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE_PATH || undefined;
  const browser = await chromium.launch({ proxy, executablePath });
  try {
    const ctx = await browser.newContext({ viewport: { width, height }, hasTouch, acceptDownloads: true });
    // Says that this is one of the project's own checks, so the list of who has tried the demo sets it apart from people
    // (DemoEntry.OwnCheckCookie). It changes nothing else.
    await ctx.addCookies([{ name: 'ar-demo-check', value: '1', url: BASE }]);

    const page = await ctx.newPage();
    const events = [];
    page.on('console', (m) => { if (['error', 'warning'].includes(m.type())) events.push(`console.${m.type()}: ${m.text().slice(0, 300)}`); });
    page.on('pageerror', (e) => events.push(`pageerror: ${e.message.slice(0, 300)}`));
    // Each 503 with the problem code its body gives (null when it is no problem document, such as a proxy's page), so a
    // check can tell an answer the app documents from an outage. `event` is its line in `events`.
    const unavailable = [];
    page.on('response', (r) => {
      if (r.status() < 400) return;
      const event = `http${r.status()}: ${r.url()}`;
      events.push(event);
      if (r.status() === 503) unavailable.push({ event, code: r.json().then((body) => body?.code ?? null).catch(() => null) });
    });
    page.on('dialog', (d) => { events.push(`dialog: ${d.message()}`); d.accept(); });

    await page.goto(`${BASE}/Account/Login`);
    // Where the server asks for a tick on its notice (Authentication:LogonNotice:Acknowledgement = Checkbox), as a user would.
    for (const tick of await page.locator('input[name="NoticeAcknowledged"]').all()) await tick.check();
    if (login === 'demo') {
      if (role) await page.locator(`input[name="DemoRole"][value="${role}"]`).check();
      await Promise.all([
        page.waitForURL((u) => u.pathname.toLowerCase() !== '/account/login', { timeout: 10000 }).catch(() => {}),
        page.click('text=Explore the live demo'),
      ]);
      await page.waitForLoadState('load');
      await page.waitForTimeout(400);
    } else if (login) {
      await page.fill('input[name="Input.Email"]', login.email);
      await page.fill('input[name="Input.Password"]', login.password);
      await Promise.all([
        page.waitForURL((u) => u.pathname.toLowerCase() !== '/account/login', { timeout: 10000 }).catch(() => {}),
        page.click('button:has-text("Sign in")'),
      ]);
      await page.waitForLoadState('load');
      await page.waitForTimeout(300);
    } else {
      await page.waitForLoadState('load');
    }

    const go = async (p, wait = 2000) => { await page.goto(BASE + p, { waitUntil: 'load' }); await page.waitForTimeout(wait); };
    const shot = (name) => page.screenshot({ path: path.join(SHOTS, `${name}.png`), fullPage: true });
    const blazorError = () => page.evaluate(() => { const e = document.getElementById('blazor-error-ui'); return !!e && getComputedStyle(e).display !== 'none'; });
    return { browser, ctx, page, events, unavailable, go, shot, blazorError, BASE, SHOTS };
  } catch (e) {
    await browser.close().catch(() => {});
    throw e;
  }
}

module.exports = { start, BASE, WORK, SHOTS };
