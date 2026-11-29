# UI for the demo: plan and session briefs (29 November 2026)

The owner may show the application to low-stakes stakeholders within days. This plan puts on screen
what the backend already does and polishes what people will see. It was reviewed by a fresh agent
before it was written down (13 findings, all taken). Model and effort per brief follow the
`next-steps` skill.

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
