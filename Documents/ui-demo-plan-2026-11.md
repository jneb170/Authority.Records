# UI for the demo: plan and session briefs (29 November 2026)

The owner may show the application to low-stakes stakeholders within days. This plan puts on screen
what the backend already does and polishes what people will see. It was reviewed by a fresh agent
before it was written down (13 findings, all taken). Model and effort per brief follow the
`next-steps` skill.

**Status (30 November, 04:00 UTC).** Every brief below is merged except K (docs housekeeping, running):
A #417, B #419, C #418, D #420, E #421, F #428, H #422, I #423, J #432, L #429, M #426, N #425, O #427,
P #424, Q #430, R #431, S #433, T #434. Also merged: #413 (court-order two-person rule), #414 (D1) and #416
(D3). Tonight's scheduled Nightly was cancelled by the owner; it runs by hand once K merges, then is
switched back on.

## Phases

**Phase 1 (for the showing; four sessions at once, merged one at a time by the conductor)**

| Brief | What | Model, effort | Review rounds (`ship` skill) |
|---|---|---|---|
| A | Demo walkthrough audit (no code) | Sonnet 5.5, `medium` | none (no code) |
| B | Prints and exports in React | Sonnet 5.5, `medium` | 1 |
| C | Mugshots on the React name page (display only) | Sonnet 5.5, `medium` | 1 |
| D | NIBRS work queue screen, with demo data | Opus 5.5, `xhigh` | up to 3 |

**Phase 2 (if time allows before the showing):** polish fixes from Brief A's list, one or two
sessions at a time, Sonnet 5.5 `medium` each; and, only if Brief A ranks it high, counts, recent
activity and the map on the React home page (a new read endpoint whose audit needs care: Opus 5.5
`xhigh`).

