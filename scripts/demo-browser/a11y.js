// Accessibility crawl of a local demo instance with axe-core (WCAG 2.0/2.1 A and AA rules).
//
//   (cd scripts/demo-browser && npm ci)                  # once, for axe-core
//   scripts/run-local-demo.sh --fresh
//   node scripts/demo-browser/a11y.js                    # or pass routes: node a11y.js /admin/logs /app/arrests
//
// Signs in as a demo visitor (Supervisor) and checks the main pages, including the create forms and each record's
// edit form in Modify mode, at five profiles (roadmap 1.23, D1; layout-checks.js): desktop 1280x800 and phone 390x844
// run axe and the layout checks, laptop 1366x768, tablet-landscape 1024x768 and tablet-portrait 768x1024 the layout
// checks alone; all but desktop have a touch screen. Set A11Y_VIEWPORTS (comma-separated profile names) to crawl a
// subset, and A11Y_CHECKS=axe or layout to run one set. The layout checks (R1 to R5) run once per page state on the
// /app/ entries only, after axe; a profile that runs them alone skips the classic pages and the admin's sign-in. The
// phone profile also resizes each state to 320x640 and checks R1 there (the profile "floor"). Admin-only
// pages are checked as admin@demo.authorityrecords.dev (password DEMO_ADMIN_PASSWORD, default
// Orchard-Signal-Basalt-3); set A11Y_ADMIN=0 to skip them. When two-step sign-in is on, a fresh admin
// is enrolled with a TOTP key that is kept in $DEMO_WORK_DIR/a11y/admin-totp-key.txt for later runs.
//
// Writes $DEMO_WORK_DIR/a11y/report.json and report.txt (A11Y_REPORT_DIR overrides) and exits 1
// when a serious or critical violation is not covered by a11y-baseline.json, when a layout finding is not covered by
// layout-baseline.json, or when a layout-baseline entry covers nothing at a profile the run checked its rule at (on a
// run of the whole page list; the entry format is in layout-checks.js). Minor and moderate
// findings are reported but don't fail the run. Baseline entries that no longer match anything
// are listed as stale on full (all-viewport) runs so the file can be tightened.
//
// Baseline entries: { "rule": "<axe rule id>", "route": "<page pattern, * wildcard>",
//   "target": "<optional substring of the node's CSS selector>", "reason": "<why it is accepted>" }.
// The page pattern is matched against the route plus "#modify" for Modify mode, or "#<as>" (spaces
// as dashes) for a page opened by clicks, e.g. "/admin/logs#entry-detail" or "/app/arrests?status=*#arrest-editing".
const fs = require('fs');
const path = require('path');
const crypto = require('crypto');
const { start, BASE, WORK } = require('./lib');
const layout = require('./layout-checks');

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
const LAYOUT_BASELINE_FILE = process.env.LAYOUT_BASELINE || path.join(__dirname, 'layout-baseline.json');
const ALL_VIEWPORTS = layout.PROFILES;
const CHECKS = (() => {
  const raw = (process.env.A11Y_CHECKS || '').trim();
  if (!raw) return ['axe', 'layout'];
  const picked = raw.split(',').map((c) => c.trim()).filter(Boolean);
  for (const c of picked) if (c !== 'axe' && c !== 'layout') { console.error(`Unknown check in A11Y_CHECKS: ${c}`); process.exit(2); }
  return picked;
})();
const runs = (vp, check) => vp.checks.includes(check) && CHECKS.includes(check);
const VIEWPORTS = (() => {
  if (process.env.A11Y_VIEWPORTS === undefined || process.env.A11Y_VIEWPORTS.trim() === '') return ALL_VIEWPORTS;
  const seen = new Set();
  const selected = [];
  for (const raw of process.env.A11Y_VIEWPORTS.split(',')) {
    const name = raw.trim();
    if (!name || seen.has(name)) continue;
    const vp = ALL_VIEWPORTS.find((v) => v.name === name);
    if (!vp) { console.error(`Unknown viewport in A11Y_VIEWPORTS: ${name}`); process.exit(2); }
    seen.add(name);
    selected.push(vp);
  }
  if (selected.length === 0) {
    console.error(`No valid viewports in A11Y_VIEWPORTS: ${JSON.stringify(process.env.A11Y_VIEWPORTS)}`);
    process.exit(2);
  }
  return selected;
})();
if (!CHECKS.length || !VIEWPORTS.some((vp) => runs(vp, 'axe') || runs(vp, 'layout'))) {
  console.error(`Nothing to check: A11Y_CHECKS=${CHECKS.join(',') || '(none)'} runs at none of ${VIEWPORTS.map((v) => v.name).join(', ')}`);
  process.exit(2);
}

