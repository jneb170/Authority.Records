# Organisation structure

## Contents

- [How far to trust this file](#how-far-to-trust-this-file)
- [Two structures, not one](#two-structures-not-one)
- [The command structure](#the-command-structure)
- [Rank](#rank)
- [Shifts and squads](#shifts-and-squads)
- [Geography: beats, sectors, districts](#geography-beats-sectors-districts)
- [Personnel records and assignments](#personnel-records-and-assignments)
- [What the structure drives](#what-the-structure-drives)
- [Data model](#data-model)
- [Small-agency collapse](#small-agency-collapse)

## How far to trust this file

Every department names and nests its parts differently. What follows is the common shape
of a United States municipal department, not any agency's organisation chart. The
reference agency in `Documents/personas.md` is deliberately unnamed: never put a real
agency's name or its unit names into code, seed data, documentation or skills. Model the
shape as configurable data and let each agency enter its own names.

## Two structures, not one

An officer has a place in two independent structures at once:

- **Command (who do I report to?)**: bureau, division, unit, squad. Decides supervision,
  approval routing and most permissions.
- **Deployment (where and when do I work?)**: shift, and for patrol a beat or sector.
  Decides which calls and reports are "theirs" on a given day and how crime is counted by
  area.

A third, the **jurisdiction and agency** tenancy that already exists in the code,
separates one department's data from another's. Units and beats live inside one agency.

## The command structure

A typical large suburban department, top down:

| Level | Led by | Examples |
|---|---|---|
| Agency | Chief | |
| Bureau | Assistant or deputy chief | Operations, Investigations, Support or Administrative |
| Division | Commander, captain or lieutenant | Patrol, Criminal Investigations, Traffic, Professional Standards, Records, Communications, Detention, Training |
| Unit or section | Lieutenant or sergeant | Crimes against persons, property crimes, family violence, juvenile, narcotics, crime scene, school resource officers, K9, crime analysis, property and evidence |
| Squad or team | Sergeant | Patrol squad on a shift; a detective squad |

Rules for the model:

- It is a **tree of arbitrary depth**. A small agency has one node. Do not hard-code four
  levels; give each node a type label the agency chooses.
- **Civilian units are units.** Records, dispatch, property and evidence, crime analysis
  and detention staff are not officers but need assignments and permissions the same way.
- **Units get created, merged and dissolved.** Deactivate, never delete; historical
  reports still point at them.
- **Some units are sensitive by nature** (internal affairs, narcotics, intelligence,
  juvenile). A unit can carry a default restriction for the records it owns; see
  `permission-model.md`.

## Rank

Common sworn ranks in ascending order: officer (sometimes with corporal or senior
officer grades), sergeant, lieutenant, captain or commander, deputy or assistant chief,
chief. "Detective" or "investigator" is an assignment in most agencies and a rank in some.

Rank is a display and sorting attribute. **Do not derive permissions from rank.** A
sergeant in records and a sergeant in patrol approve different things; a lieutenant on
light duty may approve nothing. Permissions come from role and assignment.

## Shifts and squads

- Patrol runs in shifts (also called watches or platoons): commonly three eight-hour or
  ten-hour shifts, or twelve-hour shifts, often with fixed or rotating days off and an
  overlap period.
- A shift that starts before midnight and ends after it belongs to the day it started.
  Any "reports from my shift" query must use shift start and end times, not calendar
  dates.
- A squad is the set of officers under one sergeant on one shift, often for one area.
  "My squad's reports awaiting approval" is the sergeant persona's main queue.
- Shift bids move officers between squads a few times a year, in bulk. Expect a bulk
  reassignment tool, with an effective date in the future.

## Geography: beats, sectors, districts

- **Beat** (or zone, district, reporting area): the smallest patrol area; one officer or
  unit covers it on a shift.
- **Sector or district**: a group of beats under a sergeant or lieutenant.
- **Reporting district or grid**: a small statistical area used for crime analysis; may
  be finer than beats.

Design rules:

- Geography attaches to the **location**, not to the report. A master location record
  carries its beat, sector and reporting district, assigned by geocoding against boundary
  polygons or from an address table. Reports inherit it from their location.
- **Boundaries change.** Store the boundary version or effective dates, and stamp the
  beat onto the report at the time of the event as well, so that last year's burglary is
  still counted in last year's beat. `police-analytics` covers why re-districting breaks
  trend lines.
- Geography drives routing ("the sector sergeant reviews it") only in combination with
  shift. It does not usually drive visibility: officers can see reports from other beats.

## Personnel records and assignments

The RMS needs a small personnel record for each user, whether or not the agency has a
separate HR system:

| Field | Notes |
|---|---|
| Link to the login account | One person, one account. A person may exist without a login (retired officer named on old reports) |
| Name, badge or ID number | The ID number is what prints on reports and citations and what courts subpoena by. Never reused |
| Sworn or civilian, rank or title | Display only |
| State licence number | In Texas, the peace officer's TCOLE personal identification number, where the agency wants it on forms |
| Active from and to | Deactivation ends sessions and removes the person from pickers, not from history |

**Assignment** is a separate, dated record:

| Field | Notes |
|---|---|
| Person | |
| Unit | Node in the command tree |
| Position in the unit | Member or supervisor. A unit can have more than one supervisor |
| Shift, and beat or sector where it applies | |
| Effective from, effective to | Open-ended until the next one starts |
| Type | Primary, or temporary (acting sergeant, loaned to a task force, light duty) |

A person has exactly one primary assignment on any date and any number of temporary ones.
"Acting" assignments are how a senior officer legitimately approves reports for a week:
the permission follows the dated assignment and expires with it, with no change to roles.

In this codebase a `CitationOfficerProfile` exists for citation printing. Check it before
adding a personnel record, and decide whether it becomes part of one or is replaced.

## What the structure drives

| Feature | Uses |
|---|---|
| Report approval queue | Reports whose author's primary assignment on the report date is in a unit the reviewer supervises |
| Escalation when a supervisor is away | The unit's other supervisors, then the parent unit's |
| Case assignment and unit caseload | Investigative units; see `investigations-case-management` |
| Permission scope | "My unit" means the user's assigned unit and everything beneath it in the tree |
| Record ownership | A record stores its owning unit at creation: the author's primary unit on that date |
| Restricted records | A unit can own records that are restricted to it by default |
| Statistics | By division, unit, shift, beat, at the date of the event |
| Notifications | To a unit's supervisors, not to a named person who may have transferred |

## Data model

A sketch, to be checked against the code and adapted:

```
OrgUnit        Id, AgencyId, ParentId?, Name, Code, TypeLabel, IsActive,
               DefaultRestriction?            // tree; one root per agency
Shift          Id, AgencyId, Name, StartLocalTime, EndLocalTime, IsActive
PatrolArea     Id, AgencyId, ParentId?, Name, Code, Kind (beat/sector/district),
               EffectiveFrom, EffectiveTo?
Personnel      Id, AgencyId, UserId?, FirstName, LastName, IdNumber, IsSworn,
               RankOrTitle, ActiveFrom, ActiveTo?
Assignment     Id, PersonnelId, OrgUnitId, Position (Member/Supervisor), ShiftId?,
               PatrolAreaId?, Kind (Primary/Temporary), EffectiveFrom, EffectiveTo?
```

- All are agency-scoped and tenant-filtered like other agency-owned entities.
- "Units beneath mine" is a tree query. With SQLite in production, a materialised path
  column or a closure table is simpler and faster than recursive SQL in EF Core, and the
  tree is small and rarely changes.
- Resolve a user's current units, supervised units and shift once per circuit or request
  and cache them with the claims; invalidate when an assignment changes. Do not walk the
  tree in every query.
- Records gain `OwningOrgUnitId` (set once at creation) and, where analysis needs it, the
  beat stamped from the location.

## Small-agency collapse

With nothing configured:

- The agency has one implicit root unit and every user is a member of it.
- "My unit" equals "the agency", so unit-scoped permissions behave as agency-wide.
- Anyone holding the approve permission supervises everyone.
- Shifts and beats are absent and every feature that uses them falls back to "all".

Nothing in the product may require an agency to build an organisation chart before it can
write a report.
