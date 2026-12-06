# Before the showing on Wednesday 9 December: plan and session briefs (30 November 2026)

The showing moved to Friday 4 December, then to Tuesday 8 December, and then to Wednesday 9 December. Everything in `Documents/ui-demo-plan-2026-11.md` has merged and was
deployed on 30 November at 04:17 UTC. This plan uses the extra days.

**Status (30 November, 20:30 UTC).** Every brief has merged: U #439, V #440, W #441 (the owner's
rulings are recorded in `Documents/specs/1.21-reports.md`), X #438 and Y #437. They deploy with the
Nightly run at 09:07 UTC on 1 December.

**How it runs.**
- At most two Opus sessions run at once, so the owner can watch token use. Sonnet sessions may run up
  to five at once.
- The conductor (`session_01NCKqUhRkRHSNfCwNso6U4M`) merges, one PR at a time.
- **Code freeze is the end of Monday 7 December (midnight UTC).** The Nightly run deploys at
  09:07 UTC on Tuesday 8 December, and a dress rehearsal follows on the live site. A PR that misses the freeze
  waits on its branch until after the showing.

| Brief | What | Model, effort | Starts |
|---|---|---|---|
| U | "My recent work" on the React home page | Opus 5.5, `xhigh` | now |
| V | Print sections stored as exclusions | Opus 5.5, `xhigh` | now |
| W | Plan reports: standard reports and a custom report builder (spec only) | Opus 5.5, `xhigh` | when U or V finishes |
| X | The shared demo account off the unit rosters | Sonnet 5.5, `medium` | now |
| Y | NIBRS queue polish: whole-row links, and the menu entry only for record readers | Sonnet 5.5, `medium` | now |

## Rules for every brief

These are as in `Documents/ui-demo-plan-2026-11.md`:
1. **Start right.** Begin from current `master`, read `CLAUDE.md` and the skills the brief names, and
   use the `ship` skill. Your session names your branch.
2. **Stay in scope.** One PR, only this brief, and touch other briefs' files only as the brief says.
3. **Save as you go.** Push to a draft PR after each step; drafts cost about a minute of CI. Run the
   review rounds the `ship` skill sets for your diff, and the full suite once.
4. **Finish.** Take current `master`, mark the PR ready, and wait for the `ready_for_review` runs.
   Then send the conductor one line with `send_message`: the PR number, the full head SHA, and
   anything the owner must decide. **The conductor merges.** Start nothing else. Under `lean`
   (`Documents/conductor-runs.md`), send that line as soon as the PR is ready and end your turn; the
   conductor watches CI and messages you only if it fails.
5. **Never lose work.** If you stop for any reason, push first.

## Brief U: "My recent work" on the React home page (Opus 5.5, `xhigh`)

**Goal.** The home page should show the person signed in their own unfinished and recent work. On
29 November a specialist review dropped the agency-wide activity feed from home in favour of this:
`Documents/specs/web-home.md`, and `Documents/ui-demo-plan-2026-11.md` under "Phase 2 briefs".

**Do.**
- **A new read under `/api/v1`**, for example `GET /api/v1/me/recent-work`, following the
  `http-api-conventions` skill. The user and agency come from the principal only. It returns:
  - **my drafts:** incidents, arrests and citations I started that are still drafts, plus reports
    returned to me;
  - **my recent records:** the last few records I created or changed, and nothing about colleagues.
    The existing `GetRecentActivityQuery`
    (`Modules.Records.Application/Common/Queries/GetRecentActivity/`) falls back to the agency's
    latest records when the user has none; this read must never do that.
- **Its audit.** It is audited as a list (`IAuditSubject` items). It returns exactly the rows the
  page shows, with a real row limit (for example 10 a section), so the audit names only what the user
  saw. Read "Access audit" in `ARCHITECTURE.md`.
- **Permissions.** Each record type appears only to holders of its read permission. Record
  restrictions (juvenile, sensitive, sealed; `RecordAccess`) apply as they do on the lists.
