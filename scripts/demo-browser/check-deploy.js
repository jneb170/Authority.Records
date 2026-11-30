// Checks that a running instance works the way a visitor would use it. Exits 1 on failure.
// Used by the deploy workflow after each deploy (a failure rolls the deploy back), by the nightly
// reset and by the on-demand demo check, all against the public site; it also works against a
// local instance.
//
//   DEMO_BASE_URL=https://authorityrecords.dev EXPECTED_REVISION=<sha> node scripts/demo-browser/check-deploy.js
//
// Steps: GET /health reports Healthy (and the expected revision, when given), "Explore the
// live demo" signs a visitor in and its landing page, the React home, renders, the incident
// list shows seeded records, and the first incident opens. Any page error, HTTP 5xx or Blazor
// error banner along the way fails it. Each run creates one demo visitor account, which expires
// like any other.
const { start, BASE, SHOTS } = require('./lib');

const expectedRevision = process.env.EXPECTED_REVISION || '';
const healthTries = Number(process.env.HEALTH_TRIES || 20);

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

async function checkHealth() {
  let last = '';
  for (let i = 1; i <= healthTries; i++) {
    try {
      const res = await fetch(`${BASE}/health`, { cache: 'no-store' });
      const body = await res.text();
      last = `HTTP ${res.status} ${body.slice(0, 200)}`;
      if (res.ok) {
        const json = JSON.parse(body);
        if (json.status === 'Healthy' && (!expectedRevision || json.revision === expectedRevision)) {
          console.log(`ok  /health: ${body}`);
          return;
        }
      }
    } catch (e) {
      last = e.message;
    }
    await sleep(6000);
  }
  throw new Error(`/health did not report ${expectedRevision ? `revision ${expectedRevision}` : 'Healthy'}: ${last}`);
}

async function checkVisitorFlow() {
  const t = await start();
  const fatal = () => t.events.filter((e) => /^pageerror|^http5\d\d/.test(e));
  const step = async (name, fn) => {
    try {
      await fn();
    } catch (e) {
      await t.shot(`check-failed-${name}`).catch(() => {});
      throw new Error(`${name}: ${e.message.split('\n')[0]}`);
    }
    if (await t.blazorError()) throw new Error(`${name}: the Blazor error banner is showing`);
    if (fatal().length) throw new Error(`${name}: ${fatal().join('; ')}`);
    console.log(`ok  ${name}`);
  };

  try {
    await step('demo sign-in', async () => {
      const landing = new URL(t.page.url()).pathname;
      if (/\/account\/login/i.test(landing))
        throw new Error('still on the sign-in page after "Explore the live demo"');
      // A version from before visitors landed in the React app (a reset or check run from a newer
      // master than the one deployed) lands on the classic home instead, which the next steps check.
      if (landing.startsWith('/app/'))
        await t.page.getByRole('heading', { level: 1, name: 'Home' }).waitFor({ timeout: 20000 }).catch(() => {
          throw new Error(`landed on ${landing}, but the React home did not render (is the front end built?)`);
        });
    });

    let firstIncident = '';
    await step('incident list', async () => {
      await t.go('/incidents');
      const link = t.page.locator('table tbody tr td a[href^="/incidents/"]').first();
      await link.waitFor({ timeout: 20000 });
      firstIncident = await link.getAttribute('href');
    });

    await step(`incident ${firstIncident}`, async () => {
      await t.go(firstIncident);
      await t.page.getByRole('heading', { name: 'Incident Report' }).waitFor({ timeout: 20000 });
    });

    const other = t.events.filter((e) => !fatal().includes(e));
    if (other.length) console.log(`note: ${other.length} console message(s) or 4xx response(s):\n  ${other.join('\n  ')}`);
  } finally {
    await t.browser.close();
  }
}

(async () => {
  console.log(`Checking ${BASE}${expectedRevision ? ` for revision ${expectedRevision}` : ''}`);
  try {
    await checkHealth();
    await checkVisitorFlow();
    console.log('Deploy check passed.');
  } catch (e) {
    console.log(`FAILED ${e.message}`);
    console.log(`Screenshots, if any: ${SHOTS}`);
    process.exit(1);
  }
})();
