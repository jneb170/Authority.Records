# Sprint state (conductor's working file)

Kept by the conductor session on the branch `claude/brave-mendel-9hx8v7`, which holds the
current copy. The copy on `master` is only as recent as that branch's last merged PR. After a context compaction, the conductor re-reads this file and
`Documents/sprint-2026-11.md`, then lists its child sessions (`list_sessions` with
`children: true`) to refresh the Sessions table.

## Conductor's hourly check

1. Read notifications and messages from track sessions; update the tables below. Do not
   read a child's events with `list_events` and `kinds: ["result"]`: each result is tens
   of thousands of characters. Use `list_sessions` summaries, the PR list, and messages.
2. `list_sessions` with `children: true`. For each track: working, idle with work left
   (send it a message to continue), finished (start the track's next item in a fresh
   session, archive the old one), or stopped (resolve or log for the owner).
3. `Build & Test` on `master`: if red, tell every track to hold merges and get it fixed
   first.
4. At a checkpoint time (21:30, 03:30, 09:30, 15:30 UTC): run `deploy.yml` on `master` by
   hand, confirm the visitor check passed, add "what's new and where to click" to the
   status page.
5. Update the status page and push this file.
6. After 2026-11-28 17:30 UTC start no new items. At 23:30 begin the close-down in the
   rule book.

## Sessions

