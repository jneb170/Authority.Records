// Checks that a running instance works the way a visitor would use it. Exits 1 on failure.
// Used by the deploy workflow after each deploy (a failure rolls the deploy back), by the nightly
// reset and by the on-demand demo check, all against the public site; it also works against a
// local instance. CI runs it against a freshly seeded one (a11y.yml, `PostgreSQL smoke`), so a changed
// screen fails there first. That run cannot show what only a database kept over deploys lacks, such as a
// permission the visitor's role there never received.
//
//   DEMO_BASE_URL=https://authorityrecords.dev EXPECTED_REVISION=<sha> node scripts/demo-browser/check-deploy.js
//
// Steps: GET /health reports Healthy (and the expected revision, when given), "Explore the
// live demo" signs a visitor in and its landing page, the React home or the starting screen the demo gives visitors, renders, the React incident
// list (/app/incidents) shows seeded records, the first of them opens in the React app with its
// number in the heading, the simulated dispatch system's calls have arrived and the review queue opens, a Blazor page renders on the server with Blazor's script, and the hub the
// classic pages' circuits use answers a connection and a WebSocket handshake. Any
// page error or HTTP 5xx along the way fails it, and so does a React page that shows its error
// screen ("Page not found", "... is switched off", "Something went wrong!") or the Blazor error
// banner. Each run creates one demo visitor account, which expires like any other.
//
// The classic step is the deploy-time check of the Blazor host, kept while classic
// pages still carry work (ruling of 9 December 2026, Documents/rulings/process.md): the PR that
// removes the page it opens repoints it at a classic page that remains (B4 moved it from the
// incident page to the name search, B8 from the name search to the arrest page), and C2 of
// Documents/classic-retirement-plan.md deletes it. No classic page is open to a visitor since B11b,
// so the step connects to the Blazor hub (negotiation and WebSocket handshake) instead of opening a
// page, which no longer proves a circuit starts. The check runs from
// master against whatever version is deployed, so every step uses only addresses both the deployed and the next image serve.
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
  const h1 = (await page.getByRole('heading', { level: 1 }).first().innerText({ timeout: 1000 }).catch(() => '')).replace(/\s+/g, ' ').trim();
  return h1 ? `: the page shows "${h1}"` : ' (no heading: is the front end built?)';
}

/**
 * Prints what the demo holds as a visitor sees it, for whoever reads the log: after a reset with the year of history on, whether
 * it is written yet (runbook, "Reset the demo data"), and whether the optional host settings a visitor can notice are set. Yes or
 * no only for those, never a value: others may read the log, and one is a key. Fails nothing.
 */
async function printContents(t) {
  const read = async (path) => {
    const res = await t.page.request.get(`${BASE}/api/v1/${path}`);
    if (!res.ok()) throw new Error(`HTTP ${res.status()} for ${path.split('?')[0]}`);
    return res.json();
  };
  const part = async (name, value) => {
    try {
      return `${name} ${await value()}`;
    } catch (e) {
      return `${name} not read (${e.message.split('\n')[0]})`;
    }
  };
  const yes = (value) => (value ? 'yes' : 'no');
  const old = new Date(Date.now() - 90 * 86400000).toISOString().slice(0, 10);
  const parts = await Promise.all([
    part('incidents', async () => (await read('incidents?Page=1&PageSize=1')).page.totalCount),
    part('of them over 90 days old', async () => (await read(`incidents?Page=1&PageSize=1&CreatedTo=${old}`)).page.totalCount),
    part('arrests', async () => (await read('arrests?Page=1&PageSize=1')).totalCount),
    part('closed cases', async () => (await read('cases/counts')).closed),
    part('maps key set:', async () => yes((await read('locations/map-settings')).mapsApiKey)),
    part('author named:', async () => yes((await read('auth/options')).builtBy?.authorName)),
  ]);
  console.log(`note: the demo holds ${parts.join(', ')}`);
}

