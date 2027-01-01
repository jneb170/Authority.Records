---
name: run-demo
description: Start a local, production-equivalent instance of the Authority Records demo (Blazor UI host and the React app at /app/, Production env, PostgreSQL, seeded demo agency) and drive it with Playwright. Use when asked to run, demo, smoke-test, screenshot, QA or "click through" the app, to reproduce a UI bug, or to verify a UI change in the real app. Includes cloud-session gotchas (blocked hosts, SDK install, headless browser) learned the hard way.
---

# Run and drive the local demo

The live demo (https://authorityrecords.dev) and the production image on GHCR are **not
reachable from Claude Code cloud sessions**: the site is blocked by the network policy and
the GHCR package is private. Run a local, production-equivalent copy instead. It seeds the same demo
agency, users and dataset as production.

## Quick start

```bash
scripts/run-local-demo.sh --fresh          # install SDK if missing, publish, start on :8080, wait until ready
node scripts/demo-browser/smoke.js         # crawl key pages at desktop + phone width, report errors, save screenshots
                                           # (SMOKE_STRICT=1: exit 1 if any page is flagged, as CI does)
node scripts/demo-browser/check-deploy.js  # the post-deploy visitor check: React home, React incident list and incident, the Blazor hub's negotiate
scripts/run-local-demo.sh --stop           # stop it
```

* Work dir: `/tmp/authority-demo` (`DEMO_WORK_DIR`): `pub/`, `data/` (keys, mugshots), `app.log`, `shots/`.
* `--fresh` wipes the databases, so the demo dataset is re-seeded on start. Without it, data persists between runs.
* It runs on PostgreSQL, as the demo host does since the 1.6D cutover (`--postgres` is accepted and ignored; there is
  no SQLite option any more). It uses
  `DEMO_POSTGRES` (an Npgsql connection string with no database) when set, otherwise this machine's cluster: in a
  cloud session PostgreSQL 16 is installed but stopped, and the script starts it (`pg_ctlcluster`, or
  `service postgresql start`), creates a role `authority_demo` (not a superuser, no `CREATEDB`; its password in
  `$DEMO_WORK_DIR/postgres-password`) and two databases named after `DEMO_PORT` with the ICU `en-US` collation, which
  only their owner may connect to. The app applies the migrations at startup. It refuses a database that lacks a table
  or column of the model, or one built from the model before the cutover (tables but no migrations history): start
  with `--fresh` once. The work directory must be your own.
  If the container restarted, the cluster is down again; the script starts it.
* First run takes ~2-3 min (apt SDK install + restore); later runs take ~20 s.
* `DEMO_OFFLINE_TRIAL=1` turns the offline unlock trial on (`/app/offline-trial`; roadmap 3.10, PR 4), for
  `web/e2e/offline-trial.spec.ts`. Open it at `http://localhost:8080`: a browser makes no passkey for `127.0.0.1`. On a Windows
  computer with neither bash nor PostgreSQL, `scripts/run-offline-trial.ps1` runs the trial alone, on SQLite files.
* Screenshots: open them with the Read tool (`/tmp/authority-demo/shots/*.png`).

For custom flows, write a small script using the helper:

```js
const { start } = require('/home/user/Authority.Records/scripts/demo-browser/lib');
(async () => {
  const t = await start();                       // signs in via "Explore the live demo" (lands on /app/)
  await t.go('/app/arrests/by-number/10000');   // no classic record page is left (the arrest's went in classic retirement B11)
  await t.page.getByRole('button', { name: /^Modify/ }).click();   // an approved record asks a reason first ("Change the report")
  await t.page.waitForTimeout(3000);
  await t.shot('arrest-modify');
  await t.page.getByRole('button', { name: /^Release/ }).click();   // never leave a seeded record locked
  await t.page.waitForTimeout(1000);
  console.log(t.page.url(), t.events);           // events = console errors, page errors, HTTP >= 400
  await t.browser.close();
})();
```

`start({ login: { email, password } })` signs in with credentials; `start({ login: null })` stays signed out.
Use two `start()` calls for two independent visitors (separate browsers and cookies).

## The React front end (`/app/`)

`scripts/run-local-demo.sh` also builds the React app in `web/` (when its sources changed, with `npm ci` the first
time) into `Modules.Records.UI/wwwroot/app/`, so the instance serves it at `http://127.0.0.1:8080/app/` beside the
Blazor pages. `--no-web` skips that; without `npm` it warns and skips (in CI it fails). Without the build, `/app/` is
a 404, and "Explore the live demo" lands there: open a classic page by its address, or sign in from a link to one.

* **Sign in** at `/account/login` with "Explore the live demo" (a new visitor each time), or at `/app/sign-in` with email and
  password (its own "Explore the live demo" is a link to the first). The local admin on a `--fresh` database has no second factor yet, so the app sends it to set one up on the Razor page
  `/account/mfa`; after the a11y crawl has enrolled it, the app asks for the code.
* **Drive it** with roles and names, as a screen reader would (`getByRole('button', { name: 'Modify' })`). The list
  rows are `[role="row"][data-href]`; pick one with `:has-text("Not locked")` before testing Modify, because the demo
  seed holds locks on some incidents.
* **Tests:** `cd web && npx playwright test` runs the app's end-to-end tests against this instance
  (`E2E_BASE` overrides the address). Supervisor review of incident reports (submit, withdraw, return, approve, amend) is
  `web/e2e/incident-review.spec.ts` (`npx playwright test incident-review --trace off`). The browser is the preinstalled one; do not run `playwright install`.
* **Rebuild** after changing `web/`: `scripts/run-local-demo.sh --stop`, then start it again (`--fresh` for clean
  data). Copying a new build over `$DEMO_WORK_DIR/pub/wwwroot/app/` is not enough: the published static-asset
  manifest does not know the new hashed file names, so the new CSS is not served. For quick iteration use
  `npm run dev` (below).
* **`npm run dev`** in `web/` serves the app with hot reload on `http://localhost:5173/app/`, proxying everything
  else to the instance on :8080.

## Accessibility crawl

`node scripts/demo-browser/a11y.js` runs axe-core (WCAG 2.0/2.1 A and AA rules) over the main pages, the
create forms, each record in Modify mode and a few dialogs, at 1280x800 and 390x844, and the layout checks of roadmap
1.23 (R1 to R5, `scripts/demo-browser/layout-checks.js`) on the `/app/` pages at those two and three touch profiles
(1366x768, 1024x768, 768x1024) and R1 at 320x640: about 11 minutes for all five on a four-core session.
`A11Y_VIEWPORTS=desktop` (or `phone`, `laptop`, `tablet-landscape`, `tablet-portrait`) crawls fewer, and
`A11Y_CHECKS=layout` or `axe` runs one set, and `A11Y_ONLY=text` keeps the entries whose route or name holds the text
(to try a new entry in a minute; no staleness is judged on such a run); CI's jobs are `A11Y_VIEWPORTS=desktop`, `phone`, and, with
`A11Y_CHECKS=layout`, `laptop,tablet-landscape` and `tablet-portrait`, each on a fresh database. Run
`(cd scripts/demo-browser && npm ci)` once first for axe-core. Admin pages are checked as the admin account;
start the demo with `Authentication__RequireMfa=false` exported, or let the script enrol the admin's
two-step sign-in on a `--fresh` database (it keeps the key in `$DEMO_WORK_DIR/a11y/`). It writes
`report.json` and `report.txt` to `$DEMO_WORK_DIR/a11y/` and exits 1 on a serious or critical finding not in
`scripts/demo-browser/a11y-baseline.json`, on a layout finding not in `scripts/demo-browser/layout-baseline.json`, or
on an entry of that list that covers nothing at a profile the run checked (only on a run of the whole page list). It takes and releases record locks, so don't run it while you are
holding a lock on records 10000/20000 from another script, or wait the 10 minutes for the lock to expire.

## Accounts and seeded data

| Who | How | Role |
|---|---|---|
| Demo visitor | "Explore the live demo" button (posts `?handler=Demo`; no password needed). Lands on the React home, `/app/`, whichever role is chosen, unless the sign-in page was opened with a `returnUrl` naming another page | Supervisor and InvestigationsSupervisor (which screens and assigns cases since 1.3 PR 6) unless "Patrol officer" (Officer) or "Records clerk" (Records) is chosen first, Demo Police Department |
| `demo@authorityrecords.dev` / `Demo@1234` | Sign-in form (password is a public constant in `Demo/DemoUserDefaults.cs`) | same account |
| `admin@demo.authorityrecords.dev` | Password = `DEMO_ADMIN_PASSWORD` (default `Orchard-Signal-Basalt-3`), then two-step sign-in (below) | Admin, so you can see Charges, Logs, Users, Agencies, Hotkeys, Location Settings |
| `super@demo.authorityrecords.dev` | Password = `DEMO_SUPER_PASSWORD` (default `Granite-Meadow-Lantern-5`), a temporary one: the first sign-in goes to `/account/set-password` for the Super's own (the end-to-end tests set `DEMO_SUPER_OWN_PASSWORD`, default `Granite-Meadow-Lantern-6`, and use it from then on), then two-step sign-in; made on a fresh database by the production bootstrap (`Bootstrap__SuperUser*`, `scripts/run-local-demo.sh`). Lands on `/super/jurisdictions` | Super (no agency) |

**Two-step sign-in is enforced for every account except the demo ones** (`Authentication:RequireMfa`,
default true). After the admin's password, a fresh database sends you to `/account/mfa`: read the key
from `code[aria-label="Setup key"]`, compute the RFC 6238 code yourself (HMAC-SHA1, 30 s step, base32
key; 15 lines of Node `crypto`), submit it, then click "I've saved my codes". Later sign-ins go to
`/account/login-mfa` for a code. To skip all this for unrelated QA, start the app with
`Authentication__RequireMfa=false` exported (it holds for a browser on the same machine only, at `127.0.0.1` or
`localhost`). Five wrong passwords lock the admin until another admin
unlocks it (or `--fresh`); the shared `demo@…` account has lockout off. Ten wrong tries in a minute for one account, or 60
in all, get 429 until the minute is over; right ones never count. Started with this script, the app shows
administrators a banner about the server's sign-in settings on every page, because of the settings for plain HTTP; the public
demo has none for its own administrator.

**Password rules (roadmap 1.5 PR 6a).** A new or changed password needs at least 12 characters (the agency's
`PasswordMinimumLength`), no composition rules, and is refused when it is on the bundled banned list or contains the
account's name, user name, e-mail name, agency name or code, or "Authority Records" (so `admin` or `demo` in the demo
admin's password is refused). A `DEMO_ADMIN_PASSWORD` the rules refuse gives the demo admin a generated password with a
warning in the log, and a refused `DEMO_SUPER_PASSWORD` stops the Super bootstrap; on a database made before the
defaults changed (`Local-Admin-1!`, `Local-Super-1!`), start with `--fresh`. `Demo@1234` still works for the shared
account only because the demo exempts it (D16).

**Temporary passwords (roadmap 1.5 PR 6b-1).** The Users screen (`/app/admin/users`, classic B1b; `/admin/users` redirects
there) takes no typed password: "New user" and "Reset password" show a generated one once, in the region "Temporary
password for <name>" (the group labelled "Temporary password"), valid 7 days, until Done (`createUserOnUsersScreen` in
`web/e2e/helpers.ts`). Its first sign-in lands on
`/account/set-password` (fields `Input.CurrentPassword`, `Input.NewPassword`, `Input.ConfirmPassword`, button "Set password
and continue"), then two-step enrolment. The API refuses such an account's sign-in with 403 `password-change-required`.

**Officers of record:** three demo officers (Jordan Ramirez #214, Morgan Chen #231, Sgt. Leslie Thompson #108;
accounts with no password, nameable but not sign-in-able) write the seeded reports, arrests and citations, and are their
reporting, assisting, arresting and transporting officers (`Modules.Records.UI/Demo/DemoOfficers.cs`). The sergeant approves the
officers' reports, and Lt. Robin Castellano #52 the ones the sergeant wrote or helped with, so none is self-approved. The
served warrant is linked to arrest `10000`. Every arrest has a custody record: `10000`'s limits were met, `10001`'s clocks run, the juvenile's is past
(`Modules.Records.UI/Demo/DemoDataset.Custody.cs`).
**The whole story in one report** is burglary `10000` (`26-004512`): report, approval, arrest `10000` on warrant W-26-00871, the duffel bag
in evidence, and the case filed with the prosecutor. **The guided tour** (`web/src/features/tour/`, demo visitors only: "Start here" on
Home) walks that story in eight stops, opening the records by number `10000` and outlining the headings `incident-review-heading`,
`activity-title`, `evidence-chain-title` and `filing-title`; its first stop is `/app/incoming`. Whoever changes the burglary's story, one of
those headings or a visitor's permissions updates `web/src/features/tour/stops.ts` (`npx playwright test demo-tour --trace off` walks it; the
place is kept in the browser, key `authority.demoTour`, so a script's second visitor in the same browser context resumes the first's tour). **Places are made up** (`Demo/DemoPlaces.cs`, with the former names a kept database holds).
**Possible duplicate names** has one pair (`Demo/DemoDuplicateNames.cs`): Eleanor and Elenor Whitaker.

