# Feature dependency matrix and build order

Status: written 2026-11-23 against `master` at `9c71e2f`, from the items in
`Documents/rms-feature-roadmap.md`. The full matrix is in
`Documents/rms-feature-dependency-matrix.csv`. When an item, a dependency or a score
changes in the roadmap, update this document and the CSV in the same pull request.

This document answers three questions:

1. Which features depend on which, and how.
2. In what order they should be built, putting the expected (tier 0 and tier 1) features
   first and, within a tier, the ones that unblock the most work and give the most value
   for the effort.
3. Which features can be built at the same time without waiting for, or colliding with,
   each other.

## Contents

- [Kinds of dependency](#kinds-of-dependency)
- [What the dependencies show](#what-the-dependencies-show)
- [Decision D0: the technology stack](#decision-d0-the-technology-stack)
- [Dependency graph](#dependency-graph)
- [Dependency matrix](#dependency-matrix)
- [Build order](#build-order)
- [Working in parallel](#working-in-parallel)
- [Appendix: every item and its dependencies](#appendix-every-item-and-its-dependencies)

## Kinds of dependency

Most "depends on" statements in a roadmap mix three different things. Separating them is
what shows how much can run in parallel.

| Code | Kind | Meaning | Example |
|---|---|---|---|
| **B** | Build | The feature cannot be built until the other exists: it needs its code, data model or rules | 1.11 evidence custody tracks property items, so it needs 1.10 property index |
| **G** | Go-live | The feature can be built, tested and demonstrated now, but cannot hold real agency records until the other is done | 1.19 records release can be built today, but releasing real records needs 1.3 permissions |
| **E** | Extends | A later item adds a stage to this one. Neither waits for the other | 1.15 NIBRS submission file gains the property segment when 1.10N lands |

Only **B** constrains the build order. **G** defines the gate before a pilot agency can put
real records in the system. **E** is noted so the later stage is not forgotten.

Effort is converted to units for scheduling: S = 1, M = 2, L = 4, XL = 8, a decision = 0.5,
and finishing an in-flight PR = 1. A unit is roughly one small PR. The units compare items
with each other; they are not a calendar.

## What the dependencies show

- **The graph is shallow and wide.** Only one build chain among scheduled items is longer
  than three items: the hosting chain `1.6D → 1.6I → 1.6 → 3.9` (PostgreSQL, the AWS
  platform, production readiness, the hosted tier). The others are three items or fewer,
  for example `#181 → 1.2 → 1.15`, `#180 → 1.10 → 1.11` and `1.7 → 1.19 → 3.4`. Once the
  six decisions and three in-flight PRs are done, 38 scheduled items have no unfinished
  build dependency. The limit on parallel work is code areas that would collide (see
  [Working in parallel](#working-in-parallel)), not dependencies.
- **Permissions (1.3) gates going live, not building.** It is a build dependency for only
  four items (1.3R, 3.8, 4.3, 4.10), but a go-live dependency for eleven, and directly or
  through them it holds back 17 of the scheduled items. Start it early so it is finished before the features that need it
  are finished, but do not hold other work for it.
- **The go-live gate** for a pilot agency's real records is: #133 security headers, #134
  time handling, 1.3 permissions, 1.4 audit, 1.5 sessions and 1.6 production readiness,
  which needs 1.6D PostgreSQL and 1.6I the AWS platform (with decisions D2 and D3). In the
  schedule below it closes at unit 20.5, when 1.5 finishes. The hosting chain
  (1.6D → 1.6I → 1.6, 10 units) is the longest path to the gate. Since 22 December 2026 1.6I is in tier 1G and is
  built last of all core items (owner, `Documents/rulings/1.6I.md`), so the gate closes after it and the PRs of 1.6 that
  need it, not at the unit the schedule below gives. The dependencies are unchanged.
- **Four groups of early items unblock most of the rest:**
  - #126 and #181 (NIBRS) feed 1.2, which feeds 1.10N, 1.15 and 1.21 (1.21 also needs
    1.12, for reporting by area).
  - #180 (NCIC code tables) feeds 1.9 vehicles, 1.10 property and 1.16 warrants.
  - 1.7 prints and export feeds 1.19 release, 1.28 the custom report builder (with 1.21),
    3.1 portability and 3.8 the prosecutor portal.
  - D5 (permissions model) feeds 1.3, which feeds 1.3R the role editor; D0 (technology
    stack) feeds D1.
- **Corrections to the roadmap.** The roadmap had the whole of 1.10 depending on 1.2. Only
  the NIBRS property segment does. This document splits it out as **1.10N**, so the property
  index and evidence custody no longer wait for NIBRS work. Every "Depends on" line in the
  roadmap now matches this matrix and names the kind of each dependency.
- **One new expected item, 1.25: an authenticated HTTP API** over the existing MediatR
  requests. RFPs ask for full APIs, and an offline field client (3.10), a native app (6.1),
  an inbound CAD interface (1G.2) and any replacement front end all need one. It is scheduled
  early, for the reason in the next section.
- **Two new expected items make the product configurable:** 1.26 agency configuration and
  setup (typed settings with defaults, the new-agency setup wizard, configuration export
  and import) and 1.3R the role editor (agencies change the default roles or create their
  own). Neither has a build dependency on unfinished work except 1.3R on 1.3. Both are
  scheduled early because every later feature registers its settings and its module
  permissions with them; see "Configurable, with defaults" in the roadmap.
- **More tracks help, with diminishing returns.** With the area rule below, the scheduled
  items take 152 units on one track, 77 on two, 51 on three and 40 on four. The build
  order below assumes three tracks: for example three concurrent Claude Code sessions, each
  working in a different area.

## Decision D0: the technology stack

> **Decided 2026-11-24: option B.** Keep the .NET back end; if the Blazor front end is
> rewritten, it moves to a React + TypeScript single-page app (Vite, TanStack Query, React
> Hook Form + Zod) over an ASP.NET Core API, with a new visual theme and workflows where
> they improve the app. See `Documents/frontend-stack-decision.md`. The analysis below is
> kept as the record of how the options compared.

You have said you are open to moving away from Blazor and C#. That choice affects every
screen built from here on, so it is decision D0, made before D1 (the field client) and
before phase 2, which adds the most new entry screens.

**What the current stack costs.** The problems are in the front end, not the back end.
Blazor Server runs the UI on the server and keeps a live SignalR connection to every
browser:

- When the connection drops, as it does on in-car LTE, the page stops responding until it
  reconnects. Offline entry is impossible (decision D1, item 3.10).
- Each user's UI state is held in server memory, and running more than one server needs
  sticky sessions (item 6.5; the deployment guide lists this).
- The component and hiring pool is smaller than for mainstream JavaScript frameworks.

**What it is worth keeping.** The value of the codebase is in the domain, application and
infrastructure layers: the aggregates, lifecycle and locking rules, the 47 NIBRS rules in
#181, the name matching, the outbox and read models, and about 1,900 tests. .NET and SQL
Server are also common and well supported in government hosting. None of the problems
above are in those layers.

**Options:**

| Option | What changes | Cost | Gains |
|---|---|---|---|
| A. Stay on .NET end to end | Keep Blazor Server for desk users; build 1.25; if D1 wants offline, build the field client in Blazor WebAssembly as a progressive web app | Lowest. One language; DTOs and FluentValidation rules shared with the client | Keeps momentum. Still a smaller front-end ecosystem |
| B. Keep the .NET back end, move the front end to TypeScript (for example React) | Build 1.25, then a new front-end shell; build new screens there and move the 43 existing pages and 42 components over as they are touched | Medium to high: a front-end rewrite spread over time, and client-side validation written twice (the server stays the authority) | Largest ecosystem; mature offline, mobile and component tooling; easier to hire front-end developers |
| C. Rewrite everything in another language | New back end and front end | Very high: rewrites the layers that work and are tested | Little that option B does not already give |

**Recommendation.**

- Rule out C.
- Build 1.25 (the API) early whichever option you choose. It is useful under A and
  required under B.
- Choose between A and B before phase 2, based on two questions: do your target agencies
  need offline field reporting (D1), and do you expect to hire front-end developers? If
  either answer is yes, B is the better long-term path.
- If you choose B, add an item "front-end shell" (effort L, 4 units: sign-in, layout,
  navigation, the shared form components) after 1.25. The schedule and unit totals in this
  document do not include it.
- Under B, build the phase 2 entry screens (1.9, 1.11, 1.13, 1.16, 1.17, 1.18, 1.20) in the
  new front end, so they are not built twice. Phase 1 also adds screens: the new 1.10
  property index, 1.19 records release, the 1.26 settings and setup screens and the 1.3R
  role editor, and changes to the incident pages for 1.1 and 1.2. For those, either build
  the domain and application layers in phase 1 and the screens
  once the shell exists, or build the screens in Blazor and accept migrating them later.
  Keep the remaining Blazor pages until each is next changed.

This is a judgment call, not a researched comparison. If you want, a separate piece of work
can test it by building one screen, for example 1.17 field contacts, both ways against 1.25.

## Dependency graph

Build dependencies (**B**) among scheduled items only. Go-live and extends relationships
are in the matrix and the appendix. Items with no build dependency in either direction
are left out of the graph.

```mermaid
flowchart LR
    nD0["D0 Technology stack (front end; kee…"]
    nD1["D1 Field client: online-only or off…"]
    nD2["D2 Database: PostgreSQL (decided)"]
    nD3["D3 Hosting model"]
    ni132["Issue 132 Accessibility and phone layout"]
    n1_6["1.6 Production readiness and CJIS ev…"]
    n1_23["1.23 Field-usable layout"]
    n3_9["3.9 Turnkey hosted tier"]
    nD4["D4 AI provider and data handling (decided)"]
    n3_5["3.5 AI form filling with provenance"]
    n3_6["3.6 AI review assistant"]
    nD5["D5 Permissions model shape (decided)"]
    n1_3["1.3 Permissions and default roles"]
    n1_3R["1.3R Role editor and unit setup"]
    n1_4["1.4 Complete audit"]
    n2_3["2.3 Per-record access log"]
    n4_10["4.10 Explicit cross-agency sharing"]
    nP180["P180 NCIC code tables, merge permissi…"]
    nP183["P183 Persons on incidents (#183)"]
    n1_9["1.9 Vehicle index"]
    n1_10["1.10 Property index"]
    n1_12["1.12 Location index upgrade"]
    n1_13["1.13 Organization index"]
    n1_14["1.14 Search across all indices"]
    n1_17["1.17 Field interviews and contacts"]
    n3_7["3.7 Texas compliance pack (stage 1)"]
    nP181["P181 NIBRS offense, victim, offender …"]
    ni126["Issue 126 Wrong NIBRS codes in charge seed"]
    n1_2["1.2 NIBRS completion"]
    n1_10N["1.10N NIBRS property segment (second p…"]
    n1_15["1.15 Texas NIBRS submission file"]
    n1_21["1.21 Standard reports and statistics"]
    n1_28["1.28 Custom report builder"]
    ni123["Issue 123 Incident lifecycle integrity"]
    n1_1["1.1 Supervisor report review and app…"]
    n2_6["2.6 Completeness checklist before su…"]
    n1_6D["1.6D PostgreSQL for production and demo"]
    n1_6I["1.6I AWS platform as code, deployed t…"]
    n1_7["1.7 Report prints and data export"]
    n3_1["3.1 Data portability guarantee"]
    n3_2["3.2 Legacy import toolkit"]
    n1_11["1.11 Property and evidence custody"]
    n1_16["1.16 Warrants"]
    n1_19["1.19 Records release and redaction"]
    n1_20["1.20 Sealing, nondisclosure, expunction"]
    n3_3["3.3 Expunction to every copy (stage 1)"]
    n3_4["3.4 Release and redaction workbench"]
    n1_26["1.26 Agency configuration and setup"]
    n4_11["4.11 Agency-defined custom fields"]
    n3_8["3.8 Prosecutor portal"]
  nD0 --> nD1
  ni123 --> n1_1
  nP181 --> n1_2
  ni126 --> n1_2
  nD5 --> n1_3
  n1_3 --> n1_3R
  nD2 --> n1_6D
  nD3 --> n1_6I
  n1_6D --> n1_6I
  n1_6I --> n1_6
  nP180 --> n1_9
  nP180 --> n1_10
  n1_10 --> n1_10N
  n1_2 --> n1_10N
  n1_10 --> n1_11
  n1_9 --> n1_14
  n1_10 --> n1_14
  n1_13 --> n1_14
  n1_2 --> n1_15
  nP180 --> n1_16
  n1_7 --> n1_19
  nP183 --> n1_19
  n1_2 --> n1_21
  n1_12 --> n1_21
  n1_21 --> n1_28
  n1_7 --> n1_28
  ni132 --> n1_23
  n1_4 --> n2_3
  n1_1 --> n2_6
  n1_7 --> n3_1
  n3_1 --> n3_2
  n1_20 --> n3_3
  n1_19 --> n3_4
  nD4 --> n3_5
  n1_1 --> n3_5
  n1_1 --> n3_6
  nD4 --> n3_6
  n1_3 --> n3_8
  n1_7 --> n3_8
  n1_6 --> n3_9
  n1_26 --> n3_9
  n1_3 --> n4_10
  n1_26 --> n4_11
  n1_9 --> n1_17
  n1_17 --> n3_7
```

## Dependency matrix

Rows depend on columns. **B** build, **G** go-live, **E** extends. The table shows every
scheduled item that has a dependency, against every item something depends on. The CSV
holds the full matrix of all items, including tiers 1G, 5 and 6.

| Feature | D0 | D2 | D3 | D4 | D5 | P180 | P181 | P183 | #123 | #126 | #132 | #133 | #134 | 1.1 | 1.2 | 1.3 | 1.3R | 1.4 | 1.6D | 1.6I | 1.6 | 1.7 | 1.9 | 1.10 | 1.10N | 1.12 | 1.13 | 1.17 | 1.19 | 1.20 | 1.25 | 1.26 | 3.1 | 4.2 | 4.10 |
|---|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|
| D1 Field client: online-only or offline-capable | B |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 0.1 Always-on public demo |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | E |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 1.1 Supervisor report review and approval |  |  |  |  |  |  |  |  | B |  |  |  |  |  |  | E |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 1.2 NIBRS completion |  |  |  |  |  |  | B | E |  | B |  |  | G |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 1.3 Permissions and default roles |  |  |  |  | B |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | E |  |  |  |  |  |  |  |  |  |
| 1.3R Role editor and unit setup |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | B |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 1.6D PostgreSQL for production and demo |  | B |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 1.6I AWS platform as code, deployed to dev |  |  | B |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | B |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 1.6 Production readiness and CJIS evidence |  |  |  |  |  |  |  |  |  |  |  | G |  |  |  |  |  |  |  | B |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 1.7 Report prints and data export |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | G |  | G |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 1.8 Attachments on any record |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | G |  |  |  |  |  |  |  |  | E |  |  |  |  |  |
| 1.9 Vehicle index |  |  |  |  |  | B |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 1.10 Property index |  |  |  |  |  | B |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 1.10N NIBRS property segment (second part of 1.10) |  |  |  |  |  |  |  |  |  |  |  |  |  |  | B |  |  |  |  |  |  |  |  | B |  |  |  |  |  |  |  |  |  |  |  |
| 1.11 Property and evidence custody |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | G |  |  |  |  |  |  |  | B |  |  |  |  |  |  |  |  |  |  |  |
| 1.14 Search across all indices |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | G |  |  |  |  |  |  | B | B |  |  | B |  |  |  |  |  |  |  |  |
| 1.15 Texas NIBRS submission file |  |  |  |  |  |  |  |  |  |  |  |  | G |  | B |  |  |  |  |  |  |  |  |  | E |  |  |  |  |  |  |  |  |  |  |
| 1.16 Warrants |  |  |  |  |  | B |  |  |  |  |  |  |  |  |  | G |  |  |  |  |  |  | E |  |  |  |  |  |  |  |  |  |  |  |  |
| 1.17 Field interviews and contacts |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | G |  |  |  |  |  |  | B |  |  |  |  |  |  |  |  |  |  |  |  |
| 1.19 Records release and redaction |  |  |  |  |  |  |  | B |  |  |  |  |  |  |  | G |  |  |  |  |  | B |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 1.20 Sealing, nondisclosure, expunction |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | G |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 1.21 Standard reports and statistics |  |  |  |  |  |  |  |  |  |  |  |  | G |  | B | G |  |  |  |  |  |  |  |  |  | B |  |  |  |  |  |  |  |  |  |
| 1.23 Field-usable layout |  |  |  |  |  |  |  |  |  |  | B |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 1.25 Authenticated HTTP API over the MediatR requests |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | G |  | G |  |  | G |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 1.26 Agency configuration and setup |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | E |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 1.28 Custom report builder |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | G |  |  |  |  |  | B |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 2.2 "My work" queue |  |  |  |  |  |  |  |  |  |  |  |  |  | E |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 2.3 Per-record access log |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | B |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 2.6 Completeness checklist before submit |  |  |  |  |  |  | E |  |  |  |  |  |  | B |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 3.1 Data portability guarantee |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | G |  |  |  | B | E | E |  |  |  |  |  |  | E |  |  |  |  |
| 3.2 Legacy import toolkit |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | E | E |  |  |  |  |  |  |  |  | B |  |  |
| 3.3 Expunction to every copy (stage 1) |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | B |  |  |  |  | E |
| 3.4 Release and redaction workbench |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | B |  |  |  |  |  |  |
| 3.5 AI form filling with provenance |  |  |  | B |  |  |  |  |  |  |  |  |  | B |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 3.6 AI review assistant |  |  |  | B |  |  | E |  |  |  |  |  |  | B |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 3.7 Texas compliance pack (stage 1) |  |  |  |  |  |  |  |  |  |  |  |  | G |  |  |  |  |  |  |  |  |  |  |  |  |  |  | B |  |  |  |  |  | E |  |
| 3.8 Prosecutor portal |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | B |  |  |  |  | G | B |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 3.9 Turnkey hosted tier |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | B |  |  |  |  |  |  |  |  |  |  | B |  |  |  |
| 3.11 Customization layers |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | B |  |  |  |  |  |  |  |  |  |  |  |  |  |  | B |  |  |  |
| 4.2 Use-of-force and pursuit reports |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | G |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 4.10 Explicit cross-agency sharing |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | B |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |
| 4.11 Agency-defined custom fields |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  |  | G |  | B |  |  |  |

## Build order

**How the order was made.** A list scheduler with three tracks:

- **Build dependencies first.** An item starts only when its build (**B**) dependencies are
  finished.
- **Expected features first.** Among items that are ready, decisions, in-flight PRs and tier 0
  defects go first, then tier 1, then tier 2 easy wins, then tier 3, then the tier 4 items
  that tier 3 needs (4.2, 4.10) and 4.11 custom fields. A lower tier takes a track only
  when no ready item of a higher tier can use it.
- **Within a tier:** items that unblock the most other work (counting build and go-live
  dependencies) go first, then the best value for the effort.
- **One item per area at a time**, so that two sessions do not edit the same code at once.
  This is also why 3.5 follows 3.6: both are in the AI area, and the owner ruled the narrative
  check (3.6) first (`Documents/rulings/3.5.md`).
- **Three items are placed early on purpose:** the API (1.25), because of decision D0;
  agency configuration (1.26), so that later features register their settings in it
  instead of adding them to the old key and value list; and the role editor (1.3R), right
  after 1.3 and 1.4, so that a pilot agency can tailor its roles before it goes live.

**Left out of the schedule**, as in the roadmap:

- The 1G items except 1.6I, booking (1.22), the administrative modules (1.24), and tier 4 items other
  than 4.2, 4.10 and 4.11. These depend on a pilot agency's needs. 4.11 custom fields
  is scheduled because configurability is now a product rule (it builds on 1.26). Its page (PR 1) waits for nothing;
  answers on a report (PR 2) are not started before the 1.20 PRs that change how a court order is carried out are
  merged (every part of its PR 7b, PR 7c, PR 4d and PR 10; the owner, 24 December, `Documents/rulings/4.11.md`).
- 3.10 offline field reporting, which depends on the outcome of D1.
- Tiers 5 and 6.

Phases overlap: a track moves on to the next phase as soon as it runs out of ready work in
the current one. Track numbers are interchangeable; what matters is that each row is a
sequence that does not wait on the others except where the graph says so.

### Phase 0 (units 0 to 7.5)

| Track | Items in order (effort, units) |
|---|---|
| 1 | D5 Permissions model shape (decided) (decision, 0–0.5) → P180 NCIC code tables, merge permission (#180) (finish, 0.5–1.5) → P181 NIBRS offense, victim, offender segments (#181) (finish, 1.5–2.5) → #126 Wrong NIBRS codes in charge seed (S, 2.5–3.5) → #124 Citation issue checks and PDF (S, 3.5–4.5) → #129 Not-found handling (S, 4.5–5.5) → #130 List paging (S, 5.5–6.5) → #131 Demo quota (S, 6.5–7.5) |
| 2 | D2 Database: PostgreSQL (decided) (decision, 0–0.5) → #133 Security headers and SRI (S, 0.5–1.5) → #123 Incident lifecycle integrity (S, 1.5–2.5) → D0 Technology stack (front end; keep or replace Blazor) (decision, 2.5–3) → D1 Field client: online-only or offline-capable (decision, 3–3.5) → #128 Duplicate check on name create (S, 3.5–4.5) → #135 Location chip and dashboard count (S, 4.5–5.5) |
| 3 | D3 Hosting model (decision, 0–0.5) → #134 Time handling (S, 0.5–1.5) → D4 AI provider and data handling (decided) (decision, 1.5–2) → P183 Persons on incidents (#183) (finish, 2–3) → #132 Accessibility and phone layout (S, 3–4) → #127 Expired locks shown as held (S, 4–5) → 0.1 Always-on public demo (M, 5–7) |

### Phase 1 (units 5.5 to 23.5)

| Track | Items in order (effort, units) |
|---|---|
| 1 | 1.26 Agency configuration and setup (L, 7.5–11.5) → 1.7 Report prints and data export (M, 11.5–13.5) → 1.1 Supervisor report review and approval (M, 13.5–15.5) → 1.2 NIBRS completion (L, 15.5–19.5) → 1.5 Session and password hardening (S, 19.5–20.5) |
| 2 | 1.25 Authenticated HTTP API over the MediatR requests (L, 5.5–9.5) → 1.6D PostgreSQL for production and demo (M, 9.5–11.5) → 1.6I AWS platform as code, deployed to dev (L, 11.5–15.5) → 1.6 Production readiness and CJIS evidence (L, 15.5–19.5) → 1.19 Records release and redaction (L, 19.5–23.5) |
| 3 | 1.3 Permissions and default roles (L, 7–11) → 1.4 Complete audit (M, 11–13) → 1.3R Role editor and unit setup (M, 13–15) → 1.10 Property index (L, 15–19) → 1.12 Location index upgrade (M, 19–21) |

### Phase 2 (units 20.5 to 35.5)

| Track | Items in order (effort, units) |
|---|---|
| 1 | 1.10N NIBRS property segment (second part of 1.10) (L, 20.5–22.5) → 1.21 Standard reports and statistics (L, re-sized from M with its specification; 22.5–24.5) → 1.23 Field-usable layout (M, 24.5–26.5) → 1.8 Attachments on any record (M, 26.5–28.5) → 1.11 Property and evidence custody (XL, 28.5–32.5) |
| 2 | 1.20 Sealing, nondisclosure, expunction (L, 23.5–27.5) → 1.17 Field interviews and contacts (M, 27.5–29.5) → 1.18 Protection orders (M, 29.5–31.5) → 1.16 Warrants (L, 31.5–35.5) |
| 3 | 1.13 Organization index (M, 21–23) → 1.9 Vehicle index (L, 23–27) → 1.14 Search across all indices (M, 27–29) → 1.15 Texas NIBRS submission file (L, 29–33) |

### Phase 3 (units 32.5 to 37)

| Track | Items in order (effort, units) |
|---|---|
| 1 | 2.1 Driver licence barcode prefill (S, 32.5–33.5) → 2.2 "My work" queue (S, 33.5–34.5) → 2.5 Command palette and jump-to-record (S, 34.5–35.5) → 2.9 Maintenance banner and release notes (S, 35.5–36.5) |
| 2 | 2.8 Hot-spot map layer (S, 35.5–36.5) |
| 3 | 2.3 Per-record access log (S, 33–34) → 2.6 Completeness checklist before submit (S, 34–35) → 2.4 Narrative templates by offense (S, 35–36) → 2.7 Possible-duplicate incident warning (S, 36–37) |

### Phase 4 (units 36.5 to 51)

| Track | Items in order (effort, units) |
|---|---|
| 1 | 3.3 Expunction to every copy (stage 1) (M, 36.5–38.5) → 3.4 Release and redaction workbench (L, 38.5–42.5) → 3.8 Prosecutor portal (L, 42.5–46.5) → 4.2 Use-of-force and pursuit reports (L, 46.5–50.5) |
| 2 | 3.1 Data portability guarantee (M, 36.5–38.5) → 3.2 Legacy import toolkit (L, 38.5–42.5) → 3.9 Turnkey hosted tier (L, 42.5–46.5) → 4.11 Agency-defined custom fields (L, 46.5–50.5) |
| 3 | 3.7 Texas compliance pack (stage 1) (M, 37–39) → 3.6 AI review assistant (L, 39–43) → 3.5 AI form filling with provenance (L, 43–47) → 4.10 Explicit cross-agency sharing (L, 47–51) |

3.5 and 3.6 also wait for 4.13 through its PR 10 and for post-MVP item 10 (`Documents/ai-features-plan.md`). The build
order above does not hold either, and the CSV matrix has no 4.13 row.

**Pilot-driven items**, started when a pilot agency commits:

- **External interfaces:** 1G.1 NCIC, 1G.2 CAD (needs 1.25), 1G.3 NIBRS certification
  (needs 1.15), 1G.4 criminal history, 1G.5 CRIS and 1G.6 electronic filing.
- **Modules for particular agencies:** 1.22 booking, for agencies that hold prisoners, and
  1.24 administrative modules.
- **Tier 4:** 4.1, 4.3, 4.4, 4.5, 4.6, 4.7, 4.8 and 4.9.
- **3.10 offline field reporting**, if D1 chose an offline client. It needs 1.23 and 1.25.

### High value, low effort

These items have value 4 or 5 and effort S or M. The schedule already puts them early
within their tier. They are also the best candidates when a track has a short gap.

| ID | Feature | Tier | Value | Effort | Scheduled |
|---|---|---|:-:|:-:|---|
| #123 | Incident lifecycle integrity | 0 | 4 | S | Phase 0, units 1.5–2.5 |
| #124 | Citation issue checks and PDF | 0 | 4 | S | Phase 0, units 3.5–4.5 |
| #126 | Wrong NIBRS codes in charge seed | 0 | 4 | S | Phase 0, units 2.5–3.5 |
| #128 | Duplicate check on name create | 0 | 4 | S | Phase 0, units 3.5–4.5 |
| #133 | Security headers and SRI | 0 | 4 | S | Phase 0, units 0.5–1.5 |
| #134 | Time handling | 0 | 4 | S | Phase 0, units 0.5–1.5 |
| 0.1 | Always-on public demo | 0 | 4 | M | Phase 0, units 5–7 |
| 1.1 | Supervisor report review and approval | 1 | 5 | M | Phase 1, units 13.5–15.5 |
| 1.3R | Role editor and unit setup | 1 | 4 | M | Phase 1, units 13–15 |
| 1.4 | Complete audit | 1 | 5 | M | Phase 1, units 11–13 |
| 1.5 | Session and password hardening | 1 | 4 | S | Phase 1, units 19.5–20.5 |
| 1.6D | PostgreSQL for production and demo | 1 | 5 | M | Phase 1, units 9.5–11.5 |
| 1.7 | Report prints and data export | 1 | 4 | M | Phase 1, units 11.5–13.5 |
| 1.8 | Attachments on any record | 1 | 4 | M | Phase 2, units 26.5–28.5 |
| 1.10N | NIBRS property segment (second part of 1.10) | 1 | 5 | L | Phase 2, units 20.5–22.5 |
| 1.12 | Location index upgrade | 1 | 4 | M | Phase 1, units 19–21 |
| 1.14 | Search across all indices | 1 | 4 | M | Phase 2, units 27–29 |
| 1.23 | Field-usable layout | 1 | 4 | M | Phase 2, units 24.5–26.5 |
| 2.1 | Driver licence barcode prefill | 2 | 4 | S | Phase 3, units 32.5–33.5 |
| 2.2 | "My work" queue | 2 | 4 | S | Phase 3, units 33.5–34.5 |
| 2.3 | Per-record access log | 2 | 4 | S | Phase 3, units 33–34 |
| 2.6 | Completeness checklist before submit | 2 | 4 | S | Phase 3, units 34–35 |
| 3.1 | Data portability guarantee | 3 | 5 | M | Phase 4, units 36.5–38.5 |
| 3.3 | Expunction to every copy (stage 1) | 3 | 5 | M | Phase 4, units 36.5–38.5 |
| 3.7 | Texas compliance pack (stage 1) | 3 | 5 | M | Phase 4, units 37–39 |

## Working in parallel

**Areas.** Two tracks never work in the same area at the same time. Areas follow the code
an item mostly touches:

| Area | Main code touched | Items |
|---|---|---|
| Incidents | `Incident` aggregate, narratives, incident pages | #123, #127, 1.1, 2.4, 2.6, 2.7 |
| NIBRS | NIBRS segments and rules, charge catalog, reporting projections | #126, #134, #181, 1.2, 1.10N, 1.15, 1.21, 1.28, 2.8, 3.7, 4.1, 4.9 |
| Indices | Name, location, vehicle, property and organization aggregates | #128, #135, #180, #183, 1.9, 1.10, 1.12, 1.13, 1.14, 5.8 |
| Evidence | New evidence module | 1.11, 4.7 |
| Security | Identity, `AuthorizationBehavior`, `Permissions` and `RolePermissions`, audit | #133, 1.3, 1.3R, 1.4, 1.5, 2.3, 4.3, 4.5, 4.10 |
| Platform | Hosting, deployment, layout, error handling | #129, #130, #131, #132, 1.6, 1.23, 2.9, 3.9, 3.10 |
| Records unit | Release, sealing and expunction | 1.19, 1.20, 3.3, 3.4 |
| New modules | New aggregates for field records | 1.16, 1.17, 1.18, 1.22, 1.24, 4.2, 4.8 |
| Data | Prints, export, import, attachments | 1.7, 1.8, 3.1, 3.2 |
| API | New HTTP entry point | 1.25 |
| Configuration | `AgencyConfiguration`, settings and setup pages under `Pages/Admin` | 1.26, 4.11 |
| Persistence | EF Core providers, migrations, `AppDbContext` provider branches | 1.6D |
| Infrastructure | Terraform, the deploy workflow's AWS jobs | 1.6I |
| Demo | Demo deploy, seeding and reset, demo landing page | 0.1 |
| UX | Dashboard, shortcuts, prefill | 2.1, 2.2, 2.5, 4.4 |
| AI | AI form filling and review | 3.5, 3.6 |
| Citations | `Citation` aggregate and print | #124 |
| Prosecutor | Prosecutor portal | 3.8 |

**Rules for concurrent sessions:**

- **Migrations collide even across areas.** Every PR that adds an EF Core migration
  changes the model snapshot for both providers. Before merging, merge `master` into the
  branch and regenerate the migration with the runbook's snapshot procedure, rather than
  hand-merging the snapshot.
- **Shared registration files.** `AppDbContext`, `IApplicationDbContext`,
  `DependencyInjection.cs` and the read-model rebuild list are touched by most new
  modules. Keep those edits small and merge `master` often.
- **Merge the in-flight PRs first.** #180, #181 and #183 are the base of the Indices and
  NIBRS tracks. The gap #181 noted, that a name merge did not move NIBRS victims and
  offenders to the surviving name, is closed: merge and unmerge now move them.
- **Master is always demo-ready.** The public demo deploys `master` nightly when it moved (or on demand),
  and anyone may open it at any time. Unfinished features merge switched off for the demo
  agency and are switched on when presentable; migrations must keep the seeded demo data
  working. See "Always demo-ready" in the roadmap.
- **Every feature ships configurable, with defaults.** A feature that adds an
  agency-specific choice declares it as a setting (in the 1.26 catalog once it exists),
  declares its module and permissions in the 1.3 catalog, and adds its defaults to the
  new-agency setup. The roadmap's "Configurable, with defaults" section has the rules.
- **Build go-live features behind the gate.** An item with a **G** dependency that is not
  done yet can be merged and shown in the demo. It must not be offered to a pilot agency
  until the gate item lands. List such items in the pilot readiness checklist.

## Appendix: every item and its dependencies

Codes in the dependency columns are item IDs. "Unblocks" lists the items that have a build
dependency on this one.

| ID | Feature | Tier | Value | Effort | Area | Builds on (B) | Needs before go-live (G) | Extended later by (E) | Unblocks (B) |
|---|---|---|:-:|:-:|---|---|---|---|---|
| D0 | Technology stack (front end; keep or replace Blazor) | Decision | – | – | Platform |  |  |  | D1 |
| D1 | Field client: online-only or offline-capable | Decision | – | – | Platform | D0 |  |  | 3.10, 6.1 |
| D2 | Database: PostgreSQL (decided) | Decision | – | – | Platform |  |  |  | 1.6D, 6.5 |
| D3 | Hosting model | Decision | – | – | Platform |  |  |  | 1.6I |
| D4 | AI provider and data handling (decided) | Decision | – | – | AI |  |  |  | 3.5, 3.6 |
| D5 | Permissions model shape (decided) | Decision | – | – | Security |  |  |  | 1.3 |
| P180 | NCIC code tables, merge permission (#180) | In flight | – | – | Indices |  |  |  | 1.9, 1.10, 1.16, 1G.1 |
| P181 | NIBRS offense, victim, offender segments (#181) | In flight | – | – | NIBRS |  |  |  | 1.2 |
| P183 | Persons on incidents (#183) | In flight | – | – | Indices |  |  |  | 1.19 |
| #123 | Incident lifecycle integrity | 0 | 4 | S | Incidents |  |  |  | 1.1 |
| #124 | Citation issue checks and PDF | 0 | 4 | S | Citations |  |  |  |  |
| #126 | Wrong NIBRS codes in charge seed | 0 | 4 | S | NIBRS |  |  |  | 1.2 |
| #127 | Expired locks shown as held | 0 | 3 | S | Incidents |  |  |  |  |
| #128 | Duplicate check on name create | 0 | 4 | S | Indices |  |  |  |  |
| #129 | Not-found handling | 0 | 3 | S | Platform |  |  |  |  |
| #130 | List paging | 0 | 3 | S | Platform |  |  |  |  |
| #131 | Demo quota | 0 | 1 | S | Platform |  |  |  |  |
| #132 | Accessibility and phone layout | 0 | 3 | S | Platform |  |  |  | 1.23 |
| #133 | Security headers and SRI | 0 | 4 | S | Security |  |  |  |  |
| #134 | Time handling | 0 | 4 | S | NIBRS |  |  |  |  |
| #135 | Location chip and dashboard count | 0 | 2 | S | Indices |  |  |  |  |
| 0.1 | Always-on public demo | 0 | 4 | M | Demo |  |  | 1.6D |  |
| 1.1 | Supervisor report review and approval | 1 | 5 | M | Incidents | #123 |  | 1.3 | 2.6, 3.5, 3.6 |
| 1.2 | NIBRS completion | 1 | 5 | L | NIBRS | P181, #126 | #134 | P183 | 1.10N, 1.15, 1.21 |
| 1.3 | Permissions and default roles | 1 | 5 | L | Security | D5 |  | 1.12 | 1.3R, 3.8, 4.3, 4.10 |
| 1.3R | Role editor and unit setup | 1 | 4 | M | Security | 1.3 |  |  | 3.11 |
| 1.4 | Complete audit | 1 | 5 | M | Security |  |  |  | 2.3 |
| 1.5 | Session and password hardening | 1 | 4 | S | Security |  |  |  |  |
| 1.6D | PostgreSQL for production and demo | 1 | 5 | M | Persistence | D2 |  |  | 1.6I |
| 1.6I | AWS platform as code, deployed to dev | 1G | 5 | L | Infrastructure | D3, 1.6D |  |  | 1.6 |
| 1.6 | Production readiness and CJIS evidence | 1 | 5 | L | Platform | 1.6I | #133 |  | 3.9 |
| 1.7 | Report prints and data export | 1 | 4 | M | Data |  | 1.3, 1.4 |  | 1.19, 1.28, 3.1, 3.8 |
| 1.8 | Attachments on any record | 1 | 4 | M | Data |  | 1.6 | 1.20 |  |
| 1.9 | Vehicle index | 1 | 5 | L | Indices | P180 |  |  | 1.14 |
| 1.10 | Property index | 1 | 5 | L | Indices | P180 |  |  | 1.10N, 1.11, 1.14, 5.8 |
| 1.10N | NIBRS property segment (second part of 1.10) | 1 | 5 | L | NIBRS | 1.10, 1.2 |  |  |  |
| 1.11 | Property and evidence custody | 1 | 5 | XL | Evidence | 1.10 | 1.3 |  |  |
| 1.12 | Location index upgrade | 1 | 4 | M | Indices |  |  |  | 1.21 |
| 1.13 | Organization index | 1 | 3 | M | Indices |  |  |  | 1.14 |
| 1.14 | Search across all indices | 1 | 4 | M | Indices | 1.9, 1.10, 1.13 | 1.3 |  |  |
| 1.15 | Texas NIBRS submission file | 1 | 5 | L | NIBRS | 1.2 | #134 | 1.10N | 1G.3 |
| 1.16 | Warrants | 1 | 4 | L | New modules | P180 | 1.3 | 1.9 |  |
| 1.17 | Field interviews and contacts | 1 | 3 | M | New modules | 1.9 | 1.3 |  | 3.7 |
| 1.18 | Protection orders | 1 | 3 | M | New modules |  |  |  |  |
| 1.19 | Records release and redaction | 1 | 5 | L | Records unit | 1.7, P183 | 1.3 |  | 3.4 |
| 1.20 | Sealing, nondisclosure, expunction | 1 | 5 | L | Records unit |  | 1.3 |  | 3.3 |
| 1.21 | Standard reports and statistics | 1 | 4 | L | NIBRS | 1.2, 1.12 | #134, 1.3 |  | 1.28, 4.1, 4.9 |
| 1.22 | Booking record | 1 | 3 | L | New modules |  |  | 1.8 | 6.3 |
| 1.23 | Field-usable layout | 1 | 4 | M | Platform | #132 |  |  | 3.10 |
| 1.24 | Administrative modules | 1 | 2 | L | New modules |  |  | 1.3 |  |
| 1.25 | Authenticated HTTP API over the MediatR requests | 1 | 4 | L | API |  | 1.3, 1.4, 1.6 |  | 1G.2, 3.10, 6.1 |
| 1.26 | Agency configuration and setup | 1 | 5 | L | Configuration |  |  | 1.3R | 3.9, 3.11, 4.11 |
| 1.28 | Custom report builder | 1 | 5 | L | NIBRS | 1.21, 1.7 | 1.3 |  |  |
| 1.29 | History on index records | 1 | 5 | L | Data | 1.20 (to PR 10e) |  |  | 1.20 (PR 11), 3.2 (PR 4) |
| 1G.0 | Interface engine | 1G | 5 | XL | Interfaces | 1.25, 1.3, 1.4 | 1.6 |  | 1G.2, 1G.7, 4.6 |
| 1G.1 | NCIC, TCIC, TLETS queries (external) | 1G | 5 | XL | Interfaces | P180 | 1.6 | 1.16, 1.14 |  |
| 1G.2 | CAD interface (external) | 1G | 5 | L | Interfaces | 1.25, 1G.0 | 1.6 | 4.6 |  |
| 1G.3 | Texas NIBRS certification (external) | 1G | 5 | XL | Interfaces | 1.15 |  |  |  |
| 1G.4 | Criminal history reporting to DPS (external) | 1G | 4 | XL | Interfaces |  | 1.6 |  |  |
| 1G.5 | Crash reports through CRIS (external) | 1G | 3 | XL | Interfaces |  |  |  |  |
| 1G.6 | Electronic filing with prosecutor (external) | 1G | 4 | L | Interfaces |  | 1.6 |  |  |
| 1G.7 | Jail booking interface (external) | 1G | 4 | L | Interfaces | 1G.0 | 1.6 | 1.22 |  |
| 2.1 | Driver licence barcode prefill | 2 | 4 | S | UX |  |  |  |  |
| 2.2 | "My work" queue | 2 | 4 | S | UX |  |  | 1.1 |  |
| 2.3 | Per-record access log | 2 | 4 | S | Security | 1.4 |  |  |  |
| 2.4 | Narrative templates by offense | 2 | 3 | S | Incidents |  |  |  |  |
| 2.5 | Command palette and jump-to-record | 2 | 3 | S | UX |  |  |  |  |
| 2.6 | Completeness checklist before submit | 2 | 4 | S | Incidents | 1.1 |  | P181 |  |
| 2.7 | Possible-duplicate incident warning | 2 | 3 | S | Incidents |  |  |  |  |
| 2.8 | Hot-spot map layer | 2 | 3 | S | NIBRS |  |  |  |  |
| 2.9 | Maintenance banner and release notes | 2 | 3 | S | Platform |  |  |  |  |
| 3.1 | Data portability guarantee | 3 | 5 | M | Data | 1.7 | 1.4 | 1.9, 1.10, 1.25 | 3.2 |
| 3.2 | Legacy import toolkit | 3 | 5 | L | Data | 3.1 |  | 1.9, 1.10 |  |
| 3.3 | Expunction to every copy (stage 1) | 3 | 5 | M | Records unit | 1.20 |  | 4.10 |  |
| 3.4 | Release and redaction workbench | 3 | 5 | L | Records unit | 1.19 |  |  |  |
| 3.5 | AI form filling with provenance | 3 | 5 | L | AI | D4, 1.1, 4.13 |  |  |  |
| 3.6 | AI review assistant | 3 | 4 | L | AI | 1.1, D4, 4.13 |  | P181 |  |
| 3.7 | Texas compliance pack (stage 1) | 3 | 5 | M | NIBRS | 1.17 | #134 | 4.2 |  |
| 3.8 | Prosecutor portal | 3 | 4 | L | Prosecutor | 1.3, 1.7 | 1.6 |  |  |
| 3.9 | Turnkey hosted tier | 3 | 5 | L | Platform | 1.6, 1.26 |  |  |  |
| 3.10 | Offline field reporting | 3 | 4 | XL | Platform | D1, 1.23, 1.25 |  |  |  |
| 3.11 | Customization layers | 3 | 4 | XL | Configuration | 1.26, 1.3R |  | 1.23 |  |
| 4.1 | Crime analysis | 4 | 4 | L | NIBRS | 1.21 |  | 1.12 |  |
| 4.2 | Use-of-force and pursuit reports | 4 | 4 | L | New modules |  | 1.3 |  |  |
| 4.3 | Complaints and internal affairs | 4 | 3 | L | Security | 1.3 |  |  |  |
| 4.4 | Notifications | 4 | 3 | M | UX |  |  | 1.1 |  |
| 4.5 | SSO and WebAuthn | 4 | 3 | M | Security |  |  |  |  |
| 4.6 | Calls-for-service file import | 4 | 3 | M | Interfaces | 1G.0 |  | 1.25 |  |
| 4.7 | Body camera and evidence links | 4 | 3 | M | Evidence |  |  | 1.11 |  |
| 4.8 | Photo lineup builder | 4 | 3 | M | New modules |  |  |  |  |
| 4.9 | Transparency portal and open data | 4 | 3 | M | NIBRS | 1.21 | 1.3 |  |  |
| 4.10 | Explicit cross-agency sharing | 4 | 3 | L | Security | 1.3 |  |  |  |
| 4.11 | Agency-defined custom fields | 4 | 4 | L | Configuration | 1.26 | 1.20 |  |  |
| 4.13 | Record screens built around common entries | 4 | 5 | L | UX | 1.23 |  | 1.12 | 3.5, 3.6 |
| 5.1 | Recently viewed records | 5 | 2 | S | UX |  |  |  |  |
| 5.2 | Agency logo on prints | 5 | 2 | S | Data |  |  | 1.7 |  |
| 5.3 | Per-user hotkey overrides | 5 | 1 | S | UX |  |  |  |  |
| 5.4 | Dark theme | 5 | 1 | S | Platform |  |  |  |  |
| 5.5 | Pinned records | 5 | 1 | S | UX |  |  |  |  |
| 5.6 | Weather lookup | 5 | 1 | S | UX |  |  |  |  |
| 5.7 | Spanish UI | 5 | 2 | M | Platform |  |  |  |  |
| 5.8 | Pawn matching | 5 | 2 | M | Indices | 1.10 |  |  |  |
| 6.1 | Native mobile apps | 6 | 2 | XL | Platform | D1, 1.25 |  |  |  |
| 6.2 | Own video storage | 6 | 2 | XL | Interfaces |  |  |  |  |
| 6.3 | Full jail management | 6 | 2 | XL | Workflow | 1.22 |  |  |  |
| 6.4 | Own CAD | 6 | 3 | XL | Interfaces |  |  |  |  |
| 6.5 | Active-active HA | 6 | 2 | XL | Platform | D2 |  |  |  |
| 6.6 | Own geocoder | 6 | 1 | XL | Platform |  |  |  |  |