- **The React home** (`web/src/features/home/`): a "My recent work" block, each row linking to its
  record, with an empty state. Keep the "Work waiting" block. Update `Documents/specs/web-home.md`.
- **Tests:**
  - API tests: what each permission sees; a restricted record is left out; no fallback to colleagues'
    records; the audit row names exactly the returned records.
  - Vitest for the block.
- It's a new audited read, so it gets up to three review rounds and `security-review`.

**Owns:** the new query, endpoint and contracts, the OpenAPI snapshot and web types, and
`web/src/features/home/`.

## Brief V: print sections stored as exclusions (Opus 5.5, `xhigh`)

**Goal.** The owner chose option 3 on #424.
- **Today.** An agency's "Incident report sections" setting (and the arrest and case ones:
  `ConfigurationKeys.IncidentPrintSections`, `ArrestPrintSections`, `CasePrintSections`; declared by
  `PrintSectionsSetting` in `Modules.Records.Application/Configurations/Settings/SettingsCatalog.cs`)
  stores the sections it *kept*. So a section added later, such as Property (#424), never reaches an
  agency that saved its own list.
- **Wanted.** Store the sections an agency *turned off*. New sections then reach everyone by default.

**Do.**
- **Change what is stored**, following `CLAUDE.md`'s "Configurable, with defaults". A new key per
  report (for example `IncidentPrintSectionsOff`) is clearer than changing the meaning of the old
  one. Decide, and say why in the PR.
- **The screens don't change.** The settings screens (classic and React) still show "sections to
  print" as ticks; only the storage inverts.
- **Migrate the stored lists** with a data step: excluded = every section known before #424, minus
  the sections the agency kept.
  - Count Property as new, so it reaches agencies with saved lists. That is the owner's intent.
  - Write an audit row for each agency changed, as `RestrictedJuvenileGrant` does for roles.
  - It must be safe to run twice, a fresh database writes nothing, and the previous image must still
    run after it: if it reads the old key and finds none, it falls back to the default, which is
    acceptable.
- **Read the rules first.** Read `.claude/skills/production-operations/references/runbook.md`,
  "Migrations". A migration that changes stored data is the owner's to approve, and the owner
  approved this one.
- **Tests:**
  - the migration on stored lists (kept to excluded, Property included);
  - idempotence, and a fresh database;
  - prints with a saved exclusion;
  - the settings screens.
- It changes stored settings data, so: up to three review rounds and `security-review`.

**Owns:** the print-section settings, their reading in the print composition, the migration and data
step, and the settings screens' print-section field.

## Brief W: plan reports (Opus 5.5, `xhigh`; specification only)

**Goal.** Reports, and building custom reports, are a large concern for agencies, and the owner put
them first after the showing. This brief writes the plan; nothing is built yet.

**Do.**
- **Write `Documents/specs/1.21-reports.md`**, following the other specs in `Documents/specs/`
  (decisions numbered, open questions, a Progress list of PRs with model and effort per the
  `next-steps` skill). Cover:
  - **Standard reports (roadmap 1.21):** the daily activity and media blotter, offenses by period
    and area, arrests by charge, citations by officer, case workload and aging, and clearance rates.
    Every number drills down to its records and states its counting rule (the `police-analytics`
    skill).
  - **An analytics page** holding the agency-wide counts and the activity map that left the home
    page, with defined measures, and hundred-block masking and small-number rules for anything
    shown outside the agency.
  - **A custom report builder:** fields, filters, grouping, sorting, saved reports, sharing, and
    output to screen, print and CSV through 1.7's pipeline.
  - **Who may build, run and share a report.** Permissions and record restrictions (juvenile,
    sensitive, sealed); read the `agency-structure-and-permissions` skill.
  - **How each run is audited:** it reads records in bulk.
  - **Performance and limits:** row caps, timeouts, and read models versus queries.
  - **Texas first, any state** (`StateProfile`).
- **Add a roadmap item** for the custom report builder to `Documents/rms-feature-roadmap.md`, and
  update 1.21's status line.
- **Review.** Have a fresh agent attack the spec, as the repo's specs have been, and record the
  findings and what changed.
- One docs PR.

**Owns:** the new spec and the roadmap lines for 1.21 and the new item.

## Brief X: the shared demo account off the unit rosters (Sonnet 5.5, `medium`)

**Goal.** #427 left the shared "Demo User" sign-in account out of the case assignee list. The unit
personnel and members lists (`Shared.Infrastructure/Identity/UserDirectory.cs`,
`Modules.Records.Application/Abstractions/IUserDirectory.cs`) still show it.

**Do.**
- Leave it out of those lists the same way, using `DemoUserMatching` as #427 did.
- Add a test that a real user with the same role still appears.

**Owns:** `UserDirectory` and its tests.

## Brief Y: NIBRS queue polish (Sonnet 5.5, `medium`)

**Goal.** Two follow-ups Brief D (#420) declined:
1. **Whole-row links.** Make each queue row link to its record's classic page; the router bridge is
   in `web/src/main.tsx`.
2. **The menu entry.** Show the NIBRS queue only to holders of `nibrs.report` who can also read at
   least one of incidents, arrests and citations. `NavEntry` needs an any-of or all-of permission
   rule (`web/src/layout/navigation.tsx`).

**Do.** Vitest for both. Keep the keyboard behaviour accessible: one tab stop per row, and the row
link's name says where it goes.

**Owns:** `web/src/features/nibrs/*`, `web/src/main.tsx`'s bridge, and the `NavEntry` permission
rule. Brief U edits only `web/src/features/home/`.

## Owner decisions on "My recent work" (#439), 30 November

- **A returned report shows in both places**, under "Returned to me" and under "My drafts". Keep
  both. No change.
- **A record the user recently changed stays in their "recently changed",** even after a colleague
  changes it later: Brief Z.

## Brief Z: "recently changed" keeps what I changed (Opus 5.5, `xhigh`)

**Goal.** "My recent work" (#439, `GET /api/v1/me/recent-work`) lists the records the user recently
created or changed by each record's own stamps: who created it, and who made its last change. So a
record drops out of the user's list as soon as a colleague changes it after them. The owner wants it
to stay: if I changed it recently, it is in my recently changed, whoever changed it since.

**Do.**
- **Find the source.** Read #439's PR body and code first. Incidents already keep a per-user change
  history; arrests, citations and the other types on the list don't. Pick the source and say why in
  the PR. Two candidates:
  - **A small per-user "recent changes" store** (user, agency, record type, record id, when),
    written when a command saves a change. One row per user and record, updated in place, and
    pruned to a bounded number per user.
  - **The audit trail's change rows.** Weigh what reading the audit trail for a home page means for
    audit (`ARCHITECTURE.md`, "Access audit"), and its cost.
- **Keep #439's rules unchanged:**
  - the user and agency come from the principal;
  - a record type shows only to holders of its read permission;
  - restrictions apply, as on the lists;
  - the rows shown are exactly the rows the audit names;
  - nothing about a colleague appears: show only that I changed it and when, never who changed it
    after me.
- **Migrations.** A new table is additive, and it starts empty. Say what the list shows for changes
  made before this ships; backfill only if it is cheap and safe, and if you do, it is a data step the
  owner must approve, so stop and ask.
- **Tests:**
  - a record I changed stays after a colleague's change, for each record type;
  - a record I only viewed is never listed;
  - restrictions and permissions;
  - the audit names exactly the returned rows;
  - pruning.
- **Review.** It is an audited read with stored data: up to three review rounds and
  `security-review`.
- **Timing.** Code freeze is the end of Monday 7 December (midnight UTC). If it can't be merged by then, push it as a draft
  and say so: it waits until after the showing.

**Owns:** the recent-work query and its source, any new table and migration, and their tests.
`web/src/features/home/` only if the response shape changes.

## Brief DS: a demo script for the showing (Sonnet 5.5, `medium`; docs only)

**Goal.** A walkthrough the owner can follow at the showing: what to open, what to click, what to say, and
what to steer around. It covers what is live after the Nightly deploy at 09:07 UTC on Tuesday
1 December.

**Do.**
- **Find what is on master.** Read `Documents/ui-demo-plan-2026-11.md`, this file, and the two audits
  (`Documents/ui-demo-audit-2026-11.md`, `Documents/ui-demo-audit-writes-2026-11.md`).
- **Walk it on a fresh local demo** (`scripts/run-local-demo.sh --fresh`; read the `run-demo` skill
  first, which covers the visitor create quota) at desktop width as a demo visitor. Note the record
  numbers to open: demo seeds are stable after the nightly reset.
- **Write `Documents/demo-script-2026-12.md`**, about 15 minutes in short numbered steps, each with
  what to click and one line on why it matters to an agency:
  - **Start:** "Explore the live demo" lands on the React app; the home page shows "Work waiting"
    and "My recent work".
  - **An incident:** people, property and narrative; the print with property; submit for review;
    approve.
  - **Names:** a name with photos (marked "DEMO").
  - **A citation:** create one with a defendant; correct an issued citation, with its required
    reason.
  - **Reports:** an arrest report print; the CSV exports.
  - **NIBRS:** the queue, a row leading to its record, and the ORI `TXDEMO000`.
  - **Cases:** a case's work log and tasks.
  - **Avoid:** what to steer around. These are the classic-only pages (marked in the sidebar),
    warrants (hidden), and anything the audits left open.
  - **Before you start:** a Q&A cheat sheet of five likely questions, with honest answers, and a
    checklist: the demo was reset last night, sign in fresh, the browser at 100%.
- Facts only from what you saw. Don't promise unbuilt features: name them as "on the roadmap" only
  where `Documents/rms-feature-roadmap.md` says so.

**Owns:** `Documents/demo-script-2026-12.md` only. One docs PR.

## Brief SC: close out the sprint's paperwork (Sonnet 5.5, `medium`; docs only)

**Goal.** The sprint of 26–27 November is over: the owner has run every session since by hand.
Close it out on paper.

**Do.**
- **`CLAUDE.md`.** Remove the "Sprint paused since 2026-11-27 06:30 UTC" section. Keep its two
  standing rules by moving them to "Key conventions" in a line or two:
  - new modules get React screens only;
  - the rules the tracks agreed in `Documents/sprint-2026-11.md`'s later sections still describe the
    code.
- **`Documents/sprint-2026-11-state.md`.** Add a short "Closed (30 November 2026)" section:
  - what happened after the pause (the Fable run, the efficiency plan, the UI demo and demo prep
    runs), each with its plan file;
  - which drafts stay parked: #411 (legacy import, slice 1) and its "Resume here".
- **The sprint rule book's banner** (`Documents/sprint-2026-11.md`): say the sprint is closed, and
  point to the state file.
- **PR #368** ("QA: where to resume after the sprint pause", a draft).
  - Read it first. If anything in it is still true and not recorded elsewhere, copy it into the
    state file's Closed section.
  - Then close #368 with one comment saying where its content went, ending with the footer your
    session's instructions give:
    `gh api -X PATCH repos/jneb170/Authority.Records/pulls/368 -f state=closed`, and post the
    comment through `gh api repos/jneb170/Authority.Records/issues/368/comments`.
- **Don't touch:** code, workflows, or #411.

**Owns:** `CLAUDE.md`'s sprint section and its conventions lines, `Documents/sprint-2026-11-state.md`,
`Documents/sprint-2026-11.md`'s banner, and PR #368. One docs PR.

## The big items (from 1 December)

The showing moved to Tuesday 8 December (then to Wednesday 9 December), so the owner started the next large items once DS and SC
merged. Two tracks run side by side, each one PR at a time, and each takes the lock on one Opus
session (the limit of two still holds, so the second track starts when Z merges):

| Track | Spec | Order | Model, effort |
|---|---|---|---|
| R: reports and the custom report builder (1.21, 1.28) | `Documents/specs/1.21-reports.md` | PR 2, 3, 4, then 5 and 7, 6, 8, 9, 10 | each PR's line in the spec's Progress list |
| WA: warrants (1.16) | `Documents/specs/1.16-warrants.md` | PR 4 (API), 5 (React screens), 6 (where an officer meets the person) | Opus 5.5: PR 4 and 6 `xhigh`, PR 5 `high` |

- **Where they touch.** Both tracks change the OpenAPI snapshot (R PR 4 on, WA PR 4) and the
  navigation (R PR 6, WA PR 5). The conductor merges one at a time; the later PR takes current
  `master` and regenerates the snapshot, never hand-merging it.
- **Before the showing.** What merges by the freeze deploys on Tuesday 8 December. Warrants stays switched off for
  the demo (`DemoModules.WithoutScreens`) until WA PR 5 merges with its screens; that PR switches it on
  only if it lands before the freeze, and DS's script then gains a warrants step. Reports PRs 2 to 5
  change nothing a visitor sees.

## Brief R: the next reports PR (Opus 5.5, `xhigh` unless the spec's line says `high`)

- **Do** the first unticked PR in the Progress list of `Documents/specs/1.21-reports.md`, exactly as
  its line and the sections it cites say. Read the skills its sections name (`police-analytics`,
  `agency-structure-and-permissions`, `http-api-conventions`, `frontend-conventions` for screens).
- **Tick** its line in the same PR, and record anything the spec got wrong under its Review section.
- The owner's rulings at the end of the spec stand: Q2 and Q6 are per-agency settings, built in the PR
  that first needs them.
- **PR 4 only, the owner's approval (1 December).** Add a one-time data step that gives edited roles
  the permissions added since roles became editable, so that an agency whose Admin role was edited can
  still give every default role and reset its users' sign-in. Its pattern is
  `RestrictedJuvenileGrant`. It covers the Admin role (`reports.run` and the other permissions
  missing from an edited list that its default holds) and the Command role (`reports.public`). It
  adds only what the role's default holds and never removes a permission. It is idempotent, and it
  records an audit row. This is the step the spec's Review recommends (PR 2, point 9) and that #448
  left open on `RolePermissions.cs`. It overrides D28 for this one step.
- **Owns:** what that line lists. One PR.

## Brief WA: the next warrants PR (Opus 5.5; `xhigh` for PRs 4 and 6, `high` for PR 5)

- **Do** the first unticked PR in the Progress list of `Documents/specs/1.16-warrants.md`. Read
  `ncic-cjis`, `texas-arrest-to-court`, `rms-data-entry`, and `http-api-conventions` (PR 4) or
  `frontend-conventions` (PRs 5 and 6).
- **PR 5 only:** switch warrants on for the demo agency (take it out of `DemoModules.WithoutScreens`)
  and check its demo data on a local demo, but only if the PR can merge before the freeze. Otherwise
  leave the switch for a one-line PR after the showing.
- **PRs 4 and 6** decide who can see what: run `security-review` and a second reviewer briefed only
  on who can see and do what, and on what is audited, as the spec says.
- **Tick** its line in the same PR. **Owns:** what that line lists. One PR.

## Handoff (1 December, 02:15 UTC)

The owner is moving this work to a Claude project. This conductor starts no new sessions. It sees
the two running ones through to merge, then stops. A new conductor picks up from here.

**Merged since the plan above:** DS #445, SC #443 (#368 closed), Z #446, reports PR 2 #448 (its eight
declined review threads resolved by the owner), and the plan updates #444, #447 and #452.

**Running when this was written** (the old conductor merges both):

| Session | Work | Model |
|---|---|---|
| `session_01NCKqUhvck8KEbqyha6rv8V` | Reports 1.21 PR 3: fact projections | Opus 5.5, `xhigh` |
| `session_01NCKqUigQjz9torV1Ug91ZD` | Warrants 1.16 PR 4: the HTTP API | Opus 5.5, `xhigh` |

Check `gh api 'repos/jneb170/Authority.Records/pulls?state=open'` and each spec's Progress list.
A merged PR ticks its own line there.

**Next, in order:**
1. **Warrants PR 5,** the React screens (Brief WA, Opus 5.5 `high`). It switches warrants on for the
   demo only if it can merge before the freeze. It is the one big item that could be shown on
   Wednesday.
2. **Reports PR 4** (Brief R, Opus 5.5 `xhigh`), with the role data step the owner approved on
   1 December (Brief R, "PR 4 only"). It also switches the Reports module off for the demo until
   PR 6's screens (the spec's Review, PR 2 point 8).
3. Then each track's next unticked line.

**Rules that still hold:**
- **Opus limit:** at most two Opus sessions at once.
- **Usage:** the owner's seven-day usage was at the warning level on 30 November and resets at
  05:00 UTC on Sunday 6 December.
- **Freeze:** code freeze at the end of Monday 7 December (midnight UTC). The Nightly run deploys at
  09:07 UTC on Tuesday 8 December, and the dress rehearsal follows. The showing is Wednesday
  9 December.
- **The day before the showing:** walk `Documents/demo-script-2026-12.md` on the live site after the
  reset, and add a warrants step if PR 5 landed.
- **Merging:**
  - Push first, then mark ready separately. Otherwise a duplicate run is cancelled, and the
    ruleset reads it as failing. If a merge is refused for a cancelled check, re-run that run once.
  - Merge one PR at a time, only when it is green on a head holding master, or when the newer
    master commits share no files with it.
  - Never resolve a declined review thread without the owner.

## Overnight, 1 December: the Nightly run and Sonnet work

The owner asked at 03:05 UTC for two things.
- **The Nightly run is off for the night of 1 December.** It was disabled by hand in Actions, so
  nothing deploys at 09:07 UTC. The owner re-enables it, or deploys by hand, at their check-in.
- **Sonnet sessions may run as many as are needed,** beside the two Opus tracks. Each is front end
  only, over endpoints that already exist. None changes `/api/v1`, the OpenAPI snapshot, permissions,
  audit or migrations, so none collides with the Opus tracks.

## Brief DL: driver's licence scan in the React app (Sonnet 5.5, `medium`; roadmap 2.1)

- **Goal.** The classic new-name page prefills a new name from a scanned driver's licence (#202). The
  HTTP API already serves it: `POST /api/v1/names/licence-scan`, and the call beside it that adds the
  card's address to a name. The React app doesn't use either yet.
- **Do.**
  - On the React new-name screen, add a "Scan licence" action. It takes the scanner's text (a
    keyboard-wedge scanner types into a focused field) and fills the form from the answer. It shows
    the error the server returns when a card can't be read.
  - Where the classic page offers to add the card's address, do the same with the existing call. Its
    permission needs come from the server's problem details, as `frontend-conventions` says.
  - Read `frontend-conventions`, `rms-data-entry` and `rms-interfaces` (the AAMVA barcode section).
    Look at how the classic page does it (`Modules.Records.UI`, #202).
  - Tests: Vitest for the screen, an e2e test if the route has one, and the axe crawl.
  - Use a made-up card for every test; never a real person's data.
- **Owns:** `web/src/features/names/` and its tests. Leave `/api/v1` and the snapshot unchanged. If the
  API is missing something, stop and tell the conductor.

## Brief CP: command palette and jump to record (Sonnet 5.5, `medium`; roadmap 2.5)

- **Goal.** A keyboard-first user opens any record by its number, or jumps to a screen, without the
  mouse.
- **Do.**
  - Add a command palette to the React app: Ctrl+K, and Cmd+K on a Mac. It's a React Aria dialog
    with a combobox.
  - **Jump to a screen:** the entries come from the navigation the user already sees, so it never
    offers a screen the sidebar hides.
  - **Open a record by number:** use the existing by-number routes, such as
    `/app/incidents/by-number/{n}`, for the record types that have one. Add no new endpoint. A type
    without one isn't offered.
  - Don't clash with the existing hotkeys, and list the new one wherever the app lists shortcuts.
  - Read `frontend-conventions`, in particular keyboard shortcuts and the accessibility rules.
  - Tests: Vitest, one e2e test, and the axe crawl.
- **Owns:** the app shell's palette component and its tests, the shortcut list, and the roadmap 2.5
  status line. Leave `/api/v1` and the snapshot unchanged. It touches the app shell, which the warrants
  screens (WA PR 5) also change. The conductor merges them one at a time, and whichever merges second
  takes current master.

## Owner decisions (1 December, 15:30 UTC)

**Kept as built:**
- a warrant's lock-takeover reason is withheld from the audit trail only on sealed warrants (#449);
- the daily activity PDF shows juvenile rows, marked JUVENILE, to readers who may see them, while the CSV withholds them (#466, D15/D32);
- the role data step never re-grants a permission the audit trail shows an agency removed (#461);
- `reports.officer` is not added to edited roles (#461). This belongs in the release notes.
- For custom reports (#471):
  - an unsaved definition needs `reports.build`, while a shared saved report runs on `reports.run`;
  - code groups hold NIBRS or DPS codes only;
  - the arrestee age band needs `restricted.juvenile`;
  - a shared report uses its author's code groups.

**To fix:** a sharee without `reports.officer` can read a shared definition's officer and investigator filter values (#471). This goes in Brief F1.

**Kept as built (19:50 UTC):** the audit log keeps a shared report's officer and investigator filter values (#480, spec 1.21 Review item 14). Audit readers see exactly what was asked, even without `reports.officer`.

**Also decided:** the declined review threads on #449, #451, #462, #466, #469 and #472 are resolved, and #455 is closed.

**Deploy:** once #472 merges, the conductor runs "Build & Deploy (AWS Lightsail)" by hand, then "Demo reset". The Nightly run stays off.

## Brief F1: access and audit fixes (Opus 5.5, `xhigh`)

One PR, with security-review and a second reviewer briefed only on who can see what and what is audited.

1. **The sealed-warrant count (#469's follow-up).** `GET /api/v1/names/{id}/warrants` sends one restricted item per sealed warrant, so a reader who may not see sealed warrants can count them in the JSON.
   - Send at most one "restricted" marker, or none, as the spec's sealing rules allow, so no count leaks.
   - An empty answer must not add a View of the name.
   - Holders of `warrant.confidential` get a sealed flag on `WarrantOnNameDto`.
   - Check the React profile section and the arrest warning still read correctly.
2. **Duplicate audit rows.** `NameProtectionOrders.razor` (1.18) loads twice under prerender, so each classic name view writes two Search audit rows. Fix it with `RendererInfo.IsInteractive`, as #469 did for its line, and test that one view writes one row.
3. **Officer filter values on a shared report.** A sharee without `reports.officer` reads a shared definition's officer and investigator filter values (#471). Hide or mask them for such a reader, both in the definition read and in the report's caption.

## Brief F2: protection-order fixes (Opus 5.5, `xhigh`)

One PR, with security-review.

1. **Links to hidden records.** `PUT /api/v1/protection-orders/{id}/links` can clear a link to a record the writer may not read, or to a deleted one. Keep such links unless they are named, as #449 fixed for warrants.
2. **The new order's id.** `POST /api/v1/protection-orders` documents its 201 as `CreatedRecordResponse`, so the React types lack the new order's id. Correct the contract, regenerate the snapshot and types, and update the React create flow if it works around the missing id.

## Brief F3: protection-order page keeps typed corrections (Sonnet 5.5, `medium`; front end only)

A failed background re-read unmounts the React protection-order editor and loses what was typed. #462 fixed the same pattern for warrants. Fix it the same way, with a test that fails without the fix.