async function checkVisitorFlow() {
  const t = await start();
  // The home page's two number reads answer 503 report-facts-building until the agency's report figures are first built,
  // which a reset's new database has not done yet when this check runs; a database whose figures were ever built never
  // gives it again. The page says the figures are being prepared and nothing is broken, so that answer, known by its
  // problem code and on those two addresses only, does not fail the check. Any other 503 there does.
  const numberReads = /\/api\/v1\/(analytics\/summary|reports\/standard\/offenses-by-period-and-area\/run)(\?|$)/;
  const fatal = async () => {
    const beingBuilt = [];
    for (const { event, code } of t.unavailable)
      if (numberReads.test(event) && (await code) === 'report-facts-building') beingBuilt.push(event);
    return t.events.filter((e) => {
      if (!/^pageerror|^http5\d\d/.test(e)) return false;
      // One answer excuses one event: the same address may have failed another way as well.
      const known = beingBuilt.indexOf(e);
      if (known < 0) return true;
      beingBuilt.splice(known, 1);
      return false;
    });
  };
  const step = async (name, fn) => {
    try {
      await fn();
    } catch (e) {
      await t.shot(`check-failed-${name}`).catch(() => {});
      throw new Error(`${name}: ${e.message.split('\n')[0]}`);
    }
    if (await t.blazorError()) throw new Error(`${name}: the Blazor error banner is showing`);
    const failures = await fatal();
    if (failures.length) throw new Error(`${name}: ${failures.join('; ')}`);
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
        // Home, or the starting screen the demo agency gives its visitors (roadmap 3.11 PR 11): a setting somebody changed
        // must not roll back a build that works.
        await t.page.getByRole('heading', { level: 1 }).filter({ hasNotText: /not found|sign in|went wrong/i }).first().waitFor({ timeout: 20000 }).catch(() => {
          throw new Error(`landed on ${landing}, but the React app did not render (is the front end built?)`);
        });
      // Home's reads end before the next step leaves it: the body of an answer cut off by leaving cannot be read.
      await settleReact(t.page);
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
      // The screen's heading names the report by its incident number, or "Incident {ID}" for one without a number
      // (which the list shows as "ID {ID}"); either is accepted, as a visitor may type "ID 12" as a number. Since
      // roadmap 4.13 the h1 is "Incident {number} {headline}": the name must come first and be whole. A version from
      // before that (a check run from a newer master than the one deployed) has the name alone. The list's text is
      // read with runs of blanks collapsed and the heading's is not, so a blank in the name matches any run.
      const escape = (x) => x.replace(/[.*+?^${}()|[\]\\]/g, '\\$&').replace(/\s+/g, '\\s+');
      const names = [row.title, `Incident ${row.recordNumber}`].filter(Boolean).map(escape);
      await t.page
        .getByRole('heading', { level: 1 })
        .filter({ hasText: new RegExp(`^\\s*(Incident\\s+)?(${names.join('|')})(\\s|$)`) })
        .waitFor({ timeout: 20000 })
        .catch(async () => {
          throw new Error(`the incident did not open${await reactProblem(t.page)}`);
        });
      await settleReact(t.page);
    });

    // The dispatch interface (roadmap 1G.0 PR 10): on a fresh database a call in the list means the seeded connection, the
    // simulator and the inbound worker all work; they start with the host, so its first calls come some seconds later. On one
    // kept over a deploy the calls may be from before it, so there the step proves the data and the two screens only. The
    // calls are checked and not the queue's suggestions, which visitors answer and an administrator may pause: neither is
    // a reason to roll a deploy back. Nor is the module switched off (Demo__DisabledModules, or the modules screen).
    await step('dispatch calls and review queue', async () => {
      const res = await t.page.request.get(`${BASE}/api/v1/auth/me`);
      if (!res.ok()) throw new Error(`the visitor's session answered HTTP ${res.status()}`);
      const me = await res.json();
      if ((me.switchedOffModules || []).some((m) => m.key === 'interfaces')) {
        console.log('note: the interfaces module is switched off, so dispatch is not checked');
        return;
      }
      // A reset or a check on demand runs from master against the version deployed, which may be older than the simulator,
      // with or without the calls screen: a visitor has interface.read only since the seed that came with the simulator.
      // A deploy names the revision it checks, and that one has both.
      if (!expectedRevision && !(me.permissions || []).includes('interface.read')) {
        console.log('note: the version running has no simulated dispatch system, so dispatch is not checked');
        return;
      }
      const first = t.page.locator('[role="row"][data-href^="/app/calls/"]').first();
      let shown = false;
      for (let i = 0; i < 12 && !shown; i++) {
        await t.page.goto(`${BASE}/app/calls`, { waitUntil: 'load' });
        await settleReact(t.page);
        shown = await first.waitFor({ timeout: 5000 }).then(() => true).catch(() => false);
      }
      if (!shown) throw new Error(`no call from the simulated dispatch system showed${await reactProblem(t.page)}`);
      await t.page.goto(`${BASE}/app/incoming`, { waitUntil: 'load' });
      await t.page.getByRole('heading', { level: 1, name: 'Incoming review' }).waitFor({ timeout: 20000 }).catch(async () => {
        throw new Error(`the review queue did not open${await reactProblem(t.page)}`);
      });
      await settleReact(t.page);
    });

    // The jail interface (roadmap 1G.0 PR 15): what was sent opens for a visitor. A line there means the seeded rule, the
    // delivery worker and the simulated jail all work, but none is no reason to roll a deploy back: an administrator may
    // have paused the connection, and a database kept over a deploy sends its first arrest half a minute after the start.
    await step('what was sent to other systems', async () => {
      const res = await t.page.request.get(`${BASE}/api/v1/auth/me`);
      if (!res.ok()) throw new Error(`the visitor's session answered HTTP ${res.status()}`);
      const me = await res.json();
      if ((me.switchedOffModules || []).some((m) => m.key === 'interfaces') || !(me.permissions || []).includes('interface.audit')) {
        console.log('note: the interfaces module is off or the visitor may not see what was sent, so it is not checked');
        return;
      }
      await t.page.goto(`${BASE}/app/admin/interfaces/ledger`, { waitUntil: 'load' });
      await t.page.getByRole('heading', { level: 1, name: 'What was sent' }).waitFor({ timeout: 20000 }).catch(async () => {
        throw new Error(`the list of what was sent did not open${await reactProblem(t.page)}`);
      });
      await settleReact(t.page);
      // The jail's lines: the monthly reports to the state stand in the same list, and are there from the seed.
      const line = t.page.locator('[role="row"]:has-text("Arrest for booking") [role="rowheader"] a').first();
      let shown = await line.waitFor({ timeout: 5000 }).then(() => true).catch(() => false);
      for (let i = 0; i < 8 && !shown; i++) {
        await t.page.reload({ waitUntil: 'load' });
        await settleReact(t.page);
        shown = await line.waitFor({ timeout: 5000 }).then(() => true).catch(() => false);
      }
      if (!shown) console.log('note: nothing was sent to the simulated jail yet');
    });

    await step('Blazor hub', async () => {
      // No classic page is open to a visitor since the arrest page, the last classic record page, went (classic
      // retirement B11b): the administration pages are the last, this check signs in no administrator, and the
      // anonymous not-found page cannot start a circuit (Blazor drops a 404's body). So the step that opened a classic
      // page and proved its circuit now checks what a circuit needs short of one: the not-found page renders the shared
      // layout's server components with Blazor's script, the script is served, and the hub those pages' circuits use
      // answers as it does Blazor's script, as the visitor: the negotiation with a connection token and WebSockets
      // offered, then the SignalR handshake over a WebSocket, which proves the proxy carries the upgrade. It starts no
      // circuit, so a fault only a circuit meets (a circuit-scoped service, the authentication state) is not covered. Both
      // the image before B11b and the one after serve all of it. C2 deletes the step with the hub.
      const notFound = await t.page.request.get(`${BASE}/check-deploy-no-such-page`);
      const html = await notFound.text();
      // Signed in, the layout renders around it; Blazor drops a 404's body, so the page's own text may not be there.
      if (notFound.status() !== 404 || !html.includes('<!--Blazor:{"type":"server"'))
        throw new Error(`the Blazor not-found page did not render its server components (HTTP ${notFound.status()})`);
      const script = html.match(/<script[^>]+src="([^"]*_framework\/blazor\.[a-z]+\.js)"/);
      if (!script) throw new Error('the Blazor not-found page loads no Blazor script');
      const scriptRes = await t.page.request.get(new URL(script[1], `${BASE}/`).href);
      if (!scriptRes.ok()) throw new Error(`Blazor's script (${script[1]}) answered HTTP ${scriptRes.status()}`);
      const res = await t.page.request.post(`${BASE}/_blazor/negotiate?negotiateVersion=1`, {
        headers: { 'Content-Type': 'text/plain;charset=UTF-8' },
        data: '',
      });
      if (!res.ok()) throw new Error(`the Blazor hub answered HTTP ${res.status()}`);
      const body = await res.json().catch(() => ({}));
      if (!body.connectionToken) throw new Error('the Blazor hub gave no connection token');
      if (!(body.availableTransports || []).some((x) => x.transport === 'WebSockets'))
        throw new Error(`the Blazor hub offers no WebSockets (${JSON.stringify(body.availableTransports)})`);
      // From the page, so the socket carries the visitor's cookie as Blazor's would.
      const answer = await t.page.evaluate(
        ({ base, token }) =>
          new Promise((resolve) => {
            const ws = new WebSocket(`${base.replace(/^http/, 'ws')}/_blazor?id=${encodeURIComponent(token)}`);
            ws.binaryType = 'arraybuffer';
            const done = (result) => {
              clearTimeout(timer);
              ws.close();
              resolve(result);
            };
            const timer = setTimeout(() => done('no handshake answer in 15 s'), 15000);
            ws.onopen = () => ws.send(`${JSON.stringify({ protocol: 'blazorpack', version: 1 })}\u001e`);
            ws.onmessage = (e) => {
              const text = typeof e.data === 'string' ? e.data : new TextDecoder().decode(e.data);
              done(text.startsWith('{}\u001e') ? 'ok' : `the handshake was answered with ${JSON.stringify(text.slice(0, 120))}`);
            };
            ws.onerror = () => done('the WebSocket did not open');
          }),
        { base: BASE, token: body.connectionToken }
      );
      if (answer !== 'ok') throw new Error(`the Blazor hub over a WebSocket: ${answer}`);
    });

    const failures = await fatal();
    const other = t.events.filter((e) => !failures.includes(e));
    if (other.length) console.log(`note: ${other.length} console message(s) or 4xx response(s):\n  ${other.join('\n  ')}`);
    await printContents(t);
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