// { route, modify?: true, admin?: true, who?: 'anon', fills?: [[selector, text]...], clicks?: [selector...],
//   waitFor?: selector, as?: 'label', unthemed?: true, lockScreen?: true, asksPassword?: true, regionAdmin?: true, notices?: true, sharedNumbers?: true, recordsCheck?: true, affidavitDraft?: true, rolesForDates?: true, reviewsAccess?: true, profiles?: [profile name...] }.
// profiles limits an entry to those profiles (the navigation drawer, which shows only at 52 rem and below).
// fills type text into fields first (a search's term, which no address may carry); clicks open a dialog or inline form
// before the check, and waitFor holds the check until that selector shows;
// who: 'anon' checks the page signed out; unthemed marks a signed-in page outside the layout (the account pages do
// not load js/theme.js), checked once, as the sign-in page is. lockScreen shows the React shell's lock screen over the
// page (roadmap 1.5 PR 3b): the crawled host runs in Production, with no test clock to lock a session, so the page is told
// its session is locked (GET /api/v1/auth/session answered here) and renders the lock screen as it would at the lock.
// asksPassword answers the page's changes of an account as the server does once the password was given too long ago (roadmap 1.5 PR 7b): 15 minutes
// is longer than the crawl waits, so the refusal is given here, "Confirm it's you" opens over the page, and nothing is saved.
// regionAdmin gives the page a region administrator's permission and answers the region's routes from region-settings.json,
// region-picklists.json and region-narrative-templates.json (roadmap 3.11 PR 6): the demo has no such account. notices answers both maintenance notices, so both banners show, and
// gives the page Super's permission to set the one for every agency (roadmap 1.6, D32); it answers the list of former administrators
// too (roadmap 3.11 PR 13c). sharedNumbers answers the list of duplicate numbers (roadmap 3.10), which no seeded or new record can fill.
// recordsCheck shows Records' check after approval (Documents/specs/records-review.md) as an agency that has it on and somebody who
// may record it see it, answered from records-check.json: the demo has it off. rolesForDates shows a person as one whose roles may be
// changed and who has some for dates (roadmap 1.3R PR 7): nobody changes a demo account's roles while the demo is on.
// reviewsAccess shows the page to somebody who only reviews access (audit.read), which is no demo account's one permission.
// Record numbers are the fresh-database seed (see run-demo skill).
// A row of a React list (incidents, locations) whose record nobody holds, so Modify can take the lock.
const APP_FREE_ROW = '[role="row"][data-href]:has-text("Not locked")';
const ROBBERY_ARREST = '[role="row"][data-href]:has-text("Reyes, Anthony")';
const DEFAULT_PAGES = [
  // The home page and the incident, arrest and citation lists and create forms are React screens (classic retirement
  // A1), and so are the location list and create form, the case list and the name create form (A2), and the case page
  // (B17), and the Relationships pages (B3), and the location page (A4), and the incident page (B4), and the citation page
  // (B6), and the name list and name page (B8), and the arrest page (B11): their /app/ rows are below, and their classic
  // addresses (the site's root too) only redirect there. The administration pages are the last classic pages.
  { route: '/account/set-password', admin: true, unthemed: true },
  { route: '/admin/configurations', admin: true },
  { route: '/admin/agencies', admin: true }, { route: '/admin/hotkeys', admin: true },
  { route: '/admin/location-settings', admin: true }, { route: '/admin/name-index-settings', admin: true },
  { route: '/admin/nicknames', admin: true },
  // A fresh database has no nickname pairs until a person search runs, so load them to check the rows too.
  { route: '/admin/nicknames', admin: true, clicks: ['button:has-text("Add missing standard pairs")'], waitFor: 'button:has-text("Switch off")', as: 'with pairs' },
  { route: '/admin/logs', admin: true },
  // Roadmap 1.4 PR 6c: an entry's detail, and the integrity panel's logs and audit settings (the admin holds audit.manage).
  { route: '/admin/logs', admin: true, clicks: ['button:text-is("Details")'], waitFor: '.audit-log-detail', as: 'entry detail' },
  { route: '/admin/logs', admin: true, clicks: ['summary:has-text("Logs")'], waitFor: '.audit-integrity-settings', as: 'integrity panel' },
  { route: '/admin/read-model-rebuild', admin: true },
  // Opening it does not sign out (roadmap 1.5, D23): the button's POST does.
  { route: '/account/logout', as: 'sign out', unthemed: true },
  { route: '/Account/Login', as: 'signed out', who: 'anon' },
  // The React front end at /app (Documents/specs/frontend-shell.md), checked in both light and dark themes
  // in-place (web/src/theme/preferences.ts reacts live to prefers-color-scheme changes, so each route is
  // loaded once and checked in both themes without re-navigating or re-taking locks).
  ...[
    { route: '/app/sign-in', who: 'anon' },
    { route: '/app/about', who: 'anon' },
    { route: '/app/features', who: 'anon' },
    { route: '/app/help' },
    { route: '/app/help/officer-start-a-report' },
    // The offline unlock trial (roadmap 3.10, PR 4), before its set-up; "not found" on a host that has it switched off, as a local one has.
    { route: '/app/offline-trial', admin: true, waitFor: 'h1' },
    { route: '/app/', as: 'home' },
    { route: '/app/', clicks: ['button:has-text("Go to")'], waitFor: '[role="combobox"]', as: 'command palette' },
    // Roadmap 5.1: the Recent panel by itself, and beside a record that is being edited where it has a column of its own.
    { route: '/app/', clicks: ['button[aria-label="Recent"]'], waitFor: '#recent-panel [data-recent-link]', as: 'recent' },
    // Roadmap 1.23 PR 4: the navigation drawer, a modal at 52 rem and below (D12).
    { route: '/app/', clicks: ['button[aria-label="Menu"]'], waitFor: '[role="dialog"] nav', as: 'navigation drawer', profiles: ['phone', 'tablet-portrait'] },
    // The demo banner's change of role (roadmap 0.1), opened and left unanswered.
    { route: '/app/', clicks: ['button:text-is("Switch role")'], waitFor: '[role="dialog"] [role="radiogroup"]', as: 'switch role dialog' },
    { route: '/app/incidents' },
    // The stalking report by its number, so that it stays the same one whatever the demo adds to the list.
    // Its empty parts are folded into "Not on this report" (roadmap 4.13); then with one opened from the Sections menu.
    { route: '/app/incidents?q=004596', clicks: [APP_FREE_ROW], waitFor: '#sec-not-on-report', as: 'incident' },
    { route: '/app/incidents?q=004596', clicks: [APP_FREE_ROW, 'button:has-text("Sections")', '[role="menuitem"]:has-text("Digital evidence")'], waitFor: 'h2#sec-digital-evidence', as: 'incident opened part' },
    { route: '/app/incidents?q=004596', clicks: [APP_FREE_ROW, 'button:has-text("Modify")'], as: 'incident editing' },
    // Modify opens no part of the form by itself on this report (roadmap 4.13, D6): every part opened, one after another.
    { route: '/app/incidents?q=004596', clicks: [APP_FREE_ROW, 'button:has-text("Modify")', ...['Description', 'Offenses', 'When and where', 'Report numbers', 'Officers'].map((part) => `button[aria-label="Change ${part}"]`)], waitFor: 'button[aria-label="Close Officers"]', as: 'incident editing every part' },
    { route: '/app/incidents?q=004596', clicks: [APP_FREE_ROW, 'button:has-text("Modify")', 'button[aria-label="Recent"]'], waitFor: '#recent-panel [data-recent-link]', as: 'incident editing beside recent', profiles: ['desktop', 'laptop'] },
    // A form that takes a record from the panel: each row's grip and "Use" (5.1 PR 2), on a phone too.
    { route: '/app/arrests/new', clicks: ['button[aria-label="Recent"]'], waitFor: '#recent-panel button:text-is("Use")', as: 'new arrest beside recent' },
    // Roadmap 1.3R PR 10: the restrictions dialog, on a report with no mark, and on the seeded juvenile's arrest, which has one.
    { route: '/app/incidents?q=004596', clicks: [APP_FREE_ROW, 'button:text-is("Restrict")'], waitFor: '[role="dialog"] textarea', as: 'incident restrict dialog' },
    { route: '/app/arrests?status=%22Open%22&juvenileDue=true', clicks: ['[role="row"][data-href]', 'button:has-text("Who can open this")'], waitFor: '[role="dialog"] h3', as: 'arrest restrictions dialog' },
    // Roadmap 1.23 PR 6b: the Sections menu, open over the report (D18).
    { route: '/app/incidents?q=004596', clicks: [APP_FREE_ROW, 'button:has-text("Sections")'], waitFor: '[role="menu"]', as: 'incident sections menu' },
    // Records' check after approval: what waits for Records and for the officer on Home, both of its lists, its box on a
    // report, and the dialog that sends one back.
    // Home's cards open their lists under them (the reports waiting for this reviewer); what Records sent back is on the
    // line of a reviewer's own work, a link to the report while it is the only one.
    { route: '/app/', clicks: ['button:has-text("Show all")'], waitFor: '#home-opened-lists [role="grid"]', as: 'home with a list opened from its card' },
    { route: '/app/', recordsCheck: true, waitFor: '[aria-labelledby="home-work-yours"] a:has-text("returned to you")', as: 'home with a report sent back by records' },
    { route: '/app/incidents/records-check', recordsCheck: true, waitFor: 'text=Officer answered: Fixed', as: 'reports to check' },
    { route: '/app/incidents/records-check?list=with-officer', recordsCheck: true, waitFor: 'text=by Rita Records', as: 'reports with the officer' },
    { route: '/app/incidents?q=004596', recordsCheck: true, clicks: [APP_FREE_ROW], waitFor: 'button:text-is("Records checked")', as: 'incident records check' },
    { route: '/app/incidents?q=004596', recordsCheck: true, clicks: [APP_FREE_ROW, 'button:has-text("Send back for a correction")'], waitFor: '[role="alertdialog"] textarea', as: 'send back for a correction dialog' },
    // Roadmap 1.8 PR 6: the attachments section and its upload dialog.
    { route: '/app/incidents?q=004596', clicks: [APP_FREE_ROW, 'button:has-text("Modify")', 'button:has-text("Add a file")'], waitFor: '[role="dialog"]', as: 'attachment upload dialog' },
    // Roadmap 1.8 PR 8b: the seeded files (Demo/DemoAttachments.cs): the burglary's scene drawing, its preview, and the
    // harassment case's consent form (a PDF, offered for download only).
    { route: '/app/incidents?q=26-004512', clicks: ['[role="row"][data-href]'], waitFor: 'button:has-text("Preview")', as: 'incident with attachments' },
    { route: '/app/incidents?q=26-004512', clicks: ['[role="row"][data-href]', 'button:has-text("Preview")'], waitFor: '[role="dialog"] img', as: 'incident attachment preview' },
    { route: '/app/cases/by-incident/10008', waitFor: 'text=Consent to search', as: 'case with an attachment' },
    { route: '/app/incidents/new' },
    // Roadmap 4.13, entry by type: "What happened?", a type's entry page, and the page with every part and form it can open.
    { route: '/app/incidents/start', waitFor: 'a:has-text("Other information report")' },
    { route: '/app/incidents/start', clicks: ['a:has-text("Other information report")'], waitFor: '#entry-description', as: 'entry page' },
    { route: '/app/incidents/start', clicks: ['a:has-text("Other information report")', 'button:text-is("Charges")', 'button:text-is("Report numbers")', 'button:has-text("Add a person who is not on file")'], waitFor: 'legend:has-text("A person not on file")', as: 'entry page every part' },
    { route: '/app/incidents/start', clicks: ['a:has-text("Other information report")', 'button:has-text("Add somebody not identified")'], waitFor: 'legend:has-text("Somebody not identified")', as: 'entry page somebody not identified' },
    // The vehicle burglary's page (4.13 PR 10a-2): as it opens, with "For the state report", and with an item being typed in.
    { route: '/app/incidents/start', clicks: ['a:has-text("Vehicle burglary")'], waitFor: '#entry-state-title', as: 'vehicle burglary page' },
    { route: '/app/incidents/start', clicks: ['a:has-text("Vehicle burglary")', '#entry-anything-taken label:has-text("Yes")', '#entry-who-did-it label:has-text("Someone was seen")'], waitFor: 'legend:has-text("What was taken")', as: 'vehicle burglary page an item' },
    // A theft's page and "Change type" before anything is saved (4.13 PR 10b): with every question it can ask, and the dialog's lists.
    { route: '/app/incidents/start', clicks: ['a:has-text("Theft")', 'label:has-text("shop")', 'button:has-text("Add a business")'], waitFor: 'legend:has-text("A business not on file")', as: 'theft page and business forms' },
    { route: '/app/incidents/start', clicks: ['a:has-text("Vehicle burglary")', 'button:has-text("Change type")'], waitFor: '[role="dialog"]', as: 'entry page change type' },
    // An assault's page with the family violence section and the questions of an aggravated one (4.13 PR 11).
    { route: '/app/incidents/start', clicks: ['a:has-text("Assault or family violence")', 'label:has-text("this is family violence")', 'label:has-text("Used or showed a weapon")', 'button:has-text("Add a person who is not on file")'], waitFor: '#entry-violence-title', as: 'assault page with family violence' },
    // A burglary's page with every question it asks at a hotel, and vandalism's as it opens (4.13 PR 12a).
    { route: '/app/incidents/start', clicks: ['a:has-text("Burglary"):not(:has-text("Vehicle"))', 'label:has-text("Hotel or motel room")', '#entry-anything-taken label:has-text("Yes")'], waitFor: 'legend:has-text("What was taken")', as: 'burglary page an item' },
    { route: '/app/incidents/start', clicks: ['a:has-text("Vandalism")'], waitFor: 'legend:has-text("What was damaged")', as: 'vandalism page' },
    // A fraud's page with its kind asked and a card being typed in, which has no make, number or value (4.13 PR 12a, second part).
    { route: '/app/incidents/start', clicks: ['a:has-text("Fraud or identity theft")', 'label:has-text("Somebody’s identity used")', '#entry-anything-taken label:has-text("Yes")'], waitFor: 'legend:has-text("What was lost")', as: 'fraud page an item' },
    // A stolen vehicle's page with one typed as new, its motor asked, and whoever took it known (4.13 PR 12a, second part).
    { route: '/app/incidents/start', clicks: ['a:has-text("Stolen vehicle")', 'button:has-text("Enter it as a new vehicle")', '#entry-took-vehicle label:has-text("Yes")', '#entry-vehicle-found label:has-text("Yes")', '#entry-who-did-it label:has-text("We know who")'], waitFor: '#entry-had-permission', as: 'stolen vehicle page' },
    // The pages of no crime (4.13 PR 12b): a missing person with the reminder and the description, found property's item, a welfare check.
    { route: '/app/incidents/start', clicks: ['a:has-text("Missing person")', 'button:has-text("Add a person who is not on file")'], waitFor: '#entry-two-hours-title', as: 'missing person page' },
    { route: '/app/incidents/start', clicks: ['a:has-text("Found property")'], waitFor: 'legend:has-text("What was found")', as: 'found property page' },
    { route: '/app/incidents/start', clicks: ['a:has-text("Welfare check")', 'button:has-text("Add a person who is not on file")'], waitFor: 'legend:has-text("A person not on file")', as: 'welfare check page' },
    // The page of drugs or a weapon with a drug being typed in, and with drug equipment listed, its question all open (4.13 PR 12b).
    { route: '/app/incidents/start', clicks: ['a:has-text("Drugs or weapon found")', 'button:text-is("Add a drug")'], waitFor: '#entry-found-drugTypeId', as: 'drugs or weapon page a drug' },
    { route: '/app/incidents/start', clicks: ['a:has-text("Drugs or weapon found")', 'button:text-is("Add drug equipment")', 'button:text-is("Add this equipment")', 'button:has-text("Something else")'], waitFor: '#entry-activity-35B', as: 'drugs or weapon page what was found' },
    // The Relationships screen (classic retirement B3), on the seeded incident and name.
    { route: '/app/incidents/by-number/10000/relationships', as: 'incident relationships' },
    // The NIBRS section's arrestees (classic retirement B4a, crawled on the classic page until B4 removed it): the
    // seeded Redbud Corner Store robbery, whose arrestee is linked to the arrest. While a report is read the section is
    // one line that opens (roadmap 4.13, D5); the other read reports here are crawled with it closed.
    { route: '/app/incidents?q=26-004588', clicks: ['[role="row"][data-href]', 'button[aria-label="Open NIBRS"]'], waitFor: '#nibrs-arrestees', as: 'incident nibrs arrestees' },
    // The family violence section (post-MVP item 7), on the seeded draft that owes its victim's notice: read, and its form open.
    { route: '/app/incidents?q=004597', clicks: ['[role="row"][data-href]'], waitFor: 'section[aria-labelledby="sec-family-violence"] li', as: 'incident family violence' },
    { route: '/app/incidents?q=004597', clicks: ['[role="row"][data-href]', 'button:has-text("Modify")', 'button:has-text("Change the family violence section")'], waitFor: 'button:has-text("Save the family violence section")', as: 'incident family violence editing' },
    // A lifecycle dialog (roadmap 1.23 PR 4, R4): Reopen on the seeded closed assault, opened and left unanswered.
    { route: '/app/incidents?q=26-004530', clicks: ['[role="row"][data-href]', 'button:text-is("Reopen")'], waitFor: '[role="alertdialog"]', as: 'incident reopen dialog' },
    { route: '/app/names/by-number/10000/relationships', as: 'name relationships' },
    { route: '/app/incidents?deleted=true', as: 'deleted' },
    // Lock take-over between two visitors (crawlTakeOver): the dialog, editing after it, the former holder's notice.
    { route: '/app/incidents', takeOver: true, as: 'lock take-over' },
    { route: '/app/locations' },
    { route: '/app/locations', clicks: [APP_FREE_ROW], as: 'location' },
    { route: '/app/locations', clicks: [APP_FREE_ROW, 'button:has-text("Modify")'], as: 'location editing' },
    { route: '/app/locations/new' },
    // The form by kind (roadmap 1.12 PR 8), the last with its optional parts open.
    { route: '/app/locations/new', clicks: ['label:has-text("Intersection")'], as: 'new intersection' },
    { route: '/app/locations/new', clicks: ['label:has-text("Coordinates only")'], as: 'new coordinates-only location' },
    { route: '/app/locations/new', clicks: ['label:has-text("Named place")', 'button:has-text("Add coordinates")', 'button:has-text("Add premises")'], as: 'new named place' },
    // Roadmap 1.12 PR 8b: every filter open, the review queue, the seeded apartment with a hazard note, its note's window, and the
    // yard whose note is past its review (reached from the queue, which lists it first).
    { route: '/app/locations', clicks: ['button:has-text("More filters")'], as: 'locations more filters' },
    { route: '/app/locations/review', waitFor: '[role="row"][data-href]' },
    { route: '/app/locations/review?show=notes', clicks: ['[role="row"][data-href]'], waitFor: 'button[aria-label^="Change the"]', as: 'location with a hazard note' },
    { route: '/app/locations/review?show=notes', clicks: ['[role="row"][data-href]', 'button:has-text("Add a hazard note")'], waitFor: '[role="dialog"]', as: 'hazard note dialog' },
    // The new-location window over a report, opened from what was typed in the picker.
    { route: '/app/incidents/new', fills: [['#new-incident-locationId', '4521 Heron Ln']], clicks: ['[role="option"]:has-text("New location from")'], waitFor: '[role="dialog"] input', as: 'new location window' },
    { route: '/app/arrests' },
    { route: '/app/arrests?status=%22Open%22', clicks: [APP_FREE_ROW], as: 'arrest' },
    { route: '/app/arrests?status=%22Open%22', clicks: [APP_FREE_ROW, 'button:has-text("Modify")'], as: 'arrest editing' },
    // Classic B11a: the arrest's NIBRS fields and its photo dialog, open in Modify.
    { route: '/app/arrests?status=%22Open%22', clicks: [APP_FREE_ROW, 'button:has-text("Modify")', 'button:has-text("Edit NIBRS fields")'], waitFor: '#arrestee-nibrs', as: 'arrest nibrs fields' },
    { route: '/app/arrests?status=%22Open%22', clicks: [APP_FREE_ROW, 'button:has-text("Modify")', 'button:has-text("Add a photo")'], waitFor: '[role="dialog"]', as: 'arrest add photo' },
    // Arrest to court PR 2: the booking and tracking numbers, open for editing (no lock is taken).
    { route: '/app/arrests?status=%22Open%22', clicks: [APP_FREE_ROW, 'button:has-text("Edit the numbers")'], waitFor: '#arrest-numbers', as: 'arrest numbers' },
    // Arrest to court PR 4: the custody record open for editing with a foreign national's questions (no lock is taken), and
    // an arrest with a limit past (the seeded juvenile's: no parent told), and the list's filter for one, which no seeded adult meets.
    { route: '/app/arrests?status=%22Open%22', clicks: [APP_FREE_ROW, 'button:has-text("Edit the custody record")', '#arrest-custody [role="radiogroup"] label:has-text("Yes")'], waitFor: '#arrest-custody a[href*="travel.state.gov"]', as: 'arrest custody' },
    { route: '/app/arrests?status=%22Open%22&pastCustodyLimit=true', as: 'arrests past a custody limit' },
    { route: '/app/arrests?status=%22Open%22&juvenileDue=true', clicks: ['[role="row"][data-href]'], waitFor: '#arrest-sec-custody ~ ul li[data-state="past"]', as: 'arrest past a custody limit' },
    // Juvenile custody PR 2: the seeded juvenile's record, found by the list's filter, read and then open for editing.
    { route: '/app/arrests?status=%22Open%22&juvenileDue=true', clicks: ['[role="row"][data-href]'], waitFor: '#arrest-sec-custody', as: 'arrest of a juvenile' },
    { route: '/app/arrests?status=%22Open%22&juvenileDue=true', clicks: ['[role="row"][data-href]', 'button:has-text("Edit the custody record")'], waitFor: '#arrest-custody', as: 'arrest custody of a juvenile' },
    // The probable cause affidavit (post-MVP item 12, PR 2): the demo's sworn one, on the robbery's arrest, with the correction of
    // its marking; and the same one shown as a draft that is ready to be signed, with the window that marks it as sworn.
    { route: '/app/arrests?status=%22Open%22', fills: [['input[type="search"]', 'Reyes']], clicks: [ROBBERY_ARREST], waitFor: '#arrest-sec-affidavit', as: 'arrest with a sworn affidavit' },
    { route: '/app/arrests?status=%22Open%22', fills: [['input[type="search"]', 'Reyes']], clicks: [ROBBERY_ARREST, 'button:has-text("Correct the marking")'], waitFor: '[role="dialog"]', as: 'arrest affidavit marking correction' },
    { route: '/app/arrests?status=%22Open%22', affidavitDraft: true, fills: [['input[type="search"]', 'Reyes']], clicks: [ROBBERY_ARREST], waitFor: 'button:has-text("Mark as sworn")', as: 'arrest with an affidavit being written' },
    { route: '/app/arrests?status=%22Open%22', affidavitDraft: true, fills: [['input[type="search"]', 'Reyes']], clicks: [ROBBERY_ARREST, 'button:has-text("Mark as sworn")'], waitFor: '[role="dialog"]', as: 'arrest affidavit marking' },
    { route: '/app/arrests/new' },
    { route: '/app/citations' },
    { route: '/app/citations', clicks: [APP_FREE_ROW], as: 'citation' },
    { route: '/app/citations?issued=%22issued%22', clicks: [APP_FREE_ROW], as: 'issued citation' },
    // The demo seeds only issued citations (DemoDataset issues each one), so the editor is reached through the
    // correction step: its warning, then the form under the lock.
    { route: '/app/citations?issued=%22issued%22', clicks: [APP_FREE_ROW, 'button:has-text("Correct issued citation")', 'button:has-text("Continue")'], waitFor: 'text=You are editing', as: 'citation correcting' },
    { route: '/app/citations/new' },
    { route: '/app/names' },
    { route: '/app/names', clicks: ['button:has-text("Refine")'], as: 'name search refine' },
    { route: '/app/names', clicks: ['button:has-text("Search by driver")'], as: 'name licence search' },
    { route: '/app/names', clicks: ['[role="row"][data-href]'], as: 'name profile' },
    { route: '/app/names', clicks: [APP_FREE_ROW, 'button:has-text("Modify")'], as: 'name editing' },
    { route: '/app/names', clicks: [APP_FREE_ROW, 'button:has-text("Modify")', 'button:has-text("Add address")'], waitFor: '[role="dialog"]', as: 'name add address' },
    { route: '/app/names', clicks: [APP_FREE_ROW, 'button:has-text("Modify")', 'button:has-text("Record a description")'], waitFor: '[role="dialog"]', as: 'name record description' },
    // Classic retirement B8c: the photo dialog while editing, and the linked records' move form (the first row's name
    // has an arrest or citation pointing at it).
    { route: '/app/names', clicks: [APP_FREE_ROW, 'button:has-text("Modify")', 'button:has-text("Add a photo")'], waitFor: '[role="dialog"]', as: 'name add photo' },
    { route: '/app/names', clicks: ['[role="row"][data-href]', 'button:has-text("Move to another name")'], waitFor: 'form[aria-label^="Move "]', as: 'name move linked record' },
    { route: '/app/names/new' },
    // Roadmap 1.13 PR 5a: a new organization (type first, premises, identifiers), the organizations list with the
    // suggestion column, the classify screen, and the type and closed date dialog on an organization's profile.
    { route: '/app/names/new?type=Business', as: 'new organization' },
    { route: '/app/names?type=Business&org=none', as: 'organizations not classified' },
    { route: '/app/names/classify' },
    { route: '/app/names?type=Business', clicks: [APP_FREE_ROW, 'button:has-text("Modify")', 'button:has-text("Change type or closed date")'], waitFor: '[role="dialog"]', as: 'organization type dialog' },
    // Roadmap 1.13 PR 5b: the seeded pharmacy's people (a key holder, an emergency contact due for review) and its
    // location's "Organizations here", and the contact dialog while editing an organization.
    { route: '/app/names?type=Business', clicks: ['[role="row"][data-href]:has-text("Cottonbell Pharmacy")'], waitFor: 'section[aria-labelledby="organization-contacts"]', as: 'organization people' },
    { route: '/app/names?type=Business', clicks: [APP_FREE_ROW, 'button:has-text("Modify")', 'button:has-text("Add a contact")'], waitFor: '[role="dialog"]', as: 'organization add contact' },
    { route: '/app/locations', clicks: ['[role="row"][data-href]:has-text("Cottonbell Pharmacy")'], waitFor: 'section[aria-labelledby="organizations-here"] li', as: 'location organizations here' },
    // Classic retirement B9: the possible duplicate queue (empty on a fresh demo; then the scan's outcome above it) and
    // the merge screen, empty and comparing two seeded names.
    { route: '/app/names/duplicates' },
    // Roadmap 3.10: the numbers records share, for whoever may correct a report's number (empty on a fresh demo).
    { route: '/app/record-numbers/duplicates', admin: true, waitFor: 'h1:has-text("Duplicate numbers")' },
    { route: '/app/record-numbers/duplicates', admin: true, sharedNumbers: true, waitFor: 'a:has-text("Arrest record")', as: 'duplicate numbers listed' },
    { route: '/app/names/duplicates', clicks: ['button:has-text("Scan now")'], waitFor: '[role="status"]:has-text("Scan finished"), [role="status"]:has-text("already running")', as: 'duplicate scan' },
    { route: '/app/names/merge' },
    { route: '/app/names/merge?first=10000&second=10001', waitFor: 'button:has-text("Merge No.")', as: 'merge compare' },
    // The question only: the crawl never confirms it (the reason typed makes leaving ask, which the crawl's browser accepts).
    { route: '/app/names/merge?first=10000&second=10001', fills: [['#merge-reason', 'Accessibility crawl']], clicks: ['button:has-text("Merge No.")'], waitFor: '[role="alertdialog"]', as: 'merge confirm' },
    // The lock screen over a form (roadmap 1.5 PR 3b), asking for the password and the code as at the default lock.
    { route: '/app/incidents/new', lockScreen: true, waitFor: '[role="dialog"]:has-text("Session locked") input[type="password"]', as: 'lock screen' },
    // The Picklists screens (classic retirement B5): the list, a list with an NCIC table (as the visitor, and as the demo
    // admin, who holds admin.code-tables and gets Load NCIC codes), a long list with its filter, and the add and change dialogs.
    { route: '/app/admin/picklists' },
    { route: '/app/admin/picklists/EyeColor' },
    { route: '/app/admin/picklists/EyeColor', admin: true, as: 'picklist with NCIC load' },
    { route: '/app/admin/picklists/PremiseType', as: 'long picklist' },
    { route: '/app/admin/picklists/EyeColor', clicks: ['button:has-text("Add item")'], waitFor: '[role="dialog"]', as: 'picklist item dialog' },
    { route: '/app/admin/picklists/EyeColor', clicks: ['button:has-text("Change")'], waitFor: '[role="dialog"]', as: 'picklist change dialog' },
    // The Charges screen (classic retirement B5b): the catalog as the visitor (a Supervisor) browses it, and as the demo
    // admin keeps it, with the add dialog, the DPS import panel, and how officers find a charge (post-MVP item 11) with the
    // dialog that adds a shorthand.
    { route: '/app/admin/charges' },
    { route: '/app/admin/charges', admin: true, as: 'charges as admin' },
    { route: '/app/admin/charges', admin: true, clicks: ['button:has-text("Add charge")'], waitFor: '[role="dialog"]', as: 'charge dialog' },
    { route: '/app/admin/charges', admin: true, clicks: ['button:has-text("Import DPS files")'], waitFor: 'text=Import the Texas DPS files', as: 'charge DPS imports' },
    { route: '/app/admin/charges', admin: true, clicks: ['button:has-text("Shorthand and order")'], waitFor: 'h3:has-text("Shorthand")', as: 'charge shorthand and order' },
    { route: '/app/admin/charges', admin: true, clicks: ['button:has-text("Shorthand and order")', 'button:has-text("Add shorthand")'], waitFor: '[role="dialog"]', as: 'charge shorthand dialog' },
    // Narrative templates (roadmap 2.4): the list and the new-template dialog.
    { route: '/app/narrative-templates' },
    { route: '/app/narrative-templates', clicks: ['button:has-text("New template")'], waitFor: '[role="dialog"]', as: 'narrative template dialog' },
    { route: '/app/narrative-templates', clicks: ['button:has-text("Hide by role")'], waitFor: '[role="dialog"]', as: 'narrative template roles dialog' },
    // Entry types (roadmap 4.13, entry by type): the "What happened?" list, the add dialog, a default type's form with its
    // state's usual charges, and the order. The first type of the list, whichever it is: a test may have added others.
    { route: '/app/entry-types', waitFor: 'ul[aria-label="What happened?"]' },
    { route: '/app/entry-types', clicks: ['button:has-text("Add a type")'], waitFor: '[role="dialog"]', as: 'entry type dialog' },
    { route: '/app/entry-types', clicks: ['ul[aria-label="What happened?"] > li:first-child button:has-text("Change")'], waitFor: '[role="dialog"]', as: 'entry type change dialog' },
    { route: '/app/entry-types', clicks: ['button:has-text("Change the order")'], waitFor: '[role="dialog"]', as: 'entry type order dialog' },
    // Added fields (roadmap 4.11), as the demo admin (admin.config): the list, the add dialog and the seeded field's
    // preview.
    { route: '/app/admin/added-fields', admin: true },
    { route: '/app/admin/added-fields', admin: true, clicks: ['button:has-text("Add a field")'], waitFor: '[role="dialog"]', as: 'added field dialog' },
    { route: '/app/admin/added-fields', admin: true, clicks: ['ul[aria-label="Added fields"] button:has-text("Preview")'], waitFor: '[role="dialog"]', as: 'added field preview' },
    // The structure screens (1.3R PR 2a), as the demo admin (visitors are Supervisors, without admin.org): the units, a
    // unit's panel (the demo seeds the default investigative units), the move and new-unit dialogs, and the shifts.
    // Roadmap 1.12 PR 9: the agency's beats and districts, as anyone who reads locations sees them, and an administrator's windows.
    { route: '/app/admin/areas', waitFor: '[role="row"][data-href]' },
    { route: '/app/admin/areas', clicks: ['[role="row"][data-href]:has-text("Patrol beats")', 'ul[aria-label="Areas"] button'], waitFor: 'ul[aria-label="Areas"] button[aria-pressed="true"]', as: 'beats' },
    { route: '/app/admin/areas', admin: true, clicks: ['button:has-text("New layer")'], waitFor: '[role="dialog"]', as: 'new area layer' },
    { route: '/app/admin/areas', admin: true, clicks: ['[role="row"][data-href]:has-text("Patrol beats")', 'button:has-text("Load boundaries")'], waitFor: '[role="dialog"]', as: 'load boundaries' },
    { route: '/app/admin/areas', admin: true, clicks: ['[role="row"][data-href]:has-text("Patrol beats")', 'button:has-text("Work out reports again")'], waitFor: '[role="dialog"]', as: 'work out report areas' },
    { route: '/app/admin/units', admin: true },
    { route: '/app/admin/units', admin: true, clicks: ['ul[aria-label="Units"] a'], waitFor: 'h3:has-text("Members on a date")', as: 'unit' },
    { route: '/app/admin/units', admin: true, clicks: ['ul[aria-label="Units"] a', 'button:text-is("Move")'], waitFor: '[role="dialog"]', as: 'unit move dialog' },
    { route: '/app/admin/units', admin: true, clicks: ['button:has-text("New unit")'], waitFor: '[role="dialog"]', as: 'new unit dialog' },
    { route: '/app/admin/shifts', admin: true },
    { route: '/app/admin/shifts', admin: true, clicks: ['button:has-text("New shift")'], waitFor: '[role="dialog"]', as: 'new shift dialog' },
    // Personnel and modules (1.3R PR 2b), as the demo admin (admin.org and admin.roles): the list, a person (the seeded
    // investigator Dana Whitfield, not the admin, whose own assignments are read-only), the assignment dialog, the
    // modules, the switch-off question and the dialog that limits one to units.
    { route: '/app/admin/personnel', admin: true },
    { route: '/app/admin/personnel', admin: true, clicks: ['[role="row"][data-href]:has-text("Dana Whitfield")'], waitFor: 'h2:has-text("Unit assignments")', as: 'person' },
    { route: '/app/admin/personnel', admin: true, clicks: ['[role="row"][data-href]:has-text("Dana Whitfield")', 'button:has-text("Add an assignment")'], waitFor: '[role="dialog"]', as: 'person assignment dialog' },
    // Their roles (1.3R PR 7): with some for dates and each row's buttons, the dialog that gives one, and what they may do opened.
    { route: '/app/admin/personnel', admin: true, rolesForDates: true, clicks: ['[role="row"][data-href]:has-text("Dana Whitfield")', 'summary:has-text("over")'], waitFor: 'text=Revoked', as: 'person with roles for dates' },
    { route: '/app/admin/personnel', admin: true, rolesForDates: true, clicks: ['[role="row"][data-href]:has-text("Dana Whitfield")', 'button:has-text("Give a role")'], waitFor: '[role="dialog"]', as: 'give a role dialog' },
    { route: '/app/admin/personnel', admin: true, clicks: ['[role="row"][data-href]:has-text("Dana Whitfield")', 'button:has-text("may do today")', 'button:text-is("Open all")'], waitFor: 'button:text-is("Close all")', as: 'what a person may do' },
    // The same lists as whoever only reviews access reads them: the people with their roles today, and a role with nothing to change.
    { route: '/app/admin/personnel', admin: true, reviewsAccess: true, waitFor: '[role="columnheader"]:has-text("Roles today"), [data-layout="cards"]', as: 'personnel under review' },
    { route: '/app/admin/roles/Supervisor', admin: true, reviewsAccess: true, clicks: ['button:text-is("Open all")'], waitFor: 'button:text-is("Close all")', as: 'role under review' },
    // Both maintenance notices above the screen where Super sets the one for every agency (roadmap 1.6 PR 5), and its
    // question before the notice is taken away.
    { route: '/app/installation-notice', notices: true, waitFor: 'button:has-text("Take the notice away")', as: 'installation notice' },
    { route: '/app/installation-notice', notices: true, clicks: ['button:has-text("Take the notice away")'], waitFor: '[role="alertdialog"]', as: 'take the notice away question' },
    // Who was a jurisdiction administrator and left narrative templates (roadmap 3.11 PR 13c), and the question before a delete.
    { route: '/app/former-administrators', notices: true, waitFor: 'button:has-text("Delete")', as: 'former administrators' },
    { route: '/app/former-administrators', notices: true, clicks: ['button:has-text("Delete")'], waitFor: '[role="alertdialog"]', as: 'delete templates question' },
    // Who has tried the demo (roadmap 0.1): one from a known place, one still there from nowhere known.
    { route: '/app/demo-visits', notices: true, waitFor: 'text="2001:db8:85a3::8a2e:370:7334"', as: 'demo visits' },
    // The region's settings (roadmap 3.11 PR 6): the list, the form, and the review that names the agencies.
    { route: '/app/region/settings', regionAdmin: true, waitFor: 'h3:has-text("Idle lock")' },
    { route: '/app/region/settings', regionAdmin: true, clicks: ['button:has-text("Change"):has-text("Idle lock")'], waitFor: '[role="dialog"]', as: 'region setting dialog' },
    { route: '/app/region/settings', regionAdmin: true, clicks: ['button:has-text("Reset"):has-text("Idle lock")'], waitFor: '[role="dialog"] h3:has-text("Check before you save")', as: 'region setting review' },
    // The region's picklists (roadmap 3.11 PR 12): the lists, one of them, the Add item form, and the review by agency.
    { route: '/app/region/picklists', regionAdmin: true, waitFor: 'a:has-text("Booking Facility")' },
    { route: '/app/region/picklists/BookingFacility', regionAdmin: true, waitFor: 'h2:has-text("Agencies")' },
    { route: '/app/region/picklists/BookingFacility', regionAdmin: true, clicks: ['button:has-text("Add item")'], waitFor: '[role="dialog"]', as: 'region picklist item dialog' },
    { route: '/app/region/picklists/BookingFacility', regionAdmin: true, clicks: ['button:has-text("Review and publish")'], waitFor: '[role="dialog"] h3:has-text("Check before you publish")', as: 'region picklist review' },
    // The region's narrative templates (roadmap 3.11 PR 13b): the list, the form, and what is asked before every agency gets one.
    { route: '/app/region/narrative-templates', regionAdmin: true, waitFor: 'h2:has-text("Family violence")' },
    { route: '/app/region/narrative-templates', regionAdmin: true, clicks: ['button:has-text("Change"):has-text("Family violence")'], waitFor: '[role="dialog"]', as: 'region narrative template dialog' },
    { route: '/app/region/narrative-templates', regionAdmin: true, clicks: ['button:has-text("Switch off"):has-text("Family violence")'], waitFor: '[role="alertdialog"]', as: 'region narrative template question' },
    { route: '/app/admin/modules', admin: true },
    // The question only: the crawl never confirms it.
    { route: '/app/admin/modules', admin: true, clicks: ['button:has-text("Switch off")'], waitFor: '[role="alertdialog"]', as: 'module switch-off question' },
    { route: '/app/admin/modules', admin: true, clicks: ['button:has-text("Who uses it")'], waitFor: '[role="dialog"]', as: 'module units dialog' },
    // The roles (roadmap 1.3R PR 6): the list, a new one, a standard role as it is saved and with every module open and a change
    // not saved, the questions a reset and a retirement ask (the crawl never confirms them), its name, and the demo's own role.
    { route: '/app/admin/roles', admin: true, waitFor: 'a:has-text("Reserve officer")' },
    { route: '/app/admin/roles/new', admin: true, waitFor: 'button:has-text("Make the role")' },
    { route: '/app/admin/roles/Officer', admin: true, waitFor: 'section[aria-labelledby="role-preview"] li' },
    { route: '/app/admin/roles/Officer', admin: true, clicks: ['button:text-is("Open all")', 'label:has-text("name.merge")'], waitFor: 'text=not saved.', as: 'role with a change not saved' },
    { route: '/app/admin/roles/Officer', admin: true, clicks: ['button:has-text("Retire")'], waitFor: '[role="alertdialog"]', as: 'role retirement question' },
    { route: '/app/admin/roles/Officer', admin: true, clicks: ['button:has-text("Name and description")'], waitFor: '[role="dialog"]', as: 'role name dialog' },
    { route: '/app/admin/roles', admin: true, clicks: ['a:has-text("Reserve officer")', 'button:has-text("Reset to the default")'], waitFor: '[role="alertdialog"]', as: 'role reset question' },
    // Settings by role (roadmap 3.11 PR 11): the values and the order of the roles, and the form for one role's.
    { route: '/app/admin/roles/settings', admin: true, waitFor: 'h2:has-text("Order of the roles")' },
    { route: '/app/admin/roles/settings', admin: true, clicks: ['button:has-text("Change"):has-text("Dispatcher")'], waitFor: '[role="dialog"]', as: 'role setting dialog' },
    // What was sent to other systems (roadmap 1G.0 PRs 14 to 16), a line of each kind opened, a monthly report to the state among them, and its print. The demo's
    // arrests for the simulated jail (Demo/DemoCountyJail.cs) are sent and held back half a minute after the start.
    { route: '/app/admin/interfaces/ledger', admin: true, waitFor: '[role="row"]:has-text("Arrest for booking") [role="rowheader"] a' },
    { route: '/app/admin/interfaces/ledger?source=StateReports', clicks: ['[role="rowheader"] a'], waitFor: '[role="dialog"] h3:has-text("What it holds")', as: 'line of a report to the state' },
    { route: '/app/admin/interfaces/ledger', clicks: ['[role="row"]:has-text("Arrest for booking"):has-text("Sent") [role="rowheader"] a'], waitFor: '[role="dialog"] h3:has-text("What was sent")', as: 'line of one sent' },
    { route: '/app/admin/interfaces/ledger', clicks: ['[role="row"]:has-text("No date of birth") [role="rowheader"] a'], waitFor: '[role="dialog"] h3', as: 'line of one held back' },
    { route: '/app/admin/interfaces/ledger', admin: true, clicks: ['button:has-text("Print the list")'], waitFor: '[role="dialog"]', as: 'ledger print dialog' },
    // The simulated jail's connection (roadmap 1G.0 PR 15), and the rule that says what it is sent.
    { route: '/app/admin/interfaces', admin: true, clicks: ['[role="row"][data-href]:has-text("County Jail")'], waitFor: 'h2:has-text("How records are sent")', as: 'jail connection' },
    { route: '/app/admin/interfaces', admin: true, clicks: ['[role="row"][data-href]:has-text("County Jail")', 'a:has-text("Choose what is sent")'], waitFor: 'h1:has-text("What is sent")', as: 'jail rule' },
    // The interface engine (roadmap 1G.0 PRs 6 to 10), for interface.read, over the two connections to dispatch the demo is seeded
    // with (Demo/DemoInterfaces.cs): the simulated dispatch system that is on, and one in test holding two messages of a type
    // nobody has matched, so the monitor has a cause and a message to open. The simulator sends their calls within seconds
    // of the start and keeps some waiting. The crawl changes nothing: a draft, a sample and an upload are checked by their
    // Vitest tests and web/e2e (interfaces, messages and incoming), and so are the screens that neither account here may use: a
    // version tried on recent messages, and what was sent checked against what is due (test-bench).
    { route: '/app/admin/interfaces', admin: true, waitFor: '[role="row"]:has-text("Northline CAD upgrade")' },
    { route: '/app/admin/interfaces', waitFor: '[role="row"]:has-text("Northline CAD upgrade")', as: 'as a visitor' },
    { route: '/app/admin/interfaces/catalog', admin: true, waitFor: 'h2:has-text("Planned")' },
    { route: '/app/admin/interfaces/catalog', admin: true, clicks: ['button:has-text("Set up")'], waitFor: '[role="dialog"]', as: 'connection name dialog' },
    { route: '/app/admin/interfaces', admin: true, clicks: ['[role="row"][data-href]:has-text("Northline CAD"):has-text("Live")'], waitFor: 'h1:has-text("Northline")', as: 'live connection' },
    // "Incoming data" on the live connection (roadmap 1G.0 PR 22), and the question before a kind is accepted with no one checking.
    { route: '/app/admin/interfaces', admin: true, clicks: ['[role="row"][data-href]:has-text("Northline CAD"):has-text("Live")'], waitFor: 'h2:has-text("Incoming data") ~ ul li', as: 'connection incoming data' },
    { route: '/app/admin/interfaces', admin: true, clicks: ['[role="row"][data-href]:has-text("Northline CAD"):has-text("Live")', 'button[aria-label="Turn on Draft reports from calls"]'], waitFor: '[role="alertdialog"]', as: 'accept automatically question' },
    { route: '/app/admin/interfaces', admin: true, clicks: ['[role="row"][data-href]:has-text("Northline CAD upgrade")'], waitFor: 'text=Nothing here reaches live records', as: 'connection in test' },
    // Automatic acceptance's limits and its stop (roadmap 1G.0 PR 23), answered here (`acceptanceStopped`) because the demo has no
    // kind on and nothing in its data stops a connection: the limits with a proposal that waits for a second person, the
    // connection's page with "Start again", the question behind it, the banner every page shows whoever may start it again, and
    // the notification on Home.
    { route: '/app/admin/interfaces', admin: true, acceptanceStopped: 'limits', clicks: ['[role="row"][data-href]:has-text("Northline CAD"):has-text("Live")'], waitFor: 'button[aria-label="Confirm the limits"]', as: 'acceptance limits proposed' },
    { route: '/app/admin/interfaces', admin: true, acceptanceStopped: true, clicks: ['[role="row"][data-href]:has-text("Northline CAD"):has-text("Live")'], waitFor: 'button:has-text("Start again")', as: 'acceptance stopped' },
    { route: '/app/admin/interfaces', admin: true, acceptanceStopped: true, clicks: ['[role="row"][data-href]:has-text("Northline CAD"):has-text("Live")', 'button:has-text("Start again")'], waitFor: '[role="alertdialog"]', as: 'start acceptance again question' },
    { route: '/app/', admin: true, acceptanceStopped: true, waitFor: 'text=Automatic acceptance of incoming data stopped', as: 'home with acceptance stopped' },
    // What came together and is accepted together (roadmap 1G.0 PR 23, second part), answered here as well: the connection's page with a
    // count that waits, one being accepted, the earlier ones opened and a file size that waits for a second person; the question that
    // confirms a count; the count on the page of the upload; and the agency's second person, proposed to end.
    { route: '/app/admin/interfaces', admin: true, acceptanceStopped: 'counts', clicks: ['[role="row"][data-href]:has-text("Northline CAD"):has-text("Live")', 'summary:has-text("Earlier files")'], waitFor: 'button[aria-label="Confirm the size"]', as: 'acceptance counts' },
    { route: '/app/admin/interfaces', admin: true, acceptanceStopped: 'counts', clicks: ['[role="row"][data-href]:has-text("Northline CAD"):has-text("Live")', 'button:has-text("Accept 3,912 draft reports")'], waitFor: '[role="alertdialog"]', as: 'confirm a count question' },
    { route: '/app/calls/import?batch=00000000-0000-4000-8000-000000000001', admin: true, acceptanceStopped: 'counts', waitFor: 'button:has-text("Accept 3,912 draft reports")', as: 'import calls count' },
    { route: '/app/admin/interfaces', admin: true, acceptanceStopped: 'counts', waitFor: 'text=Proposed: one person may put interface changes into effect again', as: 'interfaces second person' },
    { route: '/app/admin/interfaces', admin: true, clicks: ['[role="row"][data-href]:has-text("Northline CAD upgrade")', 'a:has-text("Match fields")'], waitFor: 'h1:has-text("Match fields")', as: 'connection fields' },
    { route: '/app/admin/interfaces', admin: true, clicks: ['[role="row"][data-href]:has-text("Northline CAD upgrade")', 'a:has-text("Match codes")'], waitFor: 'h3:has-text("No answer yet")', as: 'connection codes' },
    { route: '/app/admin/interfaces', admin: true, clicks: ['[role="row"][data-href]:has-text("Northline CAD"):has-text("Live")', 'a:has-text("Manage its keys")'], waitFor: 'h2:has-text("Its keys")', as: 'connection keys' },
    { route: '/app/admin/interfaces', admin: true, clicks: ['[role="row"][data-href]:has-text("Northline CAD"):has-text("Live")', 'a:has-text("Manage its keys")', 'button:has-text("Replace")'], waitFor: '[role="dialog"]', as: 'replace key dialog' },
    { route: '/app/admin/interfaces', admin: true, clicks: ['[role="row"][data-href]:has-text("Northline CAD"):has-text("Live")', 'a:has-text("Messages by day")'], waitFor: '#traffic-days', as: 'connection messages by day' },
    { route: '/app/admin/interfaces/messages', admin: true, waitFor: 'h3:has-text("a code nobody has matched")' },
    { route: '/app/admin/interfaces/messages', admin: true, clicks: ['[role="rowheader"] a'], waitFor: '[role="dialog"] h3', as: 'interface message' },
    // What dispatch sent and what of it waits (roadmap 1G.0 PR 8): the queue with one opened, the calls, one call, and a
    // report started beside its call.
    { route: '/app/incoming', admin: true, waitFor: 'a:has-text("New report")' },
    { route: '/app/incoming', clicks: ['a:has-text("New report")'], waitFor: 'h2:has-text(", call N")', as: 'new report in the queue' },
    { route: '/app/incoming', clicks: ['a:has-text("New report")', 'button:has-text("Reject")'], waitFor: '[role="dialog"]', as: 'reject dialog' },
    { route: '/app/calls', admin: true, waitFor: '[role="row"][data-href]' },
    { route: '/app/calls', clicks: ['[role="row"][data-href]:has-text("Needs a report")'], waitFor: 'h1:has-text("Call N")', as: 'call' },
    { route: '/app/calls', clicks: ['[role="row"][data-href]:has-text("Needs a report")', 'a:has-text("Start a report")', 'a:has-text("Start with a blank report")'], waitFor: 'h2:has-text("Call N")', as: 'report beside its call' },
    { route: '/app/calls', clicks: ['[role="row"][data-href]:has-text("Needs a report")', 'a:has-text("Start a report")', 'a:has-text("Other information report")'], waitFor: 'h2:has-text("Call N")', as: 'entry page beside its call' },
    { route: '/app/calls/import', admin: true },
    // The Users screen (classic B1b), as the demo admin (admin.users): the list, and the New and Edit dialogs.
    { route: '/app/admin/users', admin: true },
    { route: '/app/admin/users', admin: true, clicks: ['button:has-text("New user")'], waitFor: '[role="dialog"]', as: 'new user dialog' },
    { route: '/app/admin/users', admin: true, clicks: ['[role="rowheader"] button'], waitFor: '[role="dialog"]', as: 'edit user dialog' },
    // The password asked again over the Edit dialog (roadmap 1.5 PR 7b).
    { route: '/app/admin/users', admin: true, asksPassword: true, clicks: ['[role="rowheader"] button', '[role="dialog"] button:has-text("Save")'], waitFor: '[role="dialog"]:has-text("Confirm it’s you") input[type="password"]', as: 'password asked again' },
    // My settings (roadmap 3.11 PR 9a): the signed-in user's own theme, density and keyboard shortcuts.
    { route: '/app/settings' },
    { route: '/app/settings', clicks: ['button:has-text("New template")'], waitFor: '[role="dialog"]', as: 'own narrative template dialog' },
    { route: '/app/settings', clicks: ['button:has-text("the Incidents list")'], waitFor: '[role="dialog"]', as: 'own list dialog' },
    // Search all records (roadmap 1.14): the empty screen, and the results of a seeded search (the stalking victim, shown
    // to the visitor with the pseudonym beside the name, and the reports and places that match). The term is typed, as
    // it never travels in an address.
    { route: '/app/search' },
    { route: '/app/search', fills: [['input[type="search"]', 'Venn']], clicks: ['form[role="search"] button[type="submit"]'], waitFor: 'section h2', as: 'search results' },
    // The property index (roadmap 1.10): the list, an item, an item in Modify, the new-item form, and the Property
    // section of a seeded incident with its link form open (DemoProperty.cs puts the laptop on 26-004583, which is approved; its link form opens on the draft 26-004595).
    // The item is the burglary's duffel bag by its description, so that it stays the same one whatever the demo adds to the index.
    { route: '/app/property' },
    { route: '/app/property?q=duffel', clicks: [APP_FREE_ROW], as: 'property item' },
    { route: '/app/property?q=duffel', clicks: [APP_FREE_ROW, 'button:has-text("Modify")'], as: 'property item editing' },
    { route: '/app/property/new' },
    // A report that is read lists its items, vehicles and people as short rows (roadmap 4.13 PR 4): the first is opened, so
    // what a row holds is checked as well as the closed rows after it.
    { route: '/app/incidents?q=26-004583', clicks: ['[role="row"][data-href]', 'section[aria-labelledby="sec-property"] li button[aria-expanded="false"]'], waitFor: 'section[aria-labelledby="sec-property"] li button[aria-expanded="true"]', as: 'incident property' },
    { route: '/app/incidents?q=26-004595', clicks: ['[role="row"][data-href]', 'button:has-text("Add property")'], as: 'incident property link' },
    // Evidence custody (roadmap 1.11 PR 9): the list, an item with its chain (DemoEvidence.cs records three, the newest the
    // robbery cash), My evidence, the scan station, the scan station's act submitted with no tag (its error), and the
    // Property section's "Take into evidence" form on the shoplifting's recovered goods (26-004571), which nobody has taken in.
    { route: '/app/evidence' },
    { route: '/app/evidence', clicks: ['[role="row"][data-href]'], waitFor: 'h2:has-text("Chain of custody")', as: 'evidence item' },
    { route: '/app/evidence/mine' },
    { route: '/app/evidence/scan' },
    { route: '/app/evidence/scan', clicks: ['section[aria-labelledby="scan-act-title"] button[type="submit"]'], waitFor: '[role="alert"]', as: 'scan station error' },
    { route: '/app/incidents?q=26-004571', clicks: ['[role="row"][data-href]', 'section[aria-labelledby="sec-property"] li button[aria-expanded="false"]', 'button:has-text("Take into evidence")'], waitFor: 'h4:has-text("into evidence")', as: 'incident take into evidence' },
    // The property room (roadmap 1.11 PR 10a): the storage locations with one chosen, the counts and the form that opens one,
    // the count the demo completed (DemoEvidence.cs: one discrepancy), the list's Missing tab, an item's correction and
    // reclassification forms, and a report's digital evidence with its form (the draft no review holds, 26-004595).
    { route: '/app/evidence/locations', clicks: ['button:has-text("General shelving")'], waitFor: 'h2:has-text("General shelving")', as: 'storage location' },
    { route: '/app/evidence/inventories' },
    { route: '/app/evidence/inventories', clicks: ['button:has-text("Open a count")', 'button:has-text("Open the inventory")'], waitFor: '[role="alert"]', as: 'open a count error' },
    { route: '/app/evidence/inventories?status=Completed', clicks: ['[role="row"][data-href]'], waitFor: 'h2:has-text("What the count says")', as: 'inventory' },
    { route: '/app/evidence?tab=missing', as: 'evidence missing' },
    { route: '/app/evidence', clicks: ['[role="row"][data-href]', 'button[aria-label^="Correct event 2"]'], waitFor: 'h3:has-text("Correct event 2")', as: 'evidence correction' },
    { route: '/app/evidence', clicks: ['[role="row"][data-href]', 'button:has-text("Ask to change its category or class")'], waitFor: 'button:has-text("Ask to reclassify it")', as: 'evidence reclassify' },
    { route: '/app/incidents?q=26-004595', clicks: ['[role="row"][data-href]', 'button:has-text("Add a recording")'], waitFor: 'h3:has-text("Add a recording")', as: 'incident digital evidence' },
    // Holds, retention and dispositions (1.11 PR 10b): the queue, the seeded request that waits for approval with its Approve form, the
    // one carried out, a new request sent empty (its errors), an item's hold form, what was kept long enough, and a report's hold form.
    { route: '/app/evidence/dispositions' },
    { route: '/app/evidence/dispositions?tab=Requested', clicks: ['[role="row"][data-href]', 'button:has-text("Approve")'], waitFor: 'button:has-text("Approve it")', as: 'disposition approval' },
    { route: '/app/evidence/dispositions?tab=Completed', clicks: ['[role="row"][data-href]'], waitFor: 'h2:has-text("What is asked for")', as: 'disposition' },
    { route: '/app/evidence/dispositions/new', clicks: ['button:has-text("Send the request")'], waitFor: '[role="alert"]', as: 'new disposition error' },
    { route: '/app/evidence', clicks: ['[role="row"][data-href]', 'button:has-text("Place a hold on this item")'], waitFor: 'button:has-text("Place the hold")', as: 'evidence hold' },
    { route: '/app/evidence?tab=eligible', as: 'evidence kept long enough' },
    { route: '/app/incidents?q=26-004595', clicks: ['[role="row"][data-href]', 'button:has-text("Hold this report’s evidence")'], waitFor: 'button:has-text("Place the hold")', as: 'incident evidence hold' },
    // The NIBRS section's Property (Segment 3) panel (roadmap 1.10N PR 7) on the seeded shoplifting, with stolen and
    // recovered property.
    { route: '/app/incidents?q=26-004571', clicks: ['[role="row"][data-href]', 'button[aria-label="Open NIBRS"]'], waitFor: 'h3:has-text("Property (Segment 3)")', as: 'incident nibrs property' },
    // The vehicle index (roadmap 1.9): the list, a vehicle, a vehicle in Modify, the new-vehicle form, the Vehicles panel
    // of the seeded collision (DemoVehicles.cs puts two cars on 26-004377), and its add dialog on the seeded draft no
    // review holds (26-004595): the collision report is approved, so its vehicles change only under an amendment.
    { route: '/app/vehicles' },
    { route: '/app/vehicles', clicks: [APP_FREE_ROW], as: 'vehicle' },
    { route: '/app/vehicles', clicks: [APP_FREE_ROW, 'button:has-text("Modify")'], as: 'vehicle editing' },
    // Roadmap 1.8 PR 6b: an index record's files, added without Modify.
    { route: '/app/vehicles', clicks: [APP_FREE_ROW, 'button:has-text("Add a file")'], waitFor: '[role="dialog"]', as: 'vehicle attachment upload dialog' },
    { route: '/app/vehicles/new' },
    // Both vehicles' rows opened (the same selector finds the next closed one), for the people each row links.
    { route: '/app/incidents?q=26-004377', clicks: ['[role="row"][data-href]', 'section[aria-labelledby="sec-vehicles"] li button[aria-expanded="false"]', 'section[aria-labelledby="sec-vehicles"] li button[aria-expanded="false"]'], waitFor: 'section[aria-labelledby="sec-vehicles"] li button[aria-expanded="true"]', as: 'incident vehicles' },
    { route: '/app/incidents?q=26-004595', clicks: ['[role="row"][data-href]', 'button:has-text("Add a vehicle")'], waitFor: '[role="dialog"]', as: 'incident vehicles link' },
    // The People section (spec web-incidents, PR 5b): the people of the taproom report's arrest and citation
    // (26-004530), and the add form on the seeded draft no review holds (26-004595).
    { route: '/app/incidents?q=26-004530', clicks: ['[role="row"][data-href]', 'section[aria-labelledby="sec-people"] li button[aria-expanded="false"]'], waitFor: 'h3:has-text("From the linked arrests and citations")', as: 'incident people' },
    { route: '/app/incidents?q=26-004595', clicks: ['[role="row"][data-href]', 'button:has-text("Add person")'], waitFor: 'h3:has-text("Add a person")', as: 'incident people add' },
    { route: '/app/cases' },
    { route: '/app/cases?queue=screening', as: 'cases to screen' },
    { route: '/app/cases?queue=filing', as: 'cases to file' },
    { route: '/app/cases?queue=tasks', as: 'my case tasks' },
    { route: '/app/cases?queue=open', clicks: ['[role="row"][data-href]'], as: 'case' },
    { route: '/app/cases?queue=approvals', clicks: ['[role="row"][data-href]'], as: 'case awaiting approval' },
    // The case of incident 10000 by its number, as the classic page's address lands (B17): its Log activity form, and its
    // Close form with "Cleared by exceptional means" chosen (the reason, the date and the four conditions).
    { route: '/app/cases/by-incident/10000', clicks: ['button:has-text("Log activity")'], waitFor: '#case-step-logActivity-form', as: 'case log activity' },
    { route: '/app/cases/by-incident/10000', clicks: ['button:has-text("Close case")', '#case-step-close-code', '[role="option"]:has-text("Cleared by exceptional means")'], waitFor: '#case-step-close-conditionsMet', as: 'case close cleared exceptionally' },
    { route: '/app/protection-orders' },
    { route: '/app/protection-orders', clicks: ['[role="row"][data-href]'], as: 'protection order' },
    { route: '/app/protection-orders', clicks: ['[role="row"][data-href]', 'button:has-text("Modify")'], as: 'protection order editing' },
    { route: '/app/protection-orders/new' },
    { route: '/app/warrants' },
    { route: '/app/warrants', clicks: ['[role="row"][data-href]'], as: 'warrant' },
    { route: '/app/warrants', clicks: ['[role="row"][data-href]', 'button:has-text("Modify")'], as: 'warrant editing' },
    { route: '/app/warrants', clicks: ['[role="row"][data-href]', 'button:has-text("Record service")'], as: 'warrant service dialog' },
    // Where an officer meets the person (1.16 PR 6): the profile of an active warrant's subject, its Warrants section
    // first (the list's newest active warrant, then its wanted person's link, in the page: the menu's "Possible duplicate
    // names" is an /app/names/ link too since classic B9).
    { route: '/app/warrants', clicks: ['[role="row"][data-href]', 'main a[href^="/app/names/"]'], waitFor: 'h3:has-text("Active warrant")', as: 'name profile with a warrant' },
    { route: '/app/warrants/new' },
    { route: '/app/warrants/validation?within=0' },
    // Field contacts and stop data (1.17 PR 8a): the list, the entry form with a stop's questions and those that follow
    // from a search and an arrest, a contact with its answers (the seeded stop) and the link dialog (DemoFieldContacts.cs), and
    // "Record stop data" on an arrest nobody has recorded a stop from. Another officer's submitted contact cannot be changed, so
    // the form under the lock is left to web/e2e/stops.spec.ts: its fields are the entry form's.
    { route: '/app/field-contacts' },
    { route: '/app/field-contacts/new' },
    { route: '/app/field-contacts/new', clicks: ['label:has-text("Motor vehicle stop")', '[role="radiogroup"]:has-text("Was a search made?") label:has-text("Yes")', '[role="radiogroup"]:has-text("Result of the stop") label:has-text("Citation and arrest")'], waitFor: '[role="radiogroup"]:has-text("What the arrest was based on")', as: 'new motor vehicle stop' },
    { route: '/app/field-contacts/new', clicks: ['label:has-text("Detention")', 'button:has-text("Save and submit")'], waitFor: '[role="alert"]', as: 'new field contact errors' },
    { route: '/app/field-contacts?kind=MotorVehicleStop', clicks: ['[role="row"][data-href]'], waitFor: 'h2:has-text("Stop data")', as: 'motor vehicle stop' },
    { route: '/app/field-contacts?kind=Detention', clicks: ['[role="row"][data-href]', 'button:has-text("Link a report")'], waitFor: '[role="dialog"]', as: 'field contact link dialog' },
    // The remaining screens (1.17 PR 8b): the search and what it finds, a person's contacts on their profile, the review queue, and for
    // whoever answers for retention the queue's tabs, the seeded expired contact (70004) with its hold dialog, and a proposal's form.
    { route: '/app/field-contacts/search', fills: [['form[aria-label="Find a field contact"] input >> nth=0', 'Patel']], clicks: ['button[type="submit"]:has-text("Search")'], waitFor: '[role="row"][data-href]', as: 'field contact search' },
    // The same address again is a reload, which keeps what the entry before it typed: emptied first.
    { route: '/app/field-contacts/search', fills: [['form[aria-label="Find a field contact"] input >> nth=0', '']], clicks: ['button[type="submit"]:has-text("Search")'], waitFor: '[aria-invalid="true"]', as: 'field contact search errors' },
    { route: '/app/field-contacts/review' },
    { route: '/app/field-contacts/retention' },
    { route: '/app/field-contacts/retention', clicks: ['button:has-text("Choose all on this page")', 'button:has-text("Propose disposal of")'], waitFor: '[role="dialog"]', as: 'field contact disposal dialog' },
    { route: '/app/field-contacts/retention?tab=held', waitFor: '[role="row"][data-href]', as: 'field contacts on hold' },
    { route: '/app/field-contacts/retention?tab=proposed', as: 'field contact proposals' },
    { route: '/app/field-contacts/retention?tab=disposed', as: 'field contacts disposed of' },
    { route: '/app/field-contacts/retention', clicks: ['[role="row"][data-href]'], waitFor: 'h2:has-text("Retention")', as: 'expired field contact' },
    { route: '/app/field-contacts/retention', clicks: ['[role="row"][data-href]', 'button:has-text("Place a hold")'], waitFor: '[role="dialog"]', as: 'field contact hold dialog' },
    { route: '/app/field-contacts?kind=Consensual', clicks: ['[role="row"][data-href]', 'main a[href^="/app/names/"]'], waitFor: '#index-field-contacts', as: 'name profile with field contacts' },
    { route: '/app/arrests?status=%22Open%22', clicks: [APP_FREE_ROW, 'button:has-text("Record stop data")'], waitFor: 'form[aria-label="Record the stop"]', as: 'arrest record stop data' },
    { route: '/app/arrests?status=%22Open%22', clicks: [APP_FREE_ROW, 'button:has-text("Link a stop already recorded")'], waitFor: '[role="dialog"]', as: 'arrest link stop dialog' },
    { route: '/app/nibrs/queue' },
    { route: '/app/nibrs/queue?queue=awaiting', as: 'nibrs queue awaiting the state' },
    { route: '/app/nibrs/queue?queue=rejected', as: 'nibrs queue rejected' },
    { route: '/app/nibrs/queue?queue=rejectedAfter', as: 'nibrs queue rejected after acceptance' },
    // The NIBRS submissions (1.15 PR 8): the months, the seeded closed submission's page, and its "Load response" dialog.
    // The closed one by its status, since a visitor's prepared or withdrawn submission may be listed first.
    { route: '/app/nibrs/submissions' },
    { route: '/app/nibrs/submissions', clicks: ['xpath=//span[normalize-space()="Closed"]/preceding-sibling::a[1]'], waitFor: 'h2:has-text("Responses")', as: 'nibrs submission' },
    { route: '/app/nibrs/submissions', clicks: ['xpath=//span[normalize-space()="Closed"]/preceding-sibling::a[1]', 'button:has-text("Load response")'], waitFor: '[role="dialog"]', as: 'nibrs submission load response' },
    // Records release (1.19 PR 5): the queue, logging, a request with its step dialog, and the workbench of the copy the
    // seeded clerk prepared (DemoRelease.cs: the queue's second row is the news outlet's request, which holds it), with a
    // free text under review and the preview open.
    { route: '/app/release' },
    { route: '/app/release/new' },
    { route: '/app/release', clicks: ['[role="row"][data-href] >> nth=1'], waitFor: 'h2:has-text("Dates")', as: 'records request' },
    { route: '/app/release', clicks: ['[role="row"][data-href] >> nth=1', 'button:has-text("Record a step")'], waitFor: '[role="dialog"]', as: 'records request step' },
    { route: '/app/release', clicks: ['[role="row"][data-href] >> nth=1', 'a:has-text("Copy 1")'], waitFor: 'h2:has-text("Issue")', as: 'release copy workbench' },
    { route: '/app/release', clicks: ['[role="row"][data-href] >> nth=1', 'a:has-text("Copy 1")', 'button:has-text("Review and decide")', 'button:has-text("Show the preview")'], waitFor: 'text=Withheld from this copy', as: 'release copy review and preview' },
    // Letters to the requester (3.4, post-MVP 17 PR 1): the sent letter the seeded clerk wrote, found by its link on whichever
    // request holds it (the insurer's), and the agency's wording of the letters, which is an administrator's page.
    { route: '/app/release', clicks: ['[role="row"][data-href] >> nth=0', 'a:has-text("Letter 1")'], waitFor: 'h2:has-text("The letter")', as: 'release letter' },
    // What a request costs (3.4, post-MVP 17 PR 2): the law office's request, the queue's third row, with its statement sent and
    // its lines shown; the estimate form with a line added; a payment's dialog; and the dialog of a month's payments.
    { route: '/app/release', clicks: ['[role="row"][data-href] >> nth=2', 'button:has-text("Show the lines")'], waitFor: 'td:has-text("Standard paper copies")', as: 'records request cost' },
    { route: '/app/release', clicks: ['[role="row"][data-href] >> nth=2', 'button:has-text("Estimate again")', 'button:has-text("Add a line")'], waitFor: 'button:has-text("Work it out")', as: 'records request estimate form' },
    { route: '/app/release', clicks: ['[role="row"][data-href] >> nth=2', 'button:has-text("Write down a payment")'], waitFor: '[role="dialog"]', as: 'records request payment' },
    { route: '/app/release', clicks: ['button:has-text("payments")'], waitFor: '[role="dialog"]', as: 'records request month payments' },
    { route: '/app/release', clicks: ['[role="row"][data-href] >> nth=2', 'a:has-text("Letter 1")'], waitFor: 'h2:has-text("The letter")', as: 'release statement letter' },
    { route: '/app/release/letter-wording', admin: true, waitFor: 'h2:has-text("Required statements"), h3:has-text("Required statements")' },
    // Reports (1.21 PR 6): the catalog, a report with comparisons, the clearance report's measures side by side, a
    // drill-down, the daily activity report, and the analytics page.
    { route: '/app/reports' },
    { route: '/app/reports/standard/offenses-by-period-and-area?compare=Both', waitFor: 'table', as: 'offenses report' },
    { route: '/app/reports/standard/clearance', waitFor: 'table', as: 'clearance report' },
    // The last 28 days, not the page's year to date, which has no figure to open in the first days of a year.
    { route: '/app/reports/standard/offenses-by-period-and-area?period=Last28Days', clicks: ['table a[href*="cellMeasure"]'], waitFor: '[role="grid"]', as: 'report drill-down' },
    // Roadmap 1.12 PR 9: only some of the agency's own beats.
    { route: '/app/reports/standard/offenses-by-period-and-area', clicks: ['button:has-text("The whole agency")', '[role="option"]:has-text("Patrol beats")'], waitFor: 'fieldset label', as: 'report area choices' },
    { route: '/app/reports/daily-activity' },
    { route: '/app/analytics', waitFor: '[role="grid"]' },
    // The custom report builder (1.28 PR 8): a new report, run as a line chart, a list of records, the save dialog,
    // and the code groups with the new-group dialog.
    { route: '/app/reports/builder' },
    { route: '/app/reports/builder', clicks: ['button:has-text("Run")'], waitFor: 'table', as: 'builder run' },
    { route: '/app/reports/builder', clicks: ['button:has-text("Save")'], waitFor: '[role="dialog"]', as: 'builder save dialog' },
    { route: '/app/reports/code-groups' },
    { route: '/app/reports/code-groups', clicks: ['button:has-text("New code group")'], waitFor: '[role="dialog"]', as: 'new code group' },
    // Public outputs (1.21 PR 10): what waits for issue and what was issued, preparing a media blotter and a table, and
    // what each prepares (the demo's Supervisors prepare: Modules.Records.UI/Demo/DemoPublicOutputs.cs). A table of a year
    // long before the demo's records, whose blotters have all closed.
    { route: '/app/reports/public/blotter' },
    { route: '/app/reports/public/blotter', clicks: ['button:has-text("Prepare")'], waitFor: 'h2:has-text("Issue")', as: 'prepared blotter' },
    { route: '/app/reports/public/statistics' },
    { route: '/app/reports/public/statistics?table=offenses-by-month&period=Year&start=2020-01-01', clicks: ['button:has-text("Prepare")'], waitFor: 'table', as: 'prepared table' },
    // After the two Prepare entries, so the outputs list holds rows in every job, whatever ran before it (the layout
    // debt list judges an entry stale per job).
    { route: '/app/reports/public' },
  ].map((p) => ({ ...p, bothThemes: true })),
];

