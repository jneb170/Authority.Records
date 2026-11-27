// Accessibility crawl of a local demo instance with axe-core (WCAG 2.0/2.1 A and AA rules).
//
//   (cd scripts/demo-browser && npm ci)                  # once, for axe-core
//   scripts/run-local-demo.sh --fresh
//   node scripts/demo-browser/a11y.js                    # or pass routes: node a11y.js /names/create
//
// Signs in as a demo visitor (Supervisor) and checks the main pages at 1280x800 and 390x844,
// including the create forms and each record's edit form in Modify mode. Admin-only pages are
// checked as admin@demo.authorityrecords.dev (password DEMO_ADMIN_PASSWORD, default
// Local-Admin-1!); set A11Y_ADMIN=0 to skip them. When two-step sign-in is on, a fresh admin
// is enrolled with a TOTP key that is kept in $DEMO_WORK_DIR/a11y/admin-totp-key.txt for later runs.
//
// Writes $DEMO_WORK_DIR/a11y/report.json and report.txt (A11Y_REPORT_DIR overrides) and exits 1
// when a serious or critical violation is not covered by a11y-baseline.json. Minor and moderate
// findings are reported but don't fail the run. Baseline entries that no longer match anything
// are listed as stale so the file can be tightened.
//
// Baseline entries: { "rule": "<axe rule id>", "route": "<page pattern, * wildcard>",
//   "target": "<optional substring of the node's CSS selector>", "reason": "<why it is accepted>" }.
// The page pattern is matched against the route plus "#modify" for Modify mode, or "#<as>" (spaces
// as dashes) for a page opened by clicks, e.g. "/names/*#modify" or "/arrests/create#name-search-dialog".
const fs = require('fs');
const path = require('path');
const crypto = require('crypto');
const { start, BASE, WORK } = require('./lib');

let axeSource;
try {
  axeSource = fs.readFileSync(require.resolve('axe-core/axe.min.js', { paths: [__dirname] }), 'utf8');
} catch {
  console.error('axe-core is not installed. Run: (cd scripts/demo-browser && npm ci)');
  process.exit(2);
}

const REPORT_DIR = process.env.A11Y_REPORT_DIR || path.join(WORK, 'a11y');
const BASELINE_FILE = process.env.A11Y_BASELINE || path.join(__dirname, 'a11y-baseline.json');
const TAGS = ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'];
const FAILING = new Set(['serious', 'critical']);
const VIEWPORTS = [{ name: 'desktop', width: 1280, height: 800 }, { name: 'phone', width: 390, height: 844 }];

