# Personas and target audience

Who Authority Records is built for, and what each of them is trying to get done. Use this to decide what to build next and to settle design arguments ("who is this screen for?").

## Target agency

**Design reference: Plano Police Department.** Workflows, unit structure and report standards are modelled on a large Texas suburban department with specialised units.

**Realistic first adopter: a small Texas agency** (roughly 5-50 sworn: small-city PDs, ISD and campus police, constables, marshals). A department Plano's size buys through a formal bid and expects data migration, integrations and a vendor support staff from day one.

The working rule that reconciles the two: **design to Plano's workflow, but stay deployable without Plano's integrations.** A feature that only works when a CAD, jail or court system is connected must degrade to manual entry.

> **Unverified assumptions.** The Plano figures in this document (about 400 sworn, its own dispatch centre, city jail, records unit, crime analysts, CALEA accreditation, cases filed with the Collin and Denton County DAs) are from general knowledge and have not been checked against a source. Correct them from first-hand knowledge before relying on them.

## Primary personas

### Patrol officer (report writer)

- **Context.** Writes incident, arrest and citation reports from an in-car computer between calls. High volume. At a Plano-sized agency the call details arrive from CAD; at a small agency everything is typed by hand.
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

- **Context.** One clerk at a small agency (often the officer). At Plano, a full unit with split duties.
- **Objectives.**
  - Keep the master indexes clean: find and merge duplicate people and places.
  - Get state crime reporting (NIBRS through Texas DPS) accepted without rejections.
  - Answer open records requests, with the right redactions, inside the statutory deadline.
  - Carry out expunctions, sealing and retention correctly.
- **Needs from the product.** Index maintenance and merge tools, NIBRS validation and export, redaction and release workflow, broad search.
- **App role today.** No dedicated role; closest is `Admin` or `Supervisor`.

### Investigator

- **Context.** Picks up cases after patrol. Primary at a Plano-sized agency; at a small agency the same officer follows up their own reports.
- **Objectives.**
  - See a person's or location's full history across every record.
  - Be assigned cases, add supplements and track case status.
  - Assemble and file a case packet with the prosecutor.
- **Needs from the product.** Cross-record search and history (the master indexes already serve this), supplements, case assignment and status, prosecutor filing export.
- **App role today.** None. **Case management is the largest gap between the current app and this persona.**

## Secondary personas

### Command staff

- **Objectives.** Compliance (NIBRS, the Texas racial profiling report, CJIS), defensible records, crime and workload numbers, accreditation evidence. At a small agency the chief is also the buyer and wants low cost and no IT burden.
- **Needs from the product.** Dashboards and reports, not entry screens.

### Crime analyst

- **Context.** Exists at Plano; not at a small agency.
- **Objectives.** Reliable counts, trends and patterns by offense, time and geography.
- **Needs from the product.** Consistently coded data, beats and sectors on locations, exports, CompStat-style comparisons.

### Agency admin, city IT and procurement

- **Objectives.** Simple user and role management; picklists and the charge catalog; hosting that passes a CJIS audit. At Plano's scale this group is the real gatekeeper: single sign-on, SQL Server, uptime commitments and migration from the incumbent system.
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
4. **Internal structure over tenancy.** Divisions, units, shifts and beats drive routing and permissions at a large agency; the five flat roles will not be enough.
5. **Compliance is the entry ticket for a real sale.** State-accepted NIBRS submission, the racial profiling report and CJIS controls come before usability in any agency's evaluation.
6. **Integrations are expected at scale but must stay optional.**

## Open questions

- **Product or portfolio?** If the live demo is mainly a showcase, the audience is hiring managers and technical evaluators, compliance certification matters less, and the investigator and supervisor workflows make the strongest story. If real agencies are the goal, items 5 and 6 above move to the top.
- **Should records work get its own role** rather than borrowing `Admin` or `Supervisor`?
- **Are the Plano assumptions correct?** See the note under "Target agency".