// A11Y_ONLY=text keeps the entries of the list whose route or name holds the text, to try a new entry without the whole crawl.
const ONLY = (process.env.A11Y_ONLY || '').trim();
const pages = process.argv.slice(2).length
  ? process.argv.slice(2).map((a) => (a.endsWith('#modify') ? { route: a.slice(0, -7), modify: true } : { route: a, admin: a.startsWith('/admin/'), bothThemes: a.startsWith('/app'), unthemed: a === '/account/logout' || a === '/account/set-password' }))
  : ONLY ? DEFAULT_PAGES.filter((p) => `${p.route} (${p.as || ''})`.includes(ONLY)) : DEFAULT_PAGES;
const runAdmin = process.env.A11Y_ADMIN !== '0';

const isReact = (route) => route.startsWith('/app');
const label = (p) => `${p.route}${p.modify ? ' (Modify)' : ''}${p.as ? ` (${p.as})` : ''}${p.dark ? ' (dark)' : ''}`;
const key = (p) => `${p.route}${p.modify ? '#modify' : ''}${p.as ? `#${p.as.replace(/\s+/g, '-')}` : ''}${p.dark ? '#dark' : ''}`;
const globToRegex = (g) => new RegExp(`^${g.split('*').map((s) => s.replace(/[.+?^${}()|[\]\\]/g, '\\$&')).join('.*')}$`);