// { route, modify?: true, admin?: true, who?: 'anon', clicks?: [selector...], waitFor?: selector, as?: 'label' }.
// clicks open a dialog or inline form before the check, and waitFor holds the check until that selector shows;
// who: 'anon' checks the page signed out. Record numbers are the fresh-database seed (see run-demo skill).
// A row of a React list (incidents, locations) whose record nobody holds, so Modify can take the lock.
const APP_FREE_ROW = '[role="row"][data-href]:has-text("Not locked")';
const DEFAULT_PAGES = [
  { route: '/' },
  { route: '/incidents' }, { route: '/incidents/create' }, { route: '/incidents/10000' },
  { route: '/incidents/10000', modify: true }, { route: '/incidents/10000/relationships' },
  { route: '/incidents/create', clicks: ['button:has-text("Add Charge")'], as: 'charge search dialog' },
  { route: '/incidents/10000/case' }, { route: '/cases' },
  { route: '/incidents/10000/case', clicks: ['button:has-text("Log activity")'], as: 'log activity' },
  { route: '/incidents/10000', clicks: ['button:has-text("Print report")'], as: 'print report dialog' },
  { route: '/arrests' }, { route: '/arrests/create' }, { route: '/arrests/10000' }, { route: '/arrests/10000', modify: true },
  { route: '/arrests/create', clicks: ['button:has-text("Assign Name")'], as: 'name search dialog' },
  { route: '/citations' }, { route: '/citations/create' }, { route: '/citations/10000' }, { route: '/citations/10000', modify: true },
  { route: '/names' }, { route: '/names/create' }, { route: '/names/10000' }, { route: '/names/10000', modify: true },
  { route: '/names/10000', modify: true, clicks: ['button:text-is("Add")'], as: 'add alias' },
  { route: '/names/duplicates' },
  { route: '/locations' }, { route: '/locations/create' }, { route: '/locations/20000' }, { route: '/locations/20000', modify: true },
  { route: '/admin/picklists' }, { route: '/admin/charges' }, { route: '/admin/test-data' },
  { route: '/account/change-password', admin: true },
  { route: '/admin/configurations', admin: true }, { route: '/admin/users', admin: true },
  { route: '/admin/agencies', admin: true }, { route: '/admin/hotkeys', admin: true },
  { route: '/admin/location-settings', admin: true }, { route: '/admin/name-index-settings', admin: true },
  { route: '/admin/nicknames', admin: true },
  // A fresh database has no nickname pairs until a person search runs, so load them to check the rows too.
  { route: '/admin/nicknames', admin: true, clicks: ['button:has-text("Add missing standard pairs")'], waitFor: 'button:has-text("Switch off")', as: 'with pairs' },
  { route: '/admin/logs', admin: true },
  { route: '/admin/read-model-rebuild', admin: true },
  { route: '/Account/Login', as: 'signed out', who: 'anon' },
  // The React front end at /app (Documents/specs/frontend-shell.md), in the system theme the browser asks for:
  // light, then dark, because each token set has its own contrast.
  ...[false, true].flatMap((dark) => [
    { route: '/app/sign-in', who: 'anon', dark },
    { route: '/app/incidents', dark },
    { route: '/app/incidents', clicks: [APP_FREE_ROW], as: 'incident', dark },
    { route: '/app/incidents', clicks: [APP_FREE_ROW, 'button:has-text("Modify")'], as: 'incident editing', dark },
    { route: '/app/incidents/new', dark },
    { route: '/app/incidents?deleted=true', as: 'deleted', dark },
    // Lock take-over between two visitors (crawlTakeOver): the dialog, editing after it, the former holder's notice.
    { route: '/app/incidents', takeOver: true, as: 'lock take-over', dark },
    { route: '/app/locations', dark },
    { route: '/app/locations', clicks: [APP_FREE_ROW], as: 'location', dark },
    { route: '/app/locations', clicks: [APP_FREE_ROW, 'button:has-text("Modify")'], as: 'location editing', dark },
    { route: '/app/locations/new', dark },
    { route: '/app/arrests', dark },
    { route: '/app/arrests?status=%22Open%22', clicks: [APP_FREE_ROW], as: 'arrest', dark },
    { route: '/app/arrests?status=%22Open%22', clicks: [APP_FREE_ROW, 'button:has-text("Modify")'], as: 'arrest editing', dark },
    { route: '/app/arrests/new', dark },
    { route: '/app/citations', dark },
    { route: '/app/citations', clicks: [APP_FREE_ROW], as: 'citation', dark },
    { route: '/app/names', dark },
    { route: '/app/names', clicks: ['button:has-text("Refine")'], as: 'name search refine', dark },
    { route: '/app/names', clicks: ['[role="row"][data-href]'], as: 'name profile', dark },
    { route: '/app/names', clicks: [APP_FREE_ROW, 'button:has-text("Modify")'], as: 'name editing', dark },
    { route: '/app/names/new', dark },
    // The property index (roadmap 1.10): the list, an item, an item in Modify, the new-item form, and the Property
    // section of a seeded incident with its link form open (DemoProperty.cs puts the laptop on 26-004583).
    { route: '/app/property', dark },
    { route: '/app/property', clicks: [APP_FREE_ROW], as: 'property item', dark },
    { route: '/app/property', clicks: [APP_FREE_ROW, 'button:has-text("Modify")'], as: 'property item editing', dark },
    { route: '/app/property/new', dark },
    { route: '/app/incidents?q=26-004583', clicks: ['[role="row"][data-href]'], waitFor: 'h3:has-text("Item 1")', as: 'incident property', dark },
    { route: '/app/incidents?q=26-004583', clicks: ['[role="row"][data-href]', 'button:has-text("Add property")'], as: 'incident property link', dark },
    // The People section (spec web-incidents, PR 5b): the people of the taproom report's arrest and citation
    // (26-004530), and the add form on the seeded draft no review holds (26-004595).
    { route: '/app/incidents?q=26-004530', clicks: ['[role="row"][data-href]'], waitFor: 'h3:has-text("From the linked arrests and citations")', as: 'incident people', dark },
    { route: '/app/incidents?q=26-004595', clicks: ['[role="row"][data-href]', 'button:has-text("Add person")'], waitFor: 'h3:has-text("Add a person")', as: 'incident people add', dark },
    { route: '/app/cases', dark },
    { route: '/app/cases?queue=screening', as: 'cases to screen', dark },
    { route: '/app/cases?queue=filing', as: 'cases to file', dark },
    { route: '/app/cases?queue=tasks', as: 'my case tasks', dark },
    { route: '/app/cases?queue=open', clicks: ['[role="row"][data-href]'], as: 'case', dark },
    { route: '/app/cases?queue=approvals', clicks: ['[role="row"][data-href]'], as: 'case awaiting approval', dark },
    { route: '/app/protection-orders', dark },
    { route: '/app/protection-orders', clicks: ['[role="row"][data-href]'], as: 'protection order', dark },
    // The list has no lock column to pick a free row by (APP_FREE_ROW), so the dark pass opens another order: the light
    // pass's Release can be cut off by the next page load, leaving that order locked by this visitor, whose banner then
    // offers "Resume editing" rather than Modify.
    {
      route: '/app/protection-orders',
      clicks: [dark ? '[role="row"][data-href] >> nth=1' : '[role="row"][data-href]', 'button:has-text("Modify")'],
      as: 'protection order editing',
      dark,
    },
    { route: '/app/protection-orders/new', dark },
  ]),
];