**Field contacts** (`Demo/DemoFieldContacts.cs`, roadmap 1.17): `70000` a consensual encounter, `70001` a detention of two that
waits for a review, `70002` an unidentified teenager (restricted), `70003` the motor vehicle stop linked to citation `10003`, with
its Texas stop data. The other seeded citations are marked as not from a stop; on a seeded arrest nobody has said, so "Record stop
data" is offered there. A visitor may review any contact, and change only their own until it is reviewed. Two of more than three years
ago are past the default retention period: `70004` expired (only the retention queue has it, `/app/field-contacts/retention`) and `70005` on hold, so
it is listed as any other. The seed gives the Supervisor role `fieldcontact.manage`, so a visitor may open the queue, place and release holds and propose
a disposal; no visitor may confirm one.

**Family violence** (`Demo/DemoFamilyViolence.cs`, post-MVP item 7): one draft, `10015` (sequence `004597` in the year it is seeded, so `27-004597` in 2027; `CFS-26-019377`; an assault at Alder Flats Apartments yesterday
evening, Lena and Derek Corbin), has its family violence section answered Yes and still owes the victim's written notice and the photographs, so it can't
be submitted until the notice is answered (the Texas default). It is the newest seeded report.

**Attachments** (`Demo/DemoAttachments.cs`, roadmap 1.8 PR 8b): on a fresh database the burglary `10000` (`26-004512`)
has a scene drawing of the forced door (a PNG, so Preview is offered), the graffiti report `26-004590`, waiting for
review, has one of the painted wall, and the harassment case (`/app/cases/by-incident/10008`) has a one-page consent form
(a PDF: Download only). Each is a generated placeholder stamped "DEMO - NOT A REAL DOCUMENT" and reads "Not scanned".
A database seeded before them gets only the case's at its next start: the two reports are approved or waiting by then,
so theirs come with the next reset. A visitor's upload counts against the create quota and is capped at 2 MB.