**After the showing** (hidden or on the classic pages until then): warrants API (1.16 PR 4) and
screens in a read slice then a write slice, and the active-warrant indications (PR 6), all Opus 5.5
`xhigh`; NIBRS segments in the React incident editor (`Documents/specs/web-incidents.md` PR 6), Opus
5.5 `xhigh`; name merge and duplicates in React, Opus 5.5 `xhigh`; supplement review in React (1.1 PR
6b), Opus 5.5 `high`; records release API, screens and pseudonyms in prints (1.19 PRs 4–6; PR 3b is
merged as #372 although the spec's checklist still shows it open), Opus 5.5 `xhigh`.

**Before the showing:** deploy a day early with **Actions → Build & Deploy (AWS Lightsail)** after the
last merge (a merge no longer deploys), and check its log ends with "Deploy check passed." A manual
deploy does not reset the demo data, so any demo seeding must work on an existing database. The demo
visitor is a Supervisor (`Modules.Records.UI/Demo/DemoUserDefaults.cs`): it holds `records.print`,
`records.export` and `nibrs.report`, so Phase 1 shows to it.

## Rules for every brief

1. Start from current `master`. Read `CLAUDE.md`, this brief, and the skills it names; use the `ship`
   skill. Your session names your branch.
2. One PR, only this brief's scope. Don't edit files another brief owns (listed under each brief)
   beyond the one-line registrations it says.
3. Push to a draft PR after each step to save work (a draft costs about a minute of CI). Run the local
   review rounds the `ship` skill sets for your diff, the full suite once, then take current `master`,
   mark the PR ready, wait for the `ready_for_review` runs, and send the conductor
   (`session_01NCKqUhRkRHSNfCwNso6U4M`, with `send_message`) one line: the PR number, the full head
   SHA, and anything the owner must decide. **The conductor merges.** Start nothing else.
4. If you stop for any reason, push first.

## Brief A: demo walkthrough audit

**Goal.** A ranked list of what a stakeholder would trip over in the first fifteen minutes, so Phase 2
fixes the right things. No code changes.

**Do.**
- Start the demo with `scripts/run-local-demo.sh --fresh` and drive it with Playwright (read the
  `run-demo` skill first).
- As the demo visitor, at desktop (1366×900) and phone (390×844) width, walk these flows in the React
  app (`/app/`), and note where each sends you to a classic page:
  - home;
  - incident list, an incident, a new incident;
  - an arrest, a citation, a case;
  - a name and a location;
  - property;
  - protection orders;
  - the review queues on home.
- Do the same for the classic home page and its navigation. Answer whether stakeholders should start
  in the React app or the classic pages, and how the jumps between them feel. Many navigation entries,
  such as Users and "Possible duplicate names", leave the React layout.
- Load the `design-skills:design-critique` skill for the method.

**Deliver.**
- `Documents/ui-demo-audit-2026-11.md` in a docs-only PR. It holds:
  - the recommended entry point, with a reason;
  - a table ranked by how likely a stakeholder is to hit each item and how bad it looks, with the
    page, what is wrong, the fix, its size (S/M) and the model and effort per `next-steps`;
  - an explicit yes or no on the home page counts, activity and map (Phase 2's optional item).
- Screenshots are for you; describe them in words.
- Send the conductor the PR number and the top five items.

**Owns:** `Documents/ui-demo-audit-2026-11.md` only.

## Brief B: prints and exports in React

**Goal.** Every print and export the API already offers is on its React screen.

**Missing today.** In React only incidents and cases have them (`IncidentScreen.tsx`,
`IncidentListScreen.tsx`, `CaseScreen.tsx`, `CaseListScreen.tsx`). The API also has, in
`Modules.Records.UI/Api/OutputApiEndpoints.cs`:
- `POST /arrests/{id}/report` (the arrest report print);
- `POST /arrests/export`, with an `ArrestExportRequest` body;
- `POST /citations/export`, with a `CitationExportRequest` body;
- `POST /names/export`;
- `POST /locations/export`.

**Do.**
- Add them to the arrest screen and to the arrest, citation, name and location list screens, reusing
  `web/src/components/DownloadButtons.tsx` as the incident and case screens do.
- Show each button only to holders of `records.print` or `records.export`, as the incident screens
  decide it. The server enforces both, including withholding juvenile records; the screen must not
  offer what the server refuses.
- Arrest and citation exports send their own request bodies, built from the list's current filters.
  Follow the `frontend-conventions` skill.
- Add Vitest tests for each button's visibility and request, and extend an e2e test if one covers
  these lists.

**Owns:** `web/src/features/{arrests,citations,locations}/*`, and the name **list** screen with its
API calls only (`web/src/features/names/NameListScreen.tsx`, and in `web/src/features/names/api.ts`
only what the export needs). Brief C owns the name page, so whichever of B and C merges second takes
master first.

## Brief C: mugshots on the React name page

**Goal.** The name page shows the person's photos, display only. It is the most visible thing the
React app lacks next to the classic page.

**Do.**
- On `web/src/features/names/NameScreen.tsx`, add a photo card: the primary mugshot large, the others
  as thumbnails, each with its date and description as the API gives them.
- Use the existing mugshot routes (`Modules.Records.UI/Api/MugshotApiEndpoints.cs`, and the
  `/mugshots/{id}` image endpoint) and their read permission. No upload, no set-primary, no unlink:
  those stay on the classic page, linked from the card.
- Images need alt text from the record (not "photo"). The card must work at phone width and pass the
  accessibility crawl.
- Update the file's header comment, which lists mugshots as classic-only.
- Add Vitest tests for the card: none, one, several, and no permission.
- If the demo names have no mugshots, say so in the PR. Seeding photos is not this brief.

**Owns:** `web/src/features/names/NameScreen.tsx` and new files beside it, plus in
`web/src/features/names/api.ts` only what the card needs. See Brief B about the names folder.

## Brief D: NIBRS work queue screen, with demo data

**Goal.** Roadmap 1.2 PR 9: the React NIBRS work queue (`Documents/specs/1.2-nibrs-completion.md`,
"PR 9" and the UI section), over `GET /api/v1/nibrs/queue` (`Modules.Records.UI/Api/NibrsApiEndpoints.cs`),
with enough demo data that it isn't empty.

**Do.**
- **The screen.** Its own `web/src/features/nibrs/routes.tsx`, and one line each in
  `web/src/router.tsx` and `web/src/layout/navigation.tsx`. Show it only to holders of
  `nibrs.report`, and only while the NIBRS module is on.
  - Each row comes from `GetNibrsWorkQueueQuery`'s DTO (`SourceKind`, `SourceId`,
    `SourceRecordNumber` and the rest). It links to its record's **classic** page (incident or
    arrest): the React incident page has no NIBRS section yet.
  - Agency settings come from `GET /api/v1/agency/settings`.
  - Add the route to `scripts/demo-browser/a11y.js`'s page list.
  - Follow the `frontend-conventions` and `nibrs-ucr-reporting` skills.