const pages = process.argv.slice(2).length
  ? process.argv.slice(2).map((a) => (a.endsWith('#modify') ? { route: a.slice(0, -7), modify: true } : { route: a, admin: a.startsWith('/admin/') }))
  : DEFAULT_PAGES;
const runAdmin = process.env.A11Y_ADMIN !== '0';

const label = (p) => `${p.route}${p.modify ? ' (Modify)' : ''}${p.as ? ` (${p.as})` : ''}${p.dark ? ' (dark)' : ''}`;
const key = (p) => `${p.route}${p.modify ? '#modify' : ''}${p.as ? `#${p.as.replace(/\s+/g, '-')}` : ''}${p.dark ? '#dark' : ''}`;
const globToRegex = (g) => new RegExp(`^${g.split('*').map((s) => s.replace(/[.+?^${}()|[\]\\]/g, '\\$&')).join('.*')}$`);

function loadBaseline() {
  if (!fs.existsSync(BASELINE_FILE)) return [];
  const entries = JSON.parse(fs.readFileSync(BASELINE_FILE, 'utf8')).entries || [];
  return entries.map((e) => ({ ...e, routeRe: globToRegex(e.route || '*'), hits: 0 }));
}

// RFC 6238 TOTP (HMAC-SHA1, 30 s, 6 digits) from a base32 key, for the admin's two-step sign-in.
function totp(base32) {
  const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
  let bits = '';
  for (const c of base32.replace(/[\s=-]/g, '').toUpperCase()) bits += alphabet.indexOf(c).toString(2).padStart(5, '0');
  const key = Buffer.from(bits.match(/.{8}/g).map((b) => parseInt(b, 2)));
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(Math.floor(Date.now() / 30000)));
  const h = crypto.createHmac('sha1', key).update(counter).digest();
  const o = h[h.length - 1] & 0xf;
  return String((h.readUInt32BE(o) & 0x7fffffff) % 1000000).padStart(6, '0');
}