function loadBaseline() {
  if (!fs.existsSync(BASELINE_FILE)) return [];
  const entries = JSON.parse(fs.readFileSync(BASELINE_FILE, 'utf8')).entries || [];
  return entries.map((e) => ({ ...e, routeRe: globToRegex(e.route || '*'), hits: 0 }));
}

// RFC 6238 TOTP (HMAC-SHA1, 30 s, 6 digits) from a base32 key, for the admin's two-step sign-in, for one 30-second step.
function totp(base32, step) {
  const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
  let bits = '';
  for (const c of base32.replace(/[\s=-]/g, '').toUpperCase()) bits += alphabet.indexOf(c).toString(2).padStart(5, '0');
  const key = Buffer.from(bits.match(/.{8}/g).map((b) => parseInt(b, 2)));
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(step));
  const h = crypto.createHmac('sha1', key).update(counter).digest();
  const o = h[h.length - 1] & 0xf;
  return String((h.readUInt32BE(o) & 0x7fffffff) % 1000000).padStart(6, '0');
}

// A code of the key in keyFile that was not given before: the server accepts each code once (roadmap 1.5 PR 5a). The last
// step given is kept beside the key, as web/e2e/helpers.ts keeps it. The server takes the step ahead as well as the current
// one, so only a third sign-in within half a minute waits for the clock.
async function nextTwoStepCode(keyFile) {
  const stepMs = 30000;
  const lastStepFile = `${keyFile}.last-step`;
  const last = fs.existsSync(lastStepFile) ? Number(fs.readFileSync(lastStepFile, 'utf8')) : 0;
  const step = Math.max(Math.floor(Date.now() / stepMs), last + 1);
  const wait = (step - 1) * stepMs - Date.now();
  if (wait > 0) await new Promise((resolve) => setTimeout(resolve, wait + 250));
  fs.writeFileSync(lastStepFile, String(step));
  return totp(fs.readFileSync(keyFile, 'utf8').trim(), step);
}

