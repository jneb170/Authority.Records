# Importing an agency's legacy records

The design that implements this file is `Documents/specs/3.2-legacy-import.md` (roadmap
3.2): read its Progress checklist for what exists, and where the two differ the
specification wins. Built so far: staging (projects, extracts, files read verbatim into
staging tables, exclusion rules at intake, column profiles). Mapping, dry runs and loading
are not built. The only data-movement tool in the
repository is `tools/Authority.Records.DataMigration`, which copied this application's own
data from SQL Server to SQLite. This file is the approach for the different and harder job
of loading another vendor's data.

## Contents

- [Why it matters](#why-it-matters)
- [Decide the scope first](#decide-the-scope-first)
- [What you will be given](#what-you-will-be-given)
- [Pipeline](#pipeline)
- [Mapping rules by area](#mapping-rules-by-area)
- [Rules for loading into this codebase](#rules-for-loading-into-this-codebase)
- [Reconciliation](#reconciliation)
- [Cutover](#cutover)
- [Traps](#traps)

## Why it matters

An agency cannot start with an empty system. Its history is the product's value on day
one: the name index tells an officer who they are dealing with, and prior reports are
evidence in open prosecutions and subject to records requests for decades. Conversion is
also where RMS replacements most often go wrong, usually through duplicate people and
broken links between records.

## Decide the scope first

Agree in writing with the agency, per record type:

| Option | Meaning | When |
|---|---|---|
| Full conversion | Records become native records, searchable and linkable | Master names, locations, and recent incidents, arrests and citations |
| Reference conversion | Records are loaded read-only with their original layout preserved, flagged as legacy | Older reports, modules the new system does not have yet |
| Archive only | The old database or a document export is kept accessible separately | Very old data, or data whose quality cannot be repaired |

Typical outcome: all names and locations, the last five to ten years of event records in
full, the rest as reference or archive. Retention schedules decide how far back "all"
goes; see `modern-policing-practices` before importing records that should already have
been destroyed or that are sealed or expunged in the source.

## What you will be given

- A database backup or CSV extracts from the outgoing system, with a data dictionary of
  varying honesty. The outgoing vendor may charge the agency for the extract and may not
  be cooperative.
- Code tables the agency customised over twenty years, including several values meaning
  the same thing and values nobody remembers.
- Attachments and images as files on a share or blobs in the database.
- Free-text fields holding data the old system had no field for.

Get a full extract early, even a messy one. Real data is the only way to find the
problems. It is criminal justice information: handle it under the same controls as
production, never on a personal or development machine, and never in a cloud coding
session.

## Pipeline

```
Extract ──▶ Staging (verbatim copy, never edited)
                 │
                 ▼
        Profile (counts, nulls, distinct values, orphans, date ranges)
                 │
                 ▼
        Map codes  ──  agency signs off the code mapping tables
                 │
                 ▼
        Transform into load-ready shape, keeping the legacy key on every row
                 │
                 ▼
        Load in dependency order ──▶ Reconcile ──▶ Agency review ──▶ repeat
```

- **Staging is verbatim.** Load the extract unchanged into staging tables. Every later
  step is a repeatable script from staging, so the whole conversion can be re-run after
  each fix. Expect to run it many times.
- **Every converted row keeps its legacy system name and legacy key.** That is how
  re-runs stay idempotent, how links are resolved, and how a clerk finds "old report
  2009-004512" afterwards.
- **Rejected rows go to an exceptions table** with a reason, not to the floor. The
  exceptions report is a deliverable the agency reviews.

Load order: code mappings and picklists, users and personnel (including inactive and
departed officers, without logins), locations, names, vehicles when a vehicle index
exists, incidents, arrests, citations, links between them, narratives and supplements,
attachments, then read-model rebuild.

## Mapping rules by area

**Codes.** Map every legacy code to a current picklist value. Where a national code
exists (NIBRS offense codes, NCIC descriptors), map to it. Keep the legacy code and label
on the row as well. Unmappable values map to an explicit "unknown" or "legacy: see
original", never to a guess and never to blank.

**People.** The hardest part. Legacy systems range from one row per person to one row per
appearance on a report.

- Normalise names, dates of birth and identifiers before comparing.
- Link a legacy person to an existing one automatically only on strong agreement: a
  matching state ID or driver licence number with compatible name and date of birth, or
  exact name, date of birth and another identifier. The import links; it never merges two
  records that already exist (specification, D11 and D12).
- Queue probable matches for human review; do not merge on name and date of birth alone
  (twins, juniors, common names).
- Keep every alias, prior address and identifier as history on the record the conversion
  creates. For a person the index already held, they are proposed to that record, not
  written to it (specification, D13).
- Preserve the descriptors as they were on each event in the event's snapshot
  (`ArrestNameSnapshot`, `CitationNameSnapshot`), not just on the master record.
- A wrong merge joins two people's histories and is far worse than a missed merge. When
  unsure, leave them separate and let records staff merge later.

**Locations.** Parse and standardise addresses and keep the original text. Geocoding is not
part of the import (specification, "Locations"); it can follow as its own pass. Many legacy "addresses" are intersections, business names, mile markers or
"behind the school"; these become location records with the text preserved, not
rejections.

**Record numbers.** Preserve the agency's original incident, arrest and citation numbers
exactly, as the displayed number. Then set the agency's sequence counter above the
highest imported value in each series so new records do not collide. The existing
migration tool notes that record numbers must be preserved across providers; the same
care applies here.

**Dates and times.** Find out what time zone the legacy system stored (usually local time
with no offset) and convert once, deliberately, including daylight saving ambiguity. The
app has an agency time zone setting. Sentinel dates (1900-01-01, 9999-12-31) mean unknown.

**Status.** Imported event records arrive closed or archived, flagged as legacy, not as
drafts in someone's queue. Open investigations are the exception and are handled by hand
with the investigations supervisor.

**Authorship.** Created-by and officer fields map to personnel records for the original
officers. Do not attribute history to the import account, and do not create logins for
people who have left.

**Narratives and attachments.** Convert text as is, watching character encodings and
legacy rich-text markup. Attachments keep their original file, name and hash; record the
hash at extract and compare after load.

**Restricted records.** Juvenile, sealed and sensitive flags in the source must carry
over, which means the restriction model in `agency-structure-and-permissions` has to
exist before such records are loaded. Until it does, leave them out of the load and in
the archive.

## Rules for loading into this codebase

- **Go through the EF model, not raw inserts,** so value converters, concurrency tokens
  and provider differences are handled as the app handles them. The existing migration
  tool does this for the same reason.
- **Do not replay history through the UI commands.** Lifecycle rules, locking and
  validation are written for live entry and will reject incomplete historical data. Write
  a dedicated import path that constructs aggregates through import-specific factory
  methods accepting historical dates, authors and statuses, with their own, looser
  validation and an explicit legacy marker.
- **Decide what domain events the import raises.** Raising the normal created events
  floods the outbox and audit trail with millions of entries stamped today. Prefer a
  single import event per record (or none) plus a read-model rebuild at the end, and
  record the import batch id on each row for audit.
- **Tenant fields are set explicitly** (`JurisdictionId`, `AgencyId`) and verified; a
  background import cannot rely on a signed-in user's query filters, so it names its
  agency in every query and acts as the person who started it (specification, "The acting
  scope").
- **Batch and commit in chunks.** Each chunk commits its records together with their
  legacy-key links, so a stopped run resumes without loading a row twice. The database is
  PostgreSQL since the 1.6D cutover, so a load runs beside normal use.
- **Compare read models with the aggregate tables at the end.** Since the read models
  follow the record (#340, #404), each save brings its rows up to date, so a rebuild is a
  repair, not a step; the count comparison is still part of reconciliation.
- **Make it re-runnable.** Upsert on (legacy system, legacy key). A second run changes
  nothing; a run after a mapping fix changes only the affected rows.
- **The import runs inside the application, as a module an agency switches on for its
  conversion** (specification decision D1). An earlier version of this file said to keep
  the import tool out of the deployable image. The specification reverses that: the extract
  is criminal justice information and must stay under production controls, the agency has
  to see and sign the mapping tables and reports, and only the running application has the
  matchers, validators, audit and tenant rules a load must use. What stays outside the
  product is the extraction from the outgoing vendor's database into files.

## Reconciliation

The agency signs off numbers, not assurances.

| Check | How |
|---|---|
| Row counts per record type and per year | Source, loaded, rejected; the three must add up |
| Sums and extremes | Earliest and latest dates, highest record number per series |
| Link integrity | Every arrest's incident, every involvement's person and report, resolved or listed |
| Code distribution | Counts per offense code and status before and after mapping |
| Person count | Before and after de-duplication, with the merge list available |
| Spot checks | The agency picks records it knows well (a records clerk, a detective, the chief) and compares old screen to new, field by field |
| Known hard cases | A juvenile record, a sealed record, a person with many aliases, a report with many supplements |
| Statistics | Recompute a past year's crime counts from the converted data and compare with what the agency reported |

Run at least two full rehearsals with reconciliation before the real one.

## Cutover

1. Freeze entry in the old system at an announced time. Paper reports in the gap.
2. Take the final extract. Run the rehearsed pipeline. Reconcile.
3. Agency go or no-go against the agreed counts.
4. Open the new system. Enter the gap's paper reports.
5. Keep the old system available read-only for an agreed period, with named people who
   may use it. The agency keeps the final extract under its own retention; the product
   keeps each file's hash, the counts and the outcomes as the evidence of what was
   converted, and purges the staged copy after the retention the agency sets
   (specification, D4 and D26).
6. Record the conversion: date, extract hash, counts, exceptions, sign-off.

Have a rollback decision point: if reconciliation fails on cutover day, the agency goes
back to the old system and the date moves.

## Traps

- Deleted and voided rows in the source that the old application hid; importing them
  resurrects records.
- Test and training records in the production source.
- Reused legacy record numbers across years or modules.
- Two-digit years and impossible dates of birth.
- One "person" row used for John Doe, "unknown suspect" or a business thousands of times.
- Free text containing SSNs and driver licence numbers that will become searchable.
- Expunged records that were only hidden, not destroyed, in the old system. Importing
  them violates the order.
- Images referenced by path on a server that no longer exists.
- Converting everything as one giant transaction.
- Promising a date before the first full profile of the data.