async function signInAdmin(viewport) {
  const t = await start({ ...viewport, login: { email: 'admin@demo.authorityrecords.dev', password: process.env.DEMO_ADMIN_PASSWORD || 'Local-Admin-1!' } });
  const keyFile = path.join(REPORT_DIR, 'admin-totp-key.txt');
  const at = () => new URL(t.page.url()).pathname.toLowerCase();
  if (at().startsWith('/account/mfa')) {
    const key = (await t.page.textContent('code[aria-label="Setup key"]')).trim();
    fs.writeFileSync(keyFile, key);
    await t.page.fill('input[name="Input.Code"]', totp(key));
    await t.page.click('button:has-text("Turn on two-step sign-in")');
    await t.page.waitForLoadState('load');
    await t.page.click('text=I\'ve saved my codes');
    await t.page.waitForLoadState('load');
  } else if (at().startsWith('/account/login-mfa')) {
    if (!fs.existsSync(keyFile)) throw new Error(`admin needs a two-step code and ${keyFile} is missing (start the demo with --fresh)`);
    await t.page.fill('input[name="Input.Code"]', totp(fs.readFileSync(keyFile, 'utf8').trim()));
    await t.page.click('button:has-text("Verify")');
    await t.page.waitForLoadState('load');
  }
  await t.page.waitForTimeout(1500);
  if (at().startsWith('/account/')) throw new Error(`admin sign-in stopped at ${at()}`);
  return t;
}

// Modify on an approved incident report asks why first (roadmap 1.1 PR 3), in the Blazor page and the React editor
// alike: give the reason so the crawl reaches the edit form. Does nothing where no dialog opens.
async function answerAmendment(page) {
  const react = page.getByRole('dialog', { name: 'Change an approved report?' });
  const blazor = page.locator('.modal:has-text("Change an approved report")');
  await react.or(blazor).first().waitFor({ timeout: 2000 }).catch(() => {});
  if (await react.isVisible().catch(() => false)) {
    await react.getByRole('textbox').fill('Accessibility crawl');
    await react.getByRole('button', { name: 'Change the report' }).click();
  } else if (await blazor.isVisible().catch(() => false)) {
    await blazor.locator('textarea').fill('Accessibility crawl');
    await blazor.locator('button:has-text("Change the report")').click();
  }
}

async function enterModify(t) {
  const btn = t.page.locator('button:has-text("Modify")').first();
  await btn.waitFor({ state: 'visible', timeout: 10000 });
  await btn.click();
  await answerAmendment(t.page);
  await t.page.locator('text=Modify mode').first().waitFor({ timeout: 10000 });
  await t.page.waitForTimeout(800);
}

async function leaveModify(t) {
  // Release the record lock so the next visitor (or the next viewport) can take it.
  const release = t.page.locator('.record-mode-banner button:has-text("Release")').first();
  if (await release.isVisible().catch(() => false)) {
    await release.click().catch(() => {});
    await t.page.waitForTimeout(800);
    // An unsaved-changes prompt: discard, never save, so the crawl leaves the data alone.
    const confirm = t.page.locator('button:text-is("Discard")').first();
    if (await confirm.isVisible().catch(() => false)) await confirm.click().catch(() => {});
    await t.page.waitForTimeout(500);
  }
}