async function signInAdmin(viewport) {
  const t = await start({ ...viewport, login: { email: 'admin@demo.authorityrecords.dev', password: process.env.DEMO_ADMIN_PASSWORD || 'Orchard-Signal-Basalt-3' } });
  const keyFile = path.join(REPORT_DIR, 'admin-totp-key.txt');
  const at = () => new URL(t.page.url()).pathname.toLowerCase();
  if (at().startsWith('/account/mfa')) {
    const key = (await t.page.textContent('code[aria-label="Setup key"]')).trim();
    fs.writeFileSync(keyFile, key);
    await t.page.fill('input[name="Input.Code"]', await nextTwoStepCode(keyFile));
    await t.page.click('button:has-text("Turn on two-step sign-in")');
    await t.page.waitForLoadState('load');
    await Promise.all([
      t.page.waitForURL((u) => !u.pathname.toLowerCase().startsWith('/account/'), { timeout: 10000 }),
      t.page.click('text=I\'ve saved my codes'),
    ]);
    await t.page.waitForLoadState('load');
  } else if (at().startsWith('/account/login-mfa')) {
    if (!fs.existsSync(keyFile)) throw new Error(`admin needs a two-step code and ${keyFile} is missing (start the demo with --fresh)`);
    await t.page.fill('input[name="Input.Code"]', await nextTwoStepCode(keyFile));
    await Promise.all([
      t.page.waitForURL((u) => !u.pathname.toLowerCase().startsWith('/account/'), { timeout: 10000 }),
      t.page.click('button:has-text("Verify")'),
    ]);
    await t.page.waitForLoadState('load');
  }
  await t.page.waitForTimeout(300);
  if (at().startsWith('/account/')) throw new Error(`admin sign-in stopped at ${at()}`);
  return t;
}

