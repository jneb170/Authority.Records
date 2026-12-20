// Smoke-crawl a local demo instance as the demo visitor, at desktop and phone widths.
// Prints per-page heading, row count, horizontal overflow and any console/HTTP errors,
// and writes screenshots to $DEMO_WORK_DIR/shots (default /tmp/authority-demo/shots).
//
//   scripts/run-local-demo.sh --fresh
//   node scripts/demo-browser/smoke.js            # or pass routes: node smoke.js /app/arrests/by-number/10000 /app/names
//   SMOKE_STRICT=1 node scripts/demo-browser/smoke.js   # exit 1 if any page is flagged (CI)
const { start } = require('./lib');

const routes = process.argv.slice(2).length ? process.argv.slice(2) : [
  // The home page and the incident, arrest and citation lists and create forms are React screens now (classic retirement
  // A1), and so are the location list and create form, the case list and the name create form (A2), crawled by a11y.js
  // and the end-to-end tests; their classic addresses (the site's root too) only redirect. The Relationships pages are
  // the React screen too (B3): the name's is crawled at its React address. So are the location page (A4) and the
  // incident page (B4), the citation page (B6), the name page (B8) and the arrest page (B11), opened by their numbers as
  // their classic addresses now redirect, and the Picklists and Charges screens (B5), and the name list (B8). The incident
  // 10000 and the harassment case (incident 10008) carry seeded files (roadmap 1.8 PR 8b, Demo/DemoAttachments.cs).
  '/app/incidents/by-number/10000', '/app/arrests/by-number/10000', '/app/citations/by-number/10000', '/app/names', '/app/names/by-number/10000',
  '/app/cases/by-incident/10008',
  '/app/names/by-number/10000/relationships',
  '/app/locations/by-number/20000', '/admin/configurations', '/app/admin/picklists', '/app/admin/charges',
  '/admin/read-model-rebuild', '/account/set-password', '/does-not-exist',
  // Search all records (roadmap 1.14): the React screen, empty (a term is typed, never in an address).
  '/app/search',
];

// A route that should answer 404: its own 404, and the console line the browser writes for it, are what it is for.
const EXPECTED_404 = '/does-not-exist';
const isExpected = (route, event) => route === EXPECTED_404 && (
  (event.startsWith('http404: ') && new URL(event.slice('http404: '.length)).pathname === EXPECTED_404)
  || event === 'console.error: Failed to load resource: the server responded with a status of 404 (Not Found)');

(async () => {
  let problems = 0;
  for (const vp of [{ name: 'desktop', width: 1440, height: 2200 }, { name: 'mobile', width: 390, height: 1600 }]) {
    const t = await start({ width: vp.width, height: vp.height });
    for (const r of routes) {
      t.events.length = 0;
      try {
        await t.go(r, 2500);
        const info = await t.page.evaluate(() => ({
          path: location.pathname,
          title: document.title,
          heading: document.querySelector('h1,h2')?.innerText.trim() ?? '',
          rows: document.querySelectorAll('table tbody tr').length,
          hOverflow: document.documentElement.scrollWidth > window.innerWidth + 1,
        }));
        if (await t.blazorError()) t.events.push('blazor-error-ui visible');
        await t.shot(`${vp.name}${r.replace(/\//g, '_') || '_home'}`);
        const events = t.events.filter((e) => !isExpected(r, e));
        const flag = events.length || info.hOverflow ? '!!' : 'ok';
        if (flag !== 'ok') problems++;
        console.log(`${flag} ${vp.name.padEnd(7)} ${r.padEnd(30)} -> ${info.path} | "${info.title}" | ${info.heading} | rows=${info.rows}${info.hOverflow ? ' | H-OVERFLOW' : ''}`);
        events.forEach((e) => console.log(`     ${e}`));
      } catch (e) {
        problems++;
        console.log(`!! ${vp.name.padEnd(7)} ${r.padEnd(30)} crawl error: ${e.message.split('\n')[0]}`);
      }
    }
    await t.browser.close();
  }
  console.log(`\n${problems} page(s) flagged. Screenshots: ${require('./lib').SHOTS}`);
  if (problems && process.env.SMOKE_STRICT === '1') process.exitCode = 1;
})().catch((e) => {
  console.error(e);
  process.exitCode = 1;
});