// Lock take-over in the React LockBanner, between two visitors (each "Explore the live demo" is its own Supervisor,
// whom the default LockTakeoverRoles lets take over): a second visitor holds the first free incident, this visitor's
// Modify is refused and offers the take-over. Checked: the dialog, editing after the take-over, and the former
// holder's notice once their Save is refused. Nothing is saved; the lock is released at the end.
async function crawlTakeOver(t, vp, dark, check) {
  const h = await start({ width: vp.width, height: vp.height, login: 'demo' });
  try {
    await h.page.emulateMedia({ colorScheme: dark ? 'dark' : 'light' });
    await h.go('/app/incidents', 2500);
    await h.page.locator(APP_FREE_ROW).first().click({ timeout: 10000 });
    await h.page.locator('button:has-text("Modify")').first().click({ timeout: 10000 });
    await answerAmendment(h.page);
    await h.page.getByText('You are editing').waitFor({ timeout: 10000 });
    await t.go(new URL(h.page.url()).pathname, 2500);
    await t.page.locator('button:has-text("Modify")').first().click({ timeout: 10000 });
    await answerAmendment(t.page);
    await t.page.locator('button:has-text("Take over the lock")').click({ timeout: 10000 });
    await t.page.getByRole('dialog').waitFor({ timeout: 10000 });
    await t.page.waitForTimeout(500);
    await check(t.page, 'dialog');
    await t.page.keyboard.type('Accessibility crawl');
    await t.page.keyboard.press('Enter');
    await t.page.getByText('You are editing').waitFor({ timeout: 10000 });
    await check(t.page, 'editing');
    await h.page.locator('button:has-text("Save")').first().click({ timeout: 10000 });
    await h.page.getByText('took over your lock').first().waitFor({ timeout: 10000 });
    await check(h.page, 'former holder');
  } finally {
    await t.page.locator('button:has-text("Release")').first().click({ timeout: 5000 }).catch(() => {});
    await h.browser.close();
  }
}

async function runAxe(page) {
  // Evaluate rather than addScriptTag: the app's Content-Security-Policy blocks inline scripts.
  if (!(await page.evaluate(() => typeof window.axe !== 'undefined'))) await page.evaluate(axeSource);
  return page.evaluate(async (tags) => {
    // eslint-disable-next-line no-undef
    const r = await axe.run(document, { runOnly: { type: 'tag', values: tags }, resultTypes: ['violations'] });
    return r.violations.map((v) => ({
      id: v.id, impact: v.impact, help: v.help, helpUrl: v.helpUrl,
      nodes: v.nodes.map((n) => ({ target: n.target.join(' '), html: n.html.slice(0, 300), summary: (n.failureSummary || '').slice(0, 500), impact: n.impact })),
    }));
  }, TAGS);
}

