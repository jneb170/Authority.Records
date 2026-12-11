# Personas and target audience

Who Authority Records is built for, and what each of them is trying to get done. Use this to decide what to build next and to settle design arguments ("who is this screen for?").

## Purpose of the product

Authority Records is first a portfolio piece: the live demo has to show a complete, well-built RMS to a technical or hiring audience. It is also meant to be good enough to run at a real police department. Where the two pull apart, build the thing a department would need, then make sure the demo shows it.

## Target agency

**Reference agency: a large Texas suburban police department.** About 400 sworn officers, its own dispatch centre, a city jail, a records unit, crime analysts, national accreditation, and cases filed with the district attorneys of two counties. The owner has confirmed this profile from first-hand knowledge. Workflows, unit structure and report standards are modelled on it.

**No real agency is named anywhere in the product, its seed data, its documentation or its skills.** The reference agency is a model, not a customer. Its structure is configuration (units, shifts, beats, roles, picklists), never code, so that a different agency can use the product without a fork.

**Realistic first adopter: a small Texas agency** (roughly 5-50 sworn: small-city PDs, ISD and campus police, constables, marshals). A department the size of the reference agency buys through a formal bid and expects data migration, integrations and a vendor support staff from day one.

The working rule that reconciles the two: **design to the reference agency's workflow, but stay deployable without its integrations.** A feature that only works when a CAD, jail or court system is connected must degrade to manual entry.

## Primary personas

### Patrol officer (report writer)

- **Context.** Writes incident, arrest and citation reports from an in-car computer between calls. High volume. At a large agency the call details arrive from CAD; at a small agency everything is typed by hand.
- **Objectives.**
  - Finish a report quickly and get back on the road.
  - Never re-type a person, vehicle or address the system already knows.
  - Get the report approved first time, not bounced for a missing field.
- **Needs from the product.** Keyboard-first entry, master name and location reuse, validation at entry time, visible draft and returned status, record locking that never strands a report.
- **App role today.** `Officer`.

### Patrol sergeant (reviewer)

- **Context.** Responsible for every report written on their shift and sector.
- **Objectives.**
  - Review, return and approve reports before end of shift.
  - See what is still open, returned or overdue, and who owns it.
  - Be able to show later who changed what and when.
- **Needs from the product.** A review queue per shift, a return-with-comments step, lifecycle rules that block incomplete records from closing, the audit trail.
- **App role today.** `Supervisor`.

### Records unit

- **Context.** One clerk at a small agency (often the officer). At the reference agency, a full unit with split duties.
- **Objectives.**
  - Keep the master indexes clean: find and merge duplicate people and places.
  - Get state crime reporting (NIBRS through Texas DPS) accepted without rejections.
  - Answer open records requests, with the right redactions, inside the statutory deadline.
  - Carry out expunctions, sealing and retention correctly.
- **Needs from the product.** Index maintenance and merge tools, NIBRS validation and export, redaction and release workflow, broad search.
- **App role today.** `Records`. The role exists and can reach the records pages; what it may do beyond an `Officer` (merge, release, seal) is not yet enforced. See the `agency-structure-and-permissions` skill.

### Investigator

- **Context.** Picks up cases after patrol. Primary at a large agency; at a small agency the same officer follows up their own reports.
- **Objectives.**
  - See a person's or location's full history across every record.
  - Be assigned cases, add supplements and track case status.
  - Assemble and file a case packet with the prosecutor.
- **Needs from the product.** Cross-record search and history (the master indexes already serve this), supplements, case assignment and status, prosecutor filing export.
- **App role today.** `Investigator`. Cases with assignment, status, suspension, closure and history exist (`/app/cases`); the activity log, tasks, supplements as a case record and prosecutor filing are the remaining gap.

## Secondary personas

### Command staff

- **Objectives.** Compliance (NIBRS, the Texas racial profiling report, CJIS), defensible records, crime and workload numbers, accreditation evidence. At a small agency the chief is also the buyer and wants low cost and no IT burden.
- **Needs from the product.** Dashboards and reports, not entry screens.

### Crime analyst

- **Context.** Exists at the reference agency; not at a small agency.
- **Objectives.** Reliable counts, trends and patterns by offense, time and geography.
- **Needs from the product.** Consistently coded data, beats and sectors on locations, exports, CompStat-style comparisons.

### Agency admin, city IT and procurement

- **Objectives.** Simple user and role management; picklists and the charge catalog; hosting that passes a CJIS audit. At the reference agency's scale this group is the real gatekeeper: single sign-on, SQL Server, uptime commitments and migration from the incumbent system.
- **App role today.** `Admin`, `Super`.

## Not users, but systems to exchange data with

| Group | Why not a user | What they need instead |
|---|---|---|
| Dispatch | Works in CAD, not the RMS | Fast name and location lookup; call data flowing into reports |
| Jail and booking | Has its own system | Arrest data handed over without re-keying |
| Property and evidence room | Has its own system | Item and chain-of-custody references on the report |
| Municipal court | Consumes citations | Citation export |
| Prosecutors | Consume case packets | Filing export |
| The public | Receives released records | Correctly redacted output |

The `Dispatcher` role exists in the app but, without CAD, covers lookup only.

## What this means for priorities

1. **Report entry speed for the officer comes first.** It decides whether an RMS is adopted or hated, and clean entry reduces every downstream persona's work.
2. **Supervisor review workflow** is the next most valuable workflow to deepen.
3. **Investigator case management** is the largest missing capability for the design-reference agency.
4. **Internal structure over tenancy.** Divisions, units, shifts and beats drive routing and permissions at a large agency; the flat roles will not be enough.
5. **Compliance is the entry ticket for a real sale.** State-accepted NIBRS submission, the racial profiling report and CJIS controls come before usability in any agency's evaluation.
6. **Integrations are expected at scale but must stay optional.**

## Decisions made

- **Product or portfolio?** Portfolio first, but built to the standard of a system a department could run. Compliance work (item 5) is therefore designed and demonstrated, not certified; the investigator and supervisor workflows carry the demo.
- **Records gets its own role.** `Records` was added alongside `Super`, `Admin`, `Supervisor`, `Officer` and `Dispatcher`.
- **The reference agency profile is confirmed** by the owner, and stays unnamed.

## Open questions

- Which of the further roles proposed in the `agency-structure-and-permissions` skill (`Investigator`, `Evidence custodian`, `Analyst`, `Command`) are worth adding before permissions replace flat roles?
