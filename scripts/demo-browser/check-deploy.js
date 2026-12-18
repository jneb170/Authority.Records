// Checks that a running instance works the way a visitor would use it. Exits 1 on failure.
// Used by the deploy workflow after each deploy (a failure rolls the deploy back), by the nightly
// reset and by the on-demand demo check, all against the public site; it also works against a
// local instance.
//
//   DEMO_BASE_URL=https://authorityrecords.dev EXPECTED_REVISION=<sha> node scripts/demo-browser/check-deploy.js
//
// Steps: GET /health reports Healthy (and the expected revision, when given), "Explore the
// live demo" signs a visitor in and its landing page, the React home, renders, the React incident
// list (/app/incidents) shows seeded records, the first of them opens in the React app with its
// number as the heading, and the classic arrest page of the first arrest listed opens its print dialog. Any
// page error or HTTP 5xx along the way fails it, and so does a React page that shows its error
// screen ("Page not found", "... is switched off", "Something went wrong!") or the Blazor error
// banner. Each run creates one demo visitor account, which expires like any other.
//
// The classic step is the one deploy-time proof that a Blazor circuit starts, kept while classic
// pages still carry work (ruling of 9 December 2026, Documents/rulings/process.md): the PR that
// removes the page it opens repoints it at a classic page that remains (B4 moved it from the
// incident page to the name search, B8 from the name search to the arrest page), and C2 of Documents/classic-retirement-plan.md deletes it. The check runs from master against whatever
// version is deployed, so every step uses only addresses both the deployed and the next image serve.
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

/**
 * Lets a React screen finish what it loads after its first content: the incident screen asks for
 * about a dozen sections at once, and a 5xx or page error among them must fail the step, not be
 * cut off by the next navigation. The React app keeps no socket open, so the network goes quiet.
 */
async function settleReact(page) {
  await page.waitForLoadState('networkidle', { timeout: 15000 }).catch(() => {});
  await page.waitForTimeout(500);
}

/** What a React page shows instead of its screen, if anything: its error screen, or its heading. */
async function reactProblem(page) {
  const crash = page.getByText('Something went wrong!');
  if (await crash.count()) return ': the React error screen ("Something went wrong!") is showing';
  const h1 = (await page.getByRole('heading', { level: 1 }).first().innerText({ timeout: 1000 }).catch(() => '')).trim();
  return h1 ? `: the page shows "${h1}"` : ' (no heading: is the front end built?)';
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
      // master than the one deployed) lands on the classic home instead (removed in classic retirement
      // A1b), which is not checked here; the next steps check the React list and incident either way.
      if (landing.startsWith('/app/'))
        await t.page.getByRole('heading', { level: 1, name: 'Home' }).waitFor({ timeout: 20000 }).catch(() => {
          throw new Error(`landed on ${landing}, but the React home did not render (is the front end built?)`);
        });
    });

    // The React incident list: the first row a visitor sees, its React address and its ID (record
    // number) column, which the classic page is addressed by.
    let row = { href: '', title: '', recordNumber: '' };
    await step('React incident list', async () => {
      await t.page.goto(`${BASE}/app/incidents`, { waitUntil: 'load' });
      const first = t.page.locator('[role="row"][data-href]').first();
      await first.waitFor({ timeout: 20000 }).catch(async () => {
        throw new Error(`no incident row showed${await reactProblem(t.page)}`);
      });
      await settleReact(t.page);
      // Text content, not innerText: the headers are upper-cased by CSS. A header carries its sort
      // arrow, and a cell its phone-width label (hidden at this width), so both are matched loosely.
      const headers = await t.page.getByRole('columnheader').allTextContents();
      const idColumn = headers.findIndex((h) => /^ID\W*$/.test(h.trim()));
      if (idColumn < 0) throw new Error(`the list has no ID column (columns: ${headers.join(', ')})`);
      const cells = await first.getByRole('gridcell').or(first.getByRole('rowheader')).allInnerTexts();
      row = {
        href: await first.getAttribute('data-href'),
        title: (cells[0] || '').trim(),
        recordNumber: ((cells[idColumn] || '').match(/(\d+)\s*$/) || ['', ''])[1],
      };
      if (!/^\/app\/incidents\/[^/]+$/.test(row.href || '')) throw new Error(`the first row links to "${row.href}"`);
      if (!row.recordNumber) throw new Error(`the first row's ID cell is "${cells[idColumn]}"`);
    });

    await step(`React incident ${row.title || row.recordNumber}`, async () => {
      await t.page.goto(BASE + row.href, { waitUntil: 'load' });
      // The screen's heading is the incident number, or "Incident {ID}" for a report without one
      // (which the list shows as "ID {ID}"). Either is accepted: a visitor may type "ID 12" as a number.
      const escape = (x) => x.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
      const names = [row.title, `Incident ${row.recordNumber}`].filter(Boolean).map(escape);
      await t.page
        .getByRole('heading', { level: 1 })
        .filter({ hasText: new RegExp(`^\\s*(${names.join('|')})\\s*$`) })
        .waitFor({ timeout: 20000 })
        .catch(async () => {
          throw new Error(`the incident did not open${await reactProblem(t.page)}`);
        });
      await settleReact(t.page);
    });

    await step('classic arrest page', async () => {
      // The arrest page is a classic record page every deployed image serves (B8 removed the name search this step
      // opened): the first arrest the visitor's agency lists, by its number.
      const res = await t.page.request.get(`${BASE}/api/v1/arrests?pageSize=1`);
      if (!res.ok()) throw new Error(`the arrest list answered HTTP ${res.status()}`);
      const first = ((await res.json()).items || [])[0];
      if (!first || !first.recordNumber) throw new Error('the arrest list is empty');
      await t.go(`/arrests/${first.recordNumber}`);
      await t.page.getByRole('heading', { level: 1, name: 'Arrest Record' }).waitFor({ timeout: 20000 });
      // The heading is in the prerendered page: opening the print dialog is what proves the circuit, since only the
      // server opens it, and it prints nothing until its own Print is pressed. A press before the circuit connects does
      // nothing, so it is pressed again until the dialog opens.
      const open = t.page.getByRole('button', { name: 'Print report' });
      const dialog = t.page.locator('.modal-dialog');
      const deadline = Date.now() + 20000;
      while (!(await dialog.isVisible())) {
        if (Date.now() > deadline) throw new Error('the arrest page did not answer: no Blazor circuit');
        await open.click();
        await dialog.waitFor({ timeout: 2000 }).catch(() => {});
      }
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