// Track in-flight HTTP requests (excluding SignalR /_blazor) so React SPA clicks can wait for their
// fetches to finish. Playwright's `waitForLoadState('networkidle')` fires only once per full document
// load and returns immediately on subsequent client-side TanStack Router navigations.
function trackNetwork(page) {
  const active = new Set();
  let lastQuiet = Date.now();
  const isTracked = (req) => !req.url().includes('/_blazor');
  page.on('request', (req) => {
    if (req.isNavigationRequest() && req.frame() === page.mainFrame()) active.clear();
    if (isTracked(req)) active.add(req);
  });
  const done = (req) => {
    if (active.delete(req) && active.size === 0) lastQuiet = Date.now();
  };
  page.on('requestfinished', done);
  page.on('requestfailed', done);
  return async (timeout = 5000, quietMs = 150) => {
    const deadline = Date.now() + timeout;
    while (Date.now() < deadline) {
      if (active.size === 0 && Date.now() - lastQuiet >= quietMs) return;
      await page.waitForTimeout(30);
    }
  };
}

// Wait for a React screen's fetches and loading indicators to settle (works after both goto and SPA clicks).
async function waitForReactSettled(page, waitForIdle, timeout = 5000) {
  await page.waitForTimeout(50);
  await waitForIdle(timeout, 150);
  await page.locator('[role="progressbar"], [aria-busy="true"]').first().waitFor({ state: 'hidden', timeout }).catch(() => {});
  await page.locator('main h1, h1').first().waitFor({ state: 'visible', timeout: 10000 }).catch(() => {});
  // Re-check once in case a child section started fetching after the main record resolved.
  await waitForIdle(2000, 100);
  await page.locator('[role="progressbar"], [aria-busy="true"]').first().waitFor({ state: 'hidden', timeout: 3000 }).catch(() => {});
}

// The status a locked session's page reads (GET /api/v1/auth/session, roadmap 1.5 PR 3a), for `lockScreen` entries.
const SESSION_STATUS = '**/api/v1/auth/session';
async function showLockScreen(page) {
  await page.route(SESSION_STATUS, (route) => {
    const now = new Date();
    return route.fulfill({
      json: {
        state: 'locked', nowUtc: now.toISOString(), lockAtUtc: now.toISOString(),
        endsAtUtc: new Date(now.getTime() + 3600_000).toISOString(),
        unlockNeedsCode: true, demo: false, canUnlock: true,
      },
    });
  });
}

// Two records with one number, for `sharedNumbers` entries: the server has refused a second use since the list was made.
const SHARED_NUMBERS = '**/api/v1/record-numbers/duplicates*';
async function showSharedNumbers(page) {
  const record = (n, number, on, status) => ({ id: `00000000-0000-4000-8000-0000000${n}`, recordNumber: n, number, on, status });
  await page.route(SHARED_NUMBERS, (route) => route.fulfill({
    json: {
      items: [
        { recordType: 'Arrest', recordCount: 2, records: [record(10000, '26-A0012', '2026-07-14', 'Closed'), record(10001, '26-a0012', '2026-07-15', 'Open')] },
        { recordType: 'Citation', recordCount: 1202, records: [record(10002, 'NONE', '2026-07-14', 'Issued'), record(10003, 'NONE', null, 'Draft')] },
      ],
      pageNumber: 1, pageSize: 50, totalCount: 2,
    },
  }));
}

// Every change of an account refused until the password is given again (401 `reauthentication-required`), for `asksPassword` entries.
const USER_ROUTES = '**/api/v1/users/**';
async function askForPassword(page) {
  await page.route(USER_ROUTES, (route) => (route.request().method() === 'GET' ? route.fallback() : route.fulfill({
    status: 401,
    contentType: 'application/problem+json',
    json: { status: 401, code: 'reauthentication-required', title: 'Password needed', detail: 'Enter your password again to make this change.' },
  })));
}

// A region administrator's page (roadmap 3.11 PR 6), for `regionAdmin` entries: the permission the server gives none of the
// demo's accounts, and the region's settings, picklists and narrative templates as the server sends them. Nothing is saved.
const REGION_ROUTES = ['**/api/v1/auth/me', '**/api/v1/region/settings', '**/api/v1/region/settings/*/preview',
  '**/api/v1/region/picklists', '**/api/v1/region/picklists/BookingFacility', '**/api/v1/region/picklists/*/preview',
  '**/api/v1/region/narrative-templates'];
async function actAsRegionAdmin(page) {
  const { settings, preview } = require('./region-settings.json');
  const picklists = require('./region-picklists.json');
  await page.route(REGION_ROUTES[0], async (route) => {
    const response = await route.fetch();
    const me = await response.json();
    await route.fulfill({ response, json: { ...me, permissions: [...me.permissions, 'jurisdiction.settings'] } });
  });
  await page.route(REGION_ROUTES[1], (route) => route.fulfill({ json: settings }));
  await page.route(REGION_ROUTES[2], (route) => route.fulfill({ json: preview }));
  await page.route(REGION_ROUTES[3], (route) => route.fulfill({ json: picklists.lists }));
  await page.route(REGION_ROUTES[4], (route) => route.fulfill({ json: picklists.list }));
  await page.route(REGION_ROUTES[5], (route) => route.fulfill({ json: picklists.preview }));
  await page.route(REGION_ROUTES[6], (route) => route.fulfill({ json: require('./region-narrative-templates.json') }));
}
async function stopActingAsRegionAdmin(page) {
  for (const url of REGION_ROUTES) await page.unroute(url);
}

// Both maintenance notices, for `notices` entries, answered here so that no other page of the crawl shows them, and the
// permissions of Super's screens, which no account the crawl signs in with holds; with them, the former administrators who
// left templates and who has tried the demo. Nothing is saved.
const NOTICE_ROUTES = ['**/api/v1/auth/me', '**/api/v1/agency/maintenance-notice', '**/api/v1/installation/maintenance-notice', '**/api/v1/installation/maintenance-notice/setting',
  '**/api/v1/installation/former-administrators/narrative-templates', '**/api/v1/installation/demo-visits?*'];
async function showNotices(page) {
  const agency = { message: 'Our report room is closed for painting on Friday.', atUtc: '2099-01-09T15:00:00Z' };
  const installation = { message: 'A new version is installed tonight. Save your work before then: pages reload and typing is lost.', atUtc: '2099-01-10T04:00:00Z' };
  await page.route(NOTICE_ROUTES[0], async (route) => {
    const response = await route.fetch();
    const me = await response.json();
    await route.fulfill({ response, json: { ...me, permissions: [...me.permissions, 'super.jurisdictions', 'super.audit-read'] } });
  });
  await page.route(NOTICE_ROUTES[1], (route) => route.fulfill({ json: agency }));
  await page.route(NOTICE_ROUTES[2], (route) => route.fulfill({ json: installation }));
  await page.route(NOTICE_ROUTES[3], (route) => route.fulfill({
    json: { ...installation, setAtUtc: '2026-12-22T15:30:00Z', setBy: 'Sam Super', version: '00000000-0000-0000-0000-000000000001' },
  }));
  await page.route(NOTICE_ROUTES[4], (route) => route.fulfill({
    json: [{ userId: '00000000-0000-0000-0000-000000000002', name: 'Lee Marsh', email: 'lee.marsh@region.example', jurisdiction: 'Travis County', count: 3 }],
  }));
  const now = new Date().toISOString();
  const place = { city: 'Plano', region: 'Texas', country: 'United States' };
  await page.route(NOTICE_ROUTES[5], (route) => route.fulfill({
    json: {
      visits: {
        items: [
          { id: '00000000-0000-0000-0000-000000000003', startedUtc: now, lastActiveUtc: now, roles: 'Records clerk', address: null, city: null, region: null, country: null },
          { id: '00000000-0000-0000-0000-000000000004', startedUtc: '2026-12-22T15:30:00Z', lastActiveUtc: '2026-12-22T16:12:00Z', roles: 'Supervisor, Patrol officer', address: '2001:db8:85a3::8a2e:370:7334', ...place },
        ],
        totalCount: 2, pageNumber: 1, pageSize: 50,
      },
      visitorsLastSevenDays: 2, automaticChecks: 12,
    },
  }));
}
async function stopShowingNotices(page) {
  for (const url of NOTICE_ROUTES) await page.unroute(url);
}

// A live connection whose automatic acceptance stopped (roadmap 1G.0 PR 23), for `acceptanceStopped` entries: the demo's live
// connection to dispatch as its page, the interfaces alert and the signed-in person's notifications would say it. Each answer is
// the server's own with the stop added. Nothing is saved.
const STOP_ROUTES = [/\/api\/v1\/interfaces\/connections\/[0-9a-f-]{36}\/acceptance$/, '**/api/v1/interfaces/alert', /\/api\/v1\/me\/notices(\?|$)/,
  /\/api\/v1\/interfaces\/connections\/[0-9a-f-]{36}\/acceptance\/batches$/, /\/api\/v1\/interfaces\/batches\/[0-9a-f-]{36}$/, '**/api/v1/interfaces/second-person'];