- **Demo data.** The queue lists only accepted reports that have changed since, or that need
  deleting. Today `Modules.Records.UI/Demo/DemoNibrs.cs` seeds arrestee fields only, and nothing
  creates a `NibrsReportState`.
  - Add an ensure step in the style of `DemoNibrs.EnsureSafelyAsync` and `DemoWarrants`. It gives a
    few demo incidents an accepted report state, has some of them changed since, and has one needing
    deletion.
  - It must be idempotent and work on an existing database: a manual deploy does not reset the
    demo, while the nightly reset reseeds it.
  - Read `CLAUDE.md`'s Deployment section on what a seed must keep working.
- **Tests.** Vitest for the screen (rows, empty state, no permission, the module off, the links), and
  an integration test that the ensure step is idempotent and fills the queue.

**Owns:** `web/src/features/nibrs/*`, `Modules.Records.UI/Demo/DemoNibrs.cs` (or a new demo file
beside it), the test files for both, and one line each in `web/src/router.tsx`,
`web/src/layout/navigation.tsx` and `scripts/demo-browser/a11y.js`.

## Phase 2 briefs (from the audit, `Documents/ui-demo-audit-2026-11.md` in #417, and a specialist review of the home page)

The specialist review, which drew on the records, investigations, analytics, permissions and UX
skills, found that the home page should show **the work waiting for the person signed in**, not
agency-wide counts, an agency activity feed or a pin map. Agency counts belong on an analytics page
with defined measures, and the map belongs there too, after the showing. The owner agreed.

## Brief E: the React home shows the work waiting, and the audit's small fixes (Sonnet 5.5, `medium`)

**Do.**
- **The home page** (`web/src/features/home/HomeScreen.tsx`):
  - Remove the three "on the classic home page for now" placeholder sections (counts, recent
    activity, the map), and their now-unused code.
  - Keep the area tiles and the report review queues.
  - Add a "Work waiting" block, shown only to holders of `case.read`, built from the existing
    `GET /api/v1/cases/counts` (`CaseQueueCountsDto`: mine, my tasks, my overdue tasks, overdue,
    unassigned, to screen, awaiting approval, returned requests, to file, stalled) and
    `GET /api/v1/cases/my-tasks` (with a real row limit).
  - Show each count as a link to its list, and hide a count of zero rather than showing a wall of
    zeros. The React cases screens already call these routes (`web/src/features/cases/api.ts`):
    reuse their queries.
  - Do **not** read the record lists (`/incidents`, `/arrests`, `/citations`) to make counts: each
    list read is audited as naming the records on its page (`Documents/specs/web-home.md`).
  - Update the file's header comment and `Documents/specs/web-home.md` to say the three sections
    were dropped from home by decision, and why (agency counts and the map go to a future analytics
    page).
- **Home's "New citation" card** goes to `/app/citations/new`. Check why it was left on the classic
  route first, and say so in the PR.
