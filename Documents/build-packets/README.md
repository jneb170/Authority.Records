# Build packets: one per remaining core PR

A build packet is the short brief a build session reads **instead of** exploring the specification, the
skills and the code from scratch. There is one per remaining PR of the core items (roadmap tiers 0, 1 and
1G, `Documents/rms-feature-roadmap.md`). The specification stays the authority: a packet links the
sections and decision numbers a PR implements and does not copy them. Where a packet and its
specification disagree, the specification wins, and the packet is corrected in the same PR.

## How a build session uses one

1. Read the packet for the PR you were given, whole. It is short.
2. Read the specification sections it links (by heading, not the whole file), then the code under
   "Read first", by the ranges given.
3. Build what "Files" lists. `/ship` (`.claude/skills/ship/SKILL.md`) still applies in full; the packet's
   "Review" line says how many rounds its risk asks for.
4. In the same PR: tick the specification's Progress line, and delete the packet (its work is done; the
   index line below goes with it). A packet that covers several PRs (a split, or #134's three releases) is
   deleted by the last of them; the earlier parts strike their own lines in it.

For work in NIBRS or state submission, or in audit and access, read the area map before the code ([NIBRS](../area-maps/nibrs-reporting.md), [audit and access](../area-maps/audit-access.md)): key types by line range, entry points, covering tests, and the invariants the reviewer will check ("Review pack"). Three more, by item:

- 1.11 (evidence and property custody): [evidence and property custody](../area-maps/evidence-property-custody.md).
- 1.3R (roles, units, assignments, scopes): [roles and assignments](../area-maps/roles-assignments.md), on top of the audit and access map.
- 1.12 (the Location index, coordinates, geocoding): [locations and GIS](../area-maps/locations-gis.md).
- 1.23 (the React frame, shared components, tokens, the crawl and Playwright), and any PR that changes a shared component under `web/src`: [web layout](../area-maps/web-layout.md).
- 1.6I (the AWS platform), and any PR that changes a workflow, `deploy/`, the `Dockerfile`, start-up, health, Data Protection or file storage: [deploying and hosting](../area-maps/deploy-infra.md).

A packet may name another packet. If that one is gone, its PR has merged: read what it built on `master`
(the specification's Progress line for that PR lists the files "as built").

**Line ranges drift.** Every range was checked against the commit named on the packet's `Base` line.
Each range is followed by the member it holds; if the file changed since, `grep -n '<member>' <file>`
and read about 60 lines from there. A packet for a later PR of an item names files an earlier PR creates
as "(by <item> PR <n>)": those have no ranges until that PR merges.

## Packet format

File name: `<item>-pr<N>.md` (for example `1.15-pr4.md`, `1.11-pr3a.md`). Under about 120 lines.

```markdown
# <item> PR <N>: <the Progress line's title>

**Spec:** [<spec title>](../specs/<file>.md), Progress line "PR <N>: …"
**Base:** `<short sha>` (<date>)
**Risk, model, effort:** <which `next-steps` rule matches and why> → <model> `<effort>`
**Review:** <rounds per the ship skill's "Rounds and reviewers by risk">; <reviewer models>; `security-review` if on the `xhigh` list
**Size:** <S, M or L, estimated>
**Depends on:** <PRs that must be on `master` first>
**Collides with:** <packets or running work that change the same shared files, and which files>

## Scope
<three to six lines; links to the specification's sections and decision numbers>

## Read first
- `path/File.cs:120-180` (`MemberName`): why. Name the closest existing model for the new code.

## Files
**Create**
- `path/NewFile.cs` (new): what it holds, modelled on `path/Existing.cs`
**Change**
- `path/File.cs:40-75` (`Member`): what changes

## Owner rulings
- <ruling, with its source: the specification's owner-decision section, the item's file in `Documents/rulings/`, or the wrap-up's dated section (before 9 December 2026 14:30 UTC)>

## Tests
- <test project>: `path/NewTests.cs` (new), modelled on `path/ExistingTests.cs`; the cases to cover

## Migration
<None, or: one, which set (records or accounts), expand-only or not, what the runbook's "Migrations" rules ask of it>

## Split
<only for a large PR, or one mixing risky and routine work: the smaller PRs proposed, each with its model and effort>
```

Rules the format carries (a checker enforced them when the packets were written):

- A path is written from the repository root, in backticks. A file the PR creates is followed by
  `(new)`; one an earlier unmerged PR creates by `(by <item> PR <n>)`. Every other path exists at `Base`.
- A line range (`path:from-to`) is given only for code, never for a Markdown file (link its heading
  instead), and is followed by brackets naming, in backticks, at least one member found inside the range.
- Links to a specification go to a heading (`../specs/<file>.md#<heading>`), never to line numbers.
- Model families and efforts are named as the specifications name them; no model identifiers.

## Index

103 packets, written at `1e9daa9` and checked again at `b3c335b` (9 December 2026), after 1.4 PR 6b
merged as #618: where a packet names #618 as in flight, it is on `master`, and the ranges in the files it
changed are the merged ones. Still in flight, and so not packeted: **1.10N PR 5a** (draft #619); the
packets that build on it say which ranges to check again once it merges, and where a packet cites
`1e9daa9` in its text it means the state before #619. Items are listed in a suggested build order: the wrap-up's queue
(`Documents/core-wrapup-2026-12.md`, "The Opus queue"), adjusted for the dependencies found while
packeting. Within an item the rows are in build order.

Eight more, for 1.23, were written with its specification at `153d1c8` (9 December 2026) and are not in the count above.
Three more, `classic-A0` to `classic-A2`, were written at `e8af631` (9 December 2026) with the attack on the classic
retirement plan; they are not an item's PRs, so their names do not follow `<item>-pr<N>`.
Two more, `classic-B0a` and `classic-B0b`, were written at `25a55c5` (9 December 2026) with the B0 specification
(`Documents/specs/classic-B0-active-agency.md`).
Eight more, for 1.6I, were written with its specification at `a2a588c` (9 December 2026); three of them propose a split.
Eleven more, for 1.6, were written with its specification at `1704dbd` (9 December 2026); four propose a split. A twelfth,
`1.6-pr6`, is the packet written as `1.6I-pr9` (the malware scanner), renamed and extended when 1.6 took that PR.
Eight more, for 1.20R, were written with its specification at `6364275` (9 December 2026); two propose a split.

Columns: **Size** is an estimate. **Model, effort** follows `.claude/skills/next-steps/SKILL.md` and the
specification's Progress line (they agree unless the packet says otherwise). **Split** says whether the
packet proposes smaller PRs; the conductor decides whether to take the split. **After** is what must be on
`master` first ("nothing unmerged" means it can start today).

### What can start today

No unbuilt dependency at `b3c335b`:

- **Closing out an item:** 1.3 PR 7, 1.9 PR 7, 1.25 PR 8, PR 13, PR 14 and
  cleanup A, web-citations PR 5.
- **Next in a started item:** 1.15 PR 5c (after 5a, #654, and 5b, #661), 1.5 PR 4, PR 5, PR 6a, PR 7a and PR 8 (1.5 PR 3a
  waits for classic B0a, see "Order between items"), 1.11 PR 3a, 1.20 PR 4 (4a) and PR 7a.
- **First build PR of an item:** 1.3R PR 2, PR 3a and PR 10, 1.8 PR 2 and PR 8a, 1.12 PR 2, 1.13 PR 2,
  1.14 PR 2, 1.17 PR 2, 1.23 PR 2 (once its specification PR has merged).
- **Since #625 merged:** 1.10N PR 6 is #627. 1.13 PR 6 needs 1.13 PR 2.
- **1.6I:** PR 2, PR 3 and PR 4 (4a); PR 5 once its question below is answered. None touches AWS: the first
  PR that does is PR 7, after PR 5 has put the workflow's stub on `master` and the owner has done the setup step.
- **1.6:** PR 2 (the control matrix), PR 3 (3a, field protection), PR 4 and PR 5. None needs AWS or a pilot agency.
  PR 7 is the first that touches the hosting and is held by the specification's question 1.
- **Classic retirement:** classic B0a (the active agency on the session); its owner questions are answered
  (`Documents/rulings/process.md`, 9 December, about 19:29 UTC), and classic A0, the deploy check, is built. A1 and
  A2 wait for B0a and B0b: the owner ruled that B0 comes before
  any record page is removed (`Documents/rulings/process.md`, 9 December, about 18:29 UTC).

### Order between items

- **1.3 PR 7 before most of 1.3R.** 1.3R PR 4 (its preview half) and 5a need its separation catalogue
  and `SetUserRolesCommand`; 5b, 5c, 6, 7 and 8a follow from those two.
- **1.13 PR 3b before 1.14 PR 6**; **1.14 PR 3a before 1.17 PR 9**; **1.14 PR 3b before 1.17 PR 4b** if
  4b is to carry the protected-name exclusion (otherwise whichever lands second adds it).
- **1.20 PR 9 and 1.17 PR 6:** 1.17's disposal leaves its audit residue to 1.20's tombstones (owner, 8
  December). Neither waits for the other; whichever lands second wires the call.
- **1.12 and 1.13** both change `Locations`, `Names`, `LocationApiEndpoints.cs` and the React location
  screen (1.12 PR 8 against 1.13 PR 5). One item at a time is cheapest. 1.13 PR 3b's strong match compares
  location ids, so it is worth most once 1.12 PR 4 checks a new location for duplicates.
- **1.13 PR 2 (2a) before 1.25 PR 14 (14b)**, which puts the picklist commands under `/api/v1`: 2a makes them
  refuse a retired list. **1.13 PR 4 and 1.20 PR 4**: whichever lands second counts a contact row in the executor's
  "name still referred to" check. **1.13 PR 5 (5b) and classic B8** build the same profile sections on the React name
  screen: whichever is second extends the first's ([1.13-attack-notes](1.13-attack-notes.md)).
- **1.12 PR 6 and 1.17 PR 4a:** whichever lands second stamps areas on field contacts (1.12 D19).
- **1.5 PR 9 and 1.3R PR 9** both extend agency setup (`SetUpAgencyCommand` and the React wizard): one
  after the other, roles and units before the first administrator.
- **1.5, classic B0 and 1.6 PR 4** change the same session files (`SessionStore.cs`, `SessionStateMiddleware.cs`,
  `HttpCurrentUserContext.cs`, `AuthApiEndpoints.cs`, `AppShell.tsx`, `sessionEvents.ts`). Recommended order: classic
  B0a (B0a1 is #652, then B0a2);
  then classic B0b beside 1.5 PR 3a; then 1.5 PR 3b on PR 3a's branch, both merged in one window; then 1.6 PR 4
  (4b). 1.5 PR 6b (6b-1) is the plan's C1; recommended before the plan's B1 (the Users screen), question 2 of the
  notes. 1.5 PR 7b's prompt on that screen and PR 8's column come after B1. 1.23 PR 9 (9c), if the owner has it built, would measure the sign-in
  page with its notice, `/account/unlock` and `/account/set-password`, so it follows 1.5 PR 3a, PR 4 and 6b-1. 1.5
  PR 7a can start today and is best after 3a and 6b-1. The reasons are in [1.5-attack-notes](1.5-attack-notes.md).
- **1.5 PR 7b** puts a re-authentication prompt on every `admin.users`, `admin.roles` and `admin.org`
  command, which covers 1.3R's new commands and screens whichever lands first.
- **1.25 cleanup A and #134 step 5** both rewrite `RecordTimeDualWriteTests`.
- **1.25 cleanup B and 1.12 PR 10:** B makes `expectedVersion` required on `UpdateLocationDetailsCommand`,
  which 1.12 PR 10 deletes; whichever lands second adjusts.
- **1.23 PR 2 first, and early.** It adds layout rules to the crawl with a debt list that may only shrink, and
  changes nothing a user sees. A React PR of any item that lands after it passes the rules at every profile, or adds
  a debt entry naming the 1.23 PR that will clear it (the specification's D4).
- **1.23 PRs 3 to 6** change files every screen imports (`tokens.css`, `fields.tsx`, `DataTable.tsx`, `AppFrame.tsx`,
  `LockBanner.tsx`): one at a time, between other items' React PRs. **1.5 PR 3a and 3b** change `AppShell.tsx` (as
  1.23 PR 3 does) and put a lock cover over `AppFrame` that makes the outlet inert (1.23 PRs 4 and 6 change the
  frame): one after the other, either order; whichever lands second keeps the action slot under the cover.
- **1.23 PRs 7 to 9** each sweep feature folders other items are building in (the packets name which): run one when
  its folders are quiet, never beside a React PR in the same folder.
- **Classic A0 before any removal**: after A1 the deploy check's classic list step finds nothing and every deploy
  rolls back. A0 meets no other packet.
- **Classic A1 and A2 against 1.23**: they delete the classic rows of `a11y.js` (1.23 PR 2 edits around that list) and
  change `web/src/layout/AppShell.tsx` (1.23 PR 3, 1.5 PR 3a and 3b), `web/src/features/incidents/` and
  `web/src/features/arrests/` (1.23 PR 7; web-citations PR 8 changes the same lines of `LinkedRecordsSections.tsx`) and
  `web/src/features/locations/` (1.23 PR 8): one at a time on each, either order. **Classic A2 before 1.12 PR 10**, which edits `LocationCreate.razor` (A2 deletes it).
- **Packets that edit a classic page** (`NavMenu.razor`, `MainLayout.razor`, `Users.razor` and the others in the plan's
  "Packets to rewrite") are rewritten before they start: the classic pages are frozen (`Documents/rulings/process.md`,
  9 December, about 17:30 UTC).
- **1.8** is not needed by 1.11 PR 8 (a digital evidence reference is a link, not a file); 1.22 and
  3.2's attachments do wait for it.
- **1.6I PR 4 (4b) after 1.8 PR 2**, whose `IRecordFileStore` it implements on S3; **1.6 PR 6 (the scanner, written as 1.6I PR 9) after 1.8 PR 4a**.
  1.6I PR 2 moves the start-up data steps of `Program.cs` into a prepare list: a PR of another item that adds a data
  step (1.12 PR 5, 1.13 PR 2 and 3a, 1.17 PR 2, 1.5 PR 5, 1.20 PR 4 and PR 9, 1.3R PR 8b) adds it there once PR 2 has merged.
  **1.20 PR 4 and 1.6I PR 4**: the court-order journal is a file on a volume, which the AWS platform does not
  have; whichever lands second gives it an S3 home (the 1.6I specification's "Risks"). After 1.6I PR 3 a new
  hosted service reports to the worker status, and after PR 8 (8a) it waits for leadership (1.8 PR 3's sweeper among them).
- **1.6I PR 7 waits for the owner**: the AWS account, the foundation stack, the GitHub environments and the DNS
  delegation (the specification's "Owner steps"), and then for the owner's approval of each run.
- **1.6 after 1.6I, except its first four PRs.** 1.6 PR 7 needs 1.6I PR 5; PR 8 needs 1.6I PR 6 and PR 8 and 1.6
  PR 4 and PR 7; PR 9 needs 1.6I PR 7 and the owner's step B; PR 10 to 12 follow PR 9; PR 13 (the database roles) needs 1.6I PR 2
  and PR 6 and is best merged before PR 9 builds staging. **1.6 PR 8 (8b) after the court-order journal has its S3
  home** (1.20 PR 4 or 1.6I PR 4, whichever lands second). 1.6 PR 3 adds a once-only
  data step and a records migration: after 1.6I PR 2 the step goes in the prepare list. **1.6 PR 3 (3b) one deploy
  after 3a**, and its column drop one deploy after that. A PR of another item that adds a column holding a Social
  Security number after 1.6 PR 3 maps it through the protected-field convention (3.2's import among them).

- **1.20R after 1.20 PR 10** (the owner, 9 December, `Documents/rulings/1.20R.md`). Its PR 2 also wants 1.11 PR 4b
  (the delayed loosening), PR 4 wants 1.11 PR 4b (`ClosedAtUtc`) and 1.6I PR 2 (the prepare list), and PR 6 needs 1.20
  PR 4 (4b, 4c), PR 9 and PR 10; evidence rows in PR 6 also need 1.20 PR 4d (a proposal with no packet yet) and the
  owner's answer. It asks 1.17 PR 6 and 1.11 PR 4b and 5a to read its manual holds (`IRetentionHolds`, by 1.20R PR 4). It asks 1.20 PR 4b
  to let the `Remove` walk take its authority as a value and to give the journal entry a kind, and 1.20 PR 10 to let
  the reach suite take the act that removes as a parameter (the 1.20R specification, "Asked of other tracks"); if they
  are built otherwise, 1.20R PR 6 makes the change.

### Steps that wait for a deploy

The Nightly run is off, so each of these waits for a deploy the owner asks for:

- **1.5 PR 3a and 3b** go out in one deploy (3a alone loses unsaved work at the lock): 3b is built on 3a's branch
  and both merge in one window (`Documents/rulings/1.5.md`).
- **1.3R PR 8b** only after PR 8a has been deployed (runbook, "Migrations", rule 3).
- **1.12 PR 11** only after PR 10 has been deployed.
- **#134 step 5** is three releases (5a, 5b, 5c), each after the one before is deployed, and the first
  needs a deploy snapshot holding the finished backfill.
- **1.8 PR 5** (uploads reachable on the public demo) after 8a's `deploy.sh` change is on the host.
- **1.20 PR 7b** only after PR 7a has been deployed, and **PR 6b** only after 6a (the image before each opens or
  releases what the new flag closes).

### Shared files: what cannot run blind in parallel

Whichever of two PRs merges second regenerates (snapshots, `web/openapi/v1.json`) or re-applies its lines.
Counts are packets whose "Files" list names the file.

| Shared file | Packets | Which |
|---|---|---|
| Records migration snapshot (`Shared.Infrastructure/Persistence/Migrations/Postgres`) | 33 | every PR with a records migration: 1.11 PR 3a, 4, 5a, 5b, 6, 8; 1.12 PR 2 to 7, 10, 11; 1.13 PR 2, 3a, 3b, 4; 1.14 PR 2; 1.15 PR 5 (5a); 1.17 PR 2, 5, 6; 1.20 PR 4 to 8, 10; 1.3R PR 3a; 1.8 PR 3; 1.9 PR 7; #134 step 5. Also #619, in flight; 1.6 PR 3 (3a, and the later column drop) |
| Accounts migration snapshot (`…/Migrations/Auth/Postgres`) | 8 | 1.5 PR 5, 6b, 8; 1.3R PR 5b, 5c, 8b; 1.20 PR 4 (4b, the journal); classic B0a; 1.6 PR 3 (the field key ring, if it needs a table) and PR 5 (the installation notice) |
| `web/openapi/v1.json` | 49 | every PR that adds or changes a route or contract (classic B0a among them). Also #619, in flight. 1.6 PR 4 (4b) and PR 5 |
| `Modules.Records.UI/Api/ApiContracts.cs` | 29 | the server PRs of 1.11, 1.12, 1.13, 1.14, 1.17, 1.8, 1.25, and 1.3R PR 4, 5a; 1.5 PR 3a, 4, 7a; classic B0a |
| `SettingsCatalog.cs` and `ConfigurationKeys.cs` | 28 | 1.11 PR 3b, 4, 5a, 7a, 8; 1.12 PR 2, 4, 6, 7; 1.13 PR 2, 3b, 4; 1.14 PR 3a; 1.17 PR 2, 5, 6; 1.20 PR 6, 10; 1.3 PR 7; 1.3R PR 3b, 7; 1.5 PR 3a, 6a, 6b, 7b, 8; 1.8 PR 3; 1.9 PR 7 |
| `RequestRolesBaseline.tsv` | 26 | every PR that adds a MediatR request (a line per request; git usually merges it). 1.6 PR 4 (4b) |
| `CourtOrderStoreCatalog.cs` | 22 | every PR that adds a table, and 1.20 PR 4 to 10, which also change the catalog itself: 1.20 PR 4 adds the key column each row is reached by, so a table PR that lands after it names that key too |
| `Permissions.cs`, `PermissionCatalog.cs`, `RolePermissions.cs` | 4 | 1.12 PR 5; 1.17 PR 2; 1.20 PR 6, 7 |
| `RecordAccess.cs` | 6 | 1.17 PR 2, 3; 1.20 PR 4, 6, 7; 1.8 PR 4a |
| `AgencyScopeExtensions.cs` | 6 | 1.11 PR 3c; 1.14 PR 3a; 1.17 PR 3, 6; 1.20 PR 6, 7 |
| `AppDbContext.cs` | 14 | the PRs that add an aggregate or a save rule: 1.11 PR 3a, 5a, 6, 8; 1.12 PR 2, 5, 6, 7; 1.14 PR 2; 1.15 PR 5; 1.17 PR 2, 3; 1.8 PR 3; 1.9 PR 7 |
| Demo seed (`Modules.Records.UI/Demo/`) | 16 | 1.11 PR 3c; 1.12 PR 3, 5, 7, 8; 1.13 PR 2; 1.15 PR 6; 1.17 PR 4b; 1.20 PR 11; 1.25 cleanup; 1.3R PR 3a, 5a, 8a; 1.5 PR 6a, 7a; 1.8 PR 8 |
| `deploy/aws/` | 6 | 1.5 PR 3a, 4, 6a, 7a; 1.8 PR 8; 1.20 PR 4 (4c, the journal volume) |
| `Dockerfile` | 4 | 1.8 PR 2 (the attachments path); 1.6I PR 4 (a new project in both `COPY` lists) and PR 6 (6b, the RDS certificate bundle); 1.6 PR 11 (base images by digest). No 1.6I or 1.6 PR edits `deploy/aws/` |
| `Modules.Records.UI/Endpoints/HealthEndpoints.cs`, the hosted services' loops | 4 | 1.6I PR 3 (the worker status), PR 8 (8a, leadership); 1.6 PR 6 (a scanner check, and a daily re-scan service); 1.20 PR 4 (4c, a readiness check); any item's PR that changes a worker's loop or adds a hosted service (1.8 PR 3, 1.9 PR 7, 1.12 PR 3, 1.13 PR 3b, 1.15 PR 5) |
| `.github/workflows/deploy.yml` (the path classifier) | 1 | 1.6I PR 5. 1.6 PR 2 and PR 12 add a step beside the area-map check in the same file, not in the classifier |
| `.github/workflows/infra.yml`, `infra/bootstrap/foundation.yml` (neither exists yet) | 6 | 1.6I PR 5 creates both, PR 7 changes them as the first build finds faults; 1.6 PR 7, 9 and 11 (the workflow's checks), PR 7 (the template). `.github/workflows/aws-release.yml`: 1.6 PR 7 (a stub), 9, 10 |
| `Documents/cjis-evidence/controls.yml` (not yet) | 12 | 1.6 PR 2 creates it; every later 1.6 PR, and any PR of another item that closes a control (1.5 PR 3a to 8, 1.3 PR 7), changes rows. One row per control, so git usually merges it |
| `Modules.Records.UI/Program.cs` (the start-up steps and the hosted services registered there) | 14 | 1.6I PR 2 moves the steps into a prepare list, PR 4 changes the Data Protection block; 1.6 PR 3 (the backfill step) and PR 4 (4c, a second listener); 1.12 PR 3, 5; 1.13 PR 2, 3a, 3b; 1.15 PR 5; 1.17 PR 2; 1.5 PR 5; 1.9 PR 7; 1.20 PR 4. Also 1.3R PR 8b if it takes the start-up-step recommendation |
| `scripts/demo-browser/a11y.js` (the `/app/` entries) | every React PR | each adds its screens' entries; 1.23 PR 2 adds the layout rules around the list and leaves the list in place, PR 6 and PR 9 add entries; classic A1 and A2 delete classic entries above them, as every later removal does |
| `Modules.Records.UI/Shared/NavMenu.razor`, `Modules.Records.UI.Tests/Authorization/PageRolesBaseline.tsv`, `scripts/demo-browser/smoke.js` | 5, and every later removal | classic A1, A2: a removed page's menu link, baseline row and smoke entry. 1.14 PR 5, 1.17 PR 8 and 1.3R PR 6 name `NavMenu.razor` and must drop that edit |
| `Modules.Records.UI/Endpoints/ClassicRedirects.cs` and its tests | 1, and every later removal | created by classic A1; each removal adds its rows |
| `scripts/demo-browser/check-deploy.js` | 1 | classic A0; the PR that removes the classic page its last step opens repoints that step |
| The web shell and shared components (`web/src/theme/`, `web/src/components/`, `web/src/layout/`, `web/src/locks/`) | 6 of 1.23, and any React PR that changes one | classic A1 (`AppShell.tsx`, `NoScreensScreen.tsx`, `NotFoundScreen.tsx`: links to `/` removed; `AppShell.tsx` is also in 1.3R PR 5a and 1.5 PR 7a); classic B0a (`locks/useRecordLock.ts`) and B0b (`AppShell.tsx`, `AppFrame.module.css`, `NotFoundScreen.tsx`, a new guard hook under `components/` that every `useBlocker` call site moves to); 1.23 PR 3 (tokens, `fields.tsx`, `AppShell.tsx`), PR 4 (`AppFrame.tsx`, every modal), PR 5 (`DataTable.tsx`), PR 6 (`AppFrame.tsx`, `LockBanner.tsx`, the command palette, the modals), PR 7 (`NarrativesSection.tsx`), PR 8 (the pickers, `NewLocationDialog.tsx`); 1.5 PR 3a and 3b (`AppShell.tsx`, a cover over `AppFrame`, `FormDialog.tsx`) |
| `.github/workflows/a11y.yml`, `web/playwright.config.ts` | 2 | 1.23 PR 2 (a `Layout` job, two Playwright projects); PR 6 (`web/playwright.config.ts` only: the projects' matches) |
| `ARCHITECTURE.md`, the roadmap, the item's specification | all | every build PR ticks its Progress line and updates what it made untrue |

Lanes that seldom meet, for choosing what to run side by side: **NIBRS** (1.10N, 1.15, 1.13 PR 6);
**access** (1.3 PR 7, 1.3R); **sign-in** (1.5; shares the accounts database with 1.3R PR 5b onward);
**audit** (1.20 PR 9); **court orders** (1.20); **indexes** (1.12, 1.13, then 1.14);
**new modules** (1.11, 1.17, 1.8: new folders, meeting others only in the shared files above);
**leftovers** (1.25, 1.9 PR 7, web-citations, #134); **layout** (1.23: no server code, but it meets every
React PR in the shared components and the feature folders). Two PRs with a records migration can still run side
by side: the second to merge regenerates its migration (runbook, "Migrations", "Regenerating a migration").

### Questions that hold a PR back

80 packets end with "Open for the owner", each question with a recommendation. Most do not block: the
builder takes the recommendation and notes it in the PR. These should be answered before the PR starts:

- **Classic B0a:** whether the active agency is one per signed-in session or one per browser tab
  (`Documents/specs/classic-B0-active-agency.md`, owner question 1). **Answered (9 December, about 19:29 UTC): per
  session**, `Documents/rulings/process.md`; B0a can start.
- **Classic A1 and A2:** no question left. The owner's answer (9 December, about 18:29 UTC) is that B0 comes first,
  so they wait for classic B0a and B0b.
- **1.11 PR 3a:** three questions change the aggregate's shape (confirmations as custody events, the names of
  the people an event names, no receipt number on the event): [1.11-attack-notes](1.11-attack-notes.md),
  questions 1 to 3. Recommended: each as the notes say.
- **1.11 PR 4 (4b):** retention counts from when a report was last closed, but incidents, arrests and
  citations keep no close time. Recommended: a nullable `ClosedAtUtc` on the three report tables.
- **1.8 PR 3:** 1.1's review freeze must cover attachments or exempt them (`ReviewFreezeCoverageTests`
  fails otherwise). Recommended: cover them.
- **1.5 PR 3a and 3b:** what is still built on the frozen classic pages ([1.5-attack-notes](1.5-attack-notes.md),
  question 1). Recommended: the activity script and leaving for the unlock page at the lock time, and no classic
  lock screen or warnings. (The seeder question was answered on #620: only requests from a browser are gated,
  `Documents/rulings/1.5.md`.)
- **1.14 PR 3b:** two rulings of 7 December disagree on whether a protected pseudonym victim is found by
  the Names search for a non-holder (1.19's "the name's own page and search" against 1.14 question 1).
  Recommended: 1.14's, and correct the 1.19 wording.
- **1.20 PR 9 and 1.6 PR 13:** the subject rows are answered (#620: updated in place, `Documents/rulings/1.20.md`).
  Open since the attack of 9 December ([1.20-attack-notes](1.20-attack-notes.md), question 2): 1.6 PR 13 takes
  update rights on the audit tables from the application's database roles, and a tombstone is an update.
  Recommended: a database function, owned by a role of its own, that can write only the tombstone. Until the
  answer 1.20 PR 9 does not start and 1.6 PR 13 does not build its audit grants (its rotation may go ahead).
- **1.20 PR 4 (4b):** what an expunction does to a NIBRS report the state accepted and to the kept submission file
  ([1.20-attack-notes](1.20-attack-notes.md), question 1). Until answered 4b refuses such an order; 4a does not wait.
- **1.20 PR 4 (4c) and 1.3R PR 8a:** state kept in the accounts database survives the demo reset while
  the records database does not; each needs a rule so a reset does not undo an order or a revocation. For 1.20
  answered on #620 (the journal carries the epoch; how it is used: the 3.3 specification's amendment A4).
- **1.13 PR 2 and 3a, 1.3R PR 8b:** the specification writes data changes with audit rows in a
  migration's SQL, which the runbook forbids since 1.4 PR 5a. Recommended: start-up data steps. **Answered on #620 (9 December): start-up
  data steps** (`Documents/rulings/1.13.md`, `Documents/rulings/1.20.md`); the 1.13 specification's A1 carries it.
- **1.13 PR 3a and PR 4 (4b):** three questions from the attack of 9 December ([1.13-attack-notes](1.13-attack-notes.md)):
  whether an older configuration file may switch off the `Premises` address type (recommended: no, always on);
  whether a tax number that may be a Social Security number is accepted as an identifier (recommended: yes for now,
  decided again in 1.6 PR 3); and whether a person's page should leave out their key-holder roles at a religious
  organization, an association or a school (recommended: no, as specified). None holds PR 2.
- **1.12 PR 10:** "no migration" cannot hold (unmapping a column changes the model); and the unreadable
  coordinate text needs a home before PR 11 drops the column.
- **1.15 PR 5 (5a):** the re-check queue needs a table, against "only PR 3 adds to the migration set".
- **1.23 PR 6:** its first step finds what Save does while a subform is open and dirty; if it would drop the
  subform's values, the fix changes every editor's Save and is the owner's call (the specification's question 4).
  Recommended: disable the bar's Save while a subform is dirty, with the reason beside it.
- **1.23 PR 9 (9c):** whether the classic account pages (sign-in, the second factor, change password) are measured and
  fixed (question 2). Recommended: yes, those pages only, as their own PR at Opus `xhigh`; without an answer 9c is
  not built.
- **1.17 PR 5:** its first step compares the statute and TCOLE's tabulation with D12 and stops if they
  differ (the specification's open question 5).
- **1.6I PR 5:** whether the account foundation is a CloudFormation template the owner uploads in the console, the
  one piece that is not Terraform (`Documents/specs/1.6I-aws-platform.md`, question 1). Recommended: yes.
- **1.6I PR 7 (the owner's setup before it):** a separate AWS account for development (question 2; recommended:
  yes) and the development hostname (question 3; recommended: `aws-dev.authorityrecords.dev`).
- **1.6I PR 8:** whether two tasks are built in this item (question 7; recommended: yes, last). Question 5 (the
  malware scanner waits for 1.6) was taken as recommended when 1.6 was specified: the packet is `1.6-pr6`.
- **1.6 PR 7:** where staging and production run (`Documents/specs/1.6-production-readiness.md`, question 1;
  recommended: AWS GovCloud, and the owner asks Texas DPS). It holds PR 7 and so PR 8 to 12. Questions 2 to 4 (key
  custody, the recovery targets, protecting the SSN only), 6 (the audit tables' database rights, PR 13) and 7 (the
  daily re-scan) have recommendations a builder takes.

- **1.20R PR 3:** the current Local Schedule PS and Local Schedule GR, supplied as files (the State Library's site
  could not be reached from a cloud session; `Documents/specs/1.20R-records-retention.md`, owner question 2). Without
  them PR 3 is not built and a Texas agency can save no rule but "keep". **1.20R PR 6:** question 3 (audit rows are
  tombstoned; recommended yes) and question 4 (evidence rows; unanswered means such a family stays held). **1.20R PR 8
  (8a):** question 7, the adviser's answers, and question 8 (a visitor cannot carry a batch out on the public demo;
  recommended), before the first route that reaches a destruction merges.

### 1.10N NIBRS property segment

Spec `Documents/specs/1.10N-nibrs-property-segment.md`. PRs 5a, 5b and 6 are merged (#619, #624, #627); PR 7 is #630, which deleted its packet. No 1.10N packet is left.

### 1.3 Permissions model

Spec `Documents/specs/1.3-permissions-remaining.md`. The last PR; 1.3R PR 4 and 5a wait for it directly, and 5b, 5c, 6, 7 and 8a through them, so it goes early.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.3-pr7](1.3-pr7.md) | separation of duties and user roles | L | Opus `xhigh` | proposed | nothing unmerged |

### 1.25 HTTP API

Spec `Documents/specs/1.25-http-api-remaining.md`. Less is left than the Progress list says: the packets cite what is already on `master`.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.25-pr8](1.25-pr8.md) | Arrests to page parity (what is left: the deleted-arrests list) | S | Opus `xhigh` |  | nothing unmerged |
| [1.25-pr13](1.25-pr13.md) | Slice F, what is left (the relationship graph) | S | Opus `xhigh` |  | nothing unmerged |
| [1.25-pr14](1.25-pr14.md) | Slice G, administration no other track owns | M | Opus `xhigh` | proposed | nothing unmerged |
| [1.25-cleanup](1.25-cleanup.md) | delete `UpdateArrestDetailsCommand`, record versions required, item finished | S and M | Opus `xhigh` (A may be Sonnet `medium`: see the packet) | A, B (two PRs) | A: nothing. B: 1.25 PR 8, 13 and 14 |

### 1.9 Vehicle index

Spec `Documents/specs/1.9-vehicle-index.md`. The last PR.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.9-pr7](1.9-pr7.md) | the citation's vehicle as a snapshot of an index record | L | Opus `xhigh` | proposed | nothing unmerged |

### React citation screens

Spec `Documents/specs/web-citations.md`. Not a numbered roadmap item, but on the wrap-up's queue (item 7).

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [web-citations-pr5](web-citations-pr5.md) | charges and incidents, under the lock | M | Opus `high` |  | nothing unmerged |
| [web-citations-pr7](web-citations-pr7.md) | issue and delete | M | Opus `xhigh` |  | web-citations PR 5 |
| [web-citations-pr8](web-citations-pr8.md) | narratives, print and export | S to M | Opus `xhigh` |  | web-citations PR 5 and 7 |

### 1.15 Texas NIBRS submission

Spec `Documents/specs/1.15-nibrs-submission.md`. PR 7 (#625) writes Level 3 and Segment 8's drug part, and PR 4 (4a #634, 4b #644) prepares a month; their packets are deleted.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.15-pr5](1.15-pr5.md) | sending and responses | L | Opus `xhigh` | 5a, 5b, 5c | nothing unmerged (5a first; 5c after 5b) |
| [1.15-pr6](1.15-pr6.md) | the HTTP API | L | Opus `xhigh` | proposed | 1.15 PR 4 and 5 |
| [1.15-pr8](1.15-pr8.md) | the React screens | L | Opus `high` | 8a, 8b (8b Sonnet `medium`) | 1.15 PR 6 |

### 1.5 Session and password hardening

Spec `Documents/specs/1.5-session-and-password-hardening.md`. One PR at a time on the accounts database (and not beside 1.3R PR 5b, 5c or 8b).

Attacked before PR 3a (9 December), against classic B0, the classic retirement plan and 1.6: [1.5-attack-notes](1.5-attack-notes.md), with what changed in these packets and the spec, the build order across the three, and the questions open for the owner. It goes when the last 1.5 packet does.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.5-pr3a](1.5-pr3a.md) | the idle lock on the server | L | Opus `xhigh` | optional | classic B0a; merge with 3b |
| [1.5-pr3b](1.5-pr3b.md) | the lock screen and warnings | M | Opus `xhigh` |  | 1.5 PR 3a (on its branch), same window; best after classic B0b |
| [1.5-pr4](1.5-pr4.md) | the logon notice | M | Opus `xhigh` |  | nothing unmerged |
| [1.5-pr5](1.5-pr5.md) | the second factor | L | Opus `xhigh` | proposed | nothing unmerged |
| [1.5-pr6a](1.5-pr6a.md) | password rules and the banned list | M | Opus `xhigh` |  | nothing unmerged |
| [1.5-pr6b](1.5-pr6b.md) | forced password change | L | Opus `xhigh` | proposed | 1.5 PR 6a |
| [1.5-pr7a](1.5-pr7a.md) | sign-in throttling and host settings | M | Opus `xhigh` |  | nothing unmerged (best after 3a and 6b) |
| [1.5-pr7b](1.5-pr7b.md) | re-authentication for privileged functions | M | Opus `xhigh` |  | 1.5 PR 3a (the Users prompt: the plan's B1) |
| [1.5-pr8](1.5-pr8.md) | accounts | M | Opus `xhigh` |  | nothing unmerged (recommended after 3a) |
| [1.5-pr9](1.5-pr9.md) | the first administrator in agency setup | M | Opus `xhigh` |  | 1.5 PR 6b (7b if setup becomes privileged); the Report needs all of 1.5 |

### 1.3R Role editor and unit setup

Spec `Documents/specs/1.3R-role-editor-and-units.md`. PR 2, 3a and 10 can start now; most of the rest waits for 1.3 PR 7.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.3R-pr2](1.3R-pr2.md) | the structure screens | L | Opus `xhigh` | proposed | nothing unmerged |
| [1.3R-pr3a](1.3R-pr3a.md) | roles as data | L | Opus `xhigh` | proposed | nothing unmerged |
| [1.3R-pr3b](1.3R-pr3b.md) | custom roles wherever a role is named | M | Opus `xhigh` |  | 1.3R PR 3a |
| [1.3R-pr4](1.3R-pr4.md) | preview, comparison, pending defaults, and confirmation on the structure | L | Opus `xhigh` | proposed | 1.3R PR 2 and 3a; 1.3 PR 7 (4a needs only 2 and 3a) |
| [1.3R-pr5a](1.3R-pr5a.md) | one answer to "which roles here today" | L | Opus `xhigh` |  | 1.3R PR 3a (best after 3b); 1.3 PR 7 |
| [1.3R-pr5b](1.3R-pr5b.md) | role assignments with dates | L | Opus `xhigh` | proposed | 1.3R PR 5a; 1.3 PR 7 |
| [1.3R-pr5c](1.3R-pr5c.md) | the agency or non-agency marker | S | Opus `xhigh` |  | 1.3R PR 5a (in practice after 5b) |
| [1.3R-pr6](1.3R-pr6.md) | the roles screens | L | Opus `xhigh` | proposed | 1.3R PR 2, 3a and 4; 1.3 PR 7 |
| [1.3R-pr7](1.3R-pr7.md) | the person screen | M | Opus `xhigh` |  | 1.3R PR 2, 5b, 5c and 6 |
| [1.3R-pr8a](1.3R-pr8a.md) | one source for role membership | M | Opus `xhigh` |  | 1.3R PR 7 |
| [1.3R-pr8b](1.3R-pr8b.md) | delete the kept standing roles | S | Opus `xhigh` |  | 1.3R PR 8a **deployed** in an earlier release |
| [1.3R-pr9](1.3R-pr9.md) | the setup steps | M | Opus `xhigh` |  | 1.3R PR 3a |
| [1.3R-pr10](1.3R-pr10.md) | the restriction screens | M | Opus `xhigh` |  | nothing unmerged |

Attacked before its first build PR (9 December): [1.3R-attack-notes](1.3R-attack-notes.md), with what changed in these packets and the questions open for the owner. It goes when the last 1.3R packet does.

### 1.20 Sealing, nondisclosure and expunction

Spec `Documents/specs/3.3-sealing-and-expunction.md` (the roadmap's 1.20 is built to the 3.3 specification). One of the four hardest designs: one review round may be on Fable.

Attacked before PR 4 (9 December), against 1.6, 1.6I, 1.4, 1.11 and 1.15: [1.20-attack-notes](1.20-attack-notes.md), with what changed in these packets and the spec (its "Amendments of 9 December 2026"), the build order and the questions open for the owner. It goes when the last 1.20 packet does.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.20-pr4](1.20-pr4.md) | Remove | L | Opus `xhigh` | 4a, 4b, 4c | nothing unmerged |
| [1.20-pr5](1.20-pr5.md) | Obliterate | L | Opus `xhigh` | proposed | 1.20 PR 4 (4b) |
| [1.20-pr6](1.20-pr6.md) | Restrict from the public (nondisclosure) | L | Opus `xhigh` | proposed | 1.20 PR 4 (4b) |
| [1.20-pr7](1.20-pr7.md) | Seal to the custodian | XL | Opus `xhigh` | 7a, 7b, 7c | 1.20 PR 4 (4b); 7a needs nothing |
| [1.20-pr8](1.20-pr8.md) | Re-identify (mistaken identity) | L | Opus `xhigh` | proposed | 1.20 PR 4 (4b) and 5 |
| [1.20-pr9](1.20-pr9.md) | audit tombstones | M | Opus `xhigh` |  | 1.20 PR 4 (5 and 8 for their rows); the attack notes' question 2 answered |
| [1.20-pr10](1.20-pr10.md) | the certificate and letters, verification and the reduction, the reach test suite and the restore check | L | Opus `xhigh` | proposed | 1.20 PR 4, 5 and 9 (6 to 8 for their lines) |
| [1.20-pr11](1.20-pr11.md) | the effects over HTTP, the React screens and synthetic demo orders | L | Opus `xhigh` | 11a, 11c, 11b | 1.20 PR 4 to 10 |
| [1.20-pr12](1.20-pr12.md) | the documents | S | Sonnet `medium` |  | 1.20 PR 4 to 11 |

### 1.20R Records retention and scheduled destruction

Spec `Documents/specs/1.20R-records-retention.md`; rulings `Documents/rulings/1.20R.md`. The whole item starts after 1.20 PR 10 (the owner's order). Nothing is destroyed before PR 6, and no route reaches the destruction before PR 8 (8a). Its "Asked of other tracks" names what it needs of 1.20 PR 4b, 4d and 10 and of 1.11 PR 4b; no packet of another item was edited for it.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.20R-pr2](1.20R-pr2.md) | the schedule: series, bands, rules with the state's floors, permissions, the status read | M | Opus `xhigh` |  | 1.20 PR 10; 1.11 PR 4b |
| [1.20R-pr3](1.20R-pr3.md) | the Texas schedule's floors and defaults | S to M | Opus `xhigh` |  | 1.20R PR 2; owner question 2 |
| [1.20R-pr4](1.20R-pr4.md) | holds, the clock on existing data, and the queue | L | Opus `xhigh` |  | 1.20R PR 2; 1.11 PR 4b; 1.6I PR 2 |
| [1.20R-pr5](1.20R-pr5.md) | the destruction batch and its log | L | Opus `xhigh` |  | 1.20R PR 4 |
| [1.20R-pr6](1.20R-pr6.md) | carrying a batch out | XL | Opus `xhigh` | 6a, 6b, 6c | 1.20R PR 5; 1.20 PR 4 (4b, 4c), 9 and 10; question 3 |
| [1.20R-pr7](1.20R-pr7.md) | the other series: records requests, public outputs, NIBRS months | M | Opus `xhigh` |  | 1.20R PR 6 (6a) |
| [1.20R-pr8](1.20R-pr8.md) | carry-out over HTTP, the React screens and the demo | L | 8a Opus `xhigh`; 8b, 8c Opus `high` | 8a, 8b, 8c | 1.20R PR 6 and 7; questions 7 and 8 (8a) |
| [1.20R-pr9](1.20R-pr9.md) | the documents | S | Sonnet `medium` |  | 1.20R PR 2 to 8 |

### 1.11 Property and evidence custody

Spec `Documents/specs/1.11-evidence-custody.md`. After PR 3c, PRs 4, 6, 7a, 8 and 9 are independent of each other.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.11-pr3a](1.11-pr3a.md) | the evidence item and its chain, domain and persistence | L | Opus `xhigh` | 3a-1 built (#648); 3a-2 left | nothing unmerged |
| [1.11-pr3b](1.11-pr3b.md) | intake and custody acts over the API | L | Opus `xhigh` | proposed | 1.11 PR 3a |
| [1.11-pr3c](1.11-pr3c.md) | visibility, report guards and the demo | M | Opus `xhigh` |  | 1.11 PR 3b |
| [1.11-pr4](1.11-pr4.md) | holds and retention | L | Opus `xhigh` | proposed | 1.11 PR 3c |
| [1.11-pr5a](1.11-pr5a.md) | the disposition workflow | L | Opus `xhigh` | proposed | 1.11 PR 4 |
| [1.11-pr5b](1.11-pr5b.md) | state rules and the return to owner | L | Opus `xhigh` | proposed | 1.11 PR 5a |
| [1.11-pr6](1.11-pr6.md) | audits and inventories | M | Opus `xhigh` |  | 1.11 PR 3c |
| [1.11-pr7a](1.11-pr7a.md) | labels and receipts | M | Opus `xhigh` |  | 1.11 PR 3c (5b for the conditional return lines) |
| [1.11-pr7b](1.11-pr7b.md) | the chain of custody for court and its verification | L | Opus `xhigh` | proposed | 1.11 PR 5b, 6 and 7a |
| [1.11-pr8](1.11-pr8.md) | digital evidence references | M | Opus `xhigh` |  | 1.11 PR 3c |
| [1.11-pr9](1.11-pr9.md) | React screens, part 1 | L | Opus `high` | optional | 1.11 PR 3c |
| [1.11-pr10](1.11-pr10.md) | React screens, part 2 | L | Opus `high` | proposed | 1.11 PR 4, 5b, 6, 7a, 7b, 8 and 9 |

Attacked before PR 3a (9 December): [1.11-attack-notes](1.11-attack-notes.md), with what changed in these packets and the spec, and the questions open for the owner. It goes when the last 1.11 packet does.

### 1.8 Attachments on any record

Spec `Documents/specs/1.8-attachments.md`. The `deploy.sh` half of PR 8 (8a) should land before PR 5 makes uploads reachable on the public demo.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.8-pr2](1.8-pr2.md) | the file store and the file checks | M | Opus `xhigh` |  | nothing unmerged |
| [1.8-pr3](1.8-pr3.md) | the attachment record, settings and catalogs | M | Opus `xhigh` |  | 1.8 PR 2 |
| [1.8-pr4a](1.8-pr4a.md) | add, list, edit, remove and restore, with visibility and audit | L | Opus `xhigh` | proposed | 1.8 PR 3 |
| [1.8-pr4b](1.8-pr4b.md) | content, download and the pseudonym rule | L | Opus `xhigh` | optional | 1.8 PR 4a |
| [1.8-pr5](1.8-pr5.md) | the HTTP API | M | Opus `xhigh` |  | 1.8 PR 4b, and 8a (the `deploy.sh` half of PR 8) |
| [1.8-pr6](1.8-pr6.md) | the React attachments section | M | Opus `high` |  | 1.8 PR 5 |
| [1.8-pr7](1.8-pr7.md) | prints, the filing packet and the release notice | L | Opus `xhigh` | proposed | 1.8 PR 4b (5 and 6 for the route and screen) |
| [1.8-pr8](1.8-pr8.md) | the demo | M | Opus `xhigh` | proposed | 8a: nothing. 8b: 1.8 PR 4a (after PR 6) |

### 1.12 Location index upgrade

Spec `Documents/specs/1.12-location-index.md`. PR 10 and PR 11 are the two contract steps; a deploy the owner asks for must fall between them.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.12-pr2](1.12-pr2.md) | location kinds and the new identity fields | L | Opus `xhigh` |  | nothing unmerged |
| [1.12-pr3](1.12-pr3.md) | numeric coordinates and the legacy rows | M | Opus `xhigh` |  | 1.12 PR 2 |
| [1.12-pr4](1.12-pr4.md) | matching and search | L | Opus `xhigh` | proposed | 1.12 PR 2 and 3 |
| [1.12-pr5](1.12-pr5.md) | the geofile | L | Opus `xhigh` | proposed | 1.12 PR 3 and 4 |
| [1.12-pr6](1.12-pr6.md) | areas on reports | L | Opus `xhigh` | proposed | 1.12 PR 5 |
| [1.12-pr7](1.12-pr7.md) | premise hazard notes and the review queue | L | Opus `xhigh` | proposed | 1.12 PR 2, 3 and 5 (after 6 in the Progress order) |
| [1.12-pr8](1.12-pr8.md) | the React location screens | L | Opus `high` | proposed | 1.12 PR 2 to 7 |
| [1.12-pr9](1.12-pr9.md) | the React geofile and area reports | M | Opus `high` | proposed | 1.12 PR 5 and 6 |
| [1.12-pr10](1.12-pr10.md) | stop mapping the coordinate text | M | Opus `xhigh` |  | 1.12 PR 2 to 9 |
| [1.12-pr11](1.12-pr11.md) | drop the coordinate text | S | Opus `xhigh` |  | 1.12 PR 10 **deployed** in an earlier release |

Attacked before PR 2 (9 December): [1.12-attack-notes](1.12-attack-notes.md), with what changed in these packets and the spec, and the questions open for the owner. It goes when the last 1.12 packet does.

### 1.13 Organization index

Spec `Documents/specs/1.13-organization-index.md`. Shares `Locations`, `Names` and the location screen with 1.12: run one of the two items at a time, or accept the re-applies the packets name.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.13-pr2](1.13-pr2.md) | the organization type and the retired picklists | L | Opus `xhigh` | proposed | nothing unmerged |
| [1.13-pr3a](1.13-pr3a.md) | names over time, premises and identifiers | M | Opus `xhigh` |  | 1.13 PR 2 |
| [1.13-pr3b](1.13-pr3b.md) | matching | L | Opus `xhigh` | proposed | 1.13 PR 2 and 3a |
| [1.13-pr4](1.13-pr4.md) | contacts, the people view and organizations at a location | L | Opus `xhigh` | proposed | 1.13 PR 2 and 3a (not 3b) |
| [1.13-pr5](1.13-pr5.md) | the React organization screens | L | Opus `high` | proposed | 1.13 PR 2, 3a, 3b and 4 |
| [1.13-pr6](1.13-pr6.md) | organizations as NIBRS victims | M | Opus `xhigh` |  | 1.13 PR 2 |

Attacked before PR 2 (9 December), against the rulings, the classic retirement plan, 1.6I, 1.20, 1.15, 1.12 and classic B0: [1.13-attack-notes](1.13-attack-notes.md), with what changed in these packets and the spec (its "Amendments of 9 December 2026"), the build order and the questions open for the owner. It goes when the last 1.13 packet does.

### 1.14 Search across all indices

Spec `Documents/specs/1.14-search-across-indices.md`. PR 6 waits for 1.13 PR 3b.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.14-pr2](1.14-pr2.md) | the search indexes (PostgreSQL) | M | Opus `xhigh` |  | nothing unmerged |
| [1.14-pr3a](1.14-pr3a.md) | the query, the term reader, reports, locations, vehicles and property | L | Opus `xhigh` | optional | 1.14 PR 2 |
| [1.14-pr3b](1.14-pr3b.md) | persons and organizations, with juveniles and pseudonyms | L | Opus `xhigh` |  | 1.14 PR 3a |
| [1.14-pr4](1.14-pr4.md) | the HTTP API | S to M | Opus `xhigh` |  | 1.14 PR 3b |
| [1.14-pr5](1.14-pr5.md) | the React screen and the command palette | M | Opus `high` |  | 1.14 PR 4 |
| [1.14-pr6](1.14-pr6.md) | organizations from the organization index | M | Opus `xhigh` |  | 1.14 PR 3b, 4 and 5; 1.13 PR 2 and 3b |

### 1.17 Field interviews and field contacts

Spec `Documents/specs/1.17-field-interviews.md`. PR 9 waits for 1.14 PR 3a.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.17-pr2](1.17-pr2.md) | the record, its module, permissions and settings | L | Opus `xhigh` | proposed | nothing unmerged |
| [1.17-pr3](1.17-pr3.md) | the restrictable record type | L | Opus `xhigh` | proposed | 1.17 PR 2 |
| [1.17-pr4a](1.17-pr4a.md) | entry and name merges | L | Opus `xhigh` | proposed | 1.17 PR 2 and 3 |
| [1.17-pr4b](1.17-pr4b.md) | reads, search, the index sections and the export | L | Opus `xhigh` | proposed | 1.17 PR 4a (1.14 PR 3b first, for the protected-name exclusion) |
| [1.17-pr5](1.17-pr5.md) | stop data | M | Opus `xhigh` |  | 1.17 PR 4a |
| [1.17-pr6](1.17-pr6.md) | retention, holds and disposal | L | Opus `xhigh` |  | 1.17 PR 4b and 5 (calls 1.20 PR 9's tombstones if merged) |
| [1.17-pr7](1.17-pr7.md) | the HTTP API | M | Opus `xhigh` |  | 1.17 PR 4a to 6 |
| [1.17-pr8](1.17-pr8.md) | the React screens | L | Opus `high` | proposed | 1.17 PR 7 |
| [1.17-pr9](1.17-pr9.md) | contacts in the search box | S | Opus `xhigh` |  | 1.14 PR 3a; 1.17 PR 3 |

### 1.23 Field-usable layout on tablets and phones

Spec `Documents/specs/1.23-field-usable-layout.md`; area map [web layout](../area-maps/web-layout.md). No server code, no contract, no migration. PR 2 first and PR 3 directly after it; PRs 4 to 6 one at a time; PRs 7 to 9 when their folders are quiet.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.23-pr2](1.23-pr2.md) | the layout checks | M | Opus `high` |  | nothing unmerged |
| [1.23-pr3](1.23-pr3.md) | tokens, density and fields | M | Opus `high` |  | 1.23 PR 2 |
| [1.23-pr4](1.23-pr4.md) | the frame, the drawer and dialogs | M | Opus `high` |  | 1.23 PR 2 and 3 |
| [1.23-pr5](1.23-pr5.md) | lists | M | Opus `high` |  | 1.23 PR 2 and 3 |
| [1.23-pr6](1.23-pr6.md) | the save bar and section navigation | M to L | Opus `high` | proposed | 1.23 PR 2, 3 and 4 |
| [1.23-pr7](1.23-pr7.md) | the reports written in the field | L | Opus `high` | proposed | 1.23 PR 2 to 6 |
| [1.23-pr8](1.23-pr8.md) | the indexes | M to L | Opus `high` |  | 1.23 PR 2 to 6 |
| [1.23-pr9](1.23-pr9.md) | lookups, desk screens and closing | L | Opus `high` (9c, the account pages: Opus `xhigh`) | proposed | 1.23 PR 2 to 8 |

### 1.6I AWS platform as code, deployed to development

Spec `Documents/specs/1.6I-aws-platform.md`; reference `.claude/skills/production-operations/references/terraform-aws.md`; area map [deploying and hosting](../area-maps/deploy-infra.md). No packet edits `deploy/aws/` or the demo's workflows. Cloud sessions have no AWS access: PRs 2 to 6 need none, and PR 7's runs are approved by the owner one at a time.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.6I-pr2](1.6I-pr2.md) | prepare and serve | M | Opus `xhigh` |  | nothing unmerged |
| [1.6I-pr3](1.6I-pr3.md) | readiness covers the background workers | M | Opus `xhigh` |  | nothing unmerged |
| [1.6I-pr4](1.6I-pr4.md) | the AWS stores | L | Opus `xhigh` | proposed | 4a: nothing. 4b: 1.8 PR 2 and 1.6I PR 2 |
| [1.6I-pr5](1.6I-pr5.md) | the foundation and the checks | M | Opus `xhigh` |  | question 1 answered |
| [1.6I-pr6](1.6I-pr6.md) | the environment stack | L | Opus `xhigh` | proposed | 1.6I PR 5 |
| [1.6I-pr7](1.6I-pr7.md) | the development workflow and the first build | L | Opus `xhigh` |  | 1.6I PR 2, 4, 5, 6 and the owner's setup step |
| [1.6I-pr8](1.6I-pr8.md) | two tasks at once | L | Opus `xhigh` | proposed | 1.6I PR 3 and 7; question 7 answered |

PR 9 (the malware scanner) moved to 1.6 as its PR 6, as the specification's question 5 recommends: [1.6-pr6](1.6-pr6.md).

### 1.6 Production readiness for real criminal justice information

Spec `Documents/specs/1.6-production-readiness.md` (the gap list by CJIS control, the owner's checklist of what no software provides, eleven questions); the same reference and area map as 1.6I. PR 2 to 5 need no AWS and can start today. No packet edits `deploy/aws/` or the demo's workflows, and no session ever holds a staging or production credential: runs are approved by the owner one at a time (the specification's D7).

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.6-pr2](1.6-pr2.md) | the control matrix and its checker | M | Opus `xhigh` |  | nothing unmerged |
| [1.6-pr3](1.6-pr3.md) | field protection for Social Security numbers | L | Opus `xhigh` | proposed | 3a: nothing. 3b: 3a deployed |
| [1.6-pr4](1.6-pr4.md) | operational events, ending every session, the encrypted hop | L | Opus `xhigh` | proposed | 4a, 4c: nothing unmerged. 4b: 1.5 PR 3a |
| [1.6-pr5](1.6-pr5.md) | the installation notice and the vulnerability reporting channel | M | Opus `xhigh` |  | nothing unmerged |
| [1.6-pr6](1.6-pr6.md) | the malware scanner | L | Opus `xhigh` | proposed | 1.8 PR 2, 3, 4a; 1.6I PR 6 |
| [1.6-pr7](1.6-pr7.md) | the foundations for real environments | L | Opus `xhigh` |  | 1.6I PR 5; question 1 answered |
| [1.6-pr8](1.6-pr8.md) | the production shape | L | Opus `xhigh` | proposed | 1.6I PR 6, 8; 1.6 PR 4, 7 |
| [1.6-pr9](1.6-pr9.md) | the release workflow and the first staging build | L | Opus `xhigh` |  | 1.6I PR 7; 1.6 PR 5, 7, 8; the owner's step B |
| [1.6-pr10](1.6-pr10.md) | the drills | L | Opus `xhigh` | proposed | 1.6 PR 8, 9; 1.6I PR 8 |
| [1.6-pr11](1.6-pr11.md) | scheduled assurance | M | Opus `xhigh` |  | 1.6 PR 7, 9 |
| [1.6-pr13](1.6-pr13.md) | the database roles (built before PR 12) | L | Opus `xhigh` |  | 1.6I PR 2, 6 |
| [1.6-pr12](1.6-pr12.md) | production, and the evidence package complete | L | Opus `xhigh` |  | every other 1.6 PR; 1.6I PR 2 to 8; the owner's step C |

### Classic retirement: the first PRs

Plan `Documents/classic-retirement-plan.md` ("Proposed PR sequence", group A) and its "Attack notes". No specification:
the plan is the authority, and each packet strikes its row in it. B0 has a short specification of its own
(`Documents/specs/classic-B0-active-agency.md`) and two packets. The later rows (A3, A4, B1 to B17, C1 to C3) are not
packeted.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [classic-B0a](classic-B0a.md) | the active agency on the session: the resolver, the switch and its audit rows, `/auth/me`, the `X-Active-Agency` rule, the classic header on the same value | M to L | Opus `xhigh` | B0a1 (the server and the client header) in #652; B0a2 (the classic header) left | nothing unmerged |
| [classic-B0b](classic-B0b.md) | choosing the agency in the React shell: the selector, other tabs, the not-found sentence, the `?agency=` prompt | M | Opus `xhigh` |  | classic B0a |
| [classic-A1](classic-A1.md) | the redirect table; home, lists and create pages of incidents, arrests and citations removed | M to L | Opus `xhigh` | proposed (A1a, A1b) | classic A0; classic B0a and B0b (the owner's ruling of 9 December) |
| [classic-A2](classic-A2.md) | location list and create, case list, name create removed | M | Opus `xhigh` |  | classic A1 (A1a) |

### Tier 0, #134: time handling, step 5

`Documents/time-handling-decision.md`, "Migration plan". Gated on deploys the owner asks for.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [0.134-step5](0.134-step5.md) | drop the old wall-clock columns | L | Opus `xhigh` | 5a, 5b, 5c (three releases) | a deploy the owner asks for, and a snapshot holding the finished backfill; three releases |

## Not packeted, and why

- **3.2 Legacy import** is tier 3 (and its first slice is the Fable item, draft #411).
- **The React arrests leftovers** (`Documents/specs/web-arrests.md`, "On `master` but not used yet") and the
  "Item finished" lines of `web-arrests`, `web-cases` and `web-incidents`: small documentation and
  report lines, done by whoever next touches the folder.
- **Report lines** (1.4, 1.21, 1.20's): a message to the conductor, not a PR. Where an item's last PR
  carries its Report, the packet says so (1.5 PR 9, 1.20 PR 12, 1.25 cleanup B).
- **1.8's "Later, with 1.6I"** line (the S3 file store and the scanner): packeted as 1.6I PR 4 (4b) and 1.6 PR 6.

## Core items with no specification yet

No packet can be written for these: each needs its specification first (one docs-only PR, attacked by a
fresh agent, as the other tier 1 specifications were). The paragraph says what that specification must
settle. Model and effort for the specification PR follow `.claude/skills/next-steps/SKILL.md`.

- **1.22 Booking record** (L; specification: Opus 5.5 `xhigh`, because it carries statutory deadlines).
  Settle: whether a booking is its own aggregate or a stage of `Arrest`, and its lifecycle (booked,
  held, released, transferred); which agencies get it (a module, off by default, for agencies with a
  holding facility) and its permissions; prisoner property and how it relates to 1.11's evidence items
  (a prisoner's property is not evidence, but both are received, stored and returned with a signature);
  the screening questions as an agency picklist or form; the Texas magistration and release-deadline
  timers as settings whose defaults come from the state profile (the `texas-arrest-to-court` skill has
  the statutes and their verification status), and what a missed timer does; juveniles (separate
  custody rules); what 1G.4 will need on the booking (TRN, TRS, fingerprint status); where the line
  with tier 6's jail management system falls. It is "later stage with 1.8" (booking photographs and
  documents are attachments; mugshots exist today).
- **1.24 Administrative modules** (L each; build only when a pilot agency needs one). The roadmap's own
  answer is "by integration". A specification is written per module (personnel and training,
  equipment, fleet, permits and licensing, civil process) when an agency asks, and must settle first
  whether the module is built or met by an interface to the city's system; then its aggregate,
  permissions and module entry. Nothing to brief now.
- **0.1 Always-on public demo** (M, in progress; no specification, the roadmap section lists the
  scope). Left: the external uptime monitor (an owner setup step in `Documents/aws-deployment-guide.md`,
  not a PR), feature switches and the landing page. Before a PR, check what is already met: the demo
  agency's modules are switched with `Demo:DisabledModules` (`Modules.Records.UI/Demo/DemoModules.cs`)
  since 1.3, and the sign-in page gained an overview in #486. What remains is likely one small PR
  (Sonnet 5.5 `medium`, or Opus 5.5 `xhigh` if it touches `deploy/` or a workflow) plus the owner's
  monitor; the owner should confirm that the remaining scope is still wanted.
- **#211** (tier 0, parked): nothing to build until other work lands (a real agency's data, 3.2).
- **Tier 1G (1G.1 to 1G.6).** None has a specification, and each is gated by an outside party. What we
  control now is a port, a fake and the data shape; a specification for one must settle the port's
  interface and what the fake returns, the code tables, the fields the RMS must already hold, and what
  the outside party's test cycle will ask for.
  - **1G.3 Texas NIBRS certification** follows 1.15 (PRs 4 to 8 are packeted here) and 1.10N; its
    specification is the DPS test plan and the list of test cases mapped to incidents the demo can
    produce.
  - **1G.4 Criminal history reporting** needs the TRN and TRS fields on arrests (the
    `texas-arrest-to-court` skill); fingerprints come through a Livescan interface, and booking is 1.22.
  - **1G.1 NCIC, TCIC and TLETS** needs the message switch port and its audit rules (the `ncic-cjis`
    skill), and 1.16 and 1.18 already hold the entry fields.
  - **1G.2 CAD** starts with 4.6 (file import) over the HTTP API (1.25).
  - **1G.5 CRIS** is a crash identifier on the incident.
  - **1G.6 Electronic filing** builds on the filing packet, which 1.8 PR 7 extends with attachments.
