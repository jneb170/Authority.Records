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
**Review:** <rounds per the ship skill's "Rounds and reviewers by risk">; <reviewer models>; `security-review` if on the `xhigh` list (a packet's "the spec's ... second reviewer" is read as the focus of the Opus `xhigh` round's brief, not a separate reviewer: `ship` skill, "Rounds and reviewers by risk")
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

Eight more, for 1.23, were written with its specification at `153d1c8` (9 December 2026) and are not in the count above. PR 2 is built (the layout checks), which deleted its packet, and so is PR 4 (the frame, the drawer and dialogs), which deleted its own.
Three more, `classic-A0` to `classic-A2`, were written at `e8af631` (9 December 2026) with the attack on the classic
retirement plan; they are not an item's PRs, so their names do not follow `<item>-pr<N>`. A0 (#651), A1 (A1a #671,
A1b #676) and A2 (#679) are built, which deleted their packets.
Two more, `classic-B1a` and `classic-B1b` (the Users screen), were written at `73d9091` (12 December 2026); both are built (B1a #702, B1b #703), which deleted their packets.
Two more, `classic-B0a` and `classic-B0b`, were written at `25a55c5` (9 December 2026) with the B0 specification
(`Documents/specs/classic-B0-active-agency.md`); both are built (B0a: #652 and #660; B0b: #665), which deleted them.
Eight more, for 1.6I, were written with its specification at `a2a588c` (9 December 2026); three of them propose a split.
Eleven more, for 1.6, were written with its specification at `1704dbd` (9 December 2026); four propose a split. A twelfth,
`1.6-pr6`, is the packet written as `1.6I-pr9` (the malware scanner), renamed and extended when 1.6 took that PR.
Eight more, for 1.20R, were written with its specification at `6364275` (9 December 2026); two propose a split. PR 2 is built, which deleted its packet.
Four more, for 1G.0 (PRs 2, 4, 5a and 5b), were written at `ccc2e29` (21 December 2026) by the session that built its PR 1;
all four are built (#814, #818, #829 and PR 5b) and their packets deleted.
Seven more, the classic administration pages (`classic-admin-ports`, the steps they share, and `classic-B15a` to `classic-B7`), were written at `bc82faf` (2 January 2027).
Six more, `1.5-one-sign-in` and the audit log, custodian and legacy import packets beside it in the tables below, were written at `a6116fe` (2 January 2027).
Two more, `4.13-pr1` and `4.13-pr2`, were written at `23a55e5e` (24 December 2026) with that item's specification, which also rewrote `1.23-pr7`. PRs 1 to 6 are built, which deleted their packets (`4.13-pr3` was written with PR 2, `4.13-pr4` with PR 3, `4.13-pr5` with PR 4, `4.13-pr6` with PR 5). Two more, `4.13-pr8a` and `4.13-pr9a`, were written at `81198ae8` (27 December 2026) with the specification of entry by type (`Documents/specs/4.13-entry-by-type.md`), which deleted the sources note gathered for it. PRs 8a, 8b, 9a and 9b are built, which deleted their packets (`4.13-pr8b` was written with PR 8a, `4.13-pr9b` with PR 9a); `4.13-pr10a` was written with PR 9b (28 December 2026), the first part of that PR replaced it with `4.13-pr10a2`, and the last part (30 December 2026) deleted that and wrote `4.13-pr10b`, which PR 10b deleted when it wrote `4.13-pr11`. Six more, `4.13-pr13a1` to `4.13-pr14`, were written at `d1ad853` (1 January 2027), which also rewrote `1.23-pr7` in two halves.
Seven more, for post-MVP items 11, 12, 14 and 17, were written at `b3d467c2` (24 December 2026); each item's first PR wrote its specification from its packet. Items 11, 14 and 17 are built, which deleted their packets and wrote `Documents/specs/charge-search.md`, `Documents/specs/records-review.md` and `Documents/specs/3.4-letters-and-fees.md`.
One more, `citation-race-or-ethnicity`, was written at `0935447` (20 December 2026) with the attack on 1.17's stop data part
(`1.17-attack-notes.md`); it was a post-MVP item's PR, not a core item's, and is built (#817). The same
attack put an amendments block in seven of the 1.17 packets and re-ordered that item (see its section below).
Three more, `3.10-pr2` (PR 2a, number books on the server), `3.10-pr3` (their screens) and `3.10-pr4` (the trial of opening
and unlocking with no connection), were written at `b50ba45c` (27 December 2026) with the offline mode specification
(`Documents/specs/3.10-offline-mode.md`). 3.10 is a tier 3 item, so they are not in the count above. PR 4 is built, which deleted
its packet. The packets for its PR 5a onward are written once PR 4's results are in.

Four more, for 1.29 (PRs 2a, 2b, 3 and 4), were written with its specification at `2987fbe0` (31 December 2026).

Columns: **Size** is an estimate. **Model, effort** follows `.claude/skills/next-steps/SKILL.md` and the
specification's Progress line (they agree unless the packet says otherwise). **Split** says whether the
packet proposes smaller PRs; the conductor decides whether to take the split. **After** is what must be on
`master` first ("nothing unmerged" means it can start today).

### What can start today

No unbuilt dependency at `b3c335b`:

- **Next in a started item:** 1.15 PR 6b (PR 5 is built: 5a #654, 5b #661, 5c #662; 6a is #664), 1.5 PR 7a, PR 7b
  and PR 8 (PRs 2 to 5a, 6a and 6b-1 are built; PR 5b goes out by itself, after all of them; see "Order between items"), 1.20 PR 4
  (4a) and PR 7a, 1.8 PR 4a (PRs 2, 8a and 3 are built:
  #749, #750, #751).
- **First build PR of an item:** 1.3R PR 8a (PRs 2, 3a, 3b, 4, 5a, 5b, 5c, 6, 7, 9 and 10 are built), 1.13 PR 2,
  1.14 PR 2. 1.17's stop data slice and PR 4c are built (PRs 2, 3, 4a, 4b, 4c, 5 and 8a), and so are PR 9, PR 6a, PR 6b and PR 8b, its last. 1.23 PR 4, PR 5 (PRs 2 and 3 are built). The citation race or ethnicity PR (post-MVP item 4,
  the first PR of the stop slice) is built (#817).
- **Since #625 merged:** 1.10N PR 6 is #627.
- **1.6I**: PR 2, PR 5, PR 4 (4a) and, after PR 2, 4b (built now, see "Order between items"); PR 3. None touches AWS: the first
  PR that does is PR 7, after PR 5 has put the workflow's stub on `master` and the owner has done the setup step.
- **1.6:** PR 3 (3a, field protection) and PR 4 (PRs 2 and 5 are built). None needs AWS or a pilot agency.
  PR 7 is the first that touches the hosting and is held by the specification's question 1.
- **Classic retirement:** classic B0 (B0a #652, #660; B0b #665, the agency in the React shell), classic
  A0, the deploy check, classic A1 (A1a #671, A1b #676) and classic A2 (#679) and classic B1 (B1a #702, B1b #703, the Users screen) are built. B15a, B15b, B14a, B16 and B7 can start today, one at a time (their section below has the order); B12 and B13 are not packeted.

### Order between items

- **1.3 PR 7 before most of 1.3R** (built: #704 to #708). 1.3R PR 4 (its preview half) and 5a needed its separation
  catalogue and `SetUserRolesCommand`; 5b, 5c and 6 followed (built), then 7 and 8a.
- **1.13 PR 3b before 1.14 PR 6** (3b is built, #796); **1.14 PR 3a before 1.17 PR 9** (both are built).
- **1.17 PR 6b after 1.20 PR 9** (built): 1.17's disposal leaves its audit residue to 1.20's tombstones (owner, 8
  December), and wires the call.
- **1.12 and 1.13** both change `Locations`, `Names`, `LocationApiEndpoints.cs` and the React location
  screen (1.12 PR 8 and 1.13 PR 5b, both built, share it; the "Organizations here" card is
  `OrganizationsHere.tsx`). One item at a time is cheapest. 1.13 PR 3b's strong match compares
  location ids, so it is worth most once 1.12 PR 4b checks a new location for duplicates.
- **1.13 PR 2 (2a)** makes the picklist commands refuse a retired list; 1.25 PR 14 (built) already puts them under
  `/api/v1`, so 2a's tests cover the `/admin/picklists` routes too. **1.13 PR 4 and 1.20 PR 4**: whichever lands second counts a contact row in the executor's
  "name still referred to" check. **1.13 PR 5 (5b) and classic B8** built the same profile sections on the React name
  screen: B8 came first and 5b extended its sections (both built).
- **1.12 PR 6a** (built) stamps areas on field contacts (1.12 D19), since 1.17 PR 4a, which writes them, was built first.
- **1.5, classic B0 and 1.6 PR 4** change the same session files (`SessionStore.cs`, `SessionStateMiddleware.cs`,
  `HttpCurrentUserContext.cs`, `AuthApiEndpoints.cs`, `AppShell.tsx`, `sessionEvents.ts`). Recommended order: classic
  B0a (built: #652, #660);
  then classic B0b (built: #665) and 1.5 PR 3a (built: #668); then 1.5 PR 3b (built: #669) on PR 3a's branch, both merged in one window; then 1.6 PR 4
  (4b). 1.5 PR 6b (6b-1) is the plan's C1; recommended before the plan's B1 (the Users screen), question 2 of the
  notes. 1.5 PR 7b's prompt on that screen and PR 8's column come after B1. 1.23 PR 9 (9c), if the owner has it built, would measure the sign-in
  page with its notice, `/account/unlock` and `/account/set-password`, so it follows 1.5 PR 3a, PR 4 and 6b-1. 1.5
  PR 7a can start today and is best after 3a and 6b-1. The reasons are in [1.5-attack-notes](1.5-attack-notes.md).
- **1.5 PR 7b** puts a re-authentication prompt on every `admin.users`, `admin.roles` and `admin.org`
  command, which covers 1.3R's new commands and screens whichever lands first.
- **1.25 cleanup A (built) and #134 step 5** both rewrote `RecordTimeDualWriteTests`; A is on `master`.
- **1.23 PR 2 is built.** It added layout rules to the crawl with a debt list that may only shrink, and
  changed nothing a user sees. A React PR of any item that lands after it passes the rules at every profile, or adds
  a debt entry naming the 1.23 PR that will clear it (the specification's D4).
- **1.23 PRs 3 to 6** change files every screen imports (`tokens.css`, `fields.tsx`, `DataTable.tsx`, `AppFrame.tsx`,
  `LockBanner.tsx`): one at a time, between other items' React PRs. **1.5 PR 3a and 3b** (built: #668, #669) change
  `AppShell.tsx` (as 1.23 PR 3 does) and put the lock screen over the whole viewport, everything else on the body made
  inert (`LockScreen.tsx`): a 1.23 PR that adds a layer (a portal, the action slot) keeps it a child of the body or of
  the frame, so the cover still hides it, and keeps the cover's `z-index` (100) the highest.
- **4.13 before 1.23 PR 7** (owner, 24 December): 4.13 lays the incident, arrest and citation screens out again. Its PRs all
  change `web/src/features/incidents/IncidentScreen.tsx` or another record screen, so no other React PR runs beside one in the
  same folder. Its order against 1.12 PR 6, 1.3R PR 10, 1.17 PR 8b and 4.11 PR 2 is in its specification, "Order against other work".
- **1.23 PRs 7 to 9** each sweep feature folders other items are building in (the packets name which): run one when
  its folders are quiet, never beside a React PR in the same folder.
- **Classic A0 before any removal**: after A1 the deploy check's classic list step finds nothing and every deploy
  rolls back. A0 meets no other packet.
- **Classic A1 and A2 against 1.23**: they delete the classic rows of `a11y.js` (1.23 PR 2 edits around that list) and
  change `web/src/layout/AppShell.tsx` (1.23 PR 3, 1.5 PR 3a and 3b), `web/src/features/incidents/` and
  `web/src/features/arrests/` (1.23 PR 7): one at a time on each, either order.
- **Packets that edit a classic page** (`NavMenu.razor`, `MainLayout.razor`, `Users.razor` and the others in the plan's
  "Packets to rewrite") are rewritten before they start: the classic pages are frozen (`Documents/rulings/process.md`,
  9 December, about 17:30 UTC).
- **1.8**: 1.22 and 3.2's attachments wait for it.
- **1.6I PR 4 (4b) after 1.8 PR 2**, whose `IRecordFileStore` it implements on S3; **1.6 PR 6 (the scanner, written as 1.6I PR 9) after 1.8 PR 4a**.
  1.6I PR 2 moves the start-up data steps of `Program.cs` into a prepare list: a PR of another item that adds a data
  step (1.12 PR 5, 1.13 PR 2 and 3a, 1.17 PR 2, 1.5 PR 5b, 1.20 PR 4, 1.3R PR 8b) adds it there once PR 2 has merged.
  **1.20 PR 4 and 1.6I PR 4**: the court-order journal is a file on a volume, which the AWS platform does not
  have. 1.20 PR 4 is built (4b, 4c), so 1.6I PR 4 gives it an S3 home (the 1.6I specification's "Risks"). After 1.6I PR 3 a new
  hosted service reports to the worker status, and after PR 8 (8a) it waits for leadership (1.8 PR 3b's sweeper among them).
- **1.6I PR 7 waits for the owner**: the AWS account, the foundation stack, the GitHub environments and the DNS
  delegation (the specification's "Owner steps"), and then for the owner's approval of each run.
- **1.6I last of all core items** (owner, 22 December: `Documents/rulings/1.6I.md`); it is in tier 1G since then. Changed on
  2 January 2027: **PR 5a (the owner waits for its file), PR 2a, PR 4a, PR 5b, PR 4b and PR 2b are built now**, in that order, and the rest keeps its place. **PR 2a merges before
  1.20R PR 4, 1.5 PR 8 and 1.3R PR 8a**, which each add a start-up step to `Program.cs`: theirs then go in the prepare list.
- **1.6 after 1.6I, except its first four PRs.** 1.6 PR 7 needs 1.6I PR 5; PR 8 needs 1.6I PR 6 and PR 8 and 1.6
  PR 4 and PR 7; PR 9 needs 1.6I PR 7 and the owner's step B; PR 10 to 12 follow PR 9; PR 13 (the database roles) needs 1.6I PR 2
  and PR 6 and is best merged before PR 9 builds staging. **1.6 PR 8 (8b) after the court-order journal has its S3
  home** (1.6I PR 4: 1.20 PR 4 is built). 1.6 PR 3 adds a once-only
  data step and a records migration: after 1.6I PR 2 the step goes in the prepare list. **1.6 PR 3 (3b) one deploy
  after 3a**, and its column drop one deploy after that. A PR of another item that adds a column holding a Social
  Security number after 1.6 PR 3 maps it through the protected-field convention (3.2's import among them).

- **1.20R after 1.20 PR 10** (the owner, 9 December, `Documents/rulings/1.20R.md`). Its PR 2 uses
  the delayed loosening and PR 4 the `ClosedAtUtc` that 1.11 PR 4b built; and PR 6 needs 1.20
  PR 4 (4b, 4c), PR 9 and PR 10; evidence rows in PR 6 also need 1.20 PR 4d (built) and the
  owner's answer. It asks 1.17 PR 6 and 1.11 PR 5a to read its manual holds (`IRetentionHolds`, by 1.20R PR 4). It asks 1.20 PR 4b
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
- **1.8 PR 5** (uploads reachable on the public demo) after 8a's `deploy.sh` change (#750) is on the host: met by
  the deploy that carries PR 5, since each deploy copies `deploy.sh` to the host before it runs (`deploy.yml`) and
  #750 merged first.
- **1.20 PR 11** only after PR 6a, PR 6b, PR 7a, the PRs built before 7b, PR 7b-1 to 7b-4, PR 7c-1 and 7c-2, and PR 10a to 10e have been deployed (they can go out
  in one deploy): nothing puts a nondisclosure mark or a seal on a record before PR 11 gives carrying out a route, and the image a failed
  deploy rolls back to must close what they close. A deploy takes all of `master`, so PR 11's route (11a) and its demo orders (11c) are
  not merged before that deploy has been live. PR 7b itself waits for no deploy: the owner moved the gate from PR 7b to PR 11 on
  24 December 2026 (`Documents/rulings/1.20.md`; the specification's B13).
  Since 31 December 2026 that deploy also holds 1.29 PRs 2a, 2b, 3 and 4 (`Documents/rulings/1.29.md`): the past values of a name are
  one more place a sealed record can show through. And 1.20 PR 10f, after 1.29 PR 2a (`1.20-pr10f`).

### Shared files: what cannot run blind in parallel

Whichever of two PRs merges second regenerates (snapshots, `web/openapi/v1.json`) or re-applies its lines.
Counts are packets whose "Files" list names the file.

| Shared file | Packets | Which |
|---|---|---|
| Records migration snapshot (`Shared.Infrastructure/Persistence/Migrations/Postgres`) | 30 | every PR with a records migration: 1.11 PR 3a, 4, 5a, 5b, 6, 8; 1.12 PR 2 to 7, 10, 11; 1.13 PR 2, 3a, 3b, 4; 1.14 PR 2; 1.15 PR 5 (5a); 1.17 PR 2, 5, 6; 1.20 PR 6, 7, 10; 1.3R PR 3a; 1.8 PR 3; 1.9 PR 7; #134 step 5. Also #619, in flight; 1.6 PR 3 (3a, and the later column drop) |
| Accounts migration snapshot (`…/Migrations/Auth/Postgres`) | 4 | 1.5 PR 6b, 8; 1.3R PR 8b; 1.20 PR 4 (4b, the journal); 1.6 PR 3 (the field key ring, if it needs a table) |
| `web/openapi/v1.json` | 46 | every PR that adds or changes a route or contract. Also #619, in flight. 1.6 PR 4 (4b) |
| `Modules.Records.UI/Api/ApiContracts.cs` | 26 | the server PRs of 1.11, 1.12, 1.13, 1.14, 1.17, 1.8, 1.25 |
| `SettingsCatalog.cs` and `ConfigurationKeys.cs` | 26 | 1.11 PR 3b, 4, 5a, 7a, 8; 1.12 PR 2, 4, 6, 7; 1.13 PR 2, 3b, 4; 1.14 PR 3a; 1.17 PR 2, 5, 6; 1.20 PR 6, 10; 1.3 PR 7; 1.5 PR 6a, 6b, 7b, 8; 1.8 PR 3; 1.9 PR 7 |
| `RequestRolesBaseline.tsv` | 26 | every PR that adds a MediatR request (a line per request; git usually merges it). 1.6 PR 4 (4b) |
| `CourtOrderStoreCatalog.cs` | 22 | every PR that adds a table, and 1.20 PR 4 to 10, which also change the catalog itself: 1.20 PR 4 adds the key column each row is reached by, so a table PR that lands after it names that key too |
| `Permissions.cs`, `PermissionCatalog.cs`, `RolePermissions.cs` | 3 | 1.17 PR 2; 1.20 PR 6, 7 |
| `RecordAccess.cs` | 4 | 1.20 PR 4, 6, 7; 1.8 PR 4a |
| `AgencyScopeExtensions.cs` | 5 | 1.11 PR 3c; 1.14 PR 3a; 1.17 PR 6; 1.20 PR 6, 7 |
| `AppDbContext.cs` | 14 | the PRs that add an aggregate or a save rule: 1.11 PR 3a, 5a, 6, 8; 1.12 PR 2, 5, 6, 7; 1.14 PR 2; 1.15 PR 5; 1.8 PR 3; 1.9 PR 7 |
| Demo seed (`Modules.Records.UI/Demo/`) | 14 | 1.11 PR 3c; 1.12 PR 3, 5, 7, 8; 1.13 PR 2; 1.15 PR 6; 1.20 PR 11; 1.25 cleanup; 1.3R PR 3a, 8a; 1.5 PR 6a, 7a |
| `deploy/aws/` | 2 | 1.5 PR 6a, 7a |
| `Dockerfile` | 3 | 1.6I PR 4 (a new project in both `COPY` lists) and PR 6 (6b, the RDS certificate bundle); 1.6 PR 11 (base images by digest). No 1.6I or 1.6 PR edits `deploy/aws/` |
| `Modules.Records.UI/Endpoints/HealthEndpoints.cs`, the hosted services' loops | 3 | 1.6I PR 3 (the worker status), PR 8 (8a, leadership); 1.6 PR 6 (a scanner check, and a daily re-scan service); any item's PR that changes a worker's loop or adds a hosted service (1.8 PR 3b, 1.9 PR 7, 1.12 PR 3, 1.13 PR 3b, 1.15 PR 5) |
| `.github/workflows/deploy.yml` (the path classifier) | 1 | 1.6I PR 5. 1.6 PR 2 (built) made the `Area maps` job run for every change that needs no build, and PR 12 adds a step beside its checks |
| `.github/workflows/infra.yml`, `infra/bootstrap/foundation.yml` (neither exists yet) | 6 | 1.6I PR 5 creates both, PR 7 changes them as the first build finds faults; 1.6 PR 7, 9 and 11 (the workflow's checks), PR 7 (the template). `.github/workflows/aws-release.yml`: 1.6 PR 7 (a stub), 9, 10 |
| `Documents/cjis-evidence/controls.yml` | 11 | built by 1.6 PR 2; every later 1.6 PR, and any PR of another item that closes a control (1.5 PR 5b to 8, 1.3R), changes rows. One row per control, so git usually merges it |
| `Modules.Records.UI/Program.cs` (the start-up steps and the hosted services registered there) | 14 | 1.6I PR 2 moves the steps into a prepare list, PR 4 changes the Data Protection block; 1.6 PR 3 (the backfill step) and PR 4 (4c, a second listener); 1.12 PR 3, 5; 1.13 PR 2, 3a, 3b; 1.15 PR 5; 1.17 PR 2; 1.5 PR 5b; 1.9 PR 7; 1.20 PR 4. Also 1.3R PR 8b if it takes the start-up-step recommendation |
| `scripts/demo-browser/a11y.js` (the `/app/` entries) | every React PR | each adds its screens' entries; 1.23 PR 2 (built) added the layout rules around the list and left it in place but for one entry it moved (`/app/reports/public`, after the two Prepare entries), PR 6 and PR 9 add entries; classic A1 and A2 delete classic entries above them, as every later removal does |
| `Modules.Records.UI/Shared/NavMenu.razor`, `Modules.Records.UI.Tests/Authorization/PageRolesBaseline.tsv`, `scripts/demo-browser/smoke.js` | 5, and every later removal | classic A1, A2: a removed page's menu link, baseline row and smoke entry. 1.14 PR 5, 1.17 PR 8 and 1.3R PR 6 name `NavMenu.razor` and must drop that edit |
| `Modules.Records.UI/Endpoints/ClassicRedirects.cs` and its tests | 1, and every later removal | created by classic A1; each removal adds its rows |
| `scripts/demo-browser/check-deploy.js` | 1 | classic A0; the PR that removes the classic page its last step opens repoints that step |
| The web shell and shared components (`web/src/theme/`, `web/src/components/`, `web/src/layout/`, `web/src/locks/`) | 6 of 1.23, and any React PR that changes one | classic A1 (`AppShell.tsx`, `NoScreensScreen.tsx`, `NotFoundScreen.tsx`: links to `/` removed; `AppShell.tsx` is also in 1.3R PR 5a and 1.5 PR 7a); classic B0b, built (#665), moved every `useBlocker` call site to `components/useUnsavedGuard.ts`: a new form with typed input reports it there; 1.23 PR 3 (tokens, `fields.tsx`, `AppShell.tsx`), PR 4 (`AppFrame.tsx`, every modal), PR 5 (`DataTable.tsx`), PR 6 (`AppFrame.tsx`, `LockBanner.tsx`, the command palette, the modals), PR 7 (`NarrativesSection.tsx`), PR 8 (the pickers, `NewLocationDialog.tsx`); 1.5 PR 3a and 3b (`AppShell.tsx`, a cover over `AppFrame`, `FormDialog.tsx`) |
| `.github/workflows/a11y.yml`, `web/playwright.config.ts` | 2 | 1.23 PR 2 (built: a `Layout` job, two Playwright projects); PR 6 (`web/playwright.config.ts` only: the projects' matches) |
| `ARCHITECTURE.md` and its detail files (`Documents/architecture/`, the API and front-end skills' `references/as-built.md`), the roadmap, the item's specification | all | every build PR ticks its Progress line and updates what it made untrue. `ARCHITECTURE.md` is a map (12 December): where a packet says to update it or add a section to it, the detail goes in the spec's "As built" section and the area map; the detail files its index names are only corrected where the change makes them untrue, and the map changes only for a new project, pattern or index row (`CLAUDE.md`, "Architecture overview") |

Lanes that seldom meet, for choosing what to run side by side: **NIBRS** (1.10N, 1.15);
**access** (1.3 PR 7, 1.3R); **sign-in** (1.5; shares the accounts database with 1.3R PR 5b onward);
**court orders** (1.20); **indexes** (1.12, 1.13, then 1.14);
**new modules** (1.11, 1.17, 1.8: new folders, meeting others only in the shared files above);
**leftovers** (1.25, 1.9 PR 7, #134); **layout** (1.23: no server code, but it meets every
React PR in the shared components and the feature folders). Two PRs with a records migration can still run side
by side: the second to merge regenerates its migration (runbook, "Migrations", "Regenerating a migration").

### Questions that hold a PR back

79 packets end with "Open for the owner", each question with a recommendation. Most do not block: the
builder takes the recommendation and notes it in the PR. These should be answered before the PR starts:

- **1.8 PR 3:** 1.1's review freeze covers attachments (the spec's A3; question 3 of
  [1.8-attack-notes](1.8-attack-notes.md), `Documents/rulings/1.8.md`).
- **1.14 (after PR 3b):** PR 3b built 1.14's question 1 and corrected the 1.19 wording, as recommended. The
  possible-matches check still shows a protected victim's record, kept so by default (`Documents/rulings/1.14.md`);
  the choice that closes that gap stays open for the owner ([1.14-attack-notes](1.14-attack-notes.md), question 1).
  It holds no PR.
- **1.20 PR 9 and 1.6 PR 13:** answered ([rulings/1.20.md](../rulings/1.20.md), 9 and 23 December) and built by 1.20 PR 9: a
  tombstone is written in place, by one database function that 1.6 PR 13 gives to a role of its own. Its audit grants wait for nothing.
- **1.20 PR 4 (4b):** what an expunction does to a NIBRS report the state accepted and to the kept submission file
  ([1.20-attack-notes](1.20-attack-notes.md), question 1). Until answered 4b refuses such an order; 4a does not wait.
- **1.3R PR 8a:** state kept in the accounts database survives the demo reset while
  the records database does not; it needs a rule so a reset does not undo a revocation. For 1.20
  answered on #620 and built (PR 4c: the 3.3 specification's amendment A4).
- **1.13 PR 2 and 3a, 1.3R PR 8b:** the specification writes data changes with audit rows in a
  migration's SQL, which the runbook forbids since 1.4 PR 5a. Recommended: start-up data steps. **Answered on #620 (9 December): start-up
  data steps** (`Documents/rulings/1.13.md`, `Documents/rulings/1.20.md`); the 1.13 specification's A1 carries it.
- **1.13 PR 3a and PR 4 (4b):** three questions from the attack of 9 December ([1.13-attack-notes](1.13-attack-notes.md)):
  whether an older configuration file may switch off the `Premises` address type (recommended: no, always on);
  whether a tax number that may be a Social Security number is accepted as an identifier (recommended: yes for now,
  decided again in 1.6 PR 3); and whether a person's page should leave out their key-holder roles at a religious
  organization, an association or a school (recommended: no, as specified). None holds PR 2. PR 3a was built (20 December)
  with the first two as recommended, unanswered (the specification's "As built: PR 3a"); the third stays open for PR 4.
- **1.23 PR 9 (9c):** whether the classic account pages (sign-in, the second factor, change password) are measured and
  fixed (question 2). Recommended: yes, those pages only, as their own PR at Opus `xhigh`; without an answer 9c is
  not built.
- **1.6I PR 5:** answered 2 January 2027 ([rulings/1.6I.md](../rulings/1.6I.md)): one CloudFormation file, uploaded in the
  console. Nothing holds it.
- **1.6I PR 7 (the owner's setup before it):** the development hostname (question 3; recommended:
  `aws-dev.authorityrecords.dev`). The accounts are answered (question 2, 2 January 2027).
- **1.6I PR 8:** whether two tasks are built in this item (question 7; recommended: yes, last). Question 5 (the
  malware scanner waits for 1.6) was taken as recommended when 1.6 was specified: the packet is `1.6-pr6`.
- **1.6 PR 7:** where staging and production run (`Documents/specs/1.6-production-readiness.md`, question 1;
  its recommendation, AWS GovCloud, lost its reason on 1 January 2027 and needs a fresh look first). It holds PR 7 and so PR 8 to 12. Questions 2 to 4 (key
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

Spec `Documents/specs/1.3-permissions-remaining.md`. Built: PR 7 (7a #704, 7b #705, 7b-2 #706, 7c #708) was the last, and 7c
deleted its packet. No 1.3 packet is left.

### 1.25 HTTP API

Spec `Documents/specs/1.25-http-api-remaining.md`. Built: cleanup B (record versions required) was the item's last PR, and
deleted its packet. No 1.25 packet is left.

### React citation screens

Spec `Documents/specs/web-citations.md`. Not a numbered roadmap item, but on the wrap-up's queue (item 7). Finished:
PR 5 (charges and incidents), PR 7 (issue and delete) and PR 8 (narratives and print) are built, and their packets
are deleted.

### 1.15 Texas NIBRS submission

Spec `Documents/specs/1.15-nibrs-submission.md`. PR 7 (#625) writes Level 3 and Segment 8's drug part, PR 4 (4a #634, 4b #644) prepares a month, PR 5 (5a #654, 5b #661, 5c #662) sends it and loads the state's responses, and PR 6 (6a #664, 6b #667) serves it over HTTP with the views' last submission, the queue's submission kinds and the demo; their packets are deleted. PR 8 (8a #670 the submissions screens, 8b the queue's kinds and the incident's "Last submission" block) is built; its packet is deleted.

### 1.5 Session and password hardening

Spec `Documents/specs/1.5-session-and-password-hardening.md`. One PR at a time on the accounts database (and not beside 1.3R PR 8b).

Attacked before PR 3a (9 December), against classic B0, the classic retirement plan and 1.6: [1.5-attack-notes](1.5-attack-notes.md), with what changed in these packets and the spec, the build order across the three, and the questions open for the owner. It goes when the last 1.5 packet does.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.5-pr5](1.5-pr5.md) | 5b, the second factor's secrets at rest (5a is built) | M | Opus `xhigh` |  | everything merged before it deployed |
| [1.5-one-sign-in](1.5-one-sign-in.md) | one sign-in when a password is too old or leaked; no unlocking yourself | S to M | Opus `xhigh` |  | nothing unmerged; before PR 8 |
| [1.5-pr8](1.5-pr8.md) | accounts | 8a S to M, 8b M | Opus `xhigh` | 8a, 8b | 1.6I PR 2a and the one sign-in change |
| [1.5-pr9](1.5-pr9.md) | the first administrator in agency setup (built); the packet keeps 1.5's Report | S | Opus `xhigh` |  | every other 1.5 PR merged |

### 1.3R Role editor and unit setup

Spec `Documents/specs/1.3R-role-editor-and-units.md`. PRs 2 (2a #642, 2b #709), 3a (3a-1 #710, 3a-2 #714), 3b, 4 (4a #921, then 4b), 5a, 5b (role assignments with dates: 5b-1 #962, then 5b-2 #970), 5c, 6, 7, 9 and 10 are built, which deleted their packets; 8a can start now; 1.3 PR 7, which most of the rest waited for, is built (#704 to #708).

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.3R-pr8a](1.3R-pr8a.md) | one source for role membership | L | Opus `xhigh` |  | 1.5 PR 8b, 1.6I PR 2a and the one sign-in change |
| [1.3R-pr8b](1.3R-pr8b.md) | delete the kept standing roles | S | Opus `xhigh` |  | 1.3R PR 8a **deployed** in an earlier release |

Attacked before its first build PR (9 December): [1.3R-attack-notes](1.3R-attack-notes.md), with what changed in these packets and the questions open for the owner. It goes when the last 1.3R packet does.

### 1.20 Sealing, nondisclosure and expunction

Spec `Documents/specs/3.3-sealing-and-expunction.md` (the roadmap's 1.20 is built to the 3.3 specification). One of the four hardest designs: one review round may be on Fable.

Attacked before PR 4 (9 December), against 1.6, 1.6I, 1.4, 1.11 and 1.15: [1.20-attack-notes](1.20-attack-notes.md), with what changed in these packets and the spec (its "Amendments of 9 December 2026"), the build order and the questions open for the owner. It goes when the last 1.20 packet does.

Attacked again before PR 7b (24 December), against PR 7a, PR 6b, the restore check and the Family Code as it reads today: [1.20-pr7b-attack-notes](1.20-pr7b-attack-notes.md), with the spec's "Amendments of 24 December 2026" (B1 to B15), PR 7b in four parts and eleven questions for the owner, one of them answered (the deploy gate). It goes when the last 1.20 packet does.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.20-pr7](1.20-pr7.md) | Seal to the custodian | XL | Opus `xhigh` | every part built | Kept for 1.20 PR 11, which reads what each part hands on to it, and deleted with that packet |
| [1.20-pr10f](1.20-pr10f.md) | a person's own numbers before an order removes a report | M | Opus `xhigh` |  | nothing unmerged; before the deploy that opens PR 11 |
| [1.20-pr11](1.20-pr11.md) | the effects over HTTP, the React screens and synthetic demo orders | XL | Opus `xhigh` (11a), `high` | 11a, 11c, 11b-1, 11b-2 | 1.20 PR 4 to 10e, 7b-4 and 7c-2 **deployed** in an earlier release |
| [1.20-pr12](1.20-pr12.md) | the documents | S | Sonnet `medium` |  | 1.20 PR 4 to 11 |

### 1.20R Records retention and scheduled destruction

Spec `Documents/specs/1.20R-records-retention.md`; rulings `Documents/rulings/1.20R.md`. The whole item starts after 1.20 PR 10 (the owner's order). Nothing is destroyed before PR 6, and no route reaches the destruction before PR 8 (8a). Its "Asked of other tracks" names what it needs of 1.20 PR 4b, 4d and 10 and of 1.11 PR 4b; no packet of another item was edited for it.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.20R-pr3](1.20R-pr3.md) | the Texas schedule's floors and defaults | S to M | Opus `xhigh` |  | 1.20R PR 2 (built); owner question 2 |
| [1.20R-pr4](1.20R-pr4.md) | holds, the clock on existing data, and the queue | L | Opus `xhigh` |  | 1.20R PR 2 and 1.11 PR 4b (both built) |
| [1.20R-pr5](1.20R-pr5.md) | the destruction batch and its log | L | Opus `xhigh` |  | 1.20R PR 4 |
| [1.20R-pr6](1.20R-pr6.md) | carrying a batch out | XL | Opus `xhigh` | 6a, 6b, 6c | 1.20R PR 5; 1.20 PR 4 (4b, 4c), 9 and 10; question 3 |
| [1.20R-pr7](1.20R-pr7.md) | the other series: records requests, public outputs, NIBRS months | M | Opus `xhigh` |  | 1.20R PR 6 (6a) |
| [1.20R-pr8](1.20R-pr8.md) | carry-out over HTTP, the React screens and the demo | L | 8a Opus `xhigh`; 8b, 8c Opus `high` | 8a, 8b, 8c | 1.20R PR 6 and 7; questions 7 and 8 (8a) |
| [1.20R-pr9](1.20R-pr9.md) | the documents | S | Sonnet `medium` |  | 1.20R PR 2 to 8 |

### 1.29 History on index records

Spec `Documents/specs/1.29-index-history.md`; rulings `Documents/rulings/1.29.md`. The four packets of the saving part, which comes before 1.20 PR 11. Those of PRs 5 to 8 are written once PR 2a is built.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.29-pr2b](1.29-pr2b.md) | facts with a report behind them (2b-1 built) | M, M | Opus `xhigh` | 2b-2, 2b-3 | 1.29 PR 2b-1 |
| [1.29-pr3](1.29-pr3.md) | vehicles, property and locations saved | M | Opus `xhigh` |  | 1.29 PR 2a |
| [1.29-pr4](1.29-pr4.md) | a report keeps the place it named | M to L | Opus `xhigh` | 4a, 4b if needed | nothing of 1.29; one records migration at a time |

### 1.8 Attachments on any record

Spec `Documents/specs/1.8-attachments.md`. The MVP builds the first half only: PRs 2, 8a, 3, 4a, 4b, 5 and 6, on
incidents, arrests, citations and cases, for images and PDFs (the spec's A1). The `deploy.sh` half of PR 8 (8a) lands
before PR 5 makes uploads reachable on the public demo. The second half (PRs 2b, 3b, 4c, 6b, 7a, 7b) waits for
the production phase, except 2b, 3b, 4c, 6b, 7a and 8b, which are built (the packets of 2, 3, 6 and 8 are gone); its parts are in the packets below, each of which says in its amendments block what moved.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.8-pr4a](1.8-pr4a.md) | add, list, edit, remove and restore, with visibility and audit (built, 4c #816 included) | M | Opus `xhigh` | 4c | 1.8 PR 3 |
| [1.8-pr4b](1.8-pr4b.md) | content, download and the pseudonym rule (clearing in 4c) | M | Opus `xhigh` |  | 1.8 PR 4a |
| [1.8-pr5](1.8-pr5.md) | the HTTP API (built) | M | Opus `xhigh` |  | 1.8 PR 4b, and 8a (the `deploy.sh` half of PR 8) |

Attacked before PR 2 (16 December), against the MVP split, 1.1's review freeze, 1.11's intake, 1.14 PR 3b and the
code at `a829246`: [1.8-attack-notes](1.8-attack-notes.md), with what changed in these packets and the spec (its
"Amendments of 16 December 2026"), the build order and the questions for the owner. It goes when the last 1.8 packet does.

### 1G.0 Interface engine

Spec `Documents/specs/1G.0-interface-engine.md`; area map [interfaces](../area-maps/interfaces.md). PR 1 (the module, the
connection, the registry and the loopback connector) is built; it wrote four packets, for PRs 2, 4, 5a and 5b, which are built
and their packets deleted. The later PRs have no packet: each one's scope is its Progress line.

Automatic acceptance (PRs 22 to 28) has a specification of its own, `Documents/specs/1G.0-automatic-acceptance.md`, attacked before PR 22:
[1G.0-acceptance-attack-notes](1G.0-acceptance-attack-notes.md), which go when the last of these packets does. Each PR's builder writes the next one's.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1G.0-pr23](1G.0-pr23.md) | decisions, trial, stop and batches | L | Opus `xhigh` |  | 1G.0 PR 22, built, **deployed** in an earlier release; the owner's answer to question 7 for its batches |

### 1G.1 State and national lookups

Spec `Documents/specs/1G.1-state-and-national-lookups.md`; area map [state lookups](../area-maps/state-lookups.md). The packet covers PR 18a in its
two parts; the first is built, and the packet goes with the second. PRs 18b and 19 have no packet yet: PR 18a's second part writes 18b's.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1G.1-pr18a](1G.1-pr18a.md) | asking, then the lookup log | L, M | Opus `xhigh` | the asking (built), the lookup log | the first part |

### 3.11 Customization layers

Spec `Documents/specs/3.11-customization-layers.md`; attack notes [3.11-attack-notes](3.11-attack-notes.md). PR 1 (layers in the catalog and the
rule reader) wrote the packets for PRs 2, 3 and 4a at its base commit, because the specification's Progress section asks PR 1's builder for them;
all three are built. The later PRs have no packet: each one's scope is its Progress line, with the notes in the "As built" sections.

### 4.11 Added fields

Spec `Documents/specs/4.11-added-fields.md` (an agency's own fields on incidents; not a core item). One packet, for PR 2, written by PR 1's builder
(24 December 2026). Each PR's builder writes the next one's.

Attacked before PR 2 (24 December), against PR 1 as merged and what 1.20, 1.12, 1.19 and the role editor changed since the spec was written:
[4.11-attack-notes](4.11-attack-notes.md), with the spec's "Amendments of 24 December 2026" (A1 to A14), PR 2 in three parts and six questions,
all closed as recommended on 24 December (three answered by the owner, three defaults: `Documents/rulings/4.11.md`). It goes when the last
4.11 packet does.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [4.11-pr2](4.11-pr2.md) | answers on incidents | 2a L, 2b M, 2c M | Opus `xhigh` (2c `high`) | answers, then court orders, then the section | 1.20's PR 7b (every part), 7c, 4d and 10; not its PR 11 and 12 (the owner, 24 December) |

### 3.2 Legacy import

Spec `Documents/specs/3.2-legacy-import.md` (tier 3, not a core item). One packet, for PR 2, with made-up data only. It starts again from `master` and ports the files of draft #411, which is closed
when the last part merges.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [3.2-pr2](3.2-pr2.md) | the staging foundation: an old system's files read and kept as they are, without the excluded rows | 2a M, 2b S, 2c L | Opus `xhigh` | access and projects, the reader, staging | nothing unmerged |

### 1.12 Location index upgrade

Spec `Documents/specs/1.12-location-index.md`. PR 10 (built) and PR 11 are the two contract steps; a deploy the owner asks for must fall between them.
Placed after 1.11, mixed with the rest of 1.17, with no quiet window (owner, 22 December: `Documents/rulings/1.12.md`). The `Location` factory (#865), PRs 2 to 10 are built, which deleted their packets; the constructor is `internal`, so a location is created through `LocationFactory` only.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.12-pr11](1.12-pr11.md) | drop the coordinate text | S | Opus `xhigh` |  | 1.12 PR 10 (built and deployed) |

Attacked before PR 2 (9 December): [1.12-attack-notes](1.12-attack-notes.md), with what changed in these packets and the spec, and its four questions, answered on 22 December. It goes when the last 1.12 packet does.

### 1.13 Organization index

Spec `Documents/specs/1.13-organization-index.md`. Shares `Locations`, `Names` and the location screen with 1.12: run one of the two items at a time, or accept the re-applies the packets name.

Every packet is built and deleted: PR 3b (#796), PR 4 (#797) and PR 6 (organizations as NIBRS victims). What each built is in the specification's "As built" sections.

Attacked before PR 2 (9 December), against the rulings, the classic retirement plan, 1.6I, 1.20, 1.15, 1.12 and classic B0: [1.13-attack-notes](1.13-attack-notes.md), with what changed in these packets and the spec (its "Amendments of 9 December 2026"), the build order and the questions open for the owner. It stays, though every 1.13 packet is built and deleted: the specification and `Documents/rulings/1.13.md` cite it.

### 1.14 Search across all indices

Spec `Documents/specs/1.14-search-across-indices.md`. Every 1.14 PR is built (PR 6, organizations from the organization index, last), which deleted its packet. No 1.14 packet is left.

Attacked before PR 2 (15 December), against classic B0, 1.27 PR 3, the usability items, the classic retirement plan and the MVP split: [1.14-attack-notes](1.14-attack-notes.md), with what changed in these packets and the spec (its "Amendments of 15 December 2026") and the questions, taken as recommended (`Documents/rulings/1.14.md`). It stays, though every 1.14 packet is built and deleted: the specification and `Documents/rulings/1.14.md` cite it.

### 1.17 Field interviews and field contacts

Spec `Documents/specs/1.17-field-interviews.md`, with its amendments of 20 December 2026 (the attack on the stop data
part, [1.17-attack-notes](1.17-attack-notes.md)). Every PR is built (PR 8b, the remaining
screens, last), which deleted its packet. No 1.17 packet is left.

### Arrest to court (post-MVP item 5)

Spec `Documents/specs/arrest-to-court.md`. Not a core item. All four PRs are built (charge lines and tracking numbers; the
custody record and the arrest types), so no packet is left. Item 6 builds on it: `Documents/specs/juvenile-custody.md` (both
PRs are built, the server and the screens).

### 1.23 Field-usable layout on tablets and phones

Spec `Documents/specs/1.23-field-usable-layout.md`; area map [web layout](../area-maps/web-layout.md). No server code, no contract, no migration. PRs 2 to 6 and 8 are built; PR 7 follows 4.13, and PR 9 goes when its folders are quiet.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.23-pr7](1.23-pr7.md) | the reports written in the field, on a tablet and a phone (rewritten 1 January) | S to M and M | Opus `high` | 7a, 7b | 7a: nothing unmerged. 7b: 4.13 PR 13c |
| [1.23-pr9](1.23-pr9.md) | lookups, desk screens and closing | L | Opus `high` (9c, the account pages: Opus `xhigh`) | proposed | 1.23 PR 2 to 8 |

### 4.13 Record screens built around common entries

Spec `Documents/specs/4.13-record-screens.md`, and for PRs 8 to 13 `Documents/specs/4.13-entry-by-type.md`, which splits them into twelve. Not a core item. PRs 1 to 12b are built and their packets are gone. All web only, no migration. One lane, in this order; PR 14 shares no file with the others and may fill any gap.

| Packet | PR | Size | Model, effort | After |
|---|---|---|---|---|
| [4.13-pr13a1](4.13-pr13a1.md) | an arrest's form, read as text and changed by its parts | M | Opus `high` | nothing unmerged |
| [4.13-pr13a2](4.13-pr13a2.md) | an arrest's empty parts folded, the state report's line | M | Opus `high` | 13a1 |
| [4.13-pr13b1](4.13-pr13b1.md) | a citation's form, changed by its parts | M | Opus `high` | 13a2 |
| [4.13-pr13b2](4.13-pr13b2.md) | empty parts folded on a citation, a case and a field contact | M | Opus `high` | 13b1 |
| [4.13-pr13c](4.13-pr13c.md) | the common arrests and citations | S | Opus `high` | 13b2 |
| [4.13-pr14](4.13-pr14.md) | the header on a location | S | Opus `high` | nothing unmerged |

### Post-MVP items 11, 12, 14 and 17

Not core items. Items 11, 14 and 17 are built ([charge-search](../specs/charge-search.md), [records-review](../specs/records-review.md),
[letters and fees](../specs/3.4-letters-and-fees.md); their packets are gone), and so are item 12's PRs 1 and 2 ([narrative-kinds](../specs/narrative-kinds.md)). Rulings:
[charge search](../rulings/charge-search.md), [narrative kinds](../rulings/narrative-kinds.md),
[records review](../rulings/records-review.md), [3.4](../rulings/3.4.md). The owner answered every question on 24 December.
The owner's plan of 24 December: two Fable lanes side by side from 26 December, 11 then 12 (PR 1, PR 2), and 14 then 17; both lanes are done. 12 PR 3 is
Opus work, and what is left.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [post-mvp-12-pr3](post-mvp-12-pr3.md) | signing on a screen, and an officer's stored signature | M | Opus `xhigh` |  | nothing unmerged |

**What the two lanes share, with each other and with 4.13.** Every one has a records migration: whichever merges second
regenerates its own (runbook, "Migrations"), and `web/openapi/v1.json`, and re-applies its lines in the other shared files.

| File | 11 | 12 | 14 | 17 | 4.13 |
|---|---|---|---|---|---|
| Records migration snapshot, `IApplicationDbContext.cs`, `AppDbContext.cs`, `CourtOrderStoreCatalog.cs` | yes | yes | yes | yes | PR 8 |
| `web/openapi/v1.json`, `ApiContracts.cs`, `RequestRolesBaseline.tsv` | yes | yes | yes | yes | PRs 6, 8, 9 |
| `SettingsCatalog.cs`, `ConfigurationKeys.cs` | no | PR 2, 3 | yes | yes | PR 8 |
| `AgencyStates.cs` (`StateProfile`, one line each; the rules in files of their own) | yes | PR 2 | no | yes | PR 11 |
| `RecordOutputs.cs` | no | PR 2 | no | PR 1 | no |
| `Permissions.cs`, `PermissionCatalog.cs`, `RolePermissions.cs` | no | no | yes | no | no |
| `Configurations/Transfer/` (the configuration file) | yes | no | no | PR 1 | PR 8 |
| `NarrativesSection.tsx` | no | PR 1 | no | no | PRs 4, 6, 13 |
| `ArrestScreen.tsx` | no | PR 2, 3 | no | no | PRs 2, 13 |
| `IncidentScreen.tsx`, `HomeScreen.tsx`, `navigation.tsx` | no | no | yes | no | PRs 4, 5, 6 (the first) |
| `ChargePicker.tsx` (its props stay) | yes | no | no | no | PRs 6, 10 to 13 use it |

So: 12 PR 1 is best merged before 4.13 PR 4 starts or after it merged, not in between; 17 meets nobody on
the screens. 4.13 PRs 5, 7, 12 and 14 share no file above but `v1.json`, if at all; the list for 4.13 PRs 5 to 14 is from its
specification, since they have no packets yet.

### 1.6I AWS platform as code, deployed to development

Built last of all core items, in tier 1G (owner, 22 December: `Documents/rulings/1.6I.md`).

Spec `Documents/specs/1.6I-aws-platform.md`; reference `.claude/skills/production-operations/references/terraform-aws.md`; area map [deploying and hosting](../area-maps/deploy-infra.md). No packet edits `deploy/aws/` or the demo's workflows. Cloud sessions have no AWS access: PRs 2 to 6 need none, and PR 7's runs are approved by the owner one at a time.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.6I-pr2](1.6I-pr2.md) | prepare and serve | M | Opus `xhigh` | 2a, 2b | nothing unmerged |
| [1.6I-pr3](1.6I-pr3.md) | readiness covers the background workers | L | Opus `xhigh` |  | 1.6 PR 4b and 4a |
| [1.6I-pr4a](1.6I-pr4a.md) | Data Protection keys and mugshots in S3 | M | Opus `xhigh` |  | 1.6I PR 2 (2a), and an attack first |
| [1.6I-pr4b](1.6I-pr4b.md) | attachments and the court order journal in S3 | M | Opus `xhigh` | 4b-1, 4b-2 | 1.6I PR 2 (2a) and PR 4a, and an attack first |
| [1.6I-pr5](1.6I-pr5.md) | the foundation and the checks | M | Opus `xhigh` | 5a, 5b | nothing unmerged |
| [1.6I-pr6](1.6I-pr6.md) | the environment stack | L | Opus `xhigh` | proposed | 1.6I PR 5 |
| [1.6I-pr7](1.6I-pr7.md) | the development workflow and the first build | L | Opus `xhigh` |  | 1.6I PR 2, 4, 5, 6 and the owner's setup step |
| [1.6I-pr8](1.6I-pr8.md) | two tasks at once | L | Opus `xhigh` | proposed | 1.6I PR 3 and 7; question 7 answered |

PR 9 (the malware scanner) moved to 1.6 as its PR 6, as the specification's question 5 recommends: [1.6-pr6](1.6-pr6.md).

### 1.6 Production readiness for real criminal justice information

Spec `Documents/specs/1.6-production-readiness.md` (the gap list by CJIS control, the owner's checklist of what no software provides, eleven questions); the same reference and area map as 1.6I. PR 2 (`Documents/cjis-evidence/`) and PR 5 (the installation notice, the reporting channel) are built; PR 3 and 4 need no AWS and can start today. No packet edits `deploy/aws/` or the demo's workflows, and no session ever holds a staging or production credential: runs are approved by the owner one at a time (the specification's D7).

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [1.6-pr3](1.6-pr3.md) | field protection for Social Security numbers | L | Opus `xhigh` | proposed | 3a: nothing. 3b: 3a deployed |
| [1.6-pr4](1.6-pr4.md) | operational events, ending every session, the encrypted hop | L | Opus `xhigh` | proposed | 4a, 4c: nothing unmerged. 4b: 1.5 PR 3a |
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
(`Documents/specs/classic-B0-active-agency.md`) and two packets, of which classic B0a is built (#652, #660). The later rows
(A3, A4, B2 to B6, B8 to B13, B17, C1 to C3) have no packet; most are built, and the plan says which. B1 (the Users screen) was, as two PRs (12 December 2026, at `73d9091`); both are built (B1a #702, B1b #703).

Classic A0 (#651), A1 (A1a #671, A1b #676) and A2 (#679) are built, which deleted their packets.

The administration pages that are left, but for the audit log (B12) and the Super pages (B13), were packeted on 2 January 2027 (at `bc82faf`). Every
builder reads [classic-admin-ports](classic-admin-ports.md) first: the steps the ports share, and the files they share with B12. No migration in any.
One lane, in this order; only B14b waits for another (B14a), and B15a before B14a saves work. The last one deletes the shared file.

| Packet | PR | Size | Model, effort | After |
|---|---|---|---|---|
| [classic-B15a](classic-B15a.md) | the agency's shortcuts and the region's maps key | M | Opus `high` | nothing unmerged |
| [classic-B15b](classic-B15b.md) | nicknames and the name index setting | M | Opus `high` | nothing unmerged |
| [classic-B14a](classic-B14a.md) | the agency's settings | L | Opus `high` | nothing unmerged |
| [classic-B14b](classic-B14b.md) | the print logo, the configuration file, the classic page's end | M | Opus `high` | B14a |
| [classic-B16](classic-B16.md) | the read model rebuild | S | Opus `high` | nothing unmerged |
| [classic-B7](classic-B7.md) | agencies | M | Opus `xhigh` | nothing unmerged; not beside 1.3R PR 8a |
| [1.4-audit-log-fixes](1.4-audit-log-fixes.md) | the audit log: numbers inside ids, and words typed on records the reader can't open | M | Opus `xhigh` | nothing unmerged |
| [classic-B12a](classic-B12a.md) | the agency's audit log, with old and new values | M to L | Opus `xhigh` | 1.4-audit-log-fixes and the lookup log (#1170) |
| [classic-B12b](classic-B12b.md) | the audit trail's protection; the older page removed | M | Opus `xhigh` | B12a |

None needs an attack before its build. B14 keeps every rule on the server, where it is already tested, and adds one route over an existing command.
B7 is a list and a change of name; the one rule it alters, who may rename, becomes stricter, as the owner ruled for users on 13 December.

If this lane is done early: [1.23 PR 9a](1.23-pr9.md) without the sign-in screen (warrants, protection orders, home and the pinned records: no folder the
record screens' lane is in). Its packet is from 9 December: check its ranges first. The Super pages wait for B12, which changes the same services.

### Tier 0, #134: time handling, step 5

`Documents/time-handling-decision.md`, "Migration plan". Gated on deploys the owner asks for.

| Packet | PR | Size | Model, effort | Split | After |
|---|---|---|---|---|---|
| [0.134-step5](0.134-step5.md) | drop the old wall-clock columns | L | Opus `xhigh` | 5a, 5b, 5c (three releases) | a deploy the owner asks for, and a snapshot holding the finished backfill; three releases |

## Sources for specifications not yet written

Facts gathered ahead of a specification, so its author spends its time on design. They are not packets: they have no
files or tests list, and the PR that writes the specification deletes them.

None at present: both notes were deleted by the specifications they served (1G.1 and 4.13 PR 7).

## Not packeted, and why

- **1G.0 Interface engine** (and 1G.7, with the no-vendor parts of 4.6, 1G.2, 1G.3, 1G.6, 1G.1, 1G.4 and 1G.5):
  specified and attacked on 21 December ([1G.0-attack-notes](1G.0-attack-notes.md), eight questions, all answered as
  recommended on 21 December, `Documents/rulings/1G.0.md`; no PR waits for an answer). PR 1 is built and wrote the
  packets for PRs 2 to 5b ([its section](#1g0-interface-engine)); all four are built; the PRs after 5b have none: each one's scope is its
  Progress line in `Documents/specs/1G.0-interface-engine.md`, built in that list's build order (PR 3 comes directly
  before PR 11).
- **3.11 Customization layers** (tier 3): specified and attacked on 21 December
  ([3.11-attack-notes](3.11-attack-notes.md); its eight questions were answered on 21 December, all as recommended,
  `Documents/rulings/3.11.md`). PRs 1 to 13b are built; the citation close rule waits until citations can be closed
  ([its section](#311-customization-layers)); the PRs after 4a have no packet: each one's scope is its Progress line in
  `Documents/specs/3.11-customization-layers.md`, built in that list's build order.
- **3.2 Legacy import** (tier 3), PR 3 onward: PR 2 has [its packet](#32-legacy-import). PR 3 is packeted once PR 2's last part is built, and after an attack on the
  specification's PRs 3 to 5.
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
- **Tier 1G (1G.1 to 1G.6).** Only 1G.1 has a specification, and each is gated by an outside party. What we
  control now is a port, a fake and the data shape; a specification for one must settle the port's
  interface and what the fake returns, the code tables, the fields the RMS must already hold, and what
  the outside party's test cycle will ask for.
  - **1G.3 Texas NIBRS certification** follows 1.15 (PRs 6 and 8 are packeted here) and 1.10N; its
    specification is the DPS test plan and the list of test cases mapped to incidents the demo can
    produce.
  - **1G.4 Criminal history reporting** has the TRN and TRS on arrests (arrest to court PR 1; the
    `texas-arrest-to-court` skill); fingerprints come through a Livescan interface, and booking is 1.22.
  - **1G.1 NCIC, TCIC and TLETS** is specified (`Documents/specs/1G.1-state-and-national-lookups.md`): lookups
    against a simulated state switch, as 1G.0's PRs 18a, 18b and 19, with no packet yet. Entry waits; 1.16 and 1.18
    already hold its fields.
  - **1G.2 CAD** starts with 4.6 (file import) over the HTTP API (1.25).
  - **1G.5 CRIS** is a crash identifier on the incident.
  - **1G.6 Electronic filing** builds on the filing packet, which carries the report's and the case's files since 1.8 PR 7b.