- **Sidebar** (`web/src/layout/navigation.tsx`): mark each entry that opens a classic page
  ("Possible duplicate names", "Picklist items", "Charges", "Test data", and any other `href` entry)
  with the external-link icon and a visually hidden "(classic view)". Brief D adds one line to this
  file: whichever merges second takes master first.
- **The arrest and citation screens:** their "Related records" links say they open the classic view.
- **Tests:** Vitest for the work block (each count, zero hidden, no `case.read`, the links), the card
  route and the sidebar markers. Also check whether `scripts/demo-browser/a11y.js` or the e2e tests
  assert on the removed sections, and update them.

**Owns:** `web/src/features/home/*`, `web/src/layout/navigation.tsx` (the markers; Brief D adds one
route line), and the "Related records" labels in `web/src/features/{arrests,citations}/` (Brief B
adds buttons there: whichever merges second takes master first). Also `Documents/specs/web-home.md`.

## Brief F: demo visitors land on the React app (Opus 5.5, `xhigh`; starts after Brief E merges)

**Do.**
- Make "Explore the live demo" sign a visitor in and land them on `/app/` instead of the classic
  home. Keep "Open the classic view" in the React sidebar.
- Find where the demo sign-in sets its return URL (the classic login and demo endpoints in
  `Modules.Records.UI`). Change only the demo visitor's landing:
  - a deep link with its own `returnUrl`, a classic page or a React route, still goes where it
    asked;
  - a normal sign-in by a real account is unchanged.
- It touches sign-in, so security-review it, and add tests for:
  - the demo landing;
  - a demo sign-in with a `returnUrl` (local only; no open redirect);
  - an ordinary account's landing, unchanged.
- Update the demo text that names the landing page, if any (the `run-demo` skill and
  `scripts/demo-browser/check-deploy.js`, which signs in as a visitor after each deploy; it must
  still pass).

**Owns:** the demo sign-in endpoint and its tests, and `scripts/demo-browser/check-deploy.js` and
`scripts/demo-browser/lib.js` if their expectations change.

## More Sonnet briefs (owner, 29 November: Sonnet sessions may run beyond four while they don't collide)

## Brief H: second audit, the write flows (Sonnet 5.5, `medium`; no code)

**Goal.** The first audit (`Documents/ui-demo-audit-2026-11.md`) walked reading only. Stakeholders
will try to *do* things. Find what they would trip over.

**Do.**
- Start the demo with `scripts/run-local-demo.sh --fresh` and read the `run-demo` skill first: it
  covers the per-visitor demo create quota and the accounts.
- As a demo visitor, at desktop and phone width, in the React app (`/app/`):
  - create an incident and save it;
  - Modify it and save;
  - add a person, a charge and property;
  - submit it for review;
  - create an arrest and a citation (one press);
  - correct an issued citation;
  - print an incident and a case report, and open the PDFs;
  - export an incident list and open the CSV;
  - open a case's steps.
- On the classic incident page, look at the NIBRS section as a supervisor would.
- Note validation messages, lock banners, error pages, slow steps, wording, and anything that loses
  typed input.

**Deliver.** `Documents/ui-demo-audit-writes-2026-11.md` in a docs-only PR, ranked as the first audit
is: page, what is wrong, the fix, size, model and effort per `next-steps`. Send the conductor the PR
number and the top five items.

**Owns:** that file only.

## Brief I: the classic home's mapped-events tile (Sonnet 5.5, `medium`)

**Goal.** The first audit saw "Mapped events 0, past 24 hours" on the classic home (its item 8),
which reads as an empty system.
- `Modules.Records.UI/Services/HomeService.cs` `GetDefaultMapWindowAsync` already picks the
  narrowest window with enough markers. So find out why the tile showed 0 for 24 hours.
- Candidates: the first render before the map state loads (`Modules.Records.UI/Pages/Index.razor`,
  `_mapWindowHours = 24` with `_mapMarkers` null), or the map being unavailable locally (no Google
  Maps key).