(async () => {
  fs.mkdirSync(REPORT_DIR, { recursive: true });
  const baseline = loadBaseline();
  const results = [];
  const crawlErrors = [];

  for (const vp of VIEWPORTS) {
    for (const who of ['visitor', 'admin', 'anon']) {
      const set = pages.filter((p) => (p.who || (p.admin ? 'admin' : 'visitor')) === who);
      if (!set.length || (who === 'admin' && !runAdmin)) continue;
      let t;
      try {
        t = who === 'admin' ? await signInAdmin(vp)
          : await start({ width: vp.width, height: vp.height, login: who === 'anon' ? null : 'demo' });
      } catch (e) {
        crawlErrors.push(`${vp.name} ${who} sign-in: ${e.message.split('\n')[0]}`);
        continue;
      }
      for (const p of set) {
        try {
          await t.page.emulateMedia({ colorScheme: p.dark ? 'dark' : 'light' });
          if (p.takeOver) {
            await crawlTakeOver(t, vp, p.dark, async (page, step) => {
              const q = { ...p, as: `${p.as} ${step}` };
              const violations = await runAxe(page);
              results.push({ viewport: vp.name, route: p.route, modify: false, as: q.as, key: key(q), path: new URL(page.url()).pathname, violations });
              const n = violations.reduce((sum, v) => sum + v.nodes.length, 0);
              console.log(`${n ? '..' : 'ok'} ${vp.name.padEnd(7)} ${label(q).padEnd(36)} ${n} node(s) in ${violations.length} rule(s)`);
            });
            continue;
          }
          await t.go(p.route, 2500);
          if (p.modify) await enterModify(t);
          for (const sel of p.clicks || []) {
            await t.page.locator(sel).first().click({ timeout: 10000 });
            if (sel.includes('Modify')) await answerAmendment(t.page);
            await t.page.waitForTimeout(1000);
          }
          if (p.waitFor) await t.page.locator(p.waitFor).first().waitFor({ timeout: 15000 });
          const violations = await runAxe(t.page);
          results.push({ viewport: vp.name, route: p.route, modify: !!p.modify, as: p.as, key: key(p), path: new URL(t.page.url()).pathname, violations });
          const n = violations.reduce((s, v) => s + v.nodes.length, 0);
          console.log(`${n ? '..' : 'ok'} ${vp.name.padEnd(7)} ${label(p).padEnd(36)} ${n} node(s) in ${violations.length} rule(s)`);
          if (p.modify) await leaveModify(t);
          if (p.route.startsWith('/app/') && p.clicks?.some((c) => c.includes('Modify'))) {
            // Release the React editor's lock too, so the next page and viewport find the record free.
            await t.page.locator('button:has-text("Release")').first().click({ timeout: 5000 }).catch(() => {});
          }
        } catch (e) {
          crawlErrors.push(`${vp.name} ${label(p)}: ${e.message.split('\n')[0]}`);
          console.log(`!! ${vp.name.padEnd(7)} ${label(p).padEnd(36)} crawl error: ${e.message.split('\n')[0]}`);
        }
      }
      await t.browser.close();
    }
  }

  // Classify each failing node as new or covered by the baseline.
  const fresh = [];
  for (const r of results) {
    for (const v of r.violations) {
      for (const n of v.nodes) {
        const impact = n.impact || v.impact;
        const entry = baseline.find((b) => b.rule === v.id && b.routeRe.test(r.key) && (!b.target || n.target.includes(b.target)));
        if (entry) entry.hits++;
        n.baselined = !!entry;
        if (FAILING.has(impact) && !entry) fresh.push({ viewport: r.viewport, page: r.key, rule: v.id, impact, help: v.help, target: n.target, html: n.html });
      }
    }
  }
  const stale = baseline.filter((b) => b.hits === 0).map(({ rule, route, target, reason }) => ({ rule, route, target, reason }));

  // Totals by rule across all pages and viewports.
  const byRule = {};
  for (const r of results) for (const v of r.violations) {
    const k = byRule[v.id] ||= { rule: v.id, impact: v.impact, help: v.help, nodes: 0, baselined: 0, pages: new Set() };
    k.nodes += v.nodes.length; k.baselined += v.nodes.filter((n) => n.baselined).length; k.pages.add(r.key);
  }
  const ruleSummary = Object.values(byRule).map((k) => ({ ...k, pages: [...k.pages] })).sort((a, b) => b.nodes - a.nodes);

  const report = { base: BASE, generatedAt: new Date().toISOString(), tags: TAGS, viewports: VIEWPORTS, summary: ruleSummary, newSeriousOrCritical: fresh, staleBaselineEntries: stale, crawlErrors, pages: results };
  fs.writeFileSync(path.join(REPORT_DIR, 'report.json'), JSON.stringify(report, null, 2));

  const lines = [`axe-core WCAG 2.1 A/AA crawl of ${BASE} at ${report.generatedAt}`, ''];
  lines.push('Rules (all impacts, all pages and viewports):');
  for (const k of ruleSummary) lines.push(`  ${k.impact.padEnd(8)} ${k.rule.padEnd(28)} ${String(k.nodes).padStart(4)} node(s), ${k.baselined} baselined, on ${k.pages.length} page(s): ${k.help}`);
  if (!ruleSummary.length) lines.push('  none');
  lines.push('', `New serious or critical violations: ${fresh.length}`);
  for (const f of fresh) lines.push(`  [${f.impact}] ${f.rule} ${f.viewport} ${f.page}\n      ${f.target}\n      ${f.html.replace(/\s+/g, ' ').slice(0, 200)}`);
  if (stale.length) { lines.push('', `Stale baseline entries (match nothing now; remove them): ${stale.length}`); stale.forEach((s) => lines.push(`  ${s.rule} ${s.route} ${s.target || ''}`)); }
  if (crawlErrors.length) { lines.push('', `Crawl errors: ${crawlErrors.length}`); crawlErrors.forEach((e) => lines.push(`  ${e}`)); }
  fs.writeFileSync(path.join(REPORT_DIR, 'report.txt'), lines.join('\n') + '\n');
  console.log('\n' + lines.join('\n'));
  console.log(`\nReports: ${path.join(REPORT_DIR, 'report.json')} and report.txt`);
  process.exit(fresh.length || crawlErrors.length ? 1 : 0);
})();
