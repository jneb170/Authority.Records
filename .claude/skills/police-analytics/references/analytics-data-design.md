# Analytics data design

How to shape RMS data so that counts are correct, fast and reproducible. Written for
this codebase's architecture (CQRS with MediatR, EF Core, read models updated by
projectors, PostgreSQL in production and in-memory SQLite in the tests, Blazor Server). Check `ARCHITECTURE.md` and the
current read models before building.

## Contents

- [Principles](#principles)
- [Grain: the fact tables](#grain-the-fact-tables)
- [Dimensions](#dimensions)
- [Time](#time)
- [Geography](#geography)
- [History and reproducibility](#history-and-reproducibility)
- [Building projections in this codebase](#building-projections-in-this-codebase)
- [Query patterns](#query-patterns)
- [Performance](#performance)
- [Dashboards, charts and maps in Blazor Server](#dashboards-charts-and-maps-in-blazor-server)
- [Exports and outside tools](#exports-and-outside-tools)
- [Access control for analytics](#access-control-for-analytics)
- [Testing](#testing)

## Principles

1. **Analysis reads from analysis-shaped tables.** The write model is shaped for
   editing one record. List read models are shaped for search screens. Counting needs
   narrow rows at a declared grain with the classification, date, place and status
   already resolved.
2. **Declare the grain of every table** in its name and documentation: one row per
   incident, per offense, per victim-offense, per arrest, per arrest charge. Most wrong
   numbers come from joining tables of different grain and counting rows.
3. **Resolve codes at projection time, keep the code.** Store the NIBRS offense code
   and its category, group and crime-against values on the fact row, so that queries
   do not join to reference data that may have changed.
4. **One measure, one definition.** Each measure is a named query object or database
   view used by every screen, export and report.
5. **Agency scope on every row and every query.**
6. **Nothing an analyst should not see.** Fact tables for aggregate analysis carry no
   names, addresses, narratives or identifiers beyond the keys needed to drill through
   to the record, where the normal access rules apply.

## Grain: the fact tables

| Table (suggested) | One row per | Key attributes | Feeds |
|---|---|---|---|
| Incident fact | Incident | Incident number, report date, occurrence start and end, status, clearance type and date, location key, area keys, case assignment, flags (family violence, gang, hate, cargo), counts of offenses, victims, suspects and arrests | Incident counts, clearance, timeliness, workload |
| Offense fact | Incident and offense code | Offense code, category, group, crime against, attempted or completed, location type, weapon categories, bias, method of entry, premises count, most-serious rank | Offense counts by type, weapon and location analysis |
| Victim-offense fact | Victim and connected offense | Victim type, age and age band, sex, race, ethnicity, resident status, injury, circumstances, relationship category to the offender | NIBRS-convention counts for person crimes, victim demographics, domestic violence |
| Offender fact | Offender in incident | Age band, sex, race, ethnicity, unknown-offender flag | Offender demographics |
| Arrest fact | Arrest | Arrest date, type, arrest offense (most serious) and its category, arrestee age band, sex, race, ethnicity, juvenile flags by each rule, linked incident, location key | Arrest counts |
| Arrest charge fact | Arrest and charge | Statute, level, NIBRS code | Charge-level analysis |
| Property fact | Incident, loss type and property description | Value, recovered date, drug type and quantity, vehicle counts | Stolen and recovered property |
| Citation fact | Citation | Issue date, type, location key, officer, outcome | Citation counts |
| Violation fact | Citation and violation | Statute or ordinance, speed data, flags | Violation analysis |
| Stop fact | Stop and person | Reason, race or ethnicity per the stop-data list, prior knowledge of race, search and basis, contraband, result, force | Stop-data reports |
| Force fact | Force incident, subject and officer | Force type, resistance, injuries, reason for contact | Force analysis |
| Call fact (if CAD data is available) | Call for service | Type received and final, priority, timestamps, intervals, units, disposition, incident link | Response time, workload |

Counting rules by grain:

- Incident counts come from the incident fact, or from `COUNT(DISTINCT incident)` over
  a finer table. Never `COUNT(*)` over offenses and call it incidents.
- An offense-type breakdown comes from the offense fact. Its rows sum to more than the
  incident count, and the output must say so.
- Person-crime counts in the NIBRS convention come from the victim-offense fact.
- Never join two fact tables of different grain and then aggregate. Aggregate each to
  a common grain first, or use the pre-computed counts on the incident fact.

## Dimensions

- **Offense**: NIBRS code, name, category, Group A or B, crime against, conventional
  groupings (violent, property), agency-defined groupings, effective dates. The seed
  for this is `nibrs-ucr-reporting/assets/nibrs-offense-codes.json`.
- **Date**: local calendar date, year, quarter, month, ISO week, day of week,
  fiscal-year fields, 28-day period number, holiday flag.
- **Time of day**: hour, and shift under the agency's shift definitions.
- **Location and area**: see Geography.
- **Person bands**: age band (the NIBRS and agency groupings), with the raw age kept
  only where needed.
- **Officer and unit**: officer key, assignment and shift as of the event date.
  Assignments change; store the assignment on the event.
- **Status**: lifecycle status, approval state, clearance state.

On a small deployment these can be columns on the fact rows with a few lookup tables.
A formal star schema is worth it once an outside BI tool is attached.

## Time

- Store instants in UTC and also store the **agency-local date and hour** on the fact
  row, computed with `AgencyTimeZone` when the row is projected. Grouping by a stored
  local date is correct, fast and provider-neutral. Converting time zones inside SQL is
  neither portable between PostgreSQL and SQLite (the tests) nor safe around daylight-saving
  changes.
- Keep occurrence start, occurrence end and report date as separate columns, with a
  flag for "occurrence unknown".
- For hour-of-day work on ranges, either project an "analysis time" using a stated
  rule (start, or midpoint when the range is short) or compute aoristic weights in the
  application for the filtered set.
- Period definitions (week starting day, fiscal year, 28-day cycles) are agency
  configuration.
- Year-to-date comparisons use the same month and day cut-off in both years.

## Geography

- Each event's location row carries: coordinates, geocoding method and quality, the
  standardized address, a block-level public address, and the reporting areas (beat,
  district, others) **as assigned for the event date**.
- Keep boundary sets versioned with effective dates. When beats are redrawn, decide
  whether history is shown under old or new boundaries, and support re-deriving areas
  from coordinates for the new set.
- "Not geocoded" and "outside jurisdiction" are explicit area values so that area
  breakdowns sum to the total.
- For built-in heat maps, pre-compute a grid or hexagon cell identifier on the
  location row and aggregate by it. This avoids spatial functions the database may not
  have. SQLite has none without an extension.
- Repeat-address analysis needs a stable place key: the standardized address or the
  location aggregate's identity, not the raw text.
- Common-place names (a named store, a school, a park) deserve their own attribute.

## History and reproducibility

Published figures must be regenerable. Options, in increasing strength:

1. **As-of stamp only**: every report prints its generation time. Weakest; the number
   cannot be regenerated after the data changes.
2. **Period snapshots**: at month close, copy the fact rows or the aggregated measures
   for the period into snapshot tables keyed by snapshot date. Official reports read
   the snapshot; live dashboards read current data. Simple and usually enough.
3. **Validity ranges on fact rows**: each row has valid-from and valid-to timestamps
   and changes insert a new version. Any past state can be queried. More storage and
   more complex queries.
4. **Rebuild from the event history** to a point in time. Possible in principle where
   domain events are retained, but the outbox here is a delivery mechanism with
   cleanup, not a permanent event store. Do not rely on it.

Also record classification changes: when an offense code on an approved report
changes, keep the previous code and the change date. Reclassification rates are a
standard integrity check.

Expunction and other legal removals override reproducibility for the person's
identity, though aggregate counts can stay. See `modern-policing-practices`.

## Building projections in this codebase

- Read models live in `Modules.Records.Application/ReadModels` with EF configurations
  in `Shared.Infrastructure/Persistence/Configurations`. They are maintained by
  handlers reacting to domain events, which are dispatched in process on save (and
  through the outbox only when that dispatch did not finish, or a handler left the
  event to it), and by scheduled rebuild services. An event can still arrive twice, so
  handlers must be idempotent, and a new handler is listed in
  `DomainEventHandlerScopeTests` (ARCHITECTURE.md, "Outbox + Synchronous Dual
  Dispatch").
- Add analysis projections the same way: a read-model class, a configuration, a
  migration for each provider, a projector handling the relevant events, and a rebuild
  path that regenerates the table from the aggregate tables.
- Write projectors as upserts keyed by the natural grain key, deleting rows that no
  longer exist (an offense removed from an incident), so that replay and rebuild
  converge on the same state.
- If numbers look right before a restart and wrong after, compare the incremental
  projector with the rebuild path. They must implement the same rules.
- Read models are tenant-scoped like everything else. Background rebuilds must set the
  agency context explicitly.
- Measures are queries in the application layer: a MediatR query per measure or per
  report, taking a filter object (period, date basis, area, offense group, status
  rule) and returning a small DTO of series and totals with its own metadata (as-of
  time, exclusions).
- Use `AsNoTracking` projections to DTOs. Do not load entities to count them.

## Query patterns

A filter object that every measure accepts keeps behaviour uniform:

| Field | Meaning |
|---|---|
| Period start and end | Agency-local dates, inclusive start, exclusive end |
| Date basis | Occurrence or report |
| Comparison | None, prior period, same period last year, N-year average |
| Area | Whole agency, or one or more areas of a boundary set |
| Offense selection | A named grouping or explicit codes |
| Status rule | Approved only, or include pending; unfounded excluded by default |
| Unit | Incidents, offenses or victims, where the measure allows a choice |

Every result carries: the filter as applied, the as-of time, the number of records
excluded for missing date or area, and whether any part of the period is provisional.

Drill-through returns record identifiers for a cell and hands them to the normal
search screen, so that record-level access rules apply there.

## Performance

- PostgreSQL is the production provider here (roadmap 1.6D): many concurrent writers,
  window functions, and PostGIS when spatial work needs it (not installed today). The
  tests run on in-memory SQLite, which has fewer date and window functions, so a query
  the tests must also run stays within what both support.
- Index fact tables on (agency, local date) and (agency, offense code, local date),
  and keep rows narrow.
- Pre-aggregate daily counts by agency, date, offense code and area into a summary
  table for dashboards. Most charts can be served from it.
- Keep LINQ queries translatable on both providers. Avoid provider-specific date
  functions, which is another reason to store local date parts as columns.
- Cache dashboard results briefly per agency and filter. Police dashboards do not need
  second-by-second freshness; show the as-of time.
- Long reports run as background jobs with a result to download, not inside a Blazor
  circuit.
- Each MediatR handler gets its own transient `AppDbContext`. A dashboard that fires
  eight queries in parallel is fine in that model, but keep them few and cheap.

## Dashboards, charts and maps in Blazor Server

- Send aggregated series to the browser. Rendering a chart from a few hundred numbers
  is cheap; shipping thousands of records over the circuit is not, and it exposes data
  the user did not need.
- Charts: SVG rendered by a component, or a JavaScript chart library through interop.
  Either way, follow the `dataviz` skill for form, colour and labelling.
- Maps: the project already integrates Google Maps for address work. For analysis
  maps, send clustered or binned points, not raw addresses, unless the user is entitled
  to incident-level locations and has zoomed to a small area.
- Every tile shows its unit, period, comparison and as-of time. Every chart has a
  "view records" path for entitled users and an export of the underlying series.
- Filters live in the URL so that a view can be shared and reproduced.
- Keep accessibility in mind: a data table alternative for each chart, and no meaning
  carried by colour alone.
- Printing matters. Command staff take packs to meetings. Provide a print layout or a
  PDF.

## Exports and outside tools

- **CSV** of any result and of record-level extracts, with a data dictionary.
- **GeoJSON** for point and area data.
- **A documented reporting schema**: database views or a replicated reporting database
  that an agency's analyst can connect a BI or GIS tool to, with stable names and
  grains. This is often the most valued analytics feature.
- **Open-data feeds**: scheduled publication of de-identified datasets. See the
  publication rules.
- Exports are disclosures. Log who exported what, apply the same restrictions as on
  screen, and mark files with the as-of time and definitions.
- A cloud BI service that receives record-level police data is a service provider
  under the CJIS Security Policy if any criminal justice information is included. See
  `ncic-cjis`.

## Access control for analytics

| Role | Sees |
|---|---|
| Command staff and analysts | Aggregates for the whole agency; drill-through subject to record restrictions |
| Supervisors | Their unit's activity and their officers' measures |
| Officers | Their own activity; agency-wide crime information |
| Public | Published aggregates and masked incident data only |

Officer-level measures (stops, force, complaints, productivity) are personnel-sensitive
and need their own permission. Restricted and sealed records are excluded from
drill-through for users who cannot open them, while remaining in aggregate counts
unless law requires otherwise.

## Testing

- Build a small fixture agency with hand-countable data: an incident with two offenses
  and three victims; an incident spanning midnight and a month end in local time; an
  unfounded report; an attempt; an incident cleared in a later period; an ungeocoded
  location; a reclassified offense; a soft-deleted record; a second agency's records.
- For each measure, assert the exact expected number, and assert that drill-through
  returns exactly the records that make it up.
- Assert that the incremental projector and a full rebuild produce identical tables.
- Assert period boundaries in an agency time zone that differs from UTC and across a
  daylight-saving change.
- Run the queries on PostgreSQL too (the PostgreSQL tests in `Build & Test`), not only on
  the in-memory SQLite the other tests use.
- Assert tenant isolation: a query for one agency never counts another's rows.