**Do.**
- Reproduce it on a fresh local demo and fix the cause in the smallest way. For example, don't show a
  count until the map state has loaded, and hide the tile when the map is unavailable.
- Don't change which records are counted or the window logic, unless that is the cause; say which in
  the PR.
- Add or extend a test in `Modules.Records.UI.Tests`.

**Owns:** `Modules.Records.UI/Pages/Index.razor`, `Modules.Records.UI/Services/HomeService.cs` and
their tests.

## Brief J: demo mugshots (Sonnet 5.5, `medium`; starts after Brief D merges)

**Goal.** The React name page's photo card (#418) shows its empty state on the demo, because no demo
name has a mugshot.

**Do.**
- Seed a few mugshots for demo names, through the existing mugshot storage and records
  (`Modules.Records.Application/Mugshots`, `Mugshots:StoragePath`).
- Images must be clearly synthetic: generated placeholder portraits, such as a silhouette with
  initials and a "DEMO" mark, never photos of real people. Generate them in code, or commit small
  generated PNGs.
- Do it as an ensure step beside the other demo seeds (`Modules.Records.UI/Demo/`, registered in
  `DemoDataset.cs` like `DemoNibrs.EnsureSafelyAsync`). It must be idempotent and work on an
  existing database and uploads volume: a manual deploy doesn't reset the demo, and the nightly
  reset moves uploads aside and reseeds.
- Add an integration test that it is idempotent and that the photos appear on those names.

**Owns:** a new demo seed file, its line in `DemoDataset.cs` (Brief D also adds one: take master
first), any image assets, and its test.

## Brief K: docs housekeeping (Sonnet 5.5, `medium`; last, after B, D, E, F merge)