**Cases:** every opened incident has a case. Two demo investigators (Dana Whitfield, Samuel Okafor;
accounts with no password, assignable but not sign-in-able) hold the scripted ones, with seeded
activity-log entries and the reporting officer's solvability answers. Three new cases wait in the
"To screen" queue (`/app/cases?queue=screening`) for a visitor to screen in or
out: the shoplift `26-004571` (`10006`, four factors and a citation already issued), the car break-in
`26-004583` (`10010`, a traceable laptop only) and the parcel theft `26-004579` (`10011`, nothing).
The collision `10001` and the welfare check `10003` were screened out at intake. The
harassment case `26-004466` (`/app/cases/by-incident/10008`) is the one in "No recent activity" (the demo
agency's `CaseStalledAfterDays` is 4) and in "Overdue", with a task two days past due
(`CaseSupplementIntervalDays` is 7). Case pages: `/app/cases`, `/app/cases/by-incident/{n}` (the classic `/incidents/{n}/case` redirects there), `/app/cases?queue=tasks`
(burglary `10000` is pending prosecution with two open tasks, one handed to Okafor; robbery `10004` is
pending lab with one; trespass `10002` was suspended at Whitfield's request with a sergeant's approval,
so its history shows the ask and the approval). The assault `26-004530` (`/app/cases/by-incident/10005`) waits in
"Awaiting approval" (`/app/cases?queue=approvals`, a supervisor's default tab while it has requests): Okafor
asked to close it as cleared by arrest, for the visitor to approve or return. The demo agency's
`CaseClosureApproval` is `Supervisor`. The same closed report holds a supplement written from the incident by its assisting
officer, Ofc. J. Ramirez (`Demo/DemoSupplements.cs`, post-MVP item 3 PR 2), waiting for review: it is in every visitor's
"Supplements awaiting my review" on Home until one approves or returns it (the nightly reset brings it back). Visitors hold Supervisor and InvestigationsSupervisor (the case screening and supervision since 1.3 PR 6), so they can record solvability factors, screen cases in or out, log and
strike activity, assign, complete, change and cancel tasks, write supplements, assign, approve or return
requests, suspend, close and reopen (in one step, as the approver; the investigators' "Ask to suspend" side
can't be driven in the browser because the demo investigators can't sign in, so it is covered by tests). A visitor's "My tasks" tab starts empty: assign a task to "You" to fill it. Demo visitor accounts and the shared demo account are left out of the
assignee list and caseload except as "You".

**NIBRS:** the React incident's "NIBRS" section shows the offense, victim and offender
segments and the NIBRS check. Seeded (`Demo/DemoNibrs.cs`, idempotent, skipped once an incident has an
offense): burglary `10000`, park narcotics `10009` and shoplift `10006` pass the check (the narcotics with one warning,
1318: the seized pipe valued at $1, the value NIBRS takes when none is known; its arrest's DE 45 is 35A, the more serious
of its two charges, and every seeded citation is unarmed and a resident, DE 46 and 51); the assault `10005` keeps FBI
errors 656 and 601 on its arrestee;
the robbery `10004` is left with two findings (no weapon, no injury) to fix in modify mode, and its arrestee with
FBI error 601 (no arrest offense, DE 45: the arrest's robbery and evading charges map to different offenses, so none
is suggested), whose message links to the arrest's NIBRS section. The demo agency's ORI (DE 1) is the fictional
`TXDEMO000` (`DemoDataset.DemoOri`); a database still holding the old placeholder `TX0000000` moves to it on its next
start. The draft
vehicle theft `10007` has none, so "Add from charges" offers 240. Report states (`Demo/DemoNibrsReports.cs`,
idempotent, skipped once an incident has one): the state accepted the park narcotics `10009` as it stands, the
burglary `10000` and the assault `10005` before a correction (changed since acceptance), and the trespass `10002`
as a burglary it no longer reports (deletion needed), so the work queue at `/app/nibrs/queue` holds three; an
incident's row opens the React incident's NIBRS section (Report status). Recording an acceptance or deletion there
takes one out until the nightly reset, unless a visitor's prepared or sent
NIBRS submission carries that report: it then waits at the state (D16) and both are refused
(`nibrs.report.pending-at-state`) until the submission is discarded or withdrawn, or the nightly reset.

**NIBRS submissions (1.15)** (`Demo/DemoNibrsSubmissions.cs`, idempotent, skipped while the agency has a submission): the
first NIBRS month is the earliest seeded incident's, and the demo's Supervisor role, which visitors hold, has `nibrs.submit`
(restricted access). One submission is seeded closed: sent thirteen days ago with the park narcotics `10009` and the
open-container citation (Kevin Doyle, a Group B 90G report), answered the next day by an Error Data Set (error 720 on the
citation: DPS's base date for the agency was wrong) and a Warning Data Set (1318 on the narcotics' property). So
`GET /api/v1/nibrs/queue/submitted?kind=Rejected` lists the citation, rejected and unchanged, and both records' NIBRS views
carry `lastSubmission`. A visitor prepares the current month (`POST /api/v1/nibrs/submissions`, a create against the demo
quota, as is loading a response file), downloads its file and records it sent; the screens are 1.15 PR 8's. The agency
has one unsent submission at a time, shared by every visitor: a prepared one never downloaded is replaced by the next
preparation, but once downloaded it refuses the next until someone records it sent or discards it confirming it was not
uploaded (`nibrs.submission.unsent-file-downloaded`), and a sent one holds its reports at the state, as above.

The year of history (demo sprint S-c): 130 incidents 30 to 410 days back, with their NIBRS offenses, 23 arrests of 16 more names and finished
cases (all approved, closed or suspended, none in a queue), written in the background by `DemoSeeder.SeedHistoryAsync` after
the app answers: about four minutes on a four-core session, `Demo history seeded in N s` at Information level. Its record numbers
come after the seeded weeks' (incidents from `10016`, arrests from `10007`, names from `10034`), so the weeks' numbers below hold; a
record you create in the first minutes takes a number before or between the history's. It is on locally (`DEMO_HISTORY=0` skips it),
off when `CI` is set, off in tests (`Demo:History:Enabled`), and only on a database seeded by that start (`--fresh`, the nightly reset).
Do not sign in as the admin for the first time before it is done: the second factor set up then ends every session of the account, the
history's too, and its later steps are refused ("You don't have permission to do this" in the log). Its first NIBRS month stays the seeded weeks', so no month of it is owed to the state.

Seeded record numbers on a fresh DB: incidents `10000-10011` (incident #s like `26-004102`; `10007`
is the draft vehicle theft, `10010` and `10011` the two thefts added for screening),
arrests `10000-10003`, the juvenile's, `10004` (Tyler Whitlock, at the processing office, person `10028`), and the simulated jail's two, `10005` and `10006` (persons `10032` and `10033`), citations `10000-10005`, names `10000-10014`, locations `20000-20019` (the last six are the citation defendants' homes and the municipal court).
Routes: `/arrests/{n}` (and `/incidents/{i}/arrests/{n}`) redirect to the React arrest (`/app/arrests/by-number/{n}`, B11; `?autoModify=true` opens it in Modify); `/arrests/{n}/relationships`, `/names/{n}/relationships` and
`/citations/{n}/relationships` redirect to the React screen `/app/{area}/by-number/{n}/relationships` (classic retirement B3); `/locations/{n}` redirects
to the React location (`/app/locations/by-number/{n}`, A4), `/incidents/{n}` to the React incident
(`/app/incidents/by-number/{n}`, B4), and `/citations/{n}` and `/citations/{n}/texas-print` to the React citation
(`/app/citations/by-number/{n}`, B6), and `/names/{n}` and `/names/{n}/print` to the React name (`/app/names/by-number/{n}`, B8, B10);
`/citations/{n}/texas-pdf`. The incident,
arrest and citation lists and create forms are React screens (`/app/incidents`, `/app/incidents/new` and the same for
arrests and citations; New on the incident list opens "What happened?", `/app/incidents/start`, which has the blank report at its foot), and so are the location list and create form, the case list, the name list and the name create form
(`/app/locations`, `/app/locations/new`, `/app/cases`, `/app/names`, `/app/names/new`); `/incidents`, `/incidents/create`, `/locations`,
`/cases`, `/names`, `/names/create` and the rest only redirect there (`Endpoints/ClassicRedirects.cs`).
So does the site's root, `/`: there is no classic home, and a sign-in lands on the React home (a Super user on
`/super/jurisdictions`), or on the starting screen of the user's role: the demo gives the dispatchers Search (roadmap 3.11 PR 11).

**Records release** (`Demo/DemoRelease.cs`, made up, run once per agency): `/app/release` holds three requests, two of them near
their deadline, all assigned to the seeded records clerk Jordan Pell (an account with no password, like the
investigators): an insurer's for the car break-in `26-004583` (no copy yet) and, second in the queue, a news outlet's for
the basic information about a stalking report seeded for it (`CFS-26-019160`, the next incident number; its victim has
the pseudonym "M.V." under CCP ch. 58 subch. D, with the prosecutor's notice outstanding, so the request lists it). That
request holds a basic information copy the clerk decided in full, for a visitor to issue. The third is a law office's, with an
estimate of $118.00 whose statement letter was sent, for the next steps of a fee (the answer, a deposit, a payment). The demo's Supervisor role, which
visitors hold, has `release.prepare` and `release.issue`: a visitor can prepare a copy, but the agency's default separation
refuses the issue of a copy they prepared (another visitor issues it). The stalking report is approved, so it has a case
in "To screen" too.

**Dispatch** (`Demo/DemoInterfaces.cs`, roadmap 1G.0 PR 10): two connections to a simulated dispatch system, "Northline CAD" (live) and
"Northline CAD upgrade" (in test, two of its four messages held for a code nobody matched). Its calls come from a background service
(`Demo/NorthlineCadSimulator.cs`) that calls `/api/v1/systems` at the host's own address with the connection's key, some seconds after the start, not from the seeder: twelve in `/app/calls` (`N104401` on), five
waiting in `/app/incoming`, topped up to five within about 20 seconds once fewer than three wait. A test that needs one to be there waits for it. A visitor holds
`interface.read` and `interface.review`. `scripts/demo-assets/northline-cad-sample.json` is the sample to set another connection up with.
An administrator makes, replaces and revokes keys on a connection's `/keys` page; a Northline one is handed to the simulator by itself, and a revoked one leaves it
silent until another is made. To play an outside system yourself, set up a **Loopback (test bench)** connection, start testing, make a test key and
`curl -H "Authorization: Bearer $KEY" http://127.0.0.1:8080/api/v1/systems/ping` (its key, and plain http, work from this machine alone).

**Jail** (`Demo/DemoCountyJail.cs`, roadmap 1G.0 PR 15a): one live connection, "County Jail", to a simulated jail inside the server, with a rule that sends each arrest whose
person is taken to the Collin County Jail, half a minute after its last change. Two arrests are seeded for it, after the juvenile's: Tobias Crane (`10005`), sent, then booked ("In custody" and a
`BK-` number under "From other systems" within a minute of the start), and Roland Teague (`10006`), held back for want of a date of birth. The lines are in `/app/admin/interfaces/ledger`, which a visitor may open
(`interface.audit`). **An arrest you make for that jail is sent too, and adds a line.** For a jail that does not answer, set up a **County Jail (simulated)** connection of your own and store a signing secret that starts
with `no-answer-`; retire it afterwards.

**Public outputs (1.21):** the demo's Supervisor role holds `reports.public` and the restricted permissions agency-wide,
and the agency names Supervisor beside Command as a preparer (`Demo/DemoPublicOutputs.cs`), so a visitor prepares a media
blotter or a public table at `/app/reports/public`; the default separation refuses the issue to whoever prepared it, so a
second visitor issues it. A day or year long before the demo's records (2020) prints nothing and is never held, but a
year with a draft report in it is (statistics wait until a period's blotters have closed), and the e2e
`incident-create.spec.ts` leaves a draft dated at a time it varies from 2020 to 2024: a statistics test uses 2019.

**Each "Explore the live demo" click creates a separate visitor account** ("Demo Visitor NNNN", Supervisor and InvestigationsSupervisor,
claim `ar:demo-visitor`; see `Demo/DemoVisitorAccounts.cs`), so two `start()` calls are two different users
and locking works between them. `start({ role: 'patrol' })` or `start({ role: 'records' })` comes in as a patrol officer ("Demo
Officer NNNN") or a records clerk ("Demo Clerk NNNN"); the banner's "Switch role" changes it, and each role a visitor takes is one more
account of the hour's 120 (`Documents/specs/frontend-shell.md`, "As built: the demo's role"). The create limit (30 per hour) is per visitor; all visitors together are
capped at 600 per hour (only records made by demo accounts count). Signing in with the `demo@…` password form still uses the shared account.
For create-heavy testing start with `DEMO_CREATE_LIMIT=1000 scripts/run-local-demo.sh --fresh`.
For repeated or multi-user runs (an e2e spec with `--repeat-each`, several lock tests) also lift the cap on new
visitor accounts: `Demo__Visitors__MaxNewAccountsPerHour=0 DEMO_CREATE_LIMIT=1000 scripts/run-local-demo.sh --fresh`.
The demo makes at most 120 visitor accounts an hour; past that, every sign-in shares one account, so two "users" are
the same user and the lock tests fail. The script lifts the cap by itself when `CI` is set (the end-to-end job signs in
more visitors than that), unless the variable is given.

## Lessons learned (cloud sessions)

1. **No `dotnet` preinstalled, and the dot.net install script fails** (`builds.dotnet.microsoft.com` is blocked).
   `packages.microsoft.com` works: the script adds the Microsoft apt repo and installs `dotnet-sdk-10.0`.
   SDK 10.0.1xx satisfies `global.json` (`rollForward: latestFeature`). NuGet (`api.nuget.org`) is reachable.
2. **Run the published output, not `bin/Release`.** With `ASPNETCORE_ENVIRONMENT=Production`, running the
   build output makes `/_framework/blazor.server.js` return 500 (`FileNotFoundException` under
   `Modules.Records.UI/wwwroot/_framework`), so no page becomes interactive. `dotnet publish` fixes it.
3. **Don't wait on log lines.** Production logging is `Warning`, so the "Demo account ready" line never
   appears. Poll `GET /Account/Login` for 200 (the script does this).
4. **Every page carries a Content-Security-Policy** (`Middleware/SecurityHeadersMiddleware.cs`, issue #133).
   Bootstrap and Bootstrap Icons are self-hosted under `wwwroot/lib`, so pages render styled with no CDN.
   A console error starting `Refused to load` or `Refused to execute` is a real bug: something the
   policy doesn't allow, such as an inline `onclick="..."` or a script from a new host.
5. **Playwright:** Chromium is preinstalled and `require('playwright')` works anywhere. Don't run
   `playwright install`. Launch with `proxy: { server: process.env.HTTPS_PROXY, bypass: '127.0.0.1,localhost' }`.
6. **Blazor Server keeps a websocket open.** Don't use `waitUntil: 'networkidle'`; use `'load'` plus about 2 s.
7. **`fullPage` screenshots stop at the viewport** because the layout scrolls an inner container. Use a tall
   viewport (the helper defaults to 1440x2200) instead.
8. Page content is inside `<main id="main-content">`; the sidebar is `nav[aria-label="Primary"]`. Headings are
   `h1`/`h2`. After each navigation focus moves to the page's `h1`, and the first Tab stop on a fresh page
   is the "Skip to main content" link.
9. **Headless Chromium can't render PDFs**, so the Texas print page shows an empty iframe. Fetch the PDF
   instead (`page.request.get('/citations/10005/texas-pdf')`), save it, and render it with
   `pdftoppm -r 150 -png file.pdf out` (installed), then view the PNG.
10. **Process control:** unanchored `pkill -f Modules.Records.UI` or `pgrep -f "dotnet Modules.Records.UI.dll"`
    also match the Bash tool's own `bash -c '…'` wrapper (its command text contains the pattern) and kill your
    shell (exit 144). Use `scripts/run-local-demo.sh --stop`, or anchor the pattern:
    `pgrep -f '^dotnet Modules\.Records\.UI\.dll'`.
11. **Docker** is installed but the daemon isn't running. Start it with `dockerd &>/tmp/dockerd.log &` if needed.
    `docker build` of the repo's `Dockerfile` is an alternative to step 2, but it is slower.
12. Data persists in `/tmp/authority-demo/data` between runs. Use `--fresh` when a test needs pristine
    seed data, for example to get record numbers starting at 10000.

## Filing issues

Check the repository's issue list for an existing report before filing a new one.