// What came together, for `counts`: a file that waits for its count, messages processed again that are being accepted, and two done with.
function countedBatches(madeUtc) {
  const batch = (n, change) => ({
    id: `00000000-0000-4000-8000-00000000000${n}`, origin: 'File', madeBy: 'Dana Whitfield', madeUtc, size: 4812, state: 'WaitsForConfirmation',
    reports: 3912, corrections: 14, reportsMade: 0, correctionsMade: 0, toDo: 0, forAPerson: 88, letThrough: null, letThroughUtc: null, confirmedBy: null,
    mayConfirm: true, connectionLive: true, acceptanceStopped: false, ...change,
  });
  return [
    batch(1, {}),
    batch(2, { origin: 'ProcessedAgain', size: 240, state: 'Accepting', reports: 212, corrections: 0, reportsMade: 96, toDo: 116, forAPerson: 3, letThrough: 'Confirmed', letThroughUtc: madeUtc, confirmedBy: 'Dana Whitfield', mayConfirm: false }),
    batch(3, { state: 'Done', size: 5000, reports: null, corrections: null, reportsMade: 4700, correctionsMade: 12, forAPerson: 1, letThrough: 'NoPersonNeeded', letThroughUtc: madeUtc, mayConfirm: false }),
    batch(4, { state: 'NothingToAccept', size: 5, reports: 0, corrections: 0, forAPerson: 0, mayConfirm: false }),
  ];
}
async function showAcceptanceStopped(page, what) {
  const stoppedUtc = new Date(Date.now() - 40 * 60 * 1000).toISOString();
  if (what === 'limits') {
    // Not stopped: higher limits somebody else proposed, which is what shows the limits while no kind is on.
    await page.route(STOP_ROUTES[0], async (route) => {
      if (route.request().method() !== 'GET') return route.fallback();
      const response = await route.fetch();
      const shown = await response.json();
      return route.fulfill({
        response,
        json: {
          ...shown,
          limits: {
            ...shown.limits,
            proposal: {
              hourlyLimit: 60, overruledLimit: shown.limits.overruledLimit, proposedBy: 'Dana Whitfield', proposedByMe: false,
              proposedAtUtc: stoppedUtc, lapsesUtc: new Date(Date.now() + 6 * 24 * 3600 * 1000).toISOString(),
            },
          },
        },
      });
    });
    return;
  }
  if (what === 'counts') {
    const lapsesUtc = new Date(Date.now() + 6 * 24 * 3600 * 1000).toISOString();
    const [waiting] = countedBatches(stoppedUtc);
    await page.route(STOP_ROUTES[0], async (route) => {
      if (route.request().method() !== 'GET') return route.fallback();
      const response = await route.fetch();
      const shown = await response.json();
      return route.fulfill({
        response,
        json: {
          ...shown, week: { ...shown.week, accepted: 4808, leftToPerson: 92, undone: 2 },
          files: { ...shown.files, proposal: { anySize: true, largestUnasked: 30, proposedBy: 'Dana Whitfield', proposedByMe: false, proposedAtUtc: stoppedUtc, lapsesUtc } },
        },
      });
    });
    await page.route(STOP_ROUTES[3], (route) => route.fulfill({ json: countedBatches(stoppedUtc) }));
    await page.route(STOP_ROUTES[4], (route) => route.fulfill({
      json: {
        batchId: waiting.id, connectionId: '00000000-0000-4000-8000-000000000099', connectionName: 'Northline CAD', testMode: false, receivedUtc: stoppedUtc,
        uploadedBy: 'Dana Whitfield', messages: waiting.size, finished: true, counts: [{ outcome: 'Suggested', heldCause: null, messages: waiting.size }], acceptance: waiting,
      },
    }));
    await page.route(STOP_ROUTES[5], (route) => route.fulfill({
      json: { required: true, endProposal: { proposedBy: 'Dana Whitfield', byMe: false, proposedAtUtc: stoppedUtc, lapsesUtc } },
    }));
    return;
  }
  const live = async (route) => {
    const list = await (await page.request.get(new URL('/api/v1/interfaces/connections?includeRetired=false', route.request().url()).href)).json();
    return (Array.isArray(list) ? list : list.items).find((c) => c.status === 'Live' && c.connectorName.includes('Northline'));
  };
  await page.route(STOP_ROUTES[0], async (route) => {
    if (route.request().method() !== 'GET') return route.fallback();
    const response = await route.fetch();
    const shown = await response.json();
    return route.fulfill({
      response,
      json: {
        ...shown, stopped: true, stoppedUtc,
        stop: {
          stoppedUtc, reason: 'TooMany', agreementDue: false, agreementReviewDue: null, leftWaiting: 4, matchingChangedSince: true,
          resumeReasons: [
            { key: 'CauseFixed', words: 'what caused it was found and fixed' },
            { key: 'VolumeWasRight', words: 'that much data was expected, and what was accepted is right' },
            { key: 'DecisionsChecked', words: 'the latest decisions were read and are right' },
          ],
          latest: [
            { suggestionId: '00000000-0000-4000-8000-000000000011', kind: 'NewReport', acceptedUtc: stoppedUtc, undone: true },
            { suggestionId: '00000000-0000-4000-8000-000000000012', kind: 'ReportChange', acceptedUtc: stoppedUtc, undone: false },
          ],
        },
      },
    });
  });
  await page.route(STOP_ROUTES[1], async (route) => {
    const response = await route.fetch();
    const alert = await response.json();
    const connection = await live(route);
    return route.fulfill({
      response,
      json: {
        ...alert,
        problems: [...alert.problems.filter((p) => p.connectionId !== connection.id), {
          connectionId: connection.id, connectionName: connection.name, held: 0, failed: 0, notProcessed: 0, sinceUtc: stoppedUtc, latestUtc: stoppedUtc,
          sendProblem: null, notSent: 0, sendLate: 0, sendNeeds: [], acceptanceStopped: true, acceptanceStopReason: 'TooMany',
        }],
      },
    });
  });
  await page.route(STOP_ROUTES[2], async (route) => {
    if (route.request().method() !== 'GET') return route.fallback();
    const response = await route.fetch();
    const mine = await response.json();
    const connection = await live(route);
    return route.fulfill({
      response,
      json: {
        ...mine, totalCount: mine.totalCount + 1,
        items: [{
          id: '00000000-0000-0000-0000-000000000023', kind: 'AcceptanceStopped', recordType: 'InterfaceConnection', recordId: connection.id,
          recordNumber: 0, identifier: connection.name, byName: null, dueOn: null, happenedAtUtc: stoppedUtc,
        }, ...mine.items],
      },
    });
  });
}
async function stopShowingAcceptanceStopped(page) {
  for (const url of STOP_ROUTES) await page.unroute(url).catch(() => {});
}

// Records' check after approval, for `recordsCheck` entries: the setting the demo keeps off, the permission the crawl's
// supervisor does not hold, and the lists and a report's check as the server sends them. Nothing is saved.
const RECORDS_CHECK_ROUTES = ['**/api/v1/auth/me', '**/api/v1/agency/settings', /\/api\/v1\/incidents\/records-check(\?|$)/,
  /\/api\/v1\/incidents\/[0-9a-f-]{36}\/records-check$/, /\/api\/v1\/incidents\/records-check\/sent-back(\?|$)/];
async function showRecordsCheck(page) {
  const { toCheck, withOfficer, check } = require('./records-check.json');
  const change = (to) => async (route) => {
    const response = await route.fetch();
    await route.fulfill({ response, json: to(await response.json()) });
  };
  await page.route(RECORDS_CHECK_ROUTES[0], change((me) => ({ ...me, permissions: [...me.permissions, 'incident.records-check'] })));
  await page.route(RECORDS_CHECK_ROUTES[1], change((settings) => ({ ...settings, recordsReviewOn: true })));
  await page.route(RECORDS_CHECK_ROUTES[2], (route) => route.fulfill({ json: /WithOfficer/i.test(route.request().url()) ? withOfficer : toCheck }));
  await page.route(RECORDS_CHECK_ROUTES[3], (route) => route.fulfill({ json: check }));
  await page.route(RECORDS_CHECK_ROUTES[4], (route) => route.fulfill({ json: withOfficer }));
}
async function stopShowingRecordsCheck(page) {
  for (const url of RECORDS_CHECK_ROUTES) await page.unroute(url);
}

// The demo's sworn affidavit as it stood before it was signed, for `affidavitDraft` entries: writing one for real would leave the next
// profile a different page, and one started by an earlier visitor of the run.
const AFFIDAVITS = '**/api/v1/arrests/*/affidavits';
async function showAffidavitDraft(page) {
  await page.route(AFFIDAVITS, async (route) => {
    const response = await route.fetch();
    const read = await response.json();
    const affidavits = read.affidavits.map((a) => ({
      ...a,
      state: 'Draft',
      sworn: null,
      missing: ['The place of the offense: the incident has no location.'],
      printsAsDraft: false,
      prints: a.prints.map((print) => ({ ...print, isCurrent: true })),
    }));
    await route.fulfill({ response, json: { ...read, affidavits } });
  });
}

// A person whose roles may be changed, for `rolesForDates` entries, with one role for dates that ends soon, one that has not started and
// one revoked. The role a real gift would leave would be there for the next profile, and a demo account takes none.
const PERSON_ROLES = '**/api/v1/personnel/*/roles';
async function showRolesForDates(page) {
  await page.route(PERSON_ROLES, async (route) => {
    const response = await route.fetch();
    const read = await response.json();
    const day = (days) => new Date(Date.parse(read.today) + days * 86400000).toISOString().slice(0, 10);
    const role = (n, key, displayName, state, from, to, changed) => ({
      id: `00000000-0000-4000-8000-00000000000${n}`, role: key, displayName, isInactive: false, state, startsOn: day(from), endsOn: day(to),
      assignedBy: 'Demo Admin', assignedAtUtc: `${day(-20)}T15:00:00`, changedBy: changed ? 'Demo Admin' : null,
      changedAtUtc: changed ? `${day(-3)}T15:00:00` : null, version: 1,
    });
    await route.fulfill({
      response,
      json: {
        ...read,
        isProtectedDemoAccount: false,
        assignments: [
          role(1, 'Supervisor', 'Supervisor', 'Current', -10, 4),
          role(2, 'Records', 'Records clerk', 'Upcoming', 10, 20),
          role(3, 'Auditor', 'Auditor', 'Revoked', -20, 30, true),
        ],
      },
    });
  });
}

// Somebody who reviews access and manages nothing, for `reviewsAccess` entries. The administrator signed in may read all they may, so the
// server answers as it would them.
const SESSION = '**/api/v1/auth/me';
async function onlyReviewAccess(page) {
  await page.route(SESSION, async (route) => {
    const response = await route.fetch();
    const me = await response.json();
    await route.fulfill({ response, json: { ...me, permissions: ['audit.read', 'config.read'] } });
  });
}

// Navigate and wait for the page to render, replacing the old fixed 2500ms sleep.
// React /app/ waits for tracked fetches + h1 + busy indicators. Blazor Server keeps a websocket open,
// so never wait for networkidle there; wait for /_blazor/negotiate (when blazor.server.js is present)
// and spinners to clear, plus a short settle so the SignalR circuit's @onclick handlers are live.
async function gotoReady(page, route, waitForIdle) {
  const react = isReact(route);
  const negotiate = !react
    ? page.waitForResponse((r) => r.url().includes('/_blazor/negotiate'), { timeout: 6000 }).catch(() => null)
    : null;
  await page.goto(BASE + route, { waitUntil: 'load' });
  if (react) {
    await waitForReactSettled(page, waitForIdle, 6000);
  } else {
    const hasBlazor = await page.locator('script[src*="blazor.server.js"]').count().catch(() => 0);
    if (hasBlazor > 0) await negotiate;
    // Give the SignalR circuit a short window after negotiate to open and start interactive initialization,
    // then wait for any interactive loading spinner to clear before returning.
    await page.waitForTimeout(hasBlazor > 0 ? 500 : 150);
    await page.locator('.spinner-border').first().waitFor({ state: 'hidden', timeout: 8000 }).catch(() => {});
    await page.locator('#main-content, main, h1, h2').first().waitFor({ state: 'visible', timeout: 10000 }).catch(() => {});
  }
}

// Wait until what moves has arrived: the CSS transitions and animations that end (a spinner's does not), such as the Recent
// panel sliding in, which is outside the window until then.
async function atRest(page) {
  await page.evaluate(async () => {
    await new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r)));
    const finite = document.getAnimations().filter((a) => a.effect?.getComputedTiming().iterations !== Infinity);
    if (finite.length) {
      await Promise.race([
        Promise.allSettled(finite.map((a) => a.finished)),
        new Promise((r) => setTimeout(r, 500)),
      ]);
    }
    await new Promise((r) => requestAnimationFrame(r));
  });
}

// Switch color scheme in place; on React pages wait until preferences.ts updates html[data-theme] and any
// CSS color/background transitions (e.g. Button.module.css var(--transition-fast)) finish before axe reads contrast.
async function setColorScheme(page, dark, react) {
  const scheme = dark ? 'dark' : 'light';
  await page.emulateMedia({ colorScheme: scheme });
  if (react !== null) {
    // The classic pages follow the system setting too (js/theme.js, roadmap 5.4), so both wait for html[data-theme].
    await page.waitForFunction((expected) => document.documentElement.dataset.theme === expected, scheme, { timeout: 3000 });
    await atRest(page);
  }
}

// Modify on an approved incident report asks why first (roadmap 1.1 PR 3), in the Blazor page and the React editor
// alike: give the reason so the crawl reaches the edit form. Races against editing/refusal banners so non-approved
// records do not stall for 2 seconds waiting for a dialog that will not open.
async function answerAmendment(page) {
  const react = page.getByRole('dialog', { name: 'Change an approved report?' });
  const blazor = page.locator('.modal:has-text("Change an approved report")');
  const lockRefused = page.getByRole('alert').filter({ hasText: /is editing this|Could not lock|could not be reached/ });
  const settled = page.getByText('You are editing')
    .or(page.locator('text=Modify mode'))
    .or(page.locator('button:has-text("Take over the lock")'))
    .or(lockRefused);
  await react.or(blazor).or(settled).first().waitFor({ timeout: 5000 }).catch(() => {});
  if (await react.isVisible().catch(() => false)) {
    await react.getByRole('textbox').fill('Accessibility crawl');
    await react.getByRole('button', { name: 'Change the report' }).click();
    await react.waitFor({ state: 'hidden', timeout: 5000 }).catch(() => {});
  } else if (await blazor.isVisible().catch(() => false)) {
    await blazor.locator('textarea').fill('Accessibility crawl');
    await blazor.locator('button:has-text("Change the report")').click();
    await blazor.waitFor({ state: 'hidden', timeout: 5000 }).catch(() => {});
  }
}

async function enterModify(t) {
  const btn = t.page.locator('button:has-text("Modify")').first();
  const modifyBanner = t.page.locator('text=Modify mode').first();
  await btn.waitFor({ state: 'visible', timeout: 10000 });
  await btn.click();
  await answerAmendment(t.page);
  // If the first click landed during Blazor Server static prerender before SignalR connected, retry once.
  if (!(await modifyBanner.isVisible().catch(() => false))) {
    const appeared = await modifyBanner.waitFor({ timeout: 3000 }).then(() => true).catch(() => false);
    if (!appeared && (await btn.isVisible().catch(() => false))) {
      await btn.click();
      await answerAmendment(t.page);
    }
  }
  await modifyBanner.waitFor({ timeout: 10000 });
  await t.page.locator('.spinner-border').first().waitFor({ state: 'hidden', timeout: 5000 }).catch(() => {});
  await t.page.waitForTimeout(250);
}

async function leaveModify(t) {
  // A dialog the row opened over the record in Modify (the charge and name searches) is closed first: it covers the
  // banner's Release, and a lock left held refuses the next viewport's Modify.
  const close = t.page.locator('.modal .btn-close').first();
  if (await close.isVisible().catch(() => false)) {
    await close.click().catch(() => {});
    await close.waitFor({ state: 'hidden', timeout: 5000 }).catch(() => {});
  }
  // Release the record lock so the next visitor (or the next viewport) can take it.
  const release = t.page.locator('.record-mode-banner button:has-text("Release")').first();
  if (await release.isVisible().catch(() => false)) {
    await release.click().catch(() => {});
    const modify = t.page.locator('button:has-text("Modify")').first();
    const confirm = t.page.locator('button:text-is("Discard")').first();
    await modify.or(confirm).first().waitFor({ timeout: 5000 }).catch(() => {});
    // An unsaved-changes prompt: discard, never save, so the crawl leaves the data alone.
    if (await confirm.isVisible().catch(() => false)) {
      await confirm.click().catch(() => {});
      await modify.waitFor({ timeout: 5000 }).catch(() => {});
    }
    await t.page.waitForTimeout(150);
  }
}

async function releaseReactLock(page) {
  const release = page.locator('button:has-text("Release")').first();
  if (await release.isVisible().catch(() => false)) {
    await release.click({ timeout: 5000 }).catch(() => {});
    // Wait for Release to complete so the next page navigation does not abort the DELETE /lock request.
    await page.locator('button:has-text("Modify")').first().waitFor({ state: 'visible', timeout: 4000 }).catch(() => {});
  }
}