Do these, without changing any code:
- Tick the spec checklists that merged work left stale: `Documents/specs/1.19-records-release.md`
  PR 3b (merged as #372), the four boxes in `Documents/specs/read-model-order-safety.md`, and
  anything else a merged PR completed (check `git log --merges` since 26 November against each
  spec's Progress list).
- Bring `Documents/rms-feature-roadmap.md`'s status lines up to date for the merges since then.
- Mark this plan's briefs done with their PR numbers.

**Owns:** `Documents/` Markdown only.

## Briefs from the write-flow audit (`Documents/ui-demo-audit-writes-2026-11.md`, #422)

Each brief names its audit items; read them there for the steps to reproduce.

## Brief L: incident page review and save (Sonnet 5.5, `medium`; audit items 2, 4, 5)

- **Save with an open inline "Add …" form** (person, property, narrative): don't drop typed input
  silently. Either keep the form open after Save, or ask "Discard the person you were adding?"
  before saving. Check Release the same way.
- **"Submit for review"** while the readiness panel already lists what is missing: disable it, with
  the reason next to it (keep the server check).
- **Approve:** name the form's confirm button "Confirm approval" and move focus to the form.
  Self-approval itself is a per-agency setting: don't change it.
- **Tests:** Vitest for each; extend the e2e test if one covers the flow.
- **Owns:** `web/src/features/incidents/IncidentScreen.tsx` and the review and inline-form
  components it uses.

## Brief M: empty creates and the citation correction (Sonnet 5.5, `medium`; audit items 3, 8)

- **New citation:** require a defendant before Create, as the arrest form requires an arrestee.
  Check what the server accepts; the screen must not offer less than the server allows for other
  flows.
- **New incident:** keep the draft, but the incident list (and nothing else) shows "No description
  yet" for an empty one.
- **Issued citation correction:** release the lock on Save, as the incident screen does. If the
  server keeps the lock for a reason, say "still editing" in the saved message instead. Don't add a
  correction reason: that is the owner's audit decision.
- **Tests:** Vitest for each.
- **Owns:** `web/src/features/citations/*` (Brief E edits a "Related records" label there: take
  master first) and the description cell in `web/src/features/incidents/IncidentListScreen.tsx`.

## Brief N: property search hint (Sonnet 5.5, `medium`; audit item 7)

- When "Find the item by" finds nothing, say which field was searched and offer the others, for
  example "No item with that serial number. Search by description instead?".
- **Tests:** Vitest.
- **Owns:** `web/src/features/property/*`.

## Brief O: the shared demo account in the assignee list (Sonnet 5.5, `medium`; audit item 10)

- `Modules.Records.Application/Cases/Queries/GetCaseAssignees/GetCaseAssigneesQuery.cs` already
  leaves out the per-visitor demo accounts. Leave out the shared demo sign-in account
  ("Demo User") the same way, using `Modules.Records.Application/Common/DemoUserMatching.cs`.
- Check the other assignee and user pickers for the same gap.
- Must not change who appears for a real agency: add a test that a real user with the same role
  still appears.
- **Owns:** that query, `DemoUserMatching.cs` if needed, and their tests.

## Brief P: property on the incident report print (Opus 5.5, `high`; audit item 1)

- The incident report PDF (1.7, `Documents/specs/1.7-prints-and-export.md`) has no property
  section. Add one: item, role (stolen, recovered, evidence…), serial, and value as recorded.
- Withhold what the print already withholds (juvenile, restricted, sealed: follow how the people
  section decides).
- Compare every section the incident screen shows against the print, and list any other gaps in the
  PR rather than fixing them.
- **Tests:** a print test with property, and one with property the reader may not see.
- **Owns:** the incident report print's composition and its tests.

## Brief Q: charge search puts statute charges first (Opus 5.5, `xhigh`; audit item 6)

- Searching "burglary" lists the generic "Burglary, Felony, degree per statute" first. Order the
  charges that carry a statute first, and label the generic ones "no statute".
- Don't change the catalog's data or which charges exist. Read the `texas-arrest-to-court` and
  `nibrs-ucr-reporting` skills on what a generic charge is for.
- **Tests:** ordering, and the label.
- **Owns:** the charge search query and the picker's label.

## Brief R: the demo ORI and the NIBRS error link (Opus 5.5, `xhigh`; audit item 9; after Brief D merges)

- **The demo agency's ORI** reads `TX0000000`. Seed a plausible, clearly fictional demo ORI through
  the ORI setting, in the ensure style; it must work on an existing database.
- **FBI error 601** on robbery 10004 ("Enter the arrest offense (DE 45)…"): link the message to the
  arrest that must be corrected.
- **Owns:** the demo seed for the ORI and the classic incident page's NIBRS error line.

## Owner decisions on the write-flow audit (30 November)

- Brief Q: start now. Brief R: after Brief D merges.
- Self-approval stays on for the demo agency (audit item 5). No change.
- A citation correction must give a reason, as a per-agency setting whose default is "required"
  (audit item 8): Brief S.

## Brief S: a reason for every citation correction, as a setting (Opus 5.5, `xhigh`; after Brief M merges)

**Goal.** Correcting an issued citation asks for no reason today, unlike changing an approved
incident (an amendment with a reason). The owner wants a reason required by default, with an agency
able to switch it off.

**Do.**
- **The setting.** Add it the way `CLAUDE.md`'s "Configurable, with defaults" says: a key in
  `ConfigurationKeys`, declared once in `SettingsCatalog`, read through `AgencySettings`. For
  example `CitationCorrectionReasonRequired`, a boolean, default `true`. Decide whether changing it
  needs more than `admin.config` (compare `SealedWarrantNotice` and `CourtOrderConfirmation`), and
  say why in the PR.
- **The rule on the server.** When the setting is on, the correction command (find it under
  `Modules.Records.Application/Citations`, "Correct issued citation") refuses a correction without
  a reason, through its FluentValidation validator, not in the handler or the screens.
  - The reason is stored and shown in the citation's history.
  - It reaches the audit row the way an incident amendment's reason does: read the 1.4 audit rules
    in `ARCHITECTURE.md`'s "Access audit"; free text carries the right `AuditRedact` mask.
  - A migration, if one is needed, adds a column and touches no existing row.
- **The screens.**
  - The React correction (`web/src/features/citations/`, after Brief M's change to its save and
    lock) asks for the reason when the setting is on, and shows the server's 400 on the field.
  - The classic page's correction does the same.
  - The OpenAPI snapshot and the web types are regenerated if the contract changes.
- **Tests:** the setting's default and range; the validator on and off; the reason in the history
  and the audit; both screens.
- **Ship:** this touches audit, so it gets up to three review rounds and `security-review`.

**Owns:** the correction command, its validator and DTOs, the setting, the citation history display,
and the correction parts of both citation screens.

## After the showing: reports come first (owner, 30 November)

Reports, and building custom reports, are a large concern for many agencies, so the owner put them
first after the showing, in this order:

1. **Print sections as exclusions (option 3 of the Property question on #424).**
   - Today an agency's "Incident report sections" setting (likewise the arrest and case report
     settings, `ConfigurationKeys.*PrintSections`, `SettingsCatalog`) stores the sections it
     *kept*. So a section added later, such as Property (#424), never reaches an agency that saved
     its own list.
   - Change the stored value to the sections an agency *turned off*, so new sections appear for
     everyone by default. Migrate the stored lists to the new meaning, keeping what each agency
     prints today, and audit each change.
   - A "Configurable, with defaults" setting change that touches existing data: Opus 5.5, `xhigh`.
2. **Plan reports: standard reports (roadmap 1.21) and a custom report builder.**
   - 1.21's standard set: a daily activity and media blotter, offenses by period and area, arrests
     by charge, citations by officer, case workload and aging, clearance rates. Every number drills
     down to its records and states its counting rule.
   - The home page's agency-wide counts and activity map belong on this analytics page, with
     defined measures (the specialist review of 29 November).
   - A **custom report builder**: agencies choosing fields, filters, grouping and output. It is not
     on the roadmap yet, so the planning step adds it.
   - **The planning step** writes the specification first, covering:
     - who may build, run and share a report;
     - how each run is audited (it reads records in bulk);
     - restricted, juvenile and sealed records;
     - small-number rules for anything published;
     - counting definitions, per the `police-analytics` skill;
     - print and export through 1.7's pipeline.
   - It touches access control and audit, so: Opus 5.5, `xhigh`, for the plan and the first slice.

## Brief T: generic DPS charges show "no statute", not "X CLASS C" (Sonnet 5.5, `medium`)

**Goal.** After #430 (Brief Q), the charge picker marks generic DPS Class C charges "no statute". But
once one is chosen, a record's charge list (incident, arrest, citation; React and classic) and its
prints still show the raw "X CLASS C" where the statute would be.

**Do.**
- Wherever a charge's statute is displayed, show "no statute" (as the picker does) for a generic code.
- Decide it once, on the server: `Modules.Records.Application/Charges/ChargeStatutes.cs` already says
  whether a statute is real, and `DpsGenericStatuteCode` is "X". Expose that to the DTOs the screens
  read, rather than checking for "X" in the browser.
- Don't change stored data, the DPS import, the citation's printed statute rules
  (`CitationChargeStatutes`), or NIBRS codes. A print that must show the DPS code as-is for a state
  form stays as it is: list any such place in the PR instead of changing it.
- If the API contract changes, regenerate the OpenAPI snapshot and the web types.
- **Tests:** a generic charge on each record type shows "no statute"; a statute charge is unchanged.

**Owns:** the charge display in `web/src/` (charge rows and the picker's shared code), the classic
pages' charge rows, the charge DTO fields that carry the statute, and their tests. Brief S is changing
the citation correction: if you touch `web/src/features/citations/`, take master before marking
ready.