| Track | Item | Session | Branch | Model, effort | State |
|---|---|---|---|---|---|
| API | 1.25 remaining endpoints | `session_01NCKqUiCfe4SC6vUzNfAKCP` | `claude/sprint-api-125` | Opus 5.5 `xhigh` | Started 15:37 |
| Persistence | 1.6D plan and first PR | `session_01NCKqUgJXZSvrBz36RrLxPk` | `claude/sprint-postgres-16d` | Fable 5.2 `high` | Started 15:37. Rest of 1.6D goes to a new Opus 5.5 `xhigh` session |
| Indices | 1.10 property index (back end and API) | `session_01NCKqUi3ZCWTQ1zRXndHbhB` | `claude/sprint-property-110` | Opus 5.5 `high` | Started 15:37 |
| NIBRS | 1.2 NIBRS completion | `session_01NCKqUhVJEDW9Npox9xZwym` | `claude/sprint-nibrs-12` | Opus 5.5 `xhigh` | Started 15:37 |
| Front end | Theme prototypes and React shell | `session_01NCKqUfqDVUHnRQkcjwsrUY` | `claude/sprint-frontend-shell` | Opus 5.5 `high` | Shell merged 17:10 (#240); one docs PR left, then done |
| Data | 1.7 prints and export | `session_01NCKqUg183zJbNoUrByRj27` | `claude/sprint-prints-17` | Opus 5.5 `high` | Started 16:01 |
| Permissions | 1.3 remaining | `session_01NCKqUhhRUz7vUyfoB6F1LY` | `claude/sprint-permissions-13` | Opus 5.5 `xhigh` | Started 16:01 |
| Audit | 1.4 complete audit | `session_01NCKqUjwzefAS5UFxHxf5Ni` | `claude/sprint-audit-14` | Opus 5.5 `xhigh` | Started 16:01 |
| Configuration | 1.26 configuration and setup | `session_01NCKqUgv5DxgFfLwi2qpr2c` | `claude/sprint-config-126` | Opus 5.5 `high` | Started 16:01 |
| Incidents | 1.1 report approval | `session_01NCKqUhUMvywEpP6JvdPhyX` | `claude/sprint-approval-11` | Opus 5.5 `high` | Started 16:01 |
| QA (one-off) | Fix flaky licence-scan test, PR #236 | `session_01NCKqUh3EKjtGJev83WngGD` | `claude/sprint-flaky-scan-test` | Sonnet 5.5 `medium` | Done 16:39, merged; session stopped |
| Front end | Names in React | `session_01NCKqUhhB7KoNJ4f7ipo1UK` | `claude/sprint-web-names` | Opus 5.5 `high` | Started 17:13 |
| Front end | Locations in React | `session_01NCKqUgeJS1mmTmXjH1a7U9` | `claude/sprint-web-locations` | Opus 5.5 `high` | Started 17:13 |

## Queue (next item per track)

| Track | Next items |
|---|---|
| Permissions | 1.3 remaining → 1.3R |
| Audit and sessions | 1.4 → 2.3 → 1.5 |
| Configuration | 1.26 (running) → 4.11. "Module switched off" is built by Permissions 1.3, so 0.1's feature switches need no item of their own |
| Persistence | 1.6D → #134 step 5 → 1.6I |
| Incidents | 1.1 → 2.6 → 2.4 → 2.2 |
| NIBRS | 1.2 → 1.15 → 1.10N → 1.21 |
| Indices | 1.10 → 1.12 → 1.9 → 1.13 → 1.14 |
| Data and records unit | 1.7 → 1.19 → 1.20 → 3.1 |
| API | 1.25 remaining (running) |
| Front end | theme prototypes and shell (running) → name search in React → new-module screens |
| QA | continuous, from the second wave |

Second wave started 16:01, after the first specification PR (#227) merged and proved a
track session can push, open a PR and merge. QA starts once the first code PRs have merged.

Screens waiting for the React shell: none yet (1.10 property will be the first).

Status page: https://claude.ai/artifact/PaSbtBoWMUUYFis4TfDSfW (source file
`sprint-board.html` in the conductor's scratchpad; if it is gone, read the artifact back).
Hourly check: scheduled task `trig_01D5NeotP29EVdjGzxYNErBC`.

## Merged PRs

| PR | Track | What it added | Where to click |
|---|---|---|---|
| #224 | (before the sprint) | Roadmap tier 0 table brought up to date | – |
| #225 | Setup | Rule book, checkpoint deploys, React go-ahead | – |
| #227 | Front end | Specification: React shell | `Documents/specs/frontend-shell.md` |
| #228 | Indices | Specification: 1.10 property index | `Documents/specs/1.10-property-index.md` |
| #230 | API | Specification: 1.25 remaining endpoints | `Documents/specs/1.25-http-api-remaining.md` |
| #229 | Front end | `web/` scaffold and three theme prototypes | `Documents/frontend-prototypes/` |
| #231, #232, #233, #234, #235, #237, #238 | Data, Config, Audit, NIBRS, Incidents, Persistence, Permissions | Specifications | `Documents/specs/` |
| #236 | QA | Flaky licence-scan test fixed | – |
| #226 | Conductor | Rule book: first-hour rules | `Documents/sprint-2026-11.md` |
| #240 | Front end | React shell at `/app`: sign-in, layout, incident list and editor under the lock; `GET /api/v1/agency/settings`, `GET /api/v1/auth/options`; conventions skill | `/app/` and the "New interface (preview)" link in the Blazor menu |

## Checkpoints

| Time (UTC) | Deployed commit | Result |
|---|---|---|

## Decisions taken on the owner's behalf

| When | Track | Decision | How to change it |
|---|---|---|---|
| 11-26 16:31 | Persistence 1.6D | PostgreSQL 16; two databases mirroring `app.db` and `auth.db`; password generated on the host; demo accounts carried over once, records reseeded; SQL Server retired at the cutover | Spec `1.6D-postgresql.md` |
| 11-26 16:45 | Configuration 1.26 | Required keys (state, time zone) cannot be reset; import never replaces them without opt-in, never imports official code tables, cannot grant a permission the importer lacks; setup writes no charges; "first administrator" step waits for 1.5 | Spec `1.26-agency-configuration.md` |
| 11-26 16:52 | Incidents 1.1 | Approval opens the report; required for incidents and supplements by a supervisor, no self-approval; authors cannot decide; pending reports frozen; demo agency uses self-approval | Settings `ReportApprovalRequired`, `ReportApprovalMode`, `ReportApprovalNibrsErrors`, `ReportAmendmentMode` |
| 11-26 16:53 | NIBRS 1.2 | Exceptional clearance on the incident with new permission `incident.clear`; arrest plus same-day citations is one apprehension; accepted reports marked for resubmission on change; acceptance recorded by hand (`nibrs.report`) until 1.15; Texas drug seizure moved to 1.10N | Spec `1.2-nibrs-completion.md` |
| 11-26 16:55 | Audit 1.4 | Outermost pipeline step, fail-closed on reads; identifiers as keyed tokens; signed and chained rows; access rows kept 1095 days (floor 365), change rows never purged; `audit.manage` for Admin only | Setting `AuditAccessRetentionDays`; Roles page |
| 11-26 16:55 | Permissions 1.3 | Modules can be switched off except core ones; unit scope only with `OrganizationScope=Units` (default agency-wide); juvenile computed at save; sealed deferred to 1.20; visibility as a global filter; existing agencies keep today's access | Settings and Roles page |
| 11-26 16:56 | Data 1.7 | Prints are internal copies only; every print and export permission-checked and logged in `RecordOutput`; CSV only with a row cap, juvenile rows and identifiers left out | Settings in the spec |
| 11-26 16:54 | Conductor | The NIBRS track builds the `/api/v1` write endpoints for the #181 offense, victim and offender segments | – |
| 11-26 17:10 | Front end | Theme "Night shift"; code-based routes per area; Zod jitless for the CSP | One `data-direction` attribute |
| 11-26 16:00 | Front end | App in `web/`, served at `/app/`; React Aria, CSS Modules, TanStack Router and Query; theme "Night shift" unless the owner picks another | Theme is one `data-direction` attribute |
| 11-26 16:18 | Conductor, Data 1.7 | A data migration may grant a new permission to agency-edited roles only where it preserves what they can already do. `records.print` goes to roles that can read incidents, arrests, cases or names; `records.export` is not added to edited roles | Roles page, per agency |
| 11-26 16:19 | Indices 1.10 | Identifiable property items shared across the jurisdiction, others agency-only; items store NIBRS and NCIC codes; role picklist with six fixed official values; settings `PropertyDuplicateMatch` (default Confirm) and `PropertyStolenNotice` (default None) | The two settings; sharing is a design choice in the spec |
| 11-26 16:20 | API 1.25 | Endpoints fix what the pages fix; no tenant or user id parameters; unpaged queries not exposed; SSNs masked in name snapshots; filing-packet export is a POST | Spec `1.25-http-api-remaining.md` |

## For the owner

- (Settled 18:05: #210 decided and closed by #261.) Was open before the sprint: the PC 38.02(a) Class C row (#210); whether to deactivate the
  retired "Fraud" row in existing databases; making "Accessibility crawl" a required check;
  the flaky licence-scan test (QA track will look at it).
- Branch protection: if "require conversation resolution" is on, declined threads will
  block sprint merges.

## Conductor notes

- 15:55 Front end: spec is PR #227. It builds `GET /api/v1/agency/settings` and
  `GET /api/v1/auth/options` in the shell PR (told the API session; tell the Configuration
  session about the settings endpoint when 1.26 starts). Lock takeover over HTTP (#127)
  is the API session's. Its recommended theme is "Night shift"; three directions and
  screenshots arrive as its PR 2, to show the owner on the status page.
- When the shell PR merges: add the OpenAPI snapshot rule (regenerate
  `web/openapi/v1.json`, never hand-merge) to the rule book's merge step and tell every
  track. For the owner: make the new "Front end" CI job a required check.
- 16:00 Front end: #227 (specification) merged. Decisions: app in `web/`, served at `/app/`;
  React Aria and CSS Modules over design tokens; TanStack Router and Query; types from a
  committed `web/openapi/v1.json`. Theme prototypes are PR #229: screenshots at
  `Documents/frontend-prototypes/{night,casefile,field}-{list,form}-{desktop,phone}-{light,dark}.png`
  with a README comparing them. Put them on the status page once #229 is on `master`.
- Messages to pass on as they arrive: the settings-catalog rule (Configuration), the audit
  rule (Audit), the permission-declaration rule (Permissions), the migration-set rule
  (Persistence), the OpenAPI snapshot rule (Front end).
- 16:17 Asked Permissions (1.3) for a general rule on how new permissions reach
  agency-edited roles; forward its answer to Data (1.7) and then to every track.
- 16:20 API: follow-ups it left out (active-agency choice over the API, user and agency
  admin over the API, client credentials for outside systems). It will ask before its
  admin slice (G). Existing access gaps it found were passed to Permissions.
- 16:23 Persistence: spec is PR #237; it will fix a stray quote at line 103 of
  `.github/workflows/demo-reset.yml` in its first code PR (not verified by the conductor).
- 16:27 hourly check: all ten tracks working. Spec PRs open: #231 Data, #232 Config,
  #233 Audit, #234 NIBRS, #235 Incidents, #237 Persistence; #229 theme prototypes.
  Master run 370 (merge of #230, docs only) failed Build & Test; taken to be the flaky
  licence-scan test; failed job re-run once. Confirm green at the next check.
- 16:31 Persistence: #237 merged (spec `Documents/specs/1.6D-postgresql.md`, eight PRs).
  Migration rule for tracks is unchanged (one SQLite and one SQL Server migration) until
  its PR 6, the cutover; then "one PostgreSQL migration only". Decisions: PostgreSQL 16;
  two databases mirroring `app.db` and `auth.db`; password generated on the host by
  `deploy.sh`; demo accounts carried over once, records reseeded; SQL Server retired at
  the cutover. **It will ask the conductor for:** (1) before its PR 2 merges, a hold of
  about 15 minutes on merges of PRs that change the EF model; (2) after its PR 5, one
  hand-started "Demo reset" run after the next checkpoint deploy; (3) at PR 6, a hold on
  model-changing PRs and a deploy of that one commit by itself. Cutover's latest time is
  2026-11-28 03:30 UTC; after that it waits for the owner. After PR 2 this Fable session
  stops: start an Opus 5.5 `xhigh` session for PR 3 onward.
- 16:30 API: resource paths sent to Data (1.7). Cases are keyed by case id. The filing
  packet stays with the API track.
- 17:10 Shell merged (#240). Broadcast the OpenAPI snapshot rule and "React screens
  released" to all nine other tracks; started Names and Locations in React. Front-end
  queue after those: incidents to parity (narratives, persons, links, transitions, NIBRS
  segments: needs API slice A and the NIBRS endpoints), arrests, citations, cases (API
  slices B, C, D), home (slice F), administration pages. One session per module.
  Image build with the new Node stage is unverified: run an early deploy.
- For the owner: three Texas citations already in code have no recorded verification
  (Family Code 51.02(2), CCP 39.14, CCP 14.06(b)(4)); make "Front end" a required check.
- Waiting for one-sentence rules from: Permissions (edited roles; `WhereVisibleTo`;
  `ModuleCatalog`), Incidents (opening an incident in tests; pending freeze),
  Configuration (declaring a setting), Audit (what a request must do), Persistence (holds).
- Tell Data (1.7) when Audit's pipeline PR (its PR 3) merges: `[Audited]` on print
  commands, `IAuditSubjects` on export responses.
- QA track: start at the 18:26 check, once code PRs beyond the shell have merged.
- 17:16 Early checkpoint deploy started by hand (`deploy.yml` on `master`, at or after
  54cf35d) to verify the image build with the new Node stage. Check its result at the
  17:26 check; if the image build fails, the Front end shell session fixes it first.
  Rule-book PR is #249 (draft): add the rules that arrive, then merge.

### 17:26 hourly check

- All sessions working; none stalled. `master` green through #247; #249's run in progress.
- **Early checkpoint deploy succeeded** (run 429, commit 54cf35d, 17:21): image built with
  the Node stage, health and visitor checks passed. `/app/` is live on the demo.
- Front end shell session finished (#247). Started Incidents in React
  (`session_01NCKqUgKpT6NyyvhwXznFTw`, `claude/sprint-web-incidents`, Opus 5.5 `high`).
- Started a fix for a second flaky test, `NameMatchingFlowTests.SsnMatch_IsStrong_...`
  (`session_01NCKqUhaABb6FXPb5KkStwc`, `claude/sprint-flaky-ssn-test`, Opus 5.5 `xhigh`).
- Code PRs in review: #239 Indices, #241 API, #242 NIBRS, #243 Data, #244 Persistence,
  #245 Config, #246 Audit, #248 Permissions, #250 Incidents. Spec PRs: #251 Names (web),
  #252 Locations (web).
- **Blocking the React screens:** response types on every `/api/v1` route (API session,
  top priority; tell Names and Incidents web sessions which PR carries it). Then its
  small PR: map key and start point in agency settings, users' display names, picklist
  labels for retired values (tell Locations web session when merged).
- Lock takeover in `LockBanner`: give to an Opus 5.5 `xhigh` session once the API
  endpoint (#241) is on `master`.
- Persistence will ask for a short hold on model-changing merges before #244 merges.
- The board's data now lives in `board_data.py` beside `sprint-board.html` in the
  scratchpad: edit it, run it, publish. If the scratchpad is gone, read the artifact back
  and rebuild the script from its `const SPRINT` block.
- Lesson: do not fetch job logs with a long tail; ask for 60 lines and search for
  "Failed" first.

### 17:30 Declined threads block merges (waiting for the owner)

The ruleset requires conversation resolution (GitHub 405 on #239). The conductor did not
resolve the threads and told every track not to: the owner authorised merging with
declined threads left open, not an agent resolving them. Asked the owner to choose:
resolve them per PR, turn the rule off for the sprint, or authorise sessions to resolve a
declined thread once a second agent agrees. Interim rule sent to all 13 sessions and
written into the rule book's merge step (in PR #253).

PRs waiting for the owner because of declined threads:

| PR | Track | Declined threads |
|---|---|---|
| #239 | Indices 1.10 | (1) a shared item's audit history stays jurisdiction-wide, like names and locations; (2) the lock holder is visible across agencies, like `LocationDto` and `NameDto`; (3) earlier audit rows keep their scope when an item is made non-identifiable |
| #243 | Data 1.7 | Four declined threads, linked at the top of the PR body; a fresh agent agreed with each |

When the owner answers: tell every track, update the merge step, and clear this table.

- 17:26 Locations (web) corrected its API asks: map key behind `location.read`
  (`GET /locations/map-settings`), not on `/agency/settings`; a POST duplicate check for
  an unsaved location; labels for sibling agencies' picklist items. Passed to API.

### 17:40 Owner turned off "require conversation resolution"

The original merge rule is back: a declined thread stays open and the PR merges. Told all
13 sessions; Indices (#239) and Data (#243) told to merge now. Rule book's merge step
restored in PR #253. The "waiting for the owner" table above is closed. The owner asked
what other decisions are needed: none block the sprint (theme pick, required checks, the
38.02(a) row, the retired Fraud row and three unverified citations are optional).
- 17:50 Owner chose the Night shift theme (already the default; nothing to change).
- 17:39 #243 merged (Data 1.7 PR 2), the first feature code PR; merges work with the
  conversation rule off. Routed Incidents-in-React's questions: allowed lifecycle actions
  with refusal reasons (API), charge in effect on the occurred-on date (NIBRS).
- 17:50 API: #241 round 2 fixed, round 3 running; then its PR 3 (map settings behind
  `location.read`, `GET /users/display-names`, date-of-birth rule), arrests, citations,
  allowed actions. It will not add a location duplicate check: that is a matching rule
  for 1.12 (Indices). Tell Names, Locations and Incidents web sessions when #241 merges,
  and Locations when PR 3 merges.
- 17:50 Started the QA track (`session_01NCKqUfc3V8L591jH9qin3J`, `claude/sprint-qa`,
  Opus 5.5 `high`): round 1 is flaky tests (third one seen: `DebouncerTests.
  ABurstOfCalls_RunsOnlyTheLast`), then repeating checks of `master`. It reads this file
  for what merged, so keep the Merged PRs notes current.
- 17:52 Owner made `Front end` and `Accessibility crawl` required checks on `master`.
  So a PR's head commit must have all three checks green: after pushing any commit,
  including a merge of `master`, wait for them. If `master` only gained documents, do not
  merge it into the branch at all. Put this wording in the rule book at the next update.
- 17:45 Lost-update bug in the React incident editor (`toUpdateRequest` sends untouched
  fields as first loaded), found by Locations (web): assigned to Incidents (web), with a
  test and a rule in the conventions skill; Names (web) told.
- 18:00 Correction: the "three unverified Texas citations" are recorded as verified (V,
  read 2026-11-22) in `.claude/skills/texas-arrest-to-court/references/`; only art.
  39.14's later subsections are SC. The conductor had relayed the Configuration session's
  claim without checking. Told that session to fix its spec's open item. Removed from the
  owner's list.
- 18:05 Owner decided issue #210: add the Class C PC 38.02(a) row with no DPS code; no
  migration for the retired Fraud row. Started `session_01NCKqUhiuHuGjMaDihznrhm`
  (`claude/sprint-charge-3802a`, Opus 5.5 `xhigh`); it verifies the statute first and its
  PR closes #210. Nothing is left on the owner's list except declined threads to read.
- 17:58 Hold for #244 announced and released within two minutes: its CI could not pull
  the PostgreSQL image (ECR Public anonymous quota). Persistence is changing the image
  source and will ask again after two green runs in a row.
- 17:58 #246 merged (Audit PR 2: citation court-appearance audit on `/admin/logs`).
- 18:10 Owner agrees with the declined findings on #239 (3), #241 (2) and #243 (4). Threads
  left open on GitHub; not resolved by the conductor (not asked to). Do not treat this as
  agreement with later declines: keep listing new ones.

### 18:26 hourly check: merge queue

- Cause of the merge refusals: the `master` ruleset requires branches to be up to date
  (strict). Check names are fine. Asked the owner at 18:16 to untick it; no answer yet.
- **Merge queue in force from 18:28** (told all 16 sessions): one merge at a time, in the
  conductor's order; a session says "ready", waits for "your turn", then merges `master`,
  waits for the three checks, merges, reports. Order: #258 (SSN test; turn given 18:28),
  #259 (QA timing tests), #239 (Indices), #248 (Permissions), #245 (Config), #242 (NIBRS),
  #261 (charge row), #257 (conductor's rule book). Put #262 (API PR 3) near the front
  when it is ready: three React sessions wait on it. #244 (PostgreSQL) when it has two
  green runs; its turn is its hold.
- When the owner unticks the rule: tell all sessions the queue is off and the normal
  merge step applies; update the rule book.
- Merged since 17:26: #243, #246, #241 (API slice A; told Names, Locations, Incidents web
  sessions), #255 (CSV exports; four declined threads for the owner).
- Started 18:15: lock take-over in the React app (`session_01NCKqUjPBvxpLATpYiqoWDc`,
  `claude/sprint-web-lock-takeover`, Opus 5.5 `xhigh`).
- Open PRs: #262 API PR 3, #261 charge row, #260 Names (web), #259 QA, #258 SSN test,
  #257 rule book, #256 Locations (web), #254 Incidents (web) spec, #250 Incidents,
  #248 Permissions, #245 Config, #244 Persistence, #242 NIBRS, #239 Indices.
- `master`: last push run green at #241; check #255's run at the next check.
- State pushes are batched to hourly checks, because each push re-runs CI on the
  conductor's open PR.
- 18:35 Permissions answered (all its points are now in the rule book on this branch):
  the edited-roles rule stands; shared master-index records are jurisdiction-wide; the
  `WhereVisibleTo` and `ModuleCatalog` rule applies when #248 merges (broadcast it then).
  #248 fixes three of the four API-found access gaps; the fourth (a deleted incident stays
  readable, read-only, by incident readers) is its spec's default for an open question the
  owner can overrule: list it for the owner. React navigation already follows
  `GET /api/v1/auth/me`, so a switched-off module disappears from `/app` once #248 merges.
- Ready and waiting for a turn: #245, #242, #244 (trial-merged the four model PRs: its
  PostgreSQL checks pass), #261 (two declined threads for the owner), #239, #259, #248
  (when CI on 4cc6e57 is green). Queue order: #258 (in turn since 18:28), #259, #239,
  #248, #242, #245, #244, then #262 when ready, #261, #257.
- Audit's pipeline PR is #263 (in review). When it merges: tell Data (1.7) to mark its
  print commands; Audit itself marks the six export commands.

### 19:20 Owner unticked "require branches to be up to date": queue over

- Through the queue before that: #258 (18:41), #259 (18:52), #262 (19:02), #239 (19:16);
  #254 was in its turn.
- Told all 15 sessions: normal merge step; HOLD on model-changing PRs until #244
  (PostgreSQL) reports merged, then release to Permissions (#248), NIBRS (#242), Config
  (#245), Incidents (#250), Indices (property on reports), Audit (#263), API, with its
  one-sentence rule. Free to merge now: #254, #256, #260, #264, #261, #257.
- Backlog (not started): injectable clock for tests that cross agency midnight; Blazor
  pages staying in Modify mode after a take-over (five pages; recommend not fixing in
  Blazor); making `ExpectedVersion` required once all screens send it (API checklist).
- For the owner: declined threads to read on #255 (4), #258 (2), #261 (2), #250 (3),
  #248 (3), #260 (2), #239/#241/#243 already agreed and resolved; open question from
  Permissions (a deleted incident stays readable, read-only, by incident readers); turn
  "require conversation resolution" and "require branches to be up to date" back on when
  the sprint ends.
- QA rounds 1 and 2 clean apart from two old minor defects (raw validation text on
  `/admin/configurations`, routed to Config; the Blazor Modify-mode one above).
- API: record versions (optional `ExpectedVersion`, 409 on mismatch) is its PR 5, after
  arrests; tell React sessions to send it when it is on `master`.

### 19:26 hourly check, and after

- `master` green through #239. #257 (rule book: required checks, permissions rules, no
  queue) merged 19:31; the conductor's branch restarts from `master` here.
- Merged without the queue: #254 (Incidents web spec, 19:27), #260 (Names search and
  profile, 19:30). Still free to merge: #256, #264, #261. Open in review: #266 arrests
  API, #267 property on reports, #265 lock take-over, #263 audit pipeline.
- Model-change hold still on, waiting for #244 (head f1df52b, in CI at 19:30).
- **Owner decisions 19:25 to 19:30:** a deleted record of any type is hidden from users
  without that type's delete permission (Permissions D30, in 1.3 PR 4: `incident.delete`,
  `arrest.delete`, `citation.delete`; narratives `records.delete` plus the owner's read;
  `name.delete`, `location.delete`, `property.delete` jurisdiction-wide; cases follow
  their incident; mugshots to be confirmed). When PR 4 merges: tell API, Indices and the
  React sessions the rule and the permission names.
- Lock take-over (#265) will change an e2e assertion in the Locations and Names screens;
  whichever PR merges second fixes it (told both sides).
- Declined threads for the owner now also on #260 (two: profile waits for settings;
  `?q=1.50` read as a number by the router).
- 19:31 to 19:35 merged: #264 (record prints; "Entered by" replaces "Arresting officer",
  told the owner), #261 (Class C PC 38.02(a) row; #210 closed; follow-up offered to the
  owner: a row for 38.02(b-1), Opus 5.5 `xhigh` if yes), #245 (settings catalog; rule
  sent to API, Persistence, Indices, NIBRS, Data, Permissions, Audit, Incidents and now
  in the rule book). #267 (property on reports) is clean and held with the model PRs.
- Asked Persistence at 19:36 where #244 stands; release the hold at 19:46 if not merged.

### 19:36 #244 merged; hold released

- #244 (PostgreSQL provider, switched off, tested in CI) merged 19:32 as 52248ef. Hold
  on model-changing PRs released 19:36 to Permissions (#248), NIBRS (#242), Incidents
  (#250), Indices (#267), Audit (#263), API, Config and Data, with the rule (now in the
  rule book). The first Persistence session (Fable 5.2) finished and stopped.
- Started the continuation: `session_01NCKqUfZDKRwbbxSuFinMdB`,
  `claude/sprint-postgres-16d-2`, Opus 5.5 `xhigh`, PR 3 (host on PostgreSQL) to PR 8.
  It will ask for: one hand-started "Demo reset" after its PR 5 and the next checkpoint
  deploy; a hold plus a deploy of the cutover commit alone at PR 6. Cutover's latest
  time: 2026-11-28 03:30 UTC.
- Instants now read back as `DateTimeKind.Utc`, so API responses write them with a
  trailing `Z`: asked API to check the snapshot and tell the React sessions if a shape
  changed; asked Audit and Data to check signed rows and printed times.

### 20:26 hourly check

- `master` green on every push run through #273 (14 merges since 19:16, none tested
  against each other; all green).
- Merged 19:44 to 20:20: #256 Locations (web), #266 arrests API, #242 NIBRS admin segment,
  #270 print and export endpoints, #250 report approval (domain and application), #273
  Arrests (web) spec.
- Ready or in review: #248 Permissions, #263 Audit, #267 Indices, #268 Incidents (web),
  #277 Data (last PR of 1.7), #278 API record versions, #279 Incidents review endpoints,
  #275 NIBRS arrestees, #276 charge row 38.02(b-1), #274 Locations (web), #272 Names
  (web), #271 Config settings page, #265 lock take-over.
- New sessions: Persistence continuation `session_01NCKqUfZDKRwbbxSuFinMdB`
  (`claude/sprint-postgres-16d-2`, Opus 5.5 `xhigh`; doing its PR 5, deploy plumbing,
  first); charge row 38.02(b-1) `session_01NCKqUiBm4tnEnMZEnD1Zab`
  (`claude/sprint-charge-3802b1`, Opus 5.5 `xhigh`); Arrests (web)
  `session_01NCKqUjkruhf3JEf1z1h6Hh` (`claude/sprint-web-arrests`, Opus 5.5 `high`).
- **Before the 21:30 deploy:** report approval (#250) makes opening an incident need
  approval by default; the screens are not built. Asked Incidents and QA at 20:18 whether
  a draft can still be opened on screen (demo agency: self-approval) and whether
  `check-deploy.js` and the smoke crawl pass. Hold the deploy if a draft cannot be opened.
- Owner decisions since 19:30: 38.02(b-1) row yes; draft-only delete for arrests and
  citations, fixed (Permissions D31). Owner has an 18-item list of declined threads
  (summarised 20:05) and has not yet said which to resolve.
- Permissions rulings (in its spec; PR 4 unless noted): D30 deleted records hidden; D31;
  D32 charges are per-agency; D33 restricted records absent from exports; D34 a permission
  can require another (PR 6); D35 link counts per caller, one audit row per agency.
- Routed this hour: cross-agency charges read (closed by #248); name-merge count leak
  (Permissions D35); ten arrests API gaps (API; two are defects: archive impossible after
  the closer's lock lapses, `ArrestNum` length); `canTakeOver` must be the server's full
  answer (API); shared pickers to `web/src/components` (Incidents web).
- To verify: a subagent said declined threads on #242, #244, #246 and #256 are marked
  resolved although the author wrote "leaving this open for the owner". Check who resolved
  them; a session must not resolve a thread it declined.
- Rules now in the rule book on this branch (PR #269): declaring a setting; model changes
  and PostgreSQL. Still to add: report approval in tests (from #250), the parent-id
  visibility rule (when #248 merges), the audit marker rule (when #263 merges).
- 20:26 QA answer: on master f53df0ec a draft incident cannot be opened by any path
  (Blazor, `/app`, API 422 `incident.review.required`); `check-deploy.js` and the smoke
  crawl pass. 20:31 asked Incidents for a small PR seeding the demo agency with
  `ReportApprovalRequired=None` until the screens land, ahead of #279, and to say whether
  the seeder writes it on an existing database (if not, hand-start "Demo reset" after the
  deploy). QA re-tests when it merges. **The 21:30 deploy waits for that merge; at 22:30
  (one-shot reminder `trig_01Mx4Syy4SWgbXdQTn5jgjSR`) deploy anyway and note the gap.**
- 20:31 relayed to Arrests (web): shared pickers move to `web/src/components/` in
  Incidents (web) PR 3; it must tell me when its `/app/arrests/new` and
  `/app/arrests/by-number/{n}` routes are on master (#280), to pass on to Incidents (web).
- Checked #242, #244, #246, #256 (20:35): no thread is both resolved and declined; all 45
  threads resolved with a "Fixed" or "Recorded" reply naming a commit. Five were fixed in
  part with the rest documented or deferred (#242 ORI prefix check left to error 059;
  #244 fingerprint precision documented with a PR 3 check, unknown provider names still
  fall to SQL Server until PR 7, re-link-after-soft-delete test deferred to PR 3,
  `NameDuplicateScanState` not tested separately on PostgreSQL). Nothing to undo.
- 20:31 #268 merged (702dcd7): start an incident in `/app` (New incident, pickers).
- 20:37 **#248 merged (4825a63)**: modules and `WhereVisibleTo`. Rule book updated on this
  branch and broadcast to all working tracks at 20:40. Three declined threads left open
  for the owner on #248 (was counted as one; the owner's list is now 20). Close-down uses
  `Demo:DisabledModules` or `PUT /api/v1/modules/{key}` to hide unfinished modules.
  Permissions PR 3 (agency structure) opens next.
- 20:34 NIBRS #275: review freeze applied to everything 1.2 writes on an incident; arrest
  and citation arrestee fields are not frozen; merges when CI is green.
- 20:42 **Demo fix changed.** Incidents answered (messages crossed): no seed change;
  on #279 the Blazor Open action submits and approves in one step when `CanApproveNow`
  (mode SelfApproval, holds `incident.approve`, wrote or changed the report). Accepted.
  Limit: a visitor cannot open a seeded draft they have not changed. #279 aims to merge by
  21:15; QA re-tests (new steps sent), then deploy. Asked Incidents whether the seeder
  writes `ReportApprovalMode=SelfApproval` on an existing database; if not, hand-start
  "Demo reset" after the deploy. Board text still says "demo agency set to open reports
  without review"; correct it at the deploy.
- 20:45 to 20:54 QA rounds 3 and 4 on #248: no leaks. Defects sent to Permissions (20:47,
  20:54): A1 a switched-off module answers with the role message (Blazor shell, the
  access-denied redirect, `/app/incidents`; `/app` lands on Incidents and its 404 links
  there); A2 "No citations recorded" on an incident that has one, module off; B1 false
  zeros without `arrest.read` ("No arrests recorded", Arrests column 0, API `arrestCount`
  0). Asked Permissions for the rule wording (recommended: withheld, null in the API,
  section not rendered; switched-off module is not found), a small fix PR, and the list of
  API fields that change. **When it answers:** broadcast the rule, tell API (snapshot) and
  give the React side (landing page, 404 link, column and section) to Incidents (web).
- 20:49 API plan: #278 ready; PR 6 defects (arrest archive after lock lapse, string
  lengths, `canTakeOver`); PR 7 arrests parity; PR 8 citations; PR 9 allowed actions;
  mugshots with names (E). Relayed to Arrests (web) 20:51.
- QA docs PR #283 (CLAUDE.md and ARCHITECTURE.md catch-up) ready.
- 20:53 Permissions adopted the withheld-not-zero rule (in the rule book). All fixes in
  #284 (PR 3, ready in about two hours): prints, Blazor sections and columns, the
  "switched off" page, `IncidentDto.arrestCount`/`citationCount` nullable. It does not
  touch `web/src`: each React track hides its own sections; Incidents (web) also owns the
  `/app` landing page and 404 link when Incidents is off. Told React tracks, Data, Indices,
  API at 20:57 to 21:00.
- 20:57 #272 merged (d46d007): names edited under the lock in `/app`.
- 21:02 **#279 merged (6b5ec701)**: review endpoints and the Blazor one-step Open. The
  seeder writes agency settings on every start, so the live demo gets
  `ReportApprovalMode=SelfApproval` at the deploy; **no Demo reset needed**. `/app` opens a
  report through `POST /incidents/{id}/review/submit` (`approveNow` where
  `actions.canApproveNow`), relayed to Incidents (web). QA re-testing 6b5ec701 (asked
  21:03, including the existing-database case); **deploy when QA passes and the master
  push run is green**. Incidents next: PR 5 Blazor review screens, PR 5b React (in the
  slot Incidents (web) PR 3 leaves; pass the file names on when PR 3 merges).
- 21:05 Incidents: the review read already answers per record (`approvalRequired`,
  `reviewStatus`, `actions.*`); a small PR adds `actions.openNeedsApproval` and
  `closeNeedsApproval` within the hour. Field names relayed to Incidents (web) and API
  (PR 9 must agree). Those three sessions now talk directly.
- 21:10 **Rule: do not chase `master`** (rule book, broadcast 21:11): merge once the three
  checks are green on a head that contained `master` when the run started, unless what
  landed since is a migration (and the PR has one), the OpenAPI snapshot (and the PR
  changes the API), a file the PR changes, or a rule in force it does not follow.
- 21:12 `master` green at 6b5ec701.
- 21:14 **Decision (conductor, cautious default; tell the owner):** a protective check
  (the export's juvenile check, found by Data after #248) reads what it needs to decide
  regardless of the caller's read permissions, inside tenant and jurisdiction, never
  outputs it, and withholds when it cannot decide. Data fixes the export in a small PR
  after #277 (security-review, access reviewer, Permissions confirms the read);
  Permissions to provide a named decision-only read and a rule-book sentence.
- Data: #277 follows the hidden-type rule (buttons need the type's read permission). After
  its final report: brief 1.19 (Opus 5.5 `xhigh`) in a new session.
- 21:07 QA re-test of 6b5ec701: PASS on every point (new report opens in one step with a
  self-approval recorded; an existing database gets the settings on start; `/app` shows
  the reports Open; `check-deploy.js` and smoke pass). Cosmetic: audit rows are inserted
  approved-first (timestamps right); told Incidents with the deploy result.
- **21:08 checkpoint deploy started** (`deploy.yml` by hand on `master` 6b5ec701). Result
  check scheduled for 21:18 (`trig_01GKu4axug8KUkWDh6BT4bLk`). The 22:30 fallback is
  deleted. Note: times I wrote in messages between 21:00 and 21:16 run about six minutes
  fast; the clock here is right.
- **21:18 checkpoint deploy succeeded** at 6b5ec701 (run 45896026636; health and visitor
  check passed). Next checkpoint 2026-11-27 03:30 UTC.
- 21:10 #280 merged (Arrests in React: list, record, edit under the lock); not in the
  21:18 deploy. `/app/arrests/by-number/{n}` live, relayed to Incidents (web). Two
  declined threads left for the owner on #280: owner's list is now 22 across ten PRs.

### 21:26 hourly check

- `master` green on every push run through #276 (16b6083). Checkpoint deploy done at
  21:18 (6b5ec701). No session stalled; idle ones are waiting on CI.
- Merged since 20:26: #268, #248, #272, #279, #280, #276 (charge row 38.02(b-1), 21:20;
  two declined threads for the owner: list is 24 across eleven PRs).
- Open: #263 Audit, #267 Indices, #271 Config, #277 Data, #278 API, #283 QA docs, #285
  Incidents (needs-approval flags) ready; #265, #274, #275, #281 (1.6D PR 5), #282, #284
  in review.
- **New sessions (21:28):** 1.9 vehicle index `session_01NCKqUfqBzvdNLxyV27Kd7U`
  (`claude/sprint-vehicle-19`, Opus 5.5 `xhigh`: existing `CitationVehicle` data and a
  legal document); 1.18 protection orders `session_01NCKqUhVNTDCtkWSiFDj1g1`
  (`claude/sprint-protection-orders-118`, Opus 5.5 `xhigh`). Both spec-first; both build
  their own `/api/v1` paths and React screens. Charge row session
  `session_01NCKqUiBm4tnEnMZEnD1Zab` finished.
- Follow-ups from #276 routed: effective dates on seed and agency charges (NIBRS, small PR
  after #275); empty "DPS code" cell on prints (Data); `SearchChargesHandler` LIKE escape
  (QA, small PR, and check the other LIKE searches).
- Still to start as capacity allows: 1.19 (Data, after its 1.7 report), 1.16 warrants and
  1.17 field interviews (better after 1.9's first slices), 1.13 organization index, 1.11
  evidence custody (`xhigh`), injectable clock (backlog; touches many files, hold until
  fewer branches are open).
- Waiting for answers: Permissions (decision-only read method and rule sentence; #284
  about two hours from 20:53); Incidents (web) (shell file for the "switched off" page and
  landing rule; file names when #282 merges); Audit (#263 merge, then the `[Audited]`
  marker rule to broadcast, Data and the two new sessions included).
- 21:27 #267 merged (bc0bd1f): property on reports (application layer). Indices next:
  PR 3b (owner link, owner search, `PropertyStolenNotice` setting, demo data). Told the
  1.10 and 1.9 sessions to agree how a stolen or recovered vehicle is recorded (once, not
  as property and again as a vehicle) before the 1.9 spec merges.
- 21:35 Permissions: `ReadToDecide(access)` (beside `WhereVisibleTo`; pins the agency,
  lifts only soft delete, ignores read permissions and module switches) goes into #284;
  spec D36. **When #284 merges, add to the rule book and broadcast:** "A protective check
  (withholding, marking or restricting a record because of a linked record) reads what it
  needs through `ReadToDecide(access)`, never `WhereVisibleTo` and never a bare
  `IgnoreQueryFilters`. Its values only decide and are never shown or exported, and the
  check fails closed when it cannot read (spec D36)." Dashboard counts are nullable too.
- 21:36 #271 merged (1683f48): Agency Settings page by area and
  `/api/v1/configuration/settings`. Config next: PR 4a, export and import of settings.
- 21:51 **#265 merged (5a616c96)**: lock take-over in the React `LockBanner`. Session
  `session_01NCKqUjPBvxpLATpYiqoWDc` finished. One declined thread for the owner (list: 25
  across twelve PRs). Its six server lock gaps sent to API (21:54); screen follow-ups
  (`holder.userId`, Modify shortcut on a held record) sent to the four React sessions.
- 21:52 **#278 merging** (record versions). Rule in the rule book; React sessions told to
  send the version the edit began with. **Make `expectedVersion` required before the
  sprint ends** (API track, once every screen sends it).
- API PR 6 (not yet up): narrative delete refused under another user's lock; archive needs
  a final arrest (`arrest.archive.not-final`); `canTakeOver` full answer; string lengths.
- Small fixes with QA: LIKE escape in charge search; `/admin/nicknames` button contrast
  and making the a11y crawl see the page with rows.
- Names (web) #287 draft: create with search-before-create.
- 21:53 PR #269 marked ready, head ad0f2d40 (master merged in); merge when the three
  checks are green (reminder 22:10, trig_019HibGefP8yWs4VPdiVT8Cj). No pushes until then.
- 21:53 API plan after #265's gaps: PR 6 defects (gap 5, narrative delete under lock,
  archive needs a final arrest, string lengths) waits on #278; PR 7 locks (GET /{id}/lock,
  takenOver on the acquire refusal, expectedHolderUserId, stale take-over notice); then
  arrests parity, allowed actions, name tools, slice F, slice G.
- 21:54 **Second API session** `session_01NCKqUjFmwigY47FNFP6sEE`
  (`claude/sprint-api-125-citations`, Opus 5.5 `xhigh`): slice C citations, then slice D
  cases, taken from the first API session's queue so React citations and cases are not
  last. First API session told at 21:56 (hand over notes; update the spec's plan).
  When citations endpoints merge: start "Citations in React" (Opus 5.5 `high`).
- 21:55 #288 merged (013dbdb): export and import of agency settings (Config PR 4a). One
  declined test-gap thread for the owner (list: 26 across thirteen PRs). Settings export
  not audited yet: told Audit 21:58. Config next: PR 4b, picklists and roles in the file.
- 21:58 asked Audit what #263 is waiting on (ready since before 20:26).
- 21:58 **MERGE HOLD for #263.** #263's `RequestAuditCoverageTests` fails for any request
  without its audit annotation, so each merge that adds a request sent it round again
  (#267 at 21:45, then #288). Told API, NIBRS, Data, Permissions, Config, Incidents,
  Indices, Persistence-2, QA: no merge that touches `Modules.Records.Application`,
  `Modules.Records.UI/Api`, a migration or `web/openapi/v1.json` until lifted; documents
  and `web/`-only PRs may merge. Audit: merge master, annotate, push, send the head, merge
  when green, then send the merge commit and the marker rule. Lift by 22:25, at the latest
  22:40 (reminder set). **On lift: broadcast the marker rule to every server-side session
  and the three new ones (1.9, 1.18, API citations).**
- 21:57 Indices #286 (PR 3b: owners on property involvements, stolen notice) ready, held.
  Property/vehicle agreed: vehicle index owns VIN, plates, make/model, registered owner;
  NIBRS loss facts stay on PropertyInvolvement; vehicle-coded PropertyItem gets a nullable
  VehicleId after the Vehicles table merges. Indices starting PR 4 (property endpoints).
- QA: LIKE-escape fix ready, held; nicknames contrast fix as its own PR after #283.
- 22:00 Config found: `SetAgencyRolePermissionsCommand` has no escalation guard (admin.roles
  can grant permissions the caller lacks); its import (PR 4b) refuses that. Sent to
  Permissions to rule on; **put the decision on the owner's list when it answers.**
- 22:04 Audit: #263 final head bff783db in CI (started ~22:01). Asked API to hold #278
  too. Permissions has #284 pre-annotated on a scratch merge (19 requests, 10,834 tests).
- 22:05 **Permissions D37** (owner's list, on the board): nobody grants a permission they
  do not hold; one rule for the Roles page, PUT /roles and the settings import; Super and
  seeded defaults excepted. Built after #284 unless the owner rules otherwise.
- 22:04 QA: fix `web/e2e/lock-takeover.spec.ts` (helper `setAgencySetting` broken by #271;
  use the settings API); CI does not run Playwright, QA runs e2e each round.
- 22:05 Persistence: #281 (1.6D PR 5, deploy plumbing: `db` container, postgres env files,
  snapshot of both stores, memory lines in the deploy log, detached rollback) ready soon;
  touches only `deploy/aws`, workflows and documents. **After it merges: at the next
  checkpoint deploy read the db-healthy and memory lines, then hand-start one "Demo
  reset", and tell Persistence whether both passed** (the cutover waits for both).
- 22:06 **Required check red.** The "Accessibility crawl" check also runs the React e2e
  suite (`a11y.yml`); `web/e2e/lock-takeover.spec.ts:155` fails on every head containing
  master 5a616c9 or later (#271 rebuilt the settings page that #265's test drove through
  `setAgencySetting`). I had wrongly told QA and the owner that CI does not run
  Playwright. QA fixed the helper in one commit, 7769dcd1 (through the settings API), on
  #283; ready PRs cherry-pick it. Hold for server-side PRs extended to 23:00 at the latest.
- 22:08 QA's full e2e run with the fix: 42 tests, 41 passed, 1 skipped by design.
- 22:15 Locations (web): #274 adopts take-over; follow-up PR after #278 to send
  `expectedVersion`. API told to set `expectedVersion: null` in `toLocationRequest` if
  #274 lands first.
- **22:21 #263 merged (2c2f2130)**: audit on every MediatR request, with the e2e fix.
  **Hold lifted 22:22.** Marker rule broadcast to API (both), NIBRS, Data, Permissions,
  Config, Incidents, Indices, QA, 1.9, 1.18, and written into the rule book. Order asked
  for among migration PRs: #284 first, then #286 (Indices waits for my word), then #275
  (NIBRS waits for both); go-ahead regardless at 23:00 and 23:10. #278 first among
  snapshot PRs. Audit next: PR 4 (sign-ins, accounts, admin, prints and exports; the
  arrest finalise change row; maybe move the settings export to Export).
- **22:24 #269 merged (e6311e83)**: the rule book on `master` now has every rule to 21:55.
  Next rule-book PR opened from this branch with the audit and crawl-check rules.
- Still to announce: `ReadToDecide` (when #284 merges); the shell file for the "switched
  off" page (Incidents (web)); API lock additions 1, 3, 4 (API PR 7).

### 22:26 hourly check

- `master` green on push runs through #269 (e6311e83); #282's run in progress. Note: push
  runs do not include the Accessibility workflow (pull requests only), which is why
  `master` looked green while the crawl check was red for every PR. Asked QA (22:32) to
  add `push` on `master` to `a11y.yml` and to check that run first in every round.
- Merged since 21:26: #267, #271, #265, #288, #263 (22:21), #269 (22:24), #282 (22:25).
- Open: #278, #277, #285, #284, #286, #283, #290 ready; #274, #275, #281, #287, #289,
  #291, #292, #293 in review or draft. Merge order asked for: #278 (snapshot), #284 then
  #286 then #275 (migrations).
- No session stalled. Three new sessions are producing: 1.18 spec PR #290 (ready), 1.9
  spec PR #291, API citations writing handlers.
- 22:24 Audit admitted hand-merging the two model snapshots in #263 (against the runbook);
  both match the model and neither is deployed. Ruling: leave it; Audit tells Persistence
  about the ordering and adds a pending-model-changes check in its PR 4; the settings
  export moves to `AuditKind.Export` there.
- 22:25 #282 merged (b47b2dc8): lifecycle, readiness, banners, deleted list, by-number in
  `/app`. File names for the review slot sent to Incidents; shared pickers now in
  `web/src/components/`, told Arrests (web).
- Owner's list: D37 (role grants), the declined findings (about 25 across twelve PRs; to
  recount exactly when asked), ruleset settings to re-enable at the end.
- 22:39 QA rounds 5 and 6 on 2c2f2130: all pass (10,380 tests, e2e 42/41/1 skipped, crawl
  clean; #276, #280, #271 confirmed; audit rows for every request kind). Finding: a name
  search stores Phone in clear in the audit criteria. Ruling: redact (new Phone kind);
  sent to Audit 22:41. Nit to Config: refusal message names the key, not the title.
- 22:42 1.18 spec merged (#290). Routed: slot in `NameScreen.tsx` (Names web); `RecordAccess`,
  juvenile masking never hiding an order, `protection-order.confidential` in the
  separation rule (Permissions). Decision: the Blazor name page gets one read-only line
  (count and most urgent status, link to `/app/names/{id}`), nothing more.
- **22:45 Audit leak found by the 1.9 session:** identifiers inside Domain types reach the
  trail in clear (`PropertyItemDetails.SerialNumber`, `OwnerAppliedNumber`); the coverage
  test walks only Application types and its regex lacks Serial and Vin. **Asked Audit for a
  small fix PR now, on master before the 03:30 deploy** (safe-by-construction walker,
  wider regex, property requests with the 1.10 session, the phone fix, a marker test over
  every request type). Audit to say by 02:00 if it cannot make 03:00. **At the 03:30
  checkpoint: confirm that fix is on master before deploying, or decide.**
- 1.9: spec #291 merging; D24 one property involvement names the vehicle
  (`PropertyItem.VehicleId`); PR 2a next (aggregate, plates, VIN rules, permissions, module
  `vehicles`). Vehicles will want a print and an export from Data later (its PR 5).
- 22:43 **#278 merged (9a161411)**: record versions. React sessions told to send the
  version the edit began with; the location save has its own body `UpdateLocationRequest`.
  API to make `expectedVersion` required before the sprint ends (after read models carry
  their version), on my word that every React screen sends it.
- 22:50 Audit: #295 open (1.4 PR 4a, sign-in audit: every log-on outcome, a `sid` per
  session). Rulings placed: phone and e-mail Token, street address and free text Omit,
  person names stay in clear (recorded in the spec), tokenizer real in PR 5, settings
  export to Export in 4d, pending-model-changes tests for SQL Server and AuthDbContext.
- 22:55 **Audit leak, corrected impact:** `AuditBehavior` keeps criteria only for Search,
  List, AuditRead and Admin queries, so Change commands (the property serial example)
  never reach a row; no serial is stored on `master`. The phone in the name search is.
  Fix goes into #295 as its own commit (Audit can push only one branch): nested values of
  non-Application types written as "not recorded", identifier-named properties masked even
  without the attribute, wider name list, the phone fix, a marker test over every request
  type. Indices adds `PropertyItemDetailsInput` separately (welcome, not blocking).
  **Still: #295's redaction commit on `master` before the 03:30 deploy; Audit says by
  02:00 if not.**
- #284 not merged at 22:50 (new head 808dd4cd at 22:35, in CI). Go-ahead to Indices at
  23:00 and NIBRS at 23:10 regardless.
- 22:50 #284 needs one more CI round (took #278's migration, snapshot and ten shared
  files); expects to merge about 23:15. **Second short hold (22:54):** PRs that carry a
  migration or change the OpenAPI snapshot stay off `master` until #284 is in, 23:30 at
  the latest (reminder `Release the hold for #284`): Indices #286, NIBRS #275 (after
  #286; regardless at 23:45), Incidents #285, API PR 6, Config #292, Audit #295. On
  release: broadcast `ReadToDecide` and the nullable counts.
- 22:55 Owner asked for a roadmap summary as a PDF with graphics: built and sent
  (scratchpad `report/authority-records-roadmap-progress-2026-11-26.pdf`, generator
  `report/build_report.py`; four pages: headline numbers and sprint clock, roadmap by
  tier, the go-live gate by slices, React and what to watch). Figures at 23:00: 56 PRs
  merged, 11 of 29 tier 1 items in work, gate slices 29 merged, 8 in review, 36 to build.
- 22:54 to 23:00: QA #283 merged (ed0ca313), #298 open (charge search, nicknames
  contrast); Config holding #292 (snapshot); Incidents (web) #294 narratives in CI, sends
  `expectedVersion`, fixed a `useRecordLock` leak; Arrests (web) #289 merged (4549ed97:
  change the arrestee, link incidents under the lock), one declined thread for the owner.
- 23:00 API gap 13 (typed search text in URLs): API PR 9 adds POST forms for incident,
  arrest, name and location searches. **Ruling 23:27:** the Audit track builds the
  free-text audit mask (SSN- and phone-shaped runs replaced by tokens, term otherwise
  readable), in #295 or 4b; API uses the attribute in PR 9 and does not wait for it.
- 23:15 Owner asked for a second PDF, tiers 1G to 6: sent
  (`report/authority-records-roadmap-later-tiers-2026-11-26.pdf`, generator
  `report/build_later_tiers.py`), and the first re-issued with tier 2 and tier 5 counts
  corrected (2.1 licence scan is partly built since #202; 5.2 and 5.4 partly delivered).
  QA asked to correct the roadmap table's status column for 2.1, 2.6, 5.2, 5.4.
- 23:08 QA #298 merged (8d760f17): charge search LIKE escape, outline-warning contrast,
  nicknames crawl entry. Next QA PR: `a11y.yml` push trigger and roadmap status fixes.
- **23:10 #284 merged (c7901bf9)**: agency structure, the QA fixes for #248 (switched-off
  pages, withheld counts), `ReadToDecide`. **Hold released 23:12**: Indices #286 goes
  first among migrations, NIBRS #275 after it (regardless at 23:45), snapshot PRs (#285,
  #297, #292, #295) at once. Rules added to the rule book (decision-only reads; agency
  structure) and broadcast.
- **Live hole reported by Permissions (fixed in its next PR, 4a):** through the Users
  page a holder of `admin.users` can add themselves to a role with permissions they lack,
  and, because Identity roles are global, an administrator of agency A can make a user of
  agency B an Admin there. PR 4a applies D37 to user-role assignment. Told the owner;
  asked Permissions to land it as early as it can and say by 02:00 if it will miss the
  03:30 deploy. Note: times I wrote in messages around 23:00 ran about twenty minutes
  fast; use `date -u` before writing a time.
- 23:11 Permissions: the user-role hole predates the sprint (global Identity roles since
  #66 in May; per-agency role permissions since 2026-11-25). **#300** (draft) carries only
  D37: the role-edit guard and the user-role assignment guard; expected on `master` well
  before 02:00. D30 to D32, D35 and the older leaks follow in the next PR. Also asked
  (23:14) for the agency's not-enabled modules on `/auth/me`, for the `/app` switched-off
  page (Incidents (web) shell PR answers "not found" until then).
- 23:14 Audit: #295 ready (sign-ins plus the redaction commit c63add4c: non-Application
  nested values "not recorded", identifier-named values masked without the attribute,
  phone/e-mail/DOB Token, addresses Omit, names kept; marker test over every request;
  `MigrationSetModelTests`). Reviews and CI running; expected well before 03:00. The
  free-text search mask is not in it yet (asked 23:07; confirm where it lands).
- 23:16 Data: #277 green three times, still chasing shared page files. **Tie-breaker added
  to the rule book:** after three green rounds, a clean trial merge plus a local run of
  the affected tests is enough. Data's fix PR (juvenile check through `ReadToDecide`, DPS
  dash) opens after #277; then its 1.7 report; **then brief 1.19 in a new session.**
- 23:12 Owner asked for the share of Fable use: about 10% of session-hours so far (the
  conductor and the 1.6D plan session; 12 of 116 session-hours), 40% Opus `xhigh`, 50%
  Opus `high`; about 5 to 6% for the rest of the sprint; about 5% going forward under the
  CLAUDE.md rules. Estimates, no token meter.

### 23:26 hourly check

- `master` green on push runs through #294 (e28e4a1a); #299's run in progress. From #299
  the Accessibility workflow also runs on pushes to `master`: check that run too.
- Merged since 22:26: #290, #278, #283, #289, #298, #284 (23:10), #294 (23:18), #299
  (23:24: `a11y.yml` push trigger, roadmap status fixes).
- Open: ready #277, #285, #286, #292, #295, #297; draft or in review #274, #275, #281,
  #287, #291, #293, #296 (citations API), #300 (D37 guard), #301 (Arrests web), #302
  (narrative take-over).
- No session stalled. Idle ones wait on CI.
- QA reproduced the user-role hole on c7901bf9 (two cases; cause in
  `UserManagementService.UpdateAsync` "Sync roles"; create may share it). Passed to
  Permissions; #300 refuses both, covers create, rule in the application layer
  (`UserRoleAssignmentRule`) with `UserRoleWriteCoverageTests`. QA re-runs on merge.
- Incidents (web): #294 merged; shell PR builds `web/src/layout/areas.ts`
  (`landingEntry`, `requireRead` in each area route's `beforeLoad`). **When it merges,
  tell the other React tracks to add `requireRead` to their routes.**
- **Before the 03:30 deploy, confirm on `master`: #295 (audit redaction) and #300 (role
  guard).** If #281 (deploy plumbing) is in, read the db-healthy and memory lines and
  hand-start one Demo reset afterwards.
- 23:28 #285 merged (ea46dbab): `openNeedsApproval` and `closeNeedsApproval` on the review
  read. Incidents next: PR 5 Blazor review screens (built, opening), then PR 5b React slot.
- 23:33 QA round 7 on c7901bf9: #284's fixes pass on the classic pages; agency structure
  passes; React e2e 47/46/1. Still open (sent to Permissions 23:35 for the PR after #300):
  a route under a switched-off module answers a plain 403 with no module code, so `/app`
  still shows the role message; three nits (visitors as "Unknown user" in unit members;
  bad shift time gets a generic 400; Supervisor may move an owning unit). Decision: a11y
  push runs get `cancel-in-progress` off so each merge has a result (QA, small PR).
  #277 appears merged (QA saw its push run); QA to re-check the logo upload for 5.2.
- 23:34 **#286 merged (9999a06e)**: owners on property involvements, stolen notice. NIBRS
  told GO for #275 at 23:36. Indices next: `PropertyItemDetailsInput` (audit), then PR 4,
  the `/api/v1/property` endpoints (reviewed locally).

### 2026-11-27 00:02: restart after the account's usage limit

- **Every track stopped between 23:36 and 23:57 UTC** when the account's usage limit was
  reached (15 sessions showed `failed`; 1.9 and Locations (web) idle on open PRs). The
  owner said at about 00:00 that usage had reset. At 00:04 I sent each of the 17 working
  sessions a restart message: check what was in flight (a tool call may have been cut
  off), then continue, with its priority and what merged meanwhile.
- `master` at 9999a06e (#286, 23:33) is green on both workflows: Build & Deploy and
  Accessibility (crawl and e2e), the first push run of the latter to finish. Nothing
  merged between 23:34 and 00:04.
- Lost time: about 25 to 30 minutes per track. **If sessions show `failed` again, the
  cause is likely the same; restart them the same way and tell the owner.** The hourly
  check must look at `status_bucket` for `failed`, not only at stalled timestamps.
- Unchanged deadlines for the 03:30 deploy: #295 (audit redaction) and #300 (role guard)
  on `master`; both sessions say by 02:00 if not. #281 (deploy plumbing) only if merged by
  03:00 with its merge report, otherwise 09:30.
- 00:04 to 00:10 restart replies: no session lost work; several lost a review agent or a
  CI run to the limit and are re-running it.
  - Permissions #300: security review found no bypass but nearby gaps, fixed with tests
    (account takeover by password/MFA reset or reset e-mail change; a demoted admin's
    stale tab; role names in the wrong case; save order). Documented, not fixed: a
    permission no role holds cannot be given back inside the agency; agency creation gives
    its creator default roles unchecked (next slice). Merge expected about 00:45.
  - Audit #295: free-text mask `[AuditRedact(AuditMask.FreeText)]` is in (SSN and phone
    shapes in search terms); page-flow test fixed; reviews done; merge expected about 01:00.
  - Persistence #281: review finished, new head fe00e62 in CI, merges in 25 to 40 minutes
    with its merge report; PR 3 (host on PostgreSQL) reviewed next.
  - Data: #277 merged (19d5f4c4, on the tie-breaker); fix PR **#306** open and green
    (juvenile check and JUVENILE mark through `ReadToDecide`, DPS dash); logo upload exists
    on the Configurations page since #277, no `/api/v1` route for it yet. Final 1.7 report
    after #306. **Then brief 1.19.**
  - NIBRS #275: master merged, migration regenerated, its one CI run started.
  - API citations #296 green, merging; then cases. Noted for API-1: a deleted record keeps
    its deleter's lock (every type).
  - Config #292 green, merging; PR 5 (new-agency setup) review found an account-takeover
    path that #300 already closes: told to build on #300's rule, not duplicate it.
  - Indices #307 open (property serials masked in audit criteria); PR 4 (property API)
    ready behind it. 1.18 PR 2 is #303, green, last review re-running. Arrests (web) #301
    green, review round 2 re-running. Locations (web) #274 re-running CI.
- 00:05 QA: #305 merged (afa9d92e): a11y push runs no longer cancel each other. Master's
  Accessibility run for 9999a06e passed. Round 8 started.
- 00:08 **1.7 finished** (Data): #306 merged (671311cc). Seven PRs: #231, #243, #255, #264,
  #270, #277, #306. Follow-ups routed 00:10: juvenile names in free text in exports
  (Permissions PR 4); `/api/v1` route for the print logo (Config, small); Print and Export
  buttons in `/app` (Incidents (web) builds the shared buttons after its shell PR, then
  the other React tracks add theirs). Data session `session_01NCKqUg183zJbNoUrByRj27`
  stopped.
- **00:06 new session: 1.19 records release and redaction**
  `session_01NCKqUjZ8iNiqBC98FCVt4Q` (`claude/sprint-release-119`, Opus 5.5 `xhigh`),
  spec-first. Permissions to send it the restriction model when PR 4's design settles.
- 00:07 rule book: a clean addition to a shared append-only list (`a11y.js` route list,
  `router.tsx`, `navigation.tsx`, `permissions.ts`) does not restart the checks (asked by
  Names (web) for #287).
- Restart replies still missing at 00:12: API-1, Incidents, Incidents (web).
- 00:07 to 00:15: Incidents #304 (Blazor review screens) in CI; API-1 #297 merged
  (4277eda7, defects), PR 7 locks next, then arrests parity, then "PR 15" POST searches;
  Incidents (web) #302 merged (d9d7210f, narrative take-over), shell PR is **#308**
  (`web/src/layout/areas.ts`: `requireRead` in each area route's `beforeLoad`,
  `landingEntry`). **When #308 merges, tell the React tracks to add `requireRead`.**
  All 17 restarted sessions have reported; none lost work.
- 00:20 Config: the account takeover of a jurisdiction admin (no home agency) by the first
  Admin of an agency they created is reachable on `master`, and #300's rule may pass it.
  Sent to Permissions 00:21: one clause in `UserRoleAssignmentRule` (a user with no home
  agency is managed by Super only), in #300 if it fits before 02:00, else first in the
  next PR. QA to reproduce and re-run it.
- **00:22 flaky required check** (QA, on 4277eda7): `web/e2e/incident-lifecycle.spec.ts:28`
  fails about 1 run in 3 with a 404 console error; cause `LifecycleBar.tsx` removing the
  readiness and review queries while their observers are mounted. Incidents (web) fixing
  it now on #308 (20 local runs first); QA carries it if #308 cannot merge in half an
  hour. Told all tracks at 00:25: a red crawl check on that test alone gets one re-run.
- 00:23 Names (web) #287 merged (89bc535): create a name with search before create. Its
  closing PR is next (record versions, the `profileSections` slot, docs).
- **00:27 #281 merged (f2f82c56)**: 1.6D PR 5, deploy plumbing. **The 03:30 deploy is the
  first through the new `deploy.sh`** (the image is still SQLite; no data moves). What to
  do at the checkpoint, from the Persistence track:
  - If the db container comes up, the Deploy step's log shows "The database is ready:
    16.x", the snapshot, "/health reports ...", and a block "Memory on the host (MB) and
    per container:" (`free -m` and `docker stats`). **Send Persistence that block** (gate 1
    of the cutover). Memory floor, read from the "available" column of the `Mem:` row:
    600 MB or more, go; 300 to 600, tell Persistence before the cutover; below 300, stop.
  - If it does not come up, the log shows "Starting the database container.", "The
    database did not become ready. Recent logs ...", "The database is not ready, so the
    deploy stops here.", a second attempt and a warning (expected on this first deploy),
    the memory block, and the step fails. Safe if there is no "Container
    authority-records-app-1 Stopping" line, no snapshot lines, and `/health` still reports
    the previous commit. Nothing to do on the host; send Persistence the step's log.
  - **After a successful deploy, hand-start "Demo reset" once** (`demo-reset.yml`,
    `workflow_dispatch`) and send Persistence pass or fail and the `free -m` block.
  - Persistence next: PR 3 (host on PostgreSQL), reviewed; then PR 4.

### 2026-11-27 00:26 hourly check

- No session `failed` or stalled since the 00:04 restart. 18 working (1.19 added).
- `master` tip 2340f53f. Accessibility push runs green through #306 (671311cc); runs for
  #287, #281, #291, #307 in progress (they take 14 to 20 minutes with the runners busy).
- Merged since 23:26: #285, #277, #286, #305, #297, #302, #306, #287 (89bc535), #281
  (f2f82c56), #291 (564dd2e1, 1.9 spec), #307 (2340f53f).
- Open and close to merging: #300 (about 01:00), #295 (about 01:00), #304, #292, #296,
  #275, #274, #301, #303, #308; my #293 (rule book).
- 00:24 Config: two more e2e failures on #292's crawl (`arrests.spec.ts:189`,
  `incident-create.spec.ts:34`: search pickers time out on first use). QA investigating
  ahead of round 8 (server slowness after #263/#298, or the tests); not to lengthen a
  timeout without cause.
- 00:26 rule book: any `.md` file is a shared document (asked by Incidents for #304);
  broadcast to API (both), Permissions, Audit, NIBRS, Config.
- 00:35 Permissions: the jurisdiction-admin case is in #300 (`ManagedBySuperOnly`).
- **Next: merge #293 when green so the rule book on `master` has tonight's rules; 03:30
  checkpoint deploy with the steps above.**
- 00:28 QA round 8 on 4277eda7: all pass (#285, #294, #289, #277 logo). Ruling 00:30:
  linking or unlinking an arrest or citation to a **Voided** incident is refused in the
  domain; Archived follows the Incident aggregate's own rule. Built in API PR 8
  (`IncidentLinkRules`: `record.voided`, `record.archived`); search filter
  `excludeVoidedAndArchived` lands with the API search PR. Arrests (web) #311 leaves
  voided incidents out of the picker.
- 00:28 to 00:45 merged: #301 (d28104e9, Arrests web: location, charges, versions), #303
  (d272af3a, protection orders application layer), #309 (07ba870b, API lock additions:
  `GET /{type}/{id}/lock`, `takenOver` on the refusal, `expectedHolderUserId`). Shared
  React lock code now belongs to Incidents (web): one PR to drop the workarounds.
- Open: #314 (property API, in CI), #311 (new arrest), #308 (shell + flake fix), #304,
  #300, #295, #292, #296, #275, #274, PR 8 (arrests parity) opening.
- Routed: lock advice vs take-over permission mismatch for a role with write but not
  records.read (API PR 7 follow-up with Permissions); `NarrativesSection` to
  `web/src/components` behind an adapter (Incidents web, after #308); `DuplicateReviewPanel`
  and `MatchCard` to components (Names web closing PR), for Arrests (web) PR 4b and 5b.
- **Three flaky or data-dependent tests in required checks tonight:**
  1. `incident-lifecycle.spec.ts:28` (delete then refetch 404): fix committed on #308's
     branch, 20 local runs in progress.
  2. `AuditWriterBusyTests...written_inside_the_write_timeout` (4 s wall-clock limit;
     4.035 s on a loaded runner, on #300): Audit to fix in #295 or straight after, and to
     say what happens in production when the write exceeds the timeout.
  3. `arrests.spec.ts:189` (and `incident-create.spec.ts:34`): the picker option for the
     test's own Draft never appears, both attempts, on PR runs of #292, #304 and #300;
     green on every master push run through d28104e9; QA measured the search at 130 to
     280 ms cold. Data- or order-dependent on PR merge refs. Arrests (web) and QA on it
     since 00:52; **#300 is blocked by it; decide by 02:30 how to land #300 if no fix.**
- 00:45 Incidents (web): the lifecycle flake fix is on #308 (20 of 20 locally). Real cause:
  the lock release invalidates the record's queries in the same tick as the delete, so an
  `enabled` computed at render time is stale; fix is `enabled` as a function of the cached
  record (`unlessDeleted(queryClient, id)`). Corrected pattern sent to Names, Locations
  and Arrests (web) at 00:47.
- 00:48 QA on `arrests.spec.ts:189`: cannot reproduce (a failing head built and run as CI
  does passed 50 of 50). Lead: the incident search reads `IncidentReadModels`; the failing
  job's app log shows `OperationCanceledException` in `AppDbContext.SaveChangesAsync`
  during immediate dispatch just before the failures; a failed immediate dispatch waits
  for the outbox. Actions 00:52: Arrests (web) adds a response capture and a bounded poll
  to both tests (small `web/e2e` PR; **send its SHA to #300, #304, #292**); **new session
  `session_01NCKqUgeCVgwPtxa8gVihLX`** (`claude/sprint-dispatch-cancel`, Opus 5.5 `xhigh`)
  investigates whether a request's cancellation reaches the post-commit dispatch and
  leaves a read model stale; reports within 30 minutes whether the hypothesis holds.
- #292: re-run green, then one more round for a real conflict with #303; in CI.
- 00:50 to 01:01 **`arrests.spec.ts:189`: cause still unknown.** Arrests (web) first said
  the search's substring match and cap of ten hid the Draft (commit 28febb44 on #311),
  then withdrew it at 00:58: the search orders by RecordNumber descending, so the Draft
  was first; 28febb44 is a hardening only. I had passed the first explanation to the
  owner, API-1, #300, #304 and #292 as the cause and corrected all of them at 01:00.
  The dispatch-cancel session reported at 00:53 that the cancelled-dispatch hypothesis is
  NOT the cause (no failed dispatch in two of three failing logs; the test's POST is never
  aborted); the mechanism is real but bounded (outbox redelivers within about 5 s).
  Now: Arrests (web) pushes a diagnostic commit on #311 (capture of the search, create and
  `/auth/me` responses; bounded poll), covering `incident-create.spec.ts:34` too; the
  dispatch-cancel session owns finding the cause and reports by 01:45; **02:30 decision on
  landing #300 stands.** Blocked PRs re-run once, then take the diagnostic commit.
- 00:50 QA reproduced the jurisdiction-admin takeover on master end to end (signed in as
  the taken-over account). #300's head 462d552f targets it.
- 00:52 NIBRS #275: one more round (migration after #303's AddProtectionOrders). Told 1.9
  and 1.18 to keep migration PRs behind it; go regardless at 01:45. NIBRS found the
  charge-in-effect rule refused DPS list-20 rows before 2025-09-01 (first import stamps the
  list's date); fixed in #275 (`ChargeEffectivePeriods`). Same misreading in
  `CaseFilingSupport` (NIBRS fixes in PR 3b) and the React `OffensesSection` warning
  (Incidents web switches to a server field NIBRS will add).
- 00:55 Names (web) closing PR is **#315** (delete flow, `DuplicateReview` to components,
  `createName`/`findMatches` to `web/src/api/names.ts`); merges within the hour.

## 2026-11-27 01:20

- **Merged 01:00 to 01:18:** #292 (Config PR 4b, `61c17763`), #308 (Incidents web shell and
  the delete/restore flake fix, `183b4f92`), #314 (property API, `fe23383e`, no migration),
  **#295 (Audit PR 4a, `9f750295`, 01:12: in before the 03:30 deploy)**, #293 (this rule
  book, `6855a0a6`: `master` now carries every rule to date).
- **Picker failure (`arrests.spec.ts:189`, `incident-create.spec.ts:34`): cause unknown.**
  Common factor: a `SearchComboBox` whose option never appears. #300's crawl was red at
  00:59 (arrests test) and again on the re-run (incident-create test, try and retry).
  The dispatch-cancel session showed its defect is real (draft **#322**, three failing
  integration tests on master, record missing from search for about 5 s after an aborted
  caller) but NOT this failure. **QA owns the cause since 01:15, answer wanted by 02:15**,
  with Arrests (web). Diagnostic commits `28febb44` + `7ece3e94` (branch
  `claude/sprint-web-arrests`, in #311) sent to Permissions, Config, Names, Locations, QA.
  Hypotheses, unconfirmed: search slower than 10 s on PR runners (per-search audit write);
  React Aria popover closed by an ancestor scroll before the answer arrives. If the second
  is confirmed, Arrests (web) fixes the shared component in its own PR.
- **#300 decision (made 01:15, replaces the 02:30 one):** the ruleset will not merge on a
  red required check and the test is not skipped, so #300 merges on the first green crawl
  on its head (now `d411ac5d`); re-run the failed job or push the diagnostics once.
- Broadcasts sent: #308's `requireRead` in `beforeLoad` (`web/src/layout/areas.ts`) to
  Names, Locations, Arrests (web). `unlessDeleted` moves to `web/src/api/deletedRecords.ts`
  (takes the detail key) with Incidents (web)'s Print and Export PR; tell the three tracks
  when it merges. Audit's note on nine- and ten-digit runs (`[SSN]`, `[PHONE]`) sent to
  Config, done in #319.
- Open: #317 API PR 8 (ready), #316 1.19 spec, #315 Names closing, #313 1.9 PR 2a
  (migration holds for #275 or 01:45), #312 1.6D PR 3, #311, #318 shared narratives,
  #319 Config PR 5 (waits for #300), #322 dispatch fix, #300, #296, #275, #274.
- Audit: no PR 4d; output confirmation (RecordOutput `Prepared` to `Completed` in the audit
  transaction) is in 4c, pending the Data track's answer.
- One-shot reminders set: 01:47 (cause report, migration go-ahead), 02:30 (#300),
  03:22 (checkpoint deploy).

## 2026-11-27 01:26 hourly check

- **Sessions:** 18 running or idle between CI events, none `failed`. Idle and waiting on CI:
  API-1 (#317), API citations (#296), Config (#319 waits for #300), Locations (#274),
  protection orders.
- **`master`:** Build & Deploy green through `6855a0a6` (#293); Accessibility push runs green
  through `fe23383e` (#314), `9f750295` and `6855a0a6` still running. Master push runs of the
  crawl have not failed once on the picker tests.
- **Merged 01:18 to 01:26:** #311 (new arrest in React, `5ab78e0f`; puts the diagnostic
  commits `28febb44` and `7ece3e94` on `master`, so PRs get them by merging master).
  Told Incidents (web) the "Add arrest" link `/app/arrests/new?incident=<id>`.
- **Picker failure, more evidence:** also red on NIBRS runs 45919133246 and 45914516844 and
  Persistence #312 run 45920706442 (offense picker "theft", or the location picker's "Clear
  the location"). The app log of run 45916720600 has no visitor-cap line, no exception, and
  one EF warning 10102 (Take without OrderBy): sent to QA as a lead (an unordered capped
  lookup). Arrests (web) lead: React Aria popover closed by an ancestor scroll. NIBRS and
  Persistence told to stop reproducing and send leads to QA.
- **Board:** version 31 at 01:27 (helper `board_update.py` + `update.json` in the scratchpad:
  `python3 board_update.py update.json && python3 board_data.py`, then publish).
- **No new sessions started this hour:** every PR is taxed by the picker failure and the
  account hit its usage limit at 23:36; start Citations in React when #296 merges.
- My message times at 01:15 to 01:33 ran up to seven minutes fast again; check `date -u`.

### Notes held during #293 CI

- 01:19 Names (web) found two form defects (20x e2e run): (a) reset gated on render-time `formState.isDirty` wipes what was just typed when a newer read lands (names editor, fixed in #315 `52af1a67`); (b) `reset(defaults, { keepDirtyValues: true })` without `keepDirty: true` sets `isDirty` false in react-hook-form 7.66, so `IncidentScreen.tsx:163`'s leave guard and `baseVersion` go wrong after a newer read (stale save not refused). Sent to Incidents (web) as a defect ahead of its next PR (failing test first; rule into the conventions skill); Arrests and Locations (web) check their forms. Owed: when Incidents (web) sends the PR number, point Arrests and Locations at the rule.
- 01:19 Names (web) adds a run-demo skill line: `Demo__Visitors__MaxNewAccountsPerHour=0 DEMO_CREATE_LIMIT=1000` for repeated multi-user runs (120 new visitor accounts an hour).
- #323 is the open state PR (draft, unsubscribed).
- 01:24 **#300 found a real conflict with #303** (protection orders gave Supervisor/Records permissions Admin lacks, so under D37 no default Admin could assign those roles; nobody could assign Records). Fix on `ab784933`: Admin holds by default every agency permission another default role holds except `RolePermissions.RestrictedAccess` (now `protection-order.confidential`); `AdminRoleDefaultsTests`; assigning a role with a restricted permission the administrator lacks follows D27's mode (default Warn: allowed, never to oneself or outside one's agencies, logged; PR 7 Enforce refuses); role edits stay strict. **Conductor accepted as sprint default; owner's list: D37 refinement.** Asked Permissions to confirm the warning is an access-audit row, the refusals have tests, and the RestrictedAccess rule is written where 1.19/1.20 find it. Diagnostics are on #300's branch.

## 2026-11-27 01:42

- 01:28 to 01:40 merged: #316 (1.19 spec), #274 (Locations web, `b8eb14a8`; sends `expectedVersion`), #324 (React review slot, 1.1 PR 5b, `3481d2b1`; new `web/e2e/incident-review.spec.ts` uses seeded draft #10007).
- 01:29 1.19 spec: Records holds all release permissions, Admin none: clashes with #300's `AdminRoleDefaultsTests`. Told Data to settle with Permissions (my recommendation: restrict only issuing and withheld-content permissions). Pseudonyms (CCP 58.103(d)(1)) must show on all records: **owed** to Incidents, Names and front-end tracks when 1.19 PR 2 (`GET /api/v1/incidents/{id}/pseudonyms`) merges. Data narrows the `[Rr]elease/` ignore rule.
- 01:31 #300 head `92c58220`: restricted grant now writes an access-audit row (`Account` / `RestrictedAccessGiven`, Warning), written before the save, fail closed; refusals tested. Merges on first green crawl.
- 01:34 picker failure: sessions cannot read e2e-report artifacts (proxy 403 on the blob host); QA puts failure evidence into the job log via a shared afterEach (small web/e2e PR, first). Pattern: the failing picker is the second `SearchComboBox` of the test. Latency alone does not reproduce. Separate test race: `chooseFirst(page,'Location','Ave')` matches the "New location from..." action when results are slow (QA fixes; check whether Enter-before-results is also a product defect). NIBRS reproduced locally 1 in 12 on #275, 0 in 8 on master. Dispatch-cancel session released from the hunt; finishes #322.
- 01:40 **Ruling, amendments (1.1 PR 3):** three PRs by the Approval track: 3a server endpoint + flag, nothing enforced; 3b Blazor and React Modify switch to it (Incidents web reviews the React part), e2e helpers updated; 3c enforcement. Spec to settle: links to an Approved incident (my default: not an amendment, audited), every child write path frozen in 3c, reason text masked in audit.
- API-1 can make `expectedVersion` required once #315 (names) merges: incidents, arrests, locations already send it.
- 01:40 #312 merged (1.6D PR 3, host can start on PostgreSQL, `2a2439a3`; demo still SQLite;
  new non-required "PostgreSQL smoke" workflow). EF warning 10102 is NOT a picker search
  (`CreateNameHandler.cs:234` `.Take(2)` uniqueness check): that lead is closed. Persistence
  reproduced the picker failure once locally, on the first run straight after `--fresh`.
- 01:41 The owner was shown a network-access prompt from a child session (not from me),
  almost certainly the Actions artifact blob host. Told the owner it is safe to decline:
  QA's job-log evidence makes it unnecessary. If it was approved, remove the host at
  close-down.
- Rule book: four rules added (D37 and RestrictedAccess; forms that refresh from a read;
  a context per call in circuit-lived services; e2e failures explain themselves in the log).

## 2026-11-27 01:58

- 01:46 **#275 merged** (NIBRS arrestees and Group B, `32042b68`, migration AddNibrsArresteeSegment) on the tie-breaker (clean trial merge, local audit tests). #313 (1.9) and #321 (1.18 PR 3) told to regenerate on top; second to merge regenerates again. NIBRS next: PR 3b with `GET /api/v1/charges/in-effect` (**owed**: its PR number to Incidents web).
- 01:45 **Read-model lost update** (found by Names web, 1 in 30 on names.spec take-over). Cause read from code by the dispatch-cancel session (`session_01NCKqUgeCVgwPtxa8gVihLX`): the immediate dispatch never marks the outbox row processed, so `OutboxProcessor` redelivers every event later and out of order with newer saves; details projectors write the event payload, so an older save regresses the row; `RecordVersionBehavior` stamps the aggregate's version on the stale content, so the save check passes and the stale values overwrite. Affects incidents, arrests, citations, locations, names. Demo data can be damaged (rare; until the nightly reset). **Approved fix:** PR A (no migration): projectors write from the aggregate's current state; mark the outbox row processed after a successful immediate dispatch; shared replay test per record type. PR B (migration): read model stores the ContentVersion of its content and that is what DTOs carry (agree with API-1; tell Persistence). Target: PR A before the 09:30 deploy. Asked whether replay lag after `--fresh` explains the picker failure.
- 01:46 1.19: pseudonyms: (b) now (release copies and prints substitute; internal screens show the true name plus a marker), (a) internal substitution is a statutory duty for CCP ch. 58 subch. C, D, F (58.208 carve-out only for family violence): follow-up D26, to be a roadmap item and a skill row; on the owner's list. `records.pseudonym` keeps only its write meaning.
- Board version 32 at 01:47.
- 01:50 **#300 merged** (D37 guards, `c3ecfd82`): both deadline PRs (#295, #300) are on master for the 03:30 deploy. 02:30 reminder cancelled. Permissions next: module-switched-off problem code + `switchedOffModules` on `/auth/me` (**owed**: tell Incidents web when it merges), then PR 4a. Owed by Permissions: QA re-runs the privilege cases on master.
- 01:50 NIBRS PR 3b is #329 (draft, no migration): `GET /api/v1/charges/in-effect?on=&ids=`; Incidents (web) has the route.
- 01:53 QA: the picker failure is on master's code (docs-only #320 failed `arrests.spec:189`
  on both tries); master push runs were green by luck. Job-log hook is **#320**
  (`web/e2e/test.ts`, every spec imports `test`/`expect` from `./test`); merges on green;
  **owed: broadcast "merge master"** to tracks with open web PRs. QA names the cause from the
  first red run after it. `trace: 'off'` in `web/playwright.config.ts`, so artifacts hold no
  network evidence anyway. QA fixes the Location 'Ave' race in its own tiny PR after #320.
- 01:53 The network prompt was QA's; the owner approved it;
  `productionresultssa0.blob.core.windows.net` is now in the environment's allowed hosts and
  bought nothing. **Remove at close-down** (update_environment, remove_allowed_hosts) or
  sooner if the owner says.
- 01:54 and 02:00 "PostgreSQL smoke" (not required, new with #312) fails intermittently on
  web-only PRs: shared-context use on PostgreSQL in `PageRefusalResultHandler.HandleAsync:42`
  (#315) and `UserLookupService.GetDisplayNamesAsync` from `GetRecentActivityHandler`
  (`Index.razor:379`, #327). Persistence asked for a sweep, not a fix per sighting.
- 01:55 #313 (vehicle record) regenerated on #275, in CI.
- 01:58 NIBRS report, unverified: charge handlers load by id with no agency check
  (cross-agency link/edit/deactivate with a known GUID). Sent to Permissions for PR 4a.
- 02:00 Arrests (web) review found the draft-only delete rule (owner, 26 Nov 20:00) is not
  enforced server-side for arrests (`SoftDeleteArrestHandler`, `Arrest.SoftDelete`); sent to
  API-1 (and citations session to check `Citation`). Also a link-specific refusal code for a
  save that stages a link to a Voided/Archived incident. Asked both API sessions where #317
  and #296 stand.

## 2026-11-27 02:26 hourly check

- 02:00 Rule: the OpenAPI snapshot does not force a CI round by itself (trial merge, regenerate, no diff, API tests); draft-only delete lives in the aggregate. Both in the rule book on the branch (#323); broadcast to both API sessions, NIBRS, property, vehicle, protection orders, Data, Config, Approval. Not yet told: Permissions, Audit (tell at next contact).
- 02:02 QA re-ran the privilege cases on master `c3ecfd82`: A, B, C, the grant of a role with permissions the granter lacks, and the reset of a more privileged user's password are all refused (checked in auth.db). Not yet run: a Roles-page edit adding a permission the editor lacks (round 10).
- 02:05 #318 merged (`a018b289`): `web/src/components/formRefresh.ts`, shared `NarrativesSection`. Told Arrests, Locations (Names knows). Shell focus defect (`useFocusOnNavigate` in `web/src/routes/base.tsx` refocuses the h1 on a same-path replace navigation): assigned to Names (web) after #315.
- 02:10 **Home page race, in the 03:30 deploy:** #304 put `ReviewQueuesSection` on `Pages/Index.razor`; it and the recent-activity load both use `IUserLookupService` on the circuit-scoped `AuthDbContext` concurrently; `GET /` intermittently answers "Something went wrong" (seen in "PostgreSQL smoke" on #315, #319, #320, #322, #323, #327, #329; provider-independent). **Persistence owns the fix** (`UserLookupService` takes its own context per call), urgent small PR aimed at 03:15; Approval told not to duplicate. QA measures the failure rate on master at about 03:10 (20 loads at each width). Deploy at 03:30 goes ahead either way; the visitor check may trip and roll back, in which case re-run once.
- 02:08 #319 (Config PR 5, new-agency setup) merging on the three required checks.
- **Sessions:** 18 active, none `failed`.
- **`master`:** Build & Deploy and Accessibility push runs green through `a018b289` (#318);
  runs for #322 and #327 queued or running. **CI is the bottleneck now:** runs queue for
  minutes (a Build run took 20 minutes end to end at 02:04); 16 PRs open. Each push starts
  four workflows since #312 added "PostgreSQL smoke". To do: ask Persistence to limit that
  workflow (master pushes, and PRs that change non-web code) in the sweep PR; I push this
  branch once an hour, not after every note.
- **Merged 02:05 to 02:26:** #318 (`a018b289`), #322 (dispatch token, `04857cd3`), #327
  (arrest lifecycle in React, `b3ac711d`).
- **Home page fix:** now inside #328 at `9ba51fa` (`UserLookupService` through
  `AccountsContextLease`; test of 40 concurrent lookups fails on the old code). #328's
  reviews are done; CI queued. Approval stood down on the cherry-pick (fallback: the two
  files `AccountsContextLease.cs` and `UserLookupService.cs`). Persistence confirmed #328
  changes nothing at start-up on the SQLite demo host. Reports at 03:10.
- **Read-model lost update:** PR A in progress on `claude/sprint-dispatch-cancel`: failing
  replay test written; (c) mark-processed done; (a) state-based projectors being built. PR B
  agreed with API-1 (it drops "Record versions from the read models" from its own list).
- **Amendments:** PR 3a is #333 (draft): recorded, not enforced; spec answers: links are not
  amendments; narratives stay fixed inside an amendment; write paths listed for 3c.
- **API:** #317 gets `arrest.delete.not-draft`, `incident.link.voided`,
  `incident.link.archived` (with `incidentId`); `citation.delete.not-draft` in #296. PR 10
  serves `GET /incidents/{id}/actions` and `GET /arrests/{id}/actions`. Incidents (web) #332
  offers Add arrest on Archived until #317 lands; hides it next PR. Arrests (web) to handle
  `incident.review.pending` in its incident picker.
- **Permissions:** charge cross-agency writes are closed on the 4a branch (D32). #331 ready.
- **Board:** version 33.
- **Owed broadcasts:** #320 merged -> "merge master" to open web PRs; 1.19 PR 4 -> pseudonym
  marker to Incidents, Names, front end; Permissions #331 merged -> Incidents (web);
  #296 merged -> start Citations in React; #315 merged -> API-1 may require `expectedVersion`.

## 2026-11-27 03:26 hourly check (written 03:45)

- 02:27 #329 merged (NIBRS PR 3b, `754b0a43`): charges carry statute dates; `GET /api/v1/charges/in-effect` live; Incidents (web) told. NIBRS next: PR 4 Texas addendum (migration AddTexasNibrsAddendum).
- 02:30 Rule: a green migration PR need not regenerate for an unrelated migration (conditions in the rule book; committed locally, **push at the next hourly check**). Told #313, #321, #333, NIBRS; Persistence may veto.
- 02:29 Asked Persistence to limit "PostgreSQL smoke" to master pushes and PRs that change non-web code, in the sweep PR.
- 02:33 Persistence: no veto on the migration rule (PR 6 generates InitialPostgres from the model). Every migration PR states "Data steps: none" or what they do; told #313, #321, #333, NIBRS.
- 02:35 Defect in the shared `useRefreshFromRead`: react-hook-form's reset sets `isSubmitting` false mid-save, so Save comes back and a second PUT can go out; also drops field errors. Incidents (web) fixes the hook in a small PR after #332; Locations (#326), Names (#315) and Arrests (#335) guard locally with a `saving` flag. **Owed:** tell the three when the hook fix merges.
- 02:35 #321 merged (protection-order history, `1292291a`, migration AddProtectionOrderHistory). Orders have no read model.
- 02:37 Ruling: a typed reason (amendment, void, reopen, take-over) is record content and stays readable; the audit copy gets the SSN/phone pattern mask, in one place (`AuditLogEntryFactory`), Audit 4b part 2, with a coverage test over `…Reason`/`…Comments` event properties.
- 02:38 Audit #330 out of draft; merge expected 03:15 to 03:30. NIBRS PR 4 is #334 (migration adds `Incidents.TexasFamilyViolenceOverride` and `IncidentTexasSexOffenses`; data steps none). Arrests PR 5b is #335. Amendments 3a is #333.
- 02:40 #296 took another round on a real conflict in `web/openapi/v1.json` and `ARCHITECTURE.md`; draft-only delete for citations is in it. Idea, not yet assigned: put the endpoint lists in ARCHITECTURE.md and CLAUDE.md one item per line so API PRs stop conflicting on one sentence.
- 02:41 **#328 merged** (`1b2790e1`): home-page context fix is on master for the 03:30 deploy; first green PostgreSQL smoke since the race. Approval stood down. QA confirms on a fresh demo at about 03:10. Persistence next: sweep PR (admin services, `Task.WhenAll`, architecture test, smoke path filter), then PR 6 after gate 1 (memory block + one Demo reset, **owed after 03:30**) and a merge hold.
- 02:45 Permissions told the snapshot refinement late (#331 was green on `7d95b02a`). 4a ready locally (five of six access-review gaps fixed).
- 02:45 Protection orders PR 4 is #336 (HTTP API, no migration). **For QA's flaky list (owed):** `Infrastructure.IntegrationTests` `CaseManagementFlowTests.Screening_queue_sorts_by_weighted_score_and_flags_cases_under_the_threshold` failed once in a full local run, passed alone 3 times and in its class 114/114.
- 02:45 QA: home page on a fresh demo with `1b2790e1`: 0 of 40 failures, "Reports needing you" rendered. #315 (Names closing) merged. #320 took another round (spec import lines); merge about 03:20.
- 02:50 QA found `ObjectDisposedException` in `Shared/KeyboardShortcutHandler.razor:22` (page left while shortcuts.js imports). QA's order after #320: (1) incident-create fixes, own PR; (2) shortcut-handler fix + one-item-per-line docs, one PR.
- 02:52 **Regression on master since #318 (in the 03:30 deploy):** `incidents.spec.ts:74` fails 2 in 10 locally; the React incident editor finds the form clean right after typing and Release discards the edit without asking. Sent to Incidents (web) as top priority, to fix in the hook PR with the `isSubmitting` and `keepErrors` fixes. **Known issue to state in the 03:30 deploy note.** A PR whose crawl is red on it re-runs once.
- 02:48 #313 kept its migration under the 02:30 rule after #321; in CI.
- 03:00 Persistence sweep is **#338** (draft, in review): admin services and two charge validators take a context per call; `ScopedContextHolderTests` architecture test (a new scoped service or validator injecting `IApplicationDbContext`, or anything injecting `AuthDbContext` or `UserManager`, fails Build & Test, naming `AccountsContextLease` or `IApplicationDbContextFactory`); PostgreSQL smoke limited to master pushes and PRs that change non-web code. **Owed when it merges:** broadcast the architecture-test rule to every server track and add it to the rule book.
- 03:03 **#317 merged** (API PR 8, `4a0245d2`): arrest parity, `arrest.delete.not-draft`, `incident.link.voided` / `incident.link.archived`. API next: PR 15 (search text out of URLs), PR 10 (allowed actions), PR 12a (name profile).
- 03:03 Master's Accessibility push run for `c9a01117` (#315) was red on `incidents.spec.ts:74` (the #318 hook regression, intermittent; five green master runs before it). #331 re-running once. Permissions cannot open 4a until #331 merges (one branch).
- 03:05 Property React screens: draft **#339** (also sends `expectedHolderUserId` from the shared takeover hook for every record type; asked it to tell Incidents web before merging).
- 03:06 1.19: roadmap item **1.27** (pseudonyms on internal records) and the duties row are in #325; told Data the migration rule.
- 03:09 **#320 merged** (`e2dd2daf`): failed e2e tests print a failure report to the job log; specs import from './test'. Broadcast sent to Incidents, Arrests, Locations, Names (web) and property. QA next: incident-create fix PR; then shortcut handlers + `DriversLicenseScanPanel` + docs in one PR.
- 03:09 Read-model **PR A is #340** (draft): six projections write from the record's current state; delivered events marked processed (the seed's ~6,000 events no longer replay after `--fresh`, which may also remove the first-run-after-fresh picker failure); in review and CI. PR B after it.
- 03:10 #333 merged (amendments 3a, `18b7ab8c`); 03:13 #335 merged (arrest narratives in React, `d2327dfe`); 03:18 #319 merged (new-agency setup, `11a8a93a`). QA's incident-create fix is #341 (draft). LocationPicker "action before results" product defect fixed by Locations in #326 (`aa6579f9`, in `SearchComboBox`).
- 03:19 **Master's Accessibility crawl red on every push run since #315** (`c9a01117`, `4a0245d2` red; `1b2790e1` and all before green) on `incidents.spec.ts:74` and `incident-create.spec.ts:54`, both tries. I had told Permissions it was not #315; corrected. Names (web) bisecting #315; Incidents (web) and QA reading reports. Broadcast to all tracks: no re-runs for those two tests until I say master is green. Blocked: #331, #326, others. Evidence for :54: `GET /api/v1/charges?q=theft&effectiveOn=…` answers 200 with results, no option rendered (client side). `gh api repos/…/actions/workflows/<file>/runs --jq` gives a compact run list (use it instead of the MCP list).
- 03:21 **Checkpoint deploy triggered** (`deploy.yml`, workflow_dispatch, master at `11a8a93a`). Build & Test green on master through `18b7ab8c`. Known issues to state: React incident editor can discard an edit on Release right after typing; offense picker in React New incident may show no options; both under repair.
- 03:23 **Retraction.** "Constant since #315" was wrong: of eleven crawl runs started since 02:41, seven passed (heads containing #315) and four failed; #315 touches only names files. The two failures are intermittent, about one in three. All tracks told: re-run the failed crawl job (up to twice), merge on first green. Names released from the bisect. Cost: about twenty minutes of held merges and two rounds of broadcasts. **Check the run list (`gh api …/runs --jq`) before stating a rate or a trigger.**
- 03:21 #313 merged (vehicle record, `c18abc75`, migration kept under the 02:30 rule; six declines listed for the owner). Next 2b. Property's `PropertyItem.VehicleId` follow-up can start.
- 03:20 Deploy run 45933615067 queued (master `11a8a93a`). Reminder at 03:34.
- 03:23 **Cause of `incidents.spec.ts:74` found and fixed** (Incidents web, commit `315f61cb` on #318 was the cause): `useRefreshFromRead`'s full `reset(defaults)` emptied react-hook-form's field registry for a render; a keystroke in that window was dropped, the form stayed clean, Release discarded the edit. Fix on **#332** (`a373ff4d`): `keepFieldsRef`; `useRefreshFromRead(form, latest, { paused })` holds reads during a save; `keepErrors`, `keepIsSubmitted`, `keepSubmitCount`; tests incl. `formRefresh.race.test.tsx`; 30 of 30 e2e locally. **Owed when #332 merges:** tell Locations, Names, Arrests, property to pass their saving flag as `paused` and drop local guards; redeploy.
- 03:25 Names' numbers: `:74` and `:54` fail 1 in 10 at `1b2790e1` and 1 in 5 at `c9a01117` locally: #315 not the trigger.
- 03:27 **#341 merged** (`aebf00b9`): incident-create's Ave race fixed; the offense step now searches "theft of trade secrets" (one match) instead of "theft" (90-odd, picked by position while loading: Incidents web's reading of `:54`). QA reads master's `e2dd2daf` run for the report.
- **Sessions:** all 18 reported within the hour; none failed (list not re-read this hour).
- **Deploy:** run 45933615067 (master `11a8a93a`): Front end and Build & Test green by
  03:36:40; Publish Image queued since then (CI queue). Reminder 03:53. **After it: memory
  block and one Demo reset to Persistence (gate 1); then a second deploy** for #332/#341.
- **Merged 03:27 to 03:45:** #337 (focus after navigation, `d8ad34d`), #332 (hook fixes,
  Print/Export, Add arrest, `92466035`). Broadcast 03:42: both e2e fixes are on master; a
  red crawl on those tests needs master merged, not a re-run (a re-run reuses the old merge
  commit).
- **#340 narrowed:** (c) (mark delivered events processed) taken out after review: link
  rows, mugshots and the state-based projections without a re-check rely on the ordered
  replay to heal. Same session takes, in order: #340, PR B (ContentVersion), then converting
  the remaining projections and restoring (c).
- **#330 / #338 collision settled:** #330 first; #338 merges master and keeps the audit
  proxies outside its per-call lease. **Owed when #330 merges:** broadcast its tighter
  `RequestAuditCoverageTests` (Search/List text properties need `AuditRedact(FreeText)` or
  `AuditKeep`; List items implement `IAuditSubject`) and the `UpdateAsync` tuple return.
- **#296 priority until 04:05:** API-1 (PR 15, PR 10), #331 and #336 hold their merge until
  #296 is in. **Owed:** release them when it merges.
- **Next items when React tracks finish:** Names asked to choose Cases in React or Admin
  screens; Arrests asked to choose Citations in React or Home; Locations finishing.
- QA: PR 2 is #346 (three disposal races, one-item-per-line docs, report shows the test's
  page first). Arrests PR 4b is #347. Amendments 3b is #345.
- Board version 34.

## 2026-11-27 04:26 hourly check

- 03:45 #343 merged (Config: print-logo API routes, `91d7c837`); next PR 6, the React setup wizard at /app/agencies/setup.
- 03:47 **Partial merge freeze** (all 17 other sessions told): until #296 merges, no PR merges that touches `web/openapi/v1.json`, `ApiContracts.cs`, `ApiProblems.cs`, the http-api-conventions skill, ARCHITECTURE.md or CLAUDE.md. #296 went dirty a fourth time after #343 and #332. Citations session merges master, pushes, sends me the head; **owed: broadcast the release when #296 merges; #346 (one-item-per-line docs) merges next.**
- 03:50 #296 pushed at `151545a0` (master `91d7c837` merged; one conflict, ARCHITECTURE.md). Merges on first green. QA holds #346, protection orders #336 (green), Permissions #331 (`d25baf1a`, in CI) under the freeze.
- 03:54 **CI is saturated:** 46 runs in progress, 28 queued; the checkpoint deploy's Publish Image job queued since 03:36:40. Cancelled the queued PostgreSQL smoke runs on web-arrests, web-incidents, web-locations and this docs branch, and this branch's other runs. Asked QA (in #346) and Persistence (in #338) to give master pushes one concurrency group with `cancel-in-progress: false` for the crawl and the smoke (one running, newest pending, intermediate commits skipped). **Do not push this branch more than once an hour.** Reminder 04:02 for the deploy.
- 03:59 Deploy: Publish Image done 03:59:27; Deploy to Lightsail (job 140303330323) queued. Reminder 04:10.
- 04:04 **Locations in React: FINAL REPORT** (#274, #326 `2933b348`). Left out: relationships view, open by record number (no API lookup), possible-duplicate POST (1.12), map with a real key. Follow-ups: (1) `SoftDeleteLocationHandler` should clear the lock server-side (Opus xhigh; **owed to API-1**); (2) location by record number lookup in /api/v1 (**owed to API-1**); (3) relationships view in React; (4) manual map QA with a real key; (5) fold LocationScreen's own `saving` into the hook.
- 04:06 **New item: Citations in React** assigned to the Locations (web) session (`session_01NCKqUgeJS1mmTmXjH1a7U9`, branch `claude/sprint-web-locations`, Opus 5.5 high): spec `Documents/specs/web-citations.md` first. Board: add a track row.
- QA put the master concurrency change for `a11y.yml` in #346 (`8b6aff78`). Persistence's smoke already has it.
- 04:14 **#296 merged** (citations API, `efa1bee9`). **Freeze lifted 04:16** (all tracks told; trial-merge check stays). Citations in React spec is draft #351 (Locations session). Citations session next: cases PR, also carrying the incident link rule on citation paths. Open thread from #296 for Permissions: the charge statute follows `citation.read`. API-1: #342 (PR 15) green and merging; PR 10, 12a, 12b queued.
- 04:14 **Checkpoint deploy succeeded** (run 45933615067; started 03:20, done 04:14:29 after CI queue waits): master `11a8a93a`; db ready 16.16; snapshot; `/health` Healthy at that revision; "Deploy check passed."; memory: available 1100 MB (app 262 MiB, db 47 MiB of 512, caddy 18). Sent to Persistence 04:18: **gate 1 part one = go**. Demo reset started 04:17 (owed: result to Persistence). Second deploy after it (for #332). Reminder 04:25.
- 04:16 **Configuration 1.26: FINAL REPORT** (#350 React setup wizard merged, `7a006d27`). Left for later: first-administrator step (after 1.5), roles and units steps (1.3R), unit tree export, open Blazor session keeps its claims until sign-in (1.5), no jurisdiction-admin demo account so the crawl cannot reach the wizard. Follow-ups: a demo or e2e jurisdiction-admin account (Opus xhigh); first-administrator step (Opus xhigh). Session stopped.
- 04:17 **New session: 1.16 warrants**, `session_01NCKqUgMpVX89SP313Af3nM`, branch `claude/sprint-warrants-116`, Opus 5.5 high. Spec first (`Documents/specs/1.16-warrants.md`).
- 04:16 #334 merged (NIBRS Texas addendum, `8cfbe7c0`, migration kept under the rule). NIBRS next: PR 5 report status and resubmission (migration).
- Citations in React (#351): API gaps placed: link rules in the cases PR; `StateProfile` booleans in a "citations to page parity" PR after it.
- 04:19 Protection orders found `SelectField` (web/src/components/fields.tsx) popover has no overflow: one click on a long list can select the option under the pointer. Fix (`overflow-y: auto` on `.popover`) to go in its first web PR (5a), with a component test; Incidents (web) takes it if 5a is over an hour away.
- 04:20 #347 merged (Arrests web PR 4b, last slice, `a9ca55ee`); docs PR then final report. #325 merged (1.19 PR 2, `18c3e954`; migration kept under the rule; data steps none). Cases API is draft #352 (36 routes; citation link rules). #345 (amendments screens) green but for the crawl. #330 took a round for a conflict in `CitationDto.cs`. #346 has master merged (`78f705b3`). #340: its own red (`locations.spec.ts:202`) fixed in `6d98380c`.
- 04:22 **SQLite shared-cache table-lock deadlock** (Approval track: 1 in 50; requests hang exactly 30 s then 500; `SQLite Error 6: 'database table is locked'`; `Cache=Shared` in the Dockerfile, run-local-demo.sh, dev defaults). **Persistence chose (b):** leave until the cutover; expected cutover deploy 08:30 to 09:30 UTC; **if PR 6 has not merged by 10:00 UTC it drops `Cache=Shared` for file databases then.** Known issue until then; QA told the signature.
- 04:18 **Demo reset passed** (run 45938935299): reset to the seeded set at 04:18:13, health and deploy check passed; no memory block in a reset log. Sent to Persistence 04:26 (gate 1 part two).
- 04:18 #331 merged (module-switched-off answer, `79764d05`) (**owed:** tell Incidents web the code and the `/auth/me` field if Permissions has not). 04:23 #349 merged (Incidents web, `8ac99886`).
- 04:24 **Second deploy triggered** (deploy.yml, master at `8ac99886` or later) for #332 and everything since `11a8a93a`. Reminder 04:50.
- **Sessions:** every track reported within the hour; none failed. New: 1.16 warrants
  (`session_01NCKqUgMpVX89SP313Af3nM`). Finished this hour: Locations (web) (now Citations in
  React), Configuration 1.26.
- **`master`:** Build & Test green through `2933b348` (04:04); six later merges queued or
  running. CI: 18 in progress, 14 queued at 04:26 (down from 46 and 28 at 03:54).
- **Open PRs (13):** #330 audit (ready), #342 API PR 15 (ready), #336 PO API, #338 sweep,
  #339 property React, #340 read models, #344 vehicle 2b, #345 amendments screens, #346 QA,
  #348 names hook switch, #351 citations React spec, #352 cases API, #323 this.
- **Gate 1 for the PostgreSQL cutover is met** (deploy memory, db container, Demo reset).
  Gate 2: when PR 6 is green and reviewed, Persistence asks for a hold on PRs that change
  the EF model or carry a migration, then a solo deploy of PR 6's merge commit. Expected
  08:30 to 09:30 UTC.
- **Owed:** second deploy result and memory sample to Persistence (reminder 04:50); broadcast
  when #330 merges (tighter audit coverage test; `UpdateAsync` tuple) and when #338 merges
  (architecture test for scoped context holders); when #346 merges (lists one item per
  line); Locations' follow-ups 1 and 2 to API-1; next items for Names (Cases in React or
  Admin screens) and Arrests (Home or Cases) after their final reports; board known-issues
  line for the SQLite table lock.
- Board version 35 (04:18).

## 2026-11-27 05:26 hourly check

- 04:33 **Master red** (found by Persistence building `8ac99886`): `AgencyModulesTests.Switching_records_release_off_refuses_the_request_log_but_keeps_recording_pseudonyms` expected `UnauthorizedAccessException`, got `ModuleSwitchedOffException`. #331 (04:18) and #325 (04:22) were each green. **Fixed by the conductor in #323** (`285b127f`: the test asserts the module refusal; 13 of 13 locally), marked ready, in CI. Broadcast to all 18 sessions at 04:37. **Owed: merge #323 on green and broadcast "merge master".** The second deploy (triggered 04:24) will fail its Build & Test on this; **re-trigger the deploy after #323 merges.**
- 04:28 #349 merged (Incidents web: Open/Close per `openNeedsApproval`/`closeNeedsApproval`; Add arrest off on voided and archived). Persistence: #338's guard caught a new circuit-shared holder from #319 (`AgencyDirectory`).
- Suggested to Permissions: one shared theory over `ModuleCatalog.All` proving the switched-off refusal for every module.
- 04:33 **#346 merged** (QA, `78edd198`): lists one item per line; three disposal-race fixes; failure report shows the test's page first; master's Accessibility runs one at a time (newest pending).
- 04:34 **Names in React: FINAL REPORT** (#251, #260, #272, #287, #315, #337, #348 `23e4d7dd`). API gaps list (identifier search, aliases etc., description history, proposed updates, mugshot gallery, licence barcode, merge/unmerge, relationships) → API track (PR 12a/12b queued). Nit for the hook: second reset does not keep errors (sent to Incidents web).
- 04:39 **New item: Cases in React** assigned to the Names (web) session (`session_01NCKqUhhB7KoNJ4f7ipo1UK`, Opus 5.5 high); API is #352 (draft). Spec `Documents/specs/web-cases.md` first.
- 04:35 Permissions 4a is **#354** (draft): D30 deleted records, D31, D32 charges, D35 merge counts, D41 charge statute; it also carried the red-test fix (told to take master's after #323).
- Remaining React choice for Arrests (web) after its final report: Home page in React.
- 04:38 The Names (web) session declined a next item (its brief says report and stop). **New session: Cases in React**, `session_01NCKqUgWGFHs6AFLVD37AXR`, branch `claude/sprint-web-cases`, Opus 5.5 high; its brief allows a next item by message. (Correct the earlier note: Cases is NOT with the Names session.) New briefs should always say a next item may come by message.
- 04:37 Warrants spec is **#355** (draft). **Conductor ruling:** `SealedWarrantNotice` default `RestrictedNotice` ("restricted warrant on file: do not release; contact the warrants unit", no details), alternative `Hidden`; my brief had pushed it to `Hidden`. For the owner's list. Asks of Names/Arrests/Citations screens kept in its spec as a PR 6 list; juvenile-subject question put to Permissions.
- 04:40 Permissions added a theory over every switchable module in `ModuleCatalog.All` (refusal names the module) in 4a (#354).
- 05:00 **#323 merged** (`9f6de4cd`): master green again after 38 minutes (04:22 to 05:00); the rule book on master now carries every rule to 02:30. Broadcast to all 19 sessions at 05:01 (merge master, push once). Branch fast-forwarded to master; a new state PR opens at the next push. **Deploy re-triggered at 05:00** on master `9f6de4cd` (the 04:24 run was cancelled); owed: memory sample to Persistence, checkpoint row on the board.
- 04:45 Protection orders: an address-exposure hole (a correction removing a protected person exposed the shared address) found by its access review; on master in the application layer since #303, unreachable until #336. **Ruling: the fix goes into #336** (refuse to non-holders of `.confidential`; would-show check for holders; three flow tests). Neighbours checked (merge/unmerge keep party ids; termination etc. do not touch parties). Residual D11 accepted.
- 04:45 `SelectField` overflow fix is on Incidents (web) #353 (`6bccb9f6`, component test + e2e).
- 04:54 Cases in React spec is **#356**. API gaps sent to the cases API session; **approve/return-closure carry no request id or version** escalated as a defect for #352 or the PR right after; asked the Approval track whether incident review approve/return has the same shape.
- 04:59 #354 (Permissions 4a) green and held for #323; now released. 4b started locally.
- QA round 9 closed (11,382 tests, 0 failing, before the 04:22 break); round 10 at 05:15. Screening-sort flake parked (no failure message; 10 clean runs).
- 05:02 **#351 merged** (Citations in React spec, `dc834e8d`). **Owner's list:** an issued citation: the domain skill says it is corrected through the court or a formal amendment, while the server allows an edit under the lock; the React screens will offer only an explicit "Correct issued citation…" step with a warning, never plain Modify, until the owner decides (gap 9). 15 API gaps with the citations session (most in its "citations to page parity" PR after #352). Next: list and record, read only.
- Board to-do at the next update: owner's list gains (a) sealed-warrant notice default, (b) issued-citation correction rule, (c) known issue: SQLite table lock until the cutover; tracks: Names done, Cases in React (new session), Warrants spec #355, second deploy row.
- 05:06 **#330 merged** (Audit 4b part 1, `01ae0fd0`): admin-service calls audited through proxies; tighter `RequestAuditCoverageTests` (Search/List text properties need `AuditRedact(FreeText)` or `AuditKeep`; List items implement `IAuditSubject`); output confirmation (`Prepared` to `Completed`); `UpdateAsync` returns a tuple. **Broadcast sent 05:08** to the server tracks. Unblocks 1.19 PR 3b. #338 (sweep) next, then Audit part 2 on top.
- 05:05 Approval: incident review approve/return name the `reviewId` and refuse a stale one (`incident.review.stale`); two tests named. Closed.
- Rule book to-do at the next push: add the tightened audit coverage rule, the admin-service registration, and "a switched-off module refuses with `ModuleSwitchedOffException`"; new briefs say a next item may come by message.
- 05:21 **Second deploy succeeded** (run 45943165524, master `9f6de4cd`): db ready 16.16; App is up; `/health` Healthy at that revision; "Deploy check passed."; memory available 1120 MB (app 210 MiB, db 49 MiB, caddy 19). Sent to Persistence 05:23 as the second sample. Board version 36 (05:22) with the extra-deploy row, Names done, Cases in React, the owner's list rewritten (issued-citation correction; sealed-warrant default; pseudonyms 1.27; D37 and restricted grants; reasons in audit; network host; declined findings "more than 40, not recounted").
- 05:09 #338 at `14e13d93` with #330 merged in, in CI. 05:10 #342 (API PR 15) pushed `f0c8c375`. API-1: PR 12a/12b/12c built and reviewed (names profile, photos/licence, merge/unmerge); identifier search (SID, FBI, local id, phone) added last on its list; arrests without `name.read` follow-up on a branch; same-pattern gaps: `GetReportPersonsHandler` (API slice F, with Data's pseudonym masking), case filing `NameOf` and `CitationDtoMapper` (citations session).
- 05:15 NIBRS PR 5 is #359 (report status and resubmission; migration AddNibrsReportStates, data steps none). Gap passed to the read-model session: `NameLinkMovedDomainEvent` loses the incident id through the outbox (asked for a round-trip test over every event type).
- 05:23 **#355 merged** (warrants spec, `b925d59e`): decisions D1 to D33 in the spec; sealed
  warrants default `RestrictedNotice` (conductor's ruling); juvenile-subject question (D20)
  pending with Permissions; PR 2 (the record) opening. 05:25 **#353 merged** (Incidents web,
  `e336d27b`): `SelectField` popover scrolls; charge warning uses `/charges/in-effect`
  (`chargesInEffectQuery`, `inEffectById` in `web/src/api/lookups.ts`). Arrests (web) asked to
  switch `chargeInEffectOn` to it before its final report; its next item is Home in React
  (brief owed at its final report).
- **Sessions:** all active (every open PR updated within the hour); none failed. 19 running
  tracks plus finished ones.
- **`master`:** Build & Test green at `01ae0fd0` (#330); later merges running. CI: 16 in
  progress, 2 queued.
- **Open PRs (13):** #338 sweep (ready), #342 API PR 15 (ready), #354 Permissions 4a
  (ready), #336 PO API, #339 property React, #340 read models, #344 vehicle 2b, #345
  amendments screens, #352 cases API, #356 cases React spec, #357 arrests docs, #358 release
  copies (1.19 PR 3a), #359 NIBRS report status.
- **Rule book:** four rules added (Search and List requests declare their text; a
  switched-off module refuses as the module; an approval names what it approves; a reason
  is record content).
- **Owed:** broadcast when #338 merges (architecture test for scoped context holders);
  gate 2 hold when Persistence asks; Home in React brief to Arrests (web) at its final
  report; 09:30 checkpoint deploy.

## 2026-11-27 05:45 to 06:30: the sprint pauses

At 05:45 UTC the owner said the account's usage would run out in about two hours and not
return for a few days. Every session draws on that budget, so I stopped the sprint cleanly
rather than let it stop mid-merge:

- 05:43 The PostgreSQL cutover notice had just gone to every track. **Withdrawn at 05:48:**
  #362 (1.6D PR 6) does not merge in this window, because nobody would be here to watch the
  demo for days after a cutover. The hold never started. Migrations stay as two sets.
- 05:48 Pause notice to all eighteen sessions: start nothing new; a PR that is green with
  its review ended may merge until 06:30; everything else is pushed as a draft with a
  "Resume here" section at the top of its body; unsubscribe from PR activity, delete
  reminders, one final message, stop.
- 06:30 Merging stops. This PR restores deploy-on-merge in `deploy.yml`, marks the sprint
  paused in `CLAUDE.md` and the rule book, and merges last, so its push is the final deploy.

Notes held since the 05:26 check:


- 05:28 **#342 merged** (API PR 15, `3c4c0e91`): POST searches for incidents, arrests, names, locations (typed text in the body, masked in audit); `excludeVoidedAndArchived` and exact-number ranking on the incident search; lock take-over needs `records.read`. **Web item assigned to Arrests (web)** after its final report: one PR moving typed search text out of URLs across the four areas, pickers send `excludeVoidedAndArchived`, plus the charge warning via `chargesInEffectQuery`; then Home in React.
- 05:28 **#338 merged** (1.6D sweep, `0c59668d`): `ScopedContextHolderTests` in Build & Test; admin services on per-call leases; PostgreSQL smoke on master pushes and non-web PRs only. **Broadcast sent 05:32** to the server tracks. Rule book to-do: the worded rule (in the scratchpad `ctx.txt`). **PR 6 (cutover)** opening as a draft; gate 2 request to come.
- #360 is the open state/rule-book PR (draft, CI cancelled, unsubscribed).
- 05:30 Read-model session: `DomainEvent.AggregateId` and `AggregateVersion` had internal setters, so every redelivered event lost `AggregateVersion` and 152 of 156 types lost `AggregateId`; fixed with `[JsonInclude]` in #340 (`af53c8cd`), with `DomainEventRoundTripTests` over every event type. No current handler affected. #340 on review round 5.
- 05:31 QA round 10: master's one-at-a-time crawl works (a "cancelled" master crawl run is the intended skip). New intermittent red: `incident-review.spec` (both tests) when seeded draft 10007 is still locked by an earlier test's visitor ("Someone else is editing this report", 409); QA sent the Approval track the fix (each review test creates its own draft). Re-run rule applies. Picker mechanism still unnamed (no red picker run since #320).
- 05:39 **#336 merged** (protection orders over HTTP, `bf802ad8`), with the address fix
  (D11): a correction that removes a protected person or place with confidential details
  needs `.confidential`, and no correction may show a withheld address.
- 05:40 Cases API (#352): closure approve and return now name the request
  (`Case.EnsurePendingRequestIs`, 409 `concurrency`), in the domain and over HTTP.
- 05:40 Incidents (web): the "switched off for this agency" screen is built and tested
  locally (`requireRead(user, permission, module?)`, `NotFoundScreen`).

## 2026-11-27 14:20 to 15:20: one more hour

The owner had about an hour of usage left and asked for work that could stop gracefully,
with few sessions. Three sessions each took one piece that was already reviewed and needed
only a merge with master and a CI round. The owner approved "merge when clean"; I merged
them myself, one at a time, each green on a head that held current master (for #373, whose
checks predated #365, a local trial merge with typecheck, lint and the 831 web tests, since
#365 changed no server code):

- 14:47 **#365** Citations in React, the list and the record, read only (`2db45028`).
- 14:52 **#373** API 12a to 12c and the arrests fix (`410081c0`).
- 15:17 **#352** the cases API, with the unreviewed citations parity commit taken off
  first (`245a015c`).

Each merge deployed. The sprint stays paused; the three sessions unsubscribed and stopped.
Left parked on purpose: #354's re-land (it shares a branch with the unreviewed 4b, #375),
#344 and #340 (reviews that would not fit), and the cutover (#362).

## 2026-11-27 15:55 to 22:10: an Opus day

The owner gave the rest of the day to Opus 5.5 and Sonnet 5.5 work on the parked drafts,
four sessions at a time, with the conductor on Opus 5.5 at `high` and the owner's
"merge when clean": the conductor merged each PR itself, one at a time, only when its
three required checks were green on a head that held current master, or, where master
had moved, after checking that the newer commits shared no file with it, or after a
local trial merge (typecheck, the affected web tests, all API tests and the OpenAPI
snapshot) where they did. Every merge deployed, and every deploy passed its checks.

Merged, in order:

| PR | What |
|---|---|
| #377 | The Fable queue (this file) |
| #356 | Cases in React: the specification |
| #370 | A switched-off module says so instead of "Page not found" |
| #344 | Vehicle matching and search, owners and status history (1.9 PRs 2b and 3; a migration that only adds two tables) |
| #371 | Property items name their vehicle record (D24; adds columns, rebuilds `PropertyItems` on SQLite, ran against the demo data cleanly) |
| #372 | Issuing release copies (1.19 PR 3b; adds one table) |
| #379 | `ReleaseRequestFlowTests` gives each test incident a unique number (it had failed master once) |
| #378 | Cases in React: the read screens |
| #380 | Cases in React: steps and the work log (one screen-only timing case left, in its body) |
| #374 | Amendments enforced after approval (1.1 PR 3c) |
| #381 | Cases in React: filings |
| #369 | Audit of every account change, refused password changes, typed reasons masked (1.4 PR 4b part 2) |
| #382 | Citations to page parity over HTTP (1.25 PR 11a) |
| #383 | The incident report's arrests and citations in React (Incidents PR 5a) |
| #367 | Protection orders in React (1.18 PRs 5a to 5c) |
| #384 | Typed search text out of web addresses on the React screens |
| #385 | A lock's release survives the next page load (found by the protection orders crawl) |
| #387 | Persons on an incident over HTTP (1.25 slice F, 13a) |
| #386 | NIBRS over HTTP: the incident endpoints and the work queue (1.2 PR 6a) |
| #388 | The case filing packet PDF over HTTP (1.7) |

Stopped at 22:00 by the owner and parked as drafts with "Resume here" notes:
- **#390** NIBRS over HTTP, 6b: arrest and citation `/nibrs` and the segment writes. Review round 1 fixed, round 2 not run.
- **#391** Home in React. Reviewed; local unit, e2e and axe checks green; CI not read.
- **#389** Incidents in React PR 5b: the people section, served by #387. Left: CI on its head and one full local e2e run.
- **#393** Report approval PR 6: supplement review (server, API and Blazor; its migration only adds). Reviewed; CI not read. The React half is not started.

Each draft has a "Resume here" note at the top of its body. Resume each on the model its
track used (Opus 5.5: `xhigh` for NIBRS, `high` for the React screens).

## The Fable queue (start it by saying "start the Fable queue")

The owner wants the work that most needs Fable 5.2 done on Fable days, and everything
else done on Opus 5.5 and Sonnet 5.5 in between. When the owner says "start the Fable
queue", the session that hears it (on Fable 5.2, `high`) works down this list in order,
conducting as in the sprint: child sessions for the building, one merge to master at a
time, each green on a head that holds current master. Check the state of each item on
GitHub first: some may have been done on an Opus day.

1. **Conduct the PostgreSQL cutover (#362).** The Persistence session (Opus 5.5, `xhigh`)
   finishes the PR from its "Resume here" note; the Fable session announces and runs the
   hold on model-changing merges, merges #362, watches the deploy (`deploy.yml` on
   `master`; read the log for the database line, "App is up" and "Deploy check passed."),
   and makes the rollback call if the account import or the visitor check fails. Do
   first, with time to watch for about two hours; drop `Cache=Shared` first if the
   cutover cannot be done that day.
2. **Rule on the deleted-records collision**, so #354 (reverted in #360) and #375 can land:
   how hiding deleted records from users who cannot restore them treats a NIBRS report
   state (`NibrsReportStatusFlowTests`), the deleted-record catalog
   (`DeletedRecordCatalogTests`) and the actions a deleted record offers
   (`RecordActionsApiTests.ADeletedRecord_OffersOnlyItsRestore`). Then the Permissions
   session (Opus 5.5, `xhigh`) re-lands 4a and 4b.
3. **Independent review of the riskiest parked changes before they merge:** #340 (every
   read model's write path), #375 (juvenile restriction and access grants), #363
   (warrants, nine open access and audit findings) and #372 (issuing a records release).
   One review each, on Fable, findings to the owning session.
4. **Plan and first slice of sealing and expunction (roadmap 3.3).**
5. **Plan and first slice of legacy import (roadmap 3.2).**
6. **Resume the sprint as conductor**, once the cutover is in, if the owner wants it.

Items 4 and 5 are what `CLAUDE.md` reserves for Fable 5.2 at `high`. Items 1 to 3 are
there because a wrong call on them is the most expensive. On an Opus day the conductor
stays on Opus 5.5 at `high` and leaves this list alone.

## Paused: how to pick the sprint up

**Rules while paused:** `CLAUDE.md` and the `ship` skill, unchanged. No PR merges itself.
`master` is demo-ready and a push to it deploys. Only the owner restarts the sprint; to do
so, re-gate `Publish Image` and `Deploy to Lightsail` on `workflow_dispatch` (see commit
`67abe927`), restore the "Sprint in progress" section of `CLAUDE.md`, and remove the
"Paused" banner from the rule book.

**Every open draft PR carries a "Resume here" section at the top of its body.** Start a
track again by opening a session on its branch and pointing it at that note and at
`Documents/sprint-2026-11.md`. Model and effort follow `CLAUDE.md` ("Suggesting next
steps"); the table gives what each track ran on.

| Track | Branch | Ran on | Where it stands |
|---|---|---|---|
| 1.6D PostgreSQL | `claude/sprint-postgres-16d-2` | Opus 5.5 `xhigh` | **Draft #362, the cutover**, at `75979cd`: all review fixes in, master merged at `bf802ad8`; its note has the rehearsal, gate 1's evidence, the open items, and the exact cutover and rollback steps. Do it first on return, with a session watching; it holds every model-changing PR for 1.5 to 2 hours. First small thing before it: drop `Cache=Shared` (never built) |
| 1.25 API | `claude/sprint-api-125` | Opus 5.5 `xhigh` | Merged through #364 (allowed actions) and **#373** (14:52 on the extra hour: 12a name profile, 12b photos and licence scan, 12c name index tools, arrests without `name.read`). Nothing parked. Left: identifier search, slices F and G (all four of G's admin areas are this track's), the amend action |
| 1.25 citations and cases | `claude/sprint-api-125-citations` | Opus 5.5 `xhigh` | Citations (#296) and **cases, 36 routes (#352, 15:17 on the extra hour)** merged. The citations parity work (1.25 PR 11a: built and tested, not reviewed) was taken off #352 and is in the branch's history as `2b1d1a70`, reverted by `6302e4b1`: reapply it as its own PR. Also left: the Cases web gaps 1, 2 and 4 (`GET /cases/choices`, the certification sentence, allowed steps) |
| 1.3 Permissions | `claude/sprint-permissions-13` | Opus 5.5 `xhigh` | Through #331 merged. **#354 (PR 4a: deleted records hidden, charges per agency) merged at 06:21 and was reverted in #360**: on master it failed three tests against #359 and #364 (below). To land it again: revert the revert commit on a branch, fix those three, one review. **Draft #375** (PR 4b: juvenile restriction, access grants, the Visibility filter, two additive migrations) builds on 4a; full suite not run on the pushed head. Settled with Warrants: a warrant is never hidden as juvenile, and `warrant.confidential` follows D27 |
| 1.4 Audit | `claude/sprint-audit-14` | Opus 5.5 `xhigh` | #330 merged. **Draft #369** (account rows, `AuditingUserManager`, typed-reason scrub): full local suite passes, needs a fresh review. Then 4c (D18: coalesce admin reads, lookups as Reference, `SignInAuditRecorder` on a per-call lease) |
| 1.2 NIBRS | `claude/sprint-nibrs-12` | Opus 5.5 `xhigh` | #275, #329, #334, #359 merged; nothing parked. Left: PR 6 (HTTP API, split 6a and 6b), PRs 7 and 8 (Blazor, demo data, docs), PR 9 (React queue); after #340, track `NameLinkMovedDomainEvent` on redelivery |
| 1.19 Records release | `claude/sprint-release-119` | Opus 5.5 `xhigh` | #325 and #358 merged. **Draft #372** (PR 3b, issue): both reviews fixed, security pass not finished, one migration to regenerate. Then PRs 4 to 6 and the 1.7 case packet PDF under `/api/v1` |
| 1.1 Report approval | `claude/sprint-approval-11` | Opus 5.5 `xhigh` | #333 and #345 merged (with the own-draft fix for `incident-review.spec`). **Draft #374** (PR 3c, enforcement): built and tested locally, not reviewed, no migration. Not started: PRs 6, 7, 8 |
| 1.9 Vehicle index | `claude/sprint-vehicle-19` | Opus 5.5 `xhigh` | #313 merged. **Draft #344**: PR 2b (matching and search) reviewed and green at `d857ccb3`, but it conflicts with master in the roadmap's 1.9 and 1.10 rows; PR 3 (owners and status history, with a migration) is pushed on the same branch after it, not reviewed |
| 1.10 Property index | `claude/sprint-property-110` | Opus 5.5 `xhigh` | **Done** with #339 (React screens). **Draft #371**, the VehicleId follow-up (D24): both reviews fixed; needs a master merge, migration regeneration and one CI round, then tell 1.9 |
| 1.16 Warrants | `claude/sprint-warrants-116` | Opus 5.5 `xhigh` | Spec merged (#355). **Draft #363** at `35d43e21`: PR 2 (reviewed) plus PR 3 (history, worklist, demo warrants; not reviewed, 9 open access and audit findings in the note). Before it merges: the module switched off for the demo agency. Then PRs 4 to 6 |
| 1.18 Protection orders | `claude/sprint-protection-orders-118` | Opus 5.5 `xhigh` | Server and API merged (#336). **Draft #367**: React 5a, 5b, 5c; typecheck, lint and unit tests pass; CI, e2e and the security review have not run |
| Read models | `claude/sprint-dispatch-cancel` | Opus 5.5 `xhigh` | **Draft #340** at `3686a7df`: five review rounds, full suite green locally; needs one review of the last commit, a master merge, then merge and tell NIBRS. The note holds PR B's design (`ContentVersion`) and the projections still to convert |
| Incidents in React | `claude/sprint-web-incidents` | Opus 5.5 `high` | #353 and #361 merged. **Draft #370**: the 'switched off for this agency' screen, tested locally, no CI or review yet. Left: PR 5 (people, arrests, citations on the report), PR 6 (NIBRS segments, `xhigh`), two `formRefresh` items, final docs |
| Arrests in React | `claude/sprint-web-arrests` | Opus 5.5 `high` | **Done**; #357 and #366 merged, nothing parked. Queued in #366's note: typed search text out of URLs (uses #342), Home in React, adopting #361's flags (Sonnet 5.5 `medium`) |
| Citations in React | `claude/sprint-web-locations` | Opus 5.5 `high` | Spec (#351) and **the list and the record, read only (#365, 14:47 on the extra hour)** merged. Left: the next slices in `Documents/specs/web-citations.md`; its `burstGapMs` fix for search history is worth adopting on the arrests list |
| Cases in React | `claude/sprint-web-cases` | Opus 5.5 `high` | **Draft #356** holds the spec and all the React work (read screens reviewed; steps, work log and filings not), stacked on #352's branch: it must not merge as it stands. #352 is on master now, so the next step is ready: cherry-pick four PRs (spec, read, steps and work log, filings) and adopt #361's `offersModify` and #370's `requireRead` |
| QA | `claude/sprint-qa` | Opus 5.5 `high` | Ten rounds; #320, #341, #346 merged. **Draft #368** is the resume note (`Documents/specs/qa-resume-2026-11-27.md`): the four intermittent failures with next steps, and the multi-user run commands |
| Finished |  |  | 1.26 settings, 1.10 property, Names, Locations and Arrests in React, the shell, flaky fixes, charge rows, lock take-over, 1.7 |

**Open pull requests at 15:20 UTC**, after the extra hour. None merges without the owner:

| PR | State | Branch | Title |
|---|---|---|---|
| #375 | draft | `claude/sprint-permissions-13` | Juvenile records seen only by who qualifies or took part (1.3, PR 4b, work in progress) |
| #374 | draft | `claude/sprint-approval-11` | Enforce amendments after approval, and ask why when a plain lock is refused (1.1, PR 3c, parked) |
| #372 | draft | `claude/sprint-release-119` | Issue release copies: drawn, stored as issued and logged (1.19 PR 3b) |
| #371 | draft | `claude/sprint-property-110` | Property items name their vehicle record (1.9 D24, property side) [parked] |
| #370 | draft | `claude/sprint-web-incidents` | Web: a switched-off module says so instead of "Page not found" |
| #369 | draft | `claude/sprint-audit-14` | Audit every account change, refused password changes, and typed reasons on change rows (1.4, PR 4b part 2) |
| #368 | draft | `claude/sprint-qa` | QA: where to resume after the sprint pause |
| #367 | draft | `claude/sprint-protection-orders-118` | Protection orders in React: list, order page, entry and correction, confidential details, history actions (1.18 PR 5, draft) |
| #363 | draft | `claude/sprint-warrants-116` | Warrants (1.16 PR 2 and PR 3 in progress): the warrant record and its history (parked) |
| #362 | draft | `claude/sprint-postgres-16d-2` | 1.6D PR 6: cut the demo over to PostgreSQL |
| #356 | draft | `claude/sprint-web-cases` | Cases in React: spec and work in progress (parked at the sprint pause) |
| #344 | draft | `claude/sprint-vehicle-19` | Add vehicle matching and search, with owners and status history parked on top (roadmap 1.9, PR 2b and PR 3) |
| #340 | draft | `claude/sprint-dispatch-cancel` | Read models follow the record, not the event (PR A) |

**Two things master needed after the freeze** (both in #360):

1. `Front end` was red from #345 (06:07): its new test in `useRecordLock.test.ts` asserted a
   take-over called with the reason alone, while the route also takes the holder. The
   assertion now matches the test beside it.
2. `Build & Test` was red from #354 (06:21), each PR green by itself: #354 met #359 and
   #364 in `NibrsReportStatusFlowTests.A_deleted_arrests_report_is_deleted_only_by_a_reader_who_could_read_the_arrest`,
   `DeletedRecordCatalogTests.Every_entity_with_a_soft_delete_flag_is_in_the_catalog` (the
   new NIBRS report state is not in the catalog) and
   `RecordActionsApiTests.ADeletedRecord_OffersOnlyItsRestore`. These are access-control
   rules, and there was no budget left to fix and review them, so **#354 is reverted**:
   master's code is the tree of `36e5ecc4`, the last commit whose `Build & Test` passed.

**Known on the demo while paused** (from QA's last look at master):

1. Very occasionally, under concurrent use, a request hangs for 30 seconds and fails
   (SQLite shared-cache table lock). The cutover removes it; dropping `Cache=Shared` from
   the connection string in the `Dockerfile` is the small fix if the cutover waits.
2. In the React location picker, ArrowDown and Enter before results arrive can open "New
   location".
3. A switched-off module's React screen says "Page not found" until #370 merges. A visitor
   sees it only if an administrator switches a module off.

**Not started (tier 1):** 1.8 attachments, 1.11 evidence custody, 1.13 organization index,
1.17 field interviews, 1.22 booking, the Admin screens in React, 1.27 pseudonyms on
internal records.

**For the owner:** the list on the status board (issued-citation corrections, sealed
warrants' default, 1.27, restricted grants under D37, typed reasons in audit, the declined
review findings, and turning "require conversation resolution" and "require branches to be
up to date" back on).

## Closed (30 November 2026)

The sprint is closed. The owner has run every session since the pause by hand, each under its own plan
file:

| Run | When | Plan file |
|---|---|---|
| Fable run (cutover to PostgreSQL, permissions, read models, API, audit, release and the rest of wave 1 and 2) | 29 November | `Documents/fable-run-2026-11-29.md` |
| Development efficiency plan (Actions minutes, tokens, time; PR #412) | 29 November | `Documents/dev-efficiency-plan.md` |
| UI demo (briefs A to T, all merged) | 29 to 30 November | `Documents/ui-demo-plan-2026-11.md` (audits: `Documents/ui-demo-audit-2026-11.md`, `Documents/ui-demo-audit-writes-2026-11.md`) |
| Demo prep for the showing on Friday 4 December (briefs U to Z, DS, SC) | 30 November | `Documents/demo-prep-2026-12.md` |

The "Paused" section above describes the state on 27 November; treat it as history. Its table of open
draft PRs is out of date: most of those PRs have since merged or been replaced.

**Parked: #411** (legacy import, slice 1, roadmap 3.2). It stays a draft. Its "Resume here" note, at the
top of its body, says what is left: run the tests on the head (never run there), the three review
rounds, the duplicate-file check per extract rather than per project, and regenerating the migration
if another model change merges first. Model and effort: Fable 5.2 at `high` for the rest of slice 1,
Opus 5.5 at `xhigh` for later slices.

**From #368 ("QA: where to resume after the sprint pause", closed).** Its note was the QA round on
PostgreSQL of 29 November at master `c36a51f2`: the React e2e passed (101 passed, 1 skipped) in every
run, and the full .NET suite passed with the PostgreSQL tests. What was still open then, and is not
recorded elsewhere (not re-checked on master):

- **Offense picker** (`incident-create.spec.ts`, earlier `arrests.spec.ts:189`): intermittent, never seen
  in 9 runs on PostgreSQL. The first red Accessibility run that prints `===== Failure report` names the
  mechanism; the fix is in `SearchComboBox`.
- **CaseManagementFlowTests screening sort** (`Screening_queue_sorts_by_weighted_score_and_flags_cases_under_the_threshold`):
  not seen again (25 of 25 alone). Keep the full xUnit output if it recurs; the suspect is the case read
  model's solvability factors not yet projected.
- **Closed:** the SQLite 30-second hang (gone with the cutover) and `incident-review.spec` with seeded
  draft 10007 (fixed by #345 and #385).
- **Home page reads when a tab closes mid-load.** Closing a tab within about 100 ms of opening the Blazor
  Home page fails its reads inside Npgsql, and the failed read's audit row cannot be written, so each one
  logs a CJIS AU-5 critical alert (`ObjectDisposedException` at `AppDbContextAuditWriter.WriteAsync`). A
  visitor who stays sees no error. Open for Audit: should a read cancelled by the circuit's end be audited
  as refused or skipped, and not raise AU-5?
- **The crawl's contrast check races a button's hover transition** (`/admin/nicknames#with-pairs`, "Add
  missing standard pairs"): the retry click in `scripts/demo-browser/a11y.js` does not wait for the
  transition before axe reads it. A crawl defect, not a product one.
- **`/admin/users` writes its four Admin audit rows twice per visit** (prerender and interactive render):
  the Audit track's call.
- Multi-user run commands are in `.claude/skills/run-demo/SKILL.md`. `UserRoleWriteCoverageTests` already
  skips agent worktrees on master.