// Lock take-over in the React LockBanner, between two visitors (each "Explore the live demo" is its own Supervisor,
// whom the default LockTakeoverRoles lets take over): a second visitor holds the first free incident, this visitor's
// Modify is refused and offers the take-over. Checked in both light and dark themes: the dialog, editing after the
// take-over, and the former holder's notice once their Save is refused. Nothing is saved; the lock is released at the end.
async function crawlTakeOver(t, vp, waitForIdle, checkBothThemes) {
  const h = await start({ width: vp.width, height: vp.height, hasTouch: vp.hasTouch, login: 'demo' });
  const hWaitForIdle = trackNetwork(h.page);
  try {
    await h.page.emulateMedia({ colorScheme: 'light' });
    await gotoReady(h.page, '/app/incidents', hWaitForIdle);
    await h.page.locator(APP_FREE_ROW).first().click({ timeout: 10000 });
    await waitForReactSettled(h.page, hWaitForIdle);
    await h.page.locator('button:has-text("Modify")').first().click({ timeout: 10000 });
    await answerAmendment(h.page);
    await h.page.getByText('You are editing').waitFor({ timeout: 10000 });
    await gotoReady(t.page, new URL(h.page.url()).pathname, waitForIdle);
    await t.page.locator('button:has-text("Modify")').first().click({ timeout: 10000 });
    await answerAmendment(t.page);
    await t.page.locator('button:has-text("Take over the lock")').click({ timeout: 10000 });
    await t.page.getByRole('dialog').waitFor({ timeout: 10000 });
    await t.page.waitForTimeout(150);
    await checkBothThemes(t.page, 'dialog');
    await t.page.keyboard.type('Accessibility crawl');
    await t.page.keyboard.press('Enter');
    await t.page.getByText('You are editing').waitFor({ timeout: 10000 });
    await checkBothThemes(t.page, 'editing');
    await h.page.locator('button:has-text("Save")').first().click({ timeout: 10000 });
    await h.page.getByText('took over your lock').first().waitFor({ timeout: 10000 });
    await checkBothThemes(h.page, 'former holder');
  } finally {
    await releaseReactLock(t.page);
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
  const startedAt = Date.now();
  fs.mkdirSync(REPORT_DIR, { recursive: true });
  const baseline = loadBaseline();
  const results = [];
  const crawlErrors = [];
  const layoutBaseline = layout.loadBaseline(LAYOUT_BASELINE_FILE);
  if (layoutBaseline.errors.length) {
    console.error(`${path.basename(LAYOUT_BASELINE_FILE)} refused:\n  ${layoutBaseline.errors.join('\n  ')}`);
    process.exit(1);
  }
  const layoutFindings = [];
  const layoutChecked = new Map(); // profile name -> the page keys measured there

  // The layout rules at a page state, once per state (light theme), on /app/ entries only (D5). At the phone profile the
  // state is then resized to the 320x640 floor for R1 alone, and back.
  async function recordLayout(page, p, vp) {
    if (!runs(vp, 'layout') || !isReact(p.route)) return;
    const measure = async (profile, rules) => {
      const found = await page.evaluate(layout.measureInPage, { rules, touch: profile.hasTouch });
      const k = key({ ...p, dark: false });
      if (!layoutChecked.has(profile.name)) layoutChecked.set(profile.name, []);
      layoutChecked.get(profile.name).push(k);
      for (const f of found) layoutFindings.push({ ...f, profile: profile.name, page: k });
      return found.length;
    };
    const settle = () => page.evaluate(() => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r))));
    await atRest(page);
    let n = await measure(vp, layout.rulesAt(vp.name));
    if (vp.name === 'phone') {
      await page.setViewportSize({ width: layout.FLOOR.width, height: layout.FLOOR.height });
      try {
        await settle();
        n += await measure(layout.FLOOR, layout.rulesAt(layout.FLOOR.name));
      } finally {
        await page.setViewportSize({ width: vp.width, height: vp.height });
        await settle().catch(() => {});
      }
    }
    console.log(`${n ? '..' : 'ok'} ${vp.name.padEnd(7)} ${label(p).padEnd(36)} ${n} layout finding(s)`);
  }

  // axe where the profile asks for it, in the themes the entry asks for, then the layout rules once.
  async function recordState(page, p, vp, react, bothThemes) {
    if (runs(vp, 'axe')) {
      if (bothThemes) {
        await setColorScheme(page, false, react);
        await recordAxe(page, { ...p, dark: false }, vp);
        await setColorScheme(page, true, react);
        await recordAxe(page, { ...p, dark: true }, vp);
        await setColorScheme(page, false, react);
      } else {
        await recordAxe(page, p, vp);
      }
    }
    await recordLayout(page, p, vp);
  }

  async function recordAxe(page, p, vp) {
    // Measure colours at rest. A click can re-render the button under the mouse, whose hover
    // background then fades in over Bootstrap's 0.15 s transition; mid-fade the text is pale on
    // pale, and axe reported a contrast failure on /admin/nicknames#with-pairs whenever a slow
    // runner measured inside those frames. CSS transitions are finite, so wait for the running
    // ones only (spinners are animations, not transitions, and never end).
    await page.waitForFunction(
      () => !document.getAnimations().some((a) => a instanceof CSSTransition && a.playState === 'running'),
      null, { timeout: 2000 },
    ).catch(() => {});
    const violations = await runAxe(page);
    results.push({ viewport: vp.name, route: p.route, modify: !!p.modify, as: p.as, key: key(p), path: new URL(page.url()).pathname, violations });
    const n = violations.reduce((s, v) => s + v.nodes.length, 0);
    console.log(`${n ? '..' : 'ok'} ${vp.name.padEnd(7)} ${label(p).padEnd(36)} ${n} node(s) in ${violations.length} rule(s)`);
  }

  for (const vp of VIEWPORTS) {
    // A profile that runs axe signs the admin in, whichever sets this run asks for, so the admin's /app/ pages are
    // measured; a run without axe at a profile crawls the /app/ entries only, and a profile that runs the layout checks
    // alone never signs the admin in (D5).
    const axe = runs(vp, 'axe');
    const everyEntry = vp.checks.includes('axe');
    if (!axe && !runs(vp, 'layout')) continue;
    for (const who of ['visitor', 'admin', 'anon']) {
      const set = pages.filter((p) => (p.who || (p.admin ? 'admin' : 'visitor')) === who && (axe || isReact(p.route))
        && (!p.profiles || p.profiles.includes(vp.name)));
      if (!set.length || (who === 'admin' && (!runAdmin || !everyEntry))) continue;
      let t;
      try {
        t = who === 'admin' ? await signInAdmin(vp)
          : await start({ width: vp.width, height: vp.height, hasTouch: vp.hasTouch, login: who === 'anon' ? null : 'demo' });
      } catch (e) {
        crawlErrors.push(`${vp.name} ${who} sign-in: ${e.message.split('\n')[0]}`);
        continue;
      }
      const waitForIdle = trackNetwork(t.page);
      for (const p of set) {
        try {
          const react = isReact(p.route);
          await t.page.emulateMedia({ colorScheme: p.dark ? 'dark' : 'light' });
          if (p.takeOver) {
            await crawlTakeOver(t, vp, waitForIdle, async (page, step) => {
              await recordState(page, { ...p, as: `${p.as} ${step}` }, vp, true, true);
            });
            continue;
          }
          if (p.regionAdmin) await actAsRegionAdmin(t.page);
          if (p.notices) await showNotices(t.page);
          if (p.acceptanceStopped) await showAcceptanceStopped(t.page, p.acceptanceStopped);
          if (p.recordsCheck) await showRecordsCheck(t.page);
          if (p.affidavitDraft) await showAffidavitDraft(t.page);
          if (p.rolesForDates) await showRolesForDates(t.page);
          if (p.reviewsAccess) await onlyReviewAccess(t.page);
          if (p.asksPassword) await askForPassword(t.page);
          // An entry that opens the Recent panel leaves it open for the next pages (roadmap 5.1): each starts with it shut.
          if (react) await t.page.evaluate(() => {
            for (const key of Object.keys(localStorage)) if (key.startsWith('ar.recent.')) localStorage.removeItem(key);
          });
          if (p.sharedNumbers) await showSharedNumbers(t.page);
          if (p.lockScreen) {
            // The page under the cover is hidden, so gotoReady's wait for its heading would only time out: the entry's
            // waitFor holds the check until the lock screen shows.
            await showLockScreen(t.page);
            await t.page.goto(BASE + p.route, { waitUntil: 'load' });
          } else await gotoReady(t.page, p.route, waitForIdle);
          if (p.modify) await enterModify(t);
          for (const [sel, text] of p.fills || []) await t.page.locator(sel).first().fill(text, { timeout: 10000 });
          for (const sel of p.clicks || []) {
            await t.page.locator(sel).first().click({ timeout: 10000 });
            if (sel.includes('Modify')) await answerAmendment(t.page);
            if (react) {
              if (sel.includes('Modify')) await t.page.getByText('You are editing').waitFor({ timeout: 10000 }).catch(() => {});
              await waitForReactSettled(t.page, waitForIdle, 5000);
            } else {
              await t.page.locator('.spinner-border').first().waitFor({ state: 'hidden', timeout: 5000 }).catch(() => {});
              await t.page.waitForTimeout(450);
            }
          }
          if (p.waitFor) {
            const target = t.page.locator(p.waitFor).first();
            const shown = await target.waitFor({ timeout: 2500 }).then(() => true).catch(() => false);
            if (!shown && !react && p.clicks?.length === 1) {
              // Retry once if the Blazor click landed before the SignalR circuit finished binding.
              await t.page.locator(p.clicks[0]).first().click({ timeout: 5000 }).catch(() => {});
            }
            await target.waitFor({ timeout: 15000 });
          }
          await recordState(t.page, p, vp, react, p.bothThemes || (!react && who !== 'anon' && !p.unthemed));
          if (p.lockScreen) await t.page.unroute(SESSION_STATUS);
          if (p.asksPassword) await t.page.unroute(USER_ROUTES);
          if (p.sharedNumbers) await t.page.unroute(SHARED_NUMBERS);
          if (p.regionAdmin) await stopActingAsRegionAdmin(t.page);
          if (p.notices) await stopShowingNotices(t.page);
          if (p.acceptanceStopped) await stopShowingAcceptanceStopped(t.page);
          if (p.recordsCheck) await stopShowingRecordsCheck(t.page);
          if (p.affidavitDraft) await t.page.unroute(AFFIDAVITS);
          if (p.rolesForDates) await t.page.unroute(PERSON_ROLES);
          if (p.reviewsAccess) await t.page.unroute(SESSION);
          if (p.modify) await leaveModify(t);
          if (react && p.clicks?.some((c) => c.includes('Modify'))) {
            // Release the React editor's lock too, so the next page and viewport find the record free.
            await releaseReactLock(t.page);
          }
        } catch (e) {
          if (p.lockScreen) await t.page.unroute(SESSION_STATUS).catch(() => {});
          if (p.asksPassword) await t.page.unroute(USER_ROUTES).catch(() => {});
          if (p.sharedNumbers) await t.page.unroute(SHARED_NUMBERS).catch(() => {});
          if (p.regionAdmin) await stopActingAsRegionAdmin(t.page).catch(() => {});
          if (p.notices) await stopShowingNotices(t.page).catch(() => {});
          if (p.acceptanceStopped) await stopShowingAcceptanceStopped(t.page).catch(() => {});
          if (p.recordsCheck) await stopShowingRecordsCheck(t.page).catch(() => {});
          if (p.affidavitDraft) await t.page.unroute(AFFIDAVITS).catch(() => {});
          if (p.rolesForDates) await t.page.unroute(PERSON_ROLES).catch(() => {});
          if (p.reviewsAccess) await t.page.unroute(SESSION).catch(() => {});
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
  const axeProfiles = ALL_VIEWPORTS.filter((v) => v.checks.includes('axe'));
  const stale = CHECKS.includes('axe') && axeProfiles.every((v) => VIEWPORTS.includes(v))
    ? baseline.filter((b) => b.hits === 0).map(({ rule, route, target, reason }) => ({ rule, route, target, reason }))
    : [];

  // Totals by rule across all pages and viewports.
  const byRule = {};
  for (const r of results) for (const v of r.violations) {
    const k = byRule[v.id] ||= { rule: v.id, impact: v.impact, help: v.help, nodes: 0, baselined: 0, pages: new Set() };
    k.nodes += v.nodes.length; k.baselined += v.nodes.filter((n) => n.baselined).length; k.pages.add(r.key);
  }
  const ruleSummary = Object.values(byRule).map((k) => ({ ...k, pages: [...k.pages] })).sort((a, b) => b.nodes - a.nodes);

  // The layout findings against the debt list. Staleness is judged only on a run of the whole page list (D4).
  const fullRun = pages === DEFAULT_PAGES && runAdmin;
  const listed = pages.filter((p) => isReact(p.route)).map((p) => key({ ...p, dark: false }));
  const layoutResult = layout.classify(layoutFindings, layoutBaseline.entries, Object.fromEntries(layoutChecked), fullRun, listed);
  const layoutCounts = layout.countByRuleAndProfile(layoutFindings);

  const report = {
    base: BASE, generatedAt: new Date().toISOString(), tags: TAGS, viewports: VIEWPORTS, checks: CHECKS, summary: ruleSummary,
    newSeriousOrCritical: fresh, staleBaselineEntries: stale, crawlErrors, pages: results,
    layout: { profiles: [...layoutChecked.keys()], counts: layoutCounts, uncovered: layoutResult.fresh, staleEntries: layoutResult.stale, findings: layoutFindings },
  };
  fs.writeFileSync(path.join(REPORT_DIR, 'report.json'), JSON.stringify(report, null, 2));

  const elapsedSec = ((Date.now() - startedAt) / 1000).toFixed(1);
  const lines = [`axe-core WCAG 2.1 A/AA crawl of ${BASE} at ${report.generatedAt} (${results.length} checks in ${elapsedSec}s)`, ''];
  lines.push('Rules (all impacts, all pages and viewports):');
  for (const k of ruleSummary) lines.push(`  ${k.impact.padEnd(8)} ${k.rule.padEnd(28)} ${String(k.nodes).padStart(4)} node(s), ${k.baselined} baselined, on ${k.pages.length} page(s): ${k.help}`);
  if (!ruleSummary.length) lines.push('  none');
  lines.push('', `New serious or critical violations: ${fresh.length}`);
  for (const f of fresh) lines.push(`  [${f.impact}] ${f.rule} ${f.viewport} ${f.page}\n      ${f.target}\n      ${f.html.replace(/\s+/g, ' ').slice(0, 200)}`);
  if (stale.length) { lines.push('', `Stale baseline entries (match nothing now; remove them): ${stale.length}`); stale.forEach((s) => lines.push(`  ${s.rule} ${s.route} ${s.target || ''}`)); }
  if (layoutChecked.size) {
    lines.push('', `Layout findings by rule and profile (${[...layoutChecked.keys()].join(', ')}):`);
    for (const rule of layout.RULES) {
      const row = layoutCounts[rule] || {};
      lines.push(`  ${rule} ${[...layoutChecked.keys()].map((pr) => `${pr} ${row[pr] || 0}`).join(', ')}`);
    }
    lines.push('', `Layout findings no layout-baseline entry covers: ${layoutResult.fresh.length}`);
    for (const f of layoutResult.fresh) lines.push(`  ${f.rule} ${f.profile} ${f.page}\n      ${f.target}: ${f.detail}`);
    if (layoutResult.stale.length) {
      lines.push('', `Layout-baseline entries that cover nothing (narrow or delete them): ${layoutResult.stale.length}`);
      layoutResult.stale.forEach((e) => lines.push(`  ${e.rule} ${e.route}${e.target ? ` "${e.target}"` : ''} at ${e.profile}`));
    }
  }
  if (crawlErrors.length) { lines.push('', `Crawl errors: ${crawlErrors.length}`); crawlErrors.forEach((e) => lines.push(`  ${e}`)); }
  fs.writeFileSync(path.join(REPORT_DIR, 'report.txt'), lines.join('\n') + '\n');
  console.log('\n' + lines.join('\n'));
  console.log(`\nReports: ${path.join(REPORT_DIR, 'report.json')} and report.txt`);
  process.exit(fresh.length || crawlErrors.length || layoutResult.fresh.length || layoutResult.stale.length ? 1 : 0);
})();
