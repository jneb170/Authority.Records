# Time-handling decision (#134)

**Proposed 2026-11-24. Decided in #196:** option A, as recommended below. The owner's
answers to the [questions at the end](#questions-for-the-owner) are summarised in
[Decisions](#decisions-196). Progress is marked on each step of the
[migration plan](#migration-plan): steps 1 to 4 are done, step 5 is next. Recommended:

> **Store every past record time as a UTC instant, plus the UTC offset and the IANA zone
> that were in force when it was entered. Store future appointments (court dates) as agency
> wall-clock time plus the zone. Ask the user when an entered time is ambiguous or does not
> exist, and print the zone beside every time.**

This is option A below. It is what issue #134 asks for. This memo surveys the code
first, because the two conventions in use today spread further than the issue describes.

## Current state

Surveyed on 2026-11-24 from the code alone, with no build or run.

**The agency zone.** `ConfigurationKeys.TimeZoneId` defaults to `America/Chicago`
(`Modules.Records.Domain/Common/ConfigurationKeys.cs`). It accepts both IANA and Windows
ids, and it cannot be deleted (`RequiredConfigurationKeys` in
`AgencyConfigurationValidators.cs`). It is resolved by `AgencyTimeZone.FromConfigValue`. In
the UI it is read once per circuit by `IAgencyClock` (`Modules.Records.UI/Services/AgencyClock.cs`).
In the application layer it is read by `CaseClock` (`Cases/CaseClock.cs`, loaded by
`CaseCommandSupport.GetClockAsync`). Every record uses the agency's **current** zone. No
record stores the zone it was entered in.

**Record times and how each is stored:**

| Field | Stored as | Entered through | Shown or printed |
|---|---|---|---|
| `Incident.OccurredOn` | **UTC** (`timestamp with time zone` on PostgreSQL, `TEXT` in the SQLite tests; `DateTimeKindConvention`. It was `datetime2` until 1.6D PR 7) | `datetime-local`, then `DateTimeLocalInputHelper.TryParseUtcFromLocal`, then `AgencyClock.ToUtc` | `Clock.Format(…, "MM/dd/yyyy HH:mm")`, no zone (`IncidentDetails.razor:221`) |
| `Arrest.ArrestedAt` | **Agency wall-clock**, by its doc comment (`Entities/Arrest.cs:16`) | Create: `InputDate`, so a date only, stored as midnight (`ArrestCreate.razor:59`). Details: `datetime-local` parsed with no conversion (`ArrestDetails.razor:1133`) | As stored, mostly date only (`ArrestList.razor:139`, `IncidentDetails.razor:318`) |
| `Citation.IssueDate` | **Agency wall-clock** (`Entities/Citation.cs:17`) | Like the arrest: a date on create, `datetime-local` on details | As stored. The Texas PDF prints it unconverted (`CitationTexasPrintModelBuilder.cs:14-19`) |
| `CitationOffenseDetails.CourtAppearanceDateTime` | Agency wall-clock | `datetime-local`, no conversion | Printed as stored, `h:mm tt`, no zone |
| `CaseActivity.PerformedOnUtc`, case task completion | UTC | `Clock.ToUtc(_performedLocal)` (`CaseDetails.razor:1070, 1235`) | `Clock.Format`, some with zone |
| Audit, lock, outbox, filing, merge and `*AtUtc` system stamps | UTC (`DateTime.UtcNow`) | System | `Clock.Format(…, withZone: true)` in the audit footer, audit log and dashboard feed |
| `CaseTask.DueOn`, `Charge.EffectiveFrom/To` | `DateOnly`, an agency calendar date | Date input | As stored |
| Date of birth, deceased date, affidavit signed date | `DateTime` holding a calendar date | Date input | As stored |

**Code that reconciles the two conventions.** Each place below converts one convention into
the other on its own:

- `CaseClock.ArrestTimeToUtc` / `AgencyLocalToUtc` and `CaseFilingClock.Compute` turn
  arrest wall-clock times into UTC for the in-custody filing deadline and the "To file"
  queue. They use the agency's **current** zone, so a rebuild after a zone change moves
  the deadline.
- `HomeService.ToAgencyLocal` sends the map query two cut-offs, `Since` in UTC for
  incidents and `SinceAgencyLocal` for arrests and citations (`GetMapMarkersHandler.cs:26-106`).
  `MapMarkerDto.OccurredAt` then mixes the two.
- `ReportPersonRules` (lines 40-60) converts the incident's time to an agency date to
  measure age, and takes `.Date` of the arrest and citation times as they are.
- `IncidentNibrsSupport.IncidentLocalDateAsync` converts the incident to the agency date
  for NIBRS ages. `FilingPacketBuilder` converts the incident and case stamps but prints
  `ArrestedAt` as stored (line 248). The packet does say "Times shown in <zone>"
  (`FilingPacketPdfDocument.cs:128`), which is the only printed zone label in the app.
- The demo seed follows both conventions: `DemoDataset.cs:907` uses UTC for incidents and
  `AgoAgencyLocal` (line 808) uses wall-clock for arrests and citations. `DemoCases.cs`
  uses UTC with "working hours in Central" arithmetic (line 577).
- Read models copy each field as it is (`IncidentReadModel.OccurredOn`,
  `ArrestReadModel.ArrestedAt`, `CitationReadModel.IssueDate`) in both the projectors and
  `RebuildReadModelsHandler`. Domain events carry the same values
  (`ArrestCreatedDomainEvent`, `CitationCreatedDomainEvent`, `IncidentDetailsUpdatedDomainEvent`),
  so outbox payloads hold both conventions too.

**Daylight saving.** `AgencyClock.ToUtc` moves a time in the spring-forward gap one hour
later. `CaseClock.AgencyLocalToUtc` reads it with the standard offset, which gives the same
instant. An ambiguous fall-back time goes through `TimeZoneInfo.ConvertTimeToUtc`, which
silently picks standard time. Nothing calls `IsAmbiguousTime`, and the user is never asked.

**Exports.** No NIBRS export exists yet. The only NIBRS rule that reads a time is
`NibrsIncidentCheck.cs:146`, which requires a date and hour when an officer was killed or
assaulted.

## Inconsistencies found

Items 1 to 4 are in the issue. Items 5 to 10 were found in this survey.

1. **No zone label** on Occurred On, Arrested At, Issue Date, court appearance, the name
   print page's "Generated" line (`NamePrint.razor:47`), or the Texas citation PDF.
   In the Razor files, 34 of 42 `Clock.Format` calls omit the zone.
2. **Two storage conventions.** If `TimeZoneId` changes, incident times shift on screen
   and arrest and citation times do not. Both still feed one filing deadline.
3. **Ambiguous fall-back times** are silently read as standard time.
4. **The dashboard feed** shows CST and CDT side by side, which is correct per instant.
   It becomes clear once every time carries its label.
5. **The "not in the future" checks compare wall-clock with UTC.** The arrest and citation
   validators (`LessThanOrEqualTo(_ => DateTime.UtcNow)` in `Arrests/Validators/*`,
   `Citations/Validators/*`) and the domain specifications
   (`ArrestDateNotFutureSpecification`, `IssueDateNotFutureSpecification`) compare a local
   time with UTC. A Central agency can save an arrest up to 5 or 6 hours in the future.
   Incidents have no future check at all.
6. **Arrests and citations created from the create screens have no time.** Their
   `InputDate` stores midnight, which cannot be told apart from a real 00:00 arrest. That
   is a problem for NIBRS error 152 (an incident at midnight is reported as one minute
   past) and for any hours-since-arrest clock.
7. **The audit log filter converts with the server's zone.** `AuditLogViewer.razor:417`
   calls `_fromLocal?.ToUniversalTime()`. On the UTC production host this treats an
   agency-local input as UTC, so the filter is off by 5 or 6 hours. `NameDetails.razor:100`
   and `NameProfilePanel.razor:647` still display with `ToLocalTime()`, which shows UTC in
   production with no label.
8. **Incident times entered before 2 November 2026 may be stored wrong.** Before #95
   (commit `2152dc4`), `DateTimeLocalInputHelper` converted with the server's zone, which
   is UTC in production. A wall-clock time was therefore stored as if it were UTC, and since
   #95 it displays 5 or 6 hours early. This affects visitor-entered incidents on the public
   demo, not the seeded ones (`Ago()` was true UTC).
9. **Stale documentation.** The `TimeZoneId` comment says "Stored timestamps are UTC; the
   print converts them into this zone". The citation print does the opposite.
10. **12-hour and 24-hour formats are mixed.** Incidents show `HH:mm`, arrests and the
    dashboard show `h:mm tt`. No setting controls it.

## Options considered

| | A. UTC instant + offset + zone (recommended) | B. Wall-clock + zone | C. Keep both, patch the edges |
|---|---|---|---|
| Stored | `XxxUtc` (`DateTime`, UTC), `XxxOffsetMinutes` (`short`) and the record's `TimeZoneId` | `XxxLocal` (`DateTime`, unspecified) and `TimeZoneId`; UTC derived when needed | As today |
| Elapsed time, deadlines, sorting across agencies | Direct subtraction | A conversion on every read, using today's zone rules | Different per field |
| Shows what the officer entered | Yes, UTC plus the stored offset rebuilds the exact entry and label | Yes | Yes for arrests, by the current zone for incidents |
| A `TimeZoneId` change moves old records | No | No | Incidents move |
| Fall-back ambiguity resolved | Once, at entry, by the offset | Not stored. It needs an extra flag | No |
| SQLite query support | Plain `DateTime` columns, which sort and compare in SQL | Same | Same |
| Migration size | Incidents get the zone fields; arrests, citations and case times convert | Incidents and every `*Utc` record time convert back | None |
| Fits the codebase | System stamps are already UTC, and so are `CaseClock` and the read-model `*AtUtc` fields | Goes against every `*AtUtc` field | Leaves the reconciling code in place |

**Why not a `DateTimeOffset` column.** It is the obvious type, but EF Core's SQLite
provider cannot translate comparisons or `ORDER BY` on `DateTimeOffset`, and production
runs on SQLite. A UTC `DateTime` with a separate offset column behaves the same on both
providers. The domain can still expose a `DateTimeOffset` property built from the two.

**Why C falls short.** It fixes labels, the future check and the DST prompt, but the
filing deadline, the map and the age rules still have to know which convention each field
uses, and every new clock (magistration, release, juvenile processing) adds another place
to get it wrong.

## Recommendation

Option A, with these rules:

1. **Past events** (occurred, arrested, issued, magistrated, released, performed) are
   stored as a UTC instant plus the offset at entry. Each aggregate stores the IANA
   `TimeZoneId` in force when it was created, and that zone is used for every time on the
   record from then on.
2. **Future appointments** (court appearance, and later hearing dates) are stored as
   wall-clock time plus the zone, because the court sets the wall-clock time and a later
   change to the zone's rules must not move it. The UTC value is derived on read.
3. **Calendar dates** (birth, death, affidavit signed, due, effective) stay dates. The
   ones held in `DateTime` should move to `DateOnly`, separately from this work.
4. **Entry** takes the local wall-clock time and an optional offset. A FluentValidation
   rule in the application layer refuses an ambiguous time that has no offset and a
   nonexistent time, with error codes the UI turns into a prompt: "01:30 CDT (first) or
   01:30 CST (second)?", or "02:30 does not exist on 8 March; did you mean 03:30 CDT?". One
   shared `AgencyLocalTime` value type in the domain replaces the three conversion paths
   in `AgencyClock`, `CaseClock` and `DateTimeLocalInputHelper`.
5. **Display** always shows the abbreviation, taken from the record's stored offset and
   zone rather than the viewer's current zone. Lists may put the zone in the column
   heading when every row shares it. Printed output says the zone as well. The Texas
   citation needs a decision (question 6).
6. **Comparisons** ("not in the future", "since", deadlines) are made between UTC
   instants only.

Fix 5, 7 and 9 first, without waiting for the rest: they are bugs under either convention.

## Reporting and deadline implications

From the `nibrs-ucr-reporting` and `texas-arrest-to-court` skills:

- **NIBRS DE 3 (Incident Date and Hour) and DE 42 (Arrest Date) are agency-local.** Under
  option A they come from the UTC instant plus the **stored** offset, not the current
  zone, so a later zone change cannot move an incident into a different report month.
  Error 152 requires an incident at exactly midnight to be reported as 00:01 on the next
  day. That only works when a real midnight can be told apart from "time not entered"
  (inconsistency 6).
- **DE 3 Report Date Indicator.** When the time of occurrence is unknown, NIBRS wants the
  report date flagged. A record therefore needs "time unknown" as an explicit state, not
  midnight. This affects the arrest and citation create screens.
- **Texas custody clocks** start at the arrest: the magistrate within 48 hours (CCP art.
  15.17, verified 2026-11-22), the probable-cause release thresholds of 24 and 48 hours,
  and the juvenile processing office limit of 6 hours. These are elapsed hours, so they
  need the UTC instant. A clock that crosses the fall-back night is one hour off if the
  ambiguous hour was guessed. The skill's mapping file asks for exactly these tests:
  "elapsed-time calculations across daylight saving changes … with the arrest time
  stored in UTC." The skill also says the RMS should record the arrest time "to the
  minute, with the agency time zone". The current create screen records neither.
- **The in-custody filing deadline** (`InCustodyFilingDays`, `CaseClock`) is measured in
  days from the arrest. Under option A it reads `ArrestedAtUtc` directly, and
  `CaseFilingClock`'s zone lookup goes away.
- **Printed legal output.** The Texas citation is a State form. Adding a zone may need
  space on the form, or may not be wanted at all. The filing packet already names its
  zone.

## Per-agency settings

All are in `AgencyConfiguration` and read with a code default when unset, following
"Configurable, with defaults".

| Key | Values | Default | Notes |
|---|---|---|---|
| `TimeZoneId` (exists) | IANA id | `America/Chicago` | Proposed: store IANA only, convert a Windows id on save, and warn that the change applies to new records only (today it re-times old incidents) |
| `AmbiguousLocalTime` | `Ask`, `AssumeDaylight` (first occurrence), `AssumeStandard` (second) | `Ask` | No law fixes this. `Ask` is the only choice that cannot record the wrong hour |
| `NonexistentLocalTime` | `Reject`, `ShiftForward` | `Reject` | `ShiftForward` matches what the code does now, silently |
| `TimeDisplayFormat` | `24h`, `12h` | `24h` | Many agencies and CAD systems use 24-hour time. The Texas citation keeps its printed AM/PM boxes whatever this says |

The zone label itself is **not** a setting. Every displayed time carries it.

## Migration plan

Every step ships on its own, and `master` stays demo-ready between them. The production
database (SQLite on a Docker volume) is snapshotted by `deploy/aws/deploy.sh` before each
deploy, and `check-deploy.js` must keep passing. Each schema step needs paired migrations,
in `Persistence/Migrations/Sqlite` and `…/SqlServer`.

1. **Done** (83ee87f, 540b26d, 1af3c40, 4f41299, ae1bdba). **Bug fixes, no schema change.** Compare future checks in UTC (convert the wall-clock
   time with the agency zone until step 3). Convert the audit log filter with
   `IAgencyClock`. Remove the last `ToLocalTime()` calls. Add zone labels everywhere times
   are shown, including `NamePrint`. Correct the `TimeZoneId` comment.
2. **Done**, with the writers (see below). **Add columns, all nullable.** Incident: `OccurredOnOffsetMinutes`, `TimeZoneId`.
   Arrest: `ArrestedAtUtc`, `ArrestedAtOffsetMinutes`, `TimeZoneId`. Citation:
   `IssuedAtUtc`, `IssuedAtOffsetMinutes`, `TimeZoneId`, `CourtAppearanceTimeZoneId`. Add
   the same fields to the read models. Adding nullable columns is safe on SQLite and SQL
   Server, and the app keeps running on the old columns.
   *As built:* migration `AddRecordTimeZones` (SQLite and SQL Server, plain `ADD COLUMN`)
   also adds `ArrestedAtTimeUnknown` and `IssuedAtTimeUnknown` (question 4), not null with
   default false. Writers already dual-write: every create and save reads the agency zone at
   save time through `IAgencyTimeZoneProvider` (no cache), the record keeps the zone it was
   created in, `AgencyLocalTime` converts it, and the domain events carry the new fields
   beside the old ones. Until the create screens ask for a time, a midnight arrest or
   citation time is flagged "time unknown". `TimeZoneId` is saved as IANA only (question 8).
3. **Done.** **Backfill in C#, not SQL.** SQLite has no time-zone functions, and SQL Server's `AT TIME
   ZONE` needs Windows names, so one idempotent startup step (beside `DemoSeeder` and
   `SqliteRecordNumberRepair`) fills the new columns for rows where they are null. For
   each row it uses the agency's current `TimeZoneId`: `ArrestedAtUtc =
   AgencyLocalToUtc(ArrestedAt)`, the offset from the zone rules, and incidents get only
   the offset and zone. It runs in batches, logs and continues on a bad row, and never
   blocks startup. Readers fall back to the old column while the new one is null. An
   ambiguous historical time takes the standard offset, as the code does now, and is
   logged. Midnight values are kept, with a "time not entered" flag if question 4 says so.
   *As built:* `RecordTimeBackfill` (`Shared.Infrastructure/Persistence`), run on both
   providers by the hosted `RecordTimeBackfillService` (registered in the UI host's
   `Program.cs`) in the background once the app has started, after migrations and the demo
   seeder, so a large database never delays `/health` and the deploy's rollback check. It
   stops at shutdown and resumes on the next start. It also
   copies the columns onto the read models, flags midnight as "time unknown", and writes with
   `ExecuteUpdate`, so no events, audit rows or `ModifiedAt` changes. Checked on a fresh demo
   database and on a seeded one with the columns emptied: it rebuilt exactly what the
   writers had written, and a second start changed nothing.
4. **Done.** **Switch writers and readers.** Commands carry an `AgencyLocalTime`, and the
   validators, projectors, `RebuildReadModelsHandler`, `CaseFilingClock`, the map query,
   `ReportPersonRules`, `FilingPacketBuilder`, the citation PDF and the demo seed all
   read the new columns. New domain-event fields are added beside the old ones, because
   read-model handlers must replay old outbox payloads idempotently. Then the reconciling
   code is deleted.
   *As built:* the arrest and citation commands carry the typed wall-clock time, the zone the
   screen showed (`EntryTimeZoneId`), the user's answer to an ambiguous time
   (`ArrestedAtChoice`, `IssueDateChoice`) and, on create, "time unknown". `LocalTimeEntry`
   (domain) reads them into an `AgencyLocalTime` under the agency's `AmbiguousLocalTime` and
   `NonexistentLocalTime` settings; the validators (`EntryTimeValidation`) refuse an unread
   time with the codes `time.ambiguous` and `time.nonexistent`, and the screens prompt with
   the same rule first (`EnteredTimePrompt`). A save that carries the stored time unchanged is
   not checked again and keeps the record's zone. Incidents send a UTC instant, so their
   screen resolves the prompt before converting; so does the case screen's "Done on" for a
   logged activity and a finished task (`DateTimeLocalInputHelper.TryReadEntry`). Readers go through `RecordTimes`, which reads
   a row the backfill has not reached in the agency's zone, the one fallback left until step
   5. The "not in the future" checks, the filing clock, the map cut-off and the list sorts
   compare UTC instants; the list date filters stay on each record's own calendar. Each
   screen labels a stored time with its own zone, and the filing packet prints the arrest and
   offense times with theirs and every other time (generated, filed, narratives, activities,
   the disclosure statement) with the abbreviation in force at that instant. Packets already
   stored when this changed keep the text they were filed with. The create screens take a date and time (default now) or "time
   unknown", which is now set only explicitly; the Texas citation prints a blank time for it.
   Deleted: `CaseClock.ArrestTimeToUtc` and `AgencyLocalToUtc`, the map's
   `SinceAgencyLocal`, `IAgencyWallClock.NowIn`, `DateTimeLocalInputHelper.TryParseUtcFromLocal`.
5. **Next.** **Drop the old columns** one release later, after a deploy snapshot exists with the
   backfill done. On SQLite, EF rebuilds the table to drop a column. Test it against a
   copy of the production volume first (see the `production-operations` skill).
6. **Dropped** (question 7: leave old demo data). **Pre-#95 incidents** (inconsistency 8): optionally, a one-off correction of
   `OccurredOn` for incidents created before 2026-11-02 04:00 UTC. It applies only if
   question 7 says to.

Tests: `AgencyLocalTime` gets domain tests at both DST transitions in Central and at a zone
with no DST (`America/Phoenix`). Integration tests on in-memory SQLite cover the backfill's
idempotence, a deadline across the fall-back night, and a `TimeZoneId` change that leaves
old records unchanged.

## Decisions (#196)

The owner answered every question below on #196:

1. Option A: a UTC instant plus the offset at entry for past events; wall-clock time plus
   the zone for future appointments (court dates).
2. A record keeps the zone it was entered in; a later `TimeZoneId` change affects new
   records only.
3. Ambiguous and nonexistent local times default to `Ask` and `Reject`, configurable per
   agency.
4. The arrest and citation create screens require a time, defaulting to now, with an
   explicit "time unknown" choice instead of midnight.
5. 24-hour display by default, as a per-agency `TimeDisplayFormat` setting.
6. The Texas citation prints no zone.
7. Old demo data is left as it is; step 6 is dropped.
8. IANA zone ids only; a Windows id is converted when the setting is saved.
9. Step 1 first.

Also: the agency zone is read on every save, with no cache, and the clock services are
registered in `AddInfrastructure` as well as `AddApplication` (with `TryAdd`).

**A re-entered time takes the agency's current zone** (found in review after step 3). Until
step 4, the entry screens show and label a record's time in the agency's **current** zone,
and `CaseClock.ArrestTimeToUtc` and `CaseFilingClock` read the old wall-clock columns in that
zone too. So on every write, `RecordTimeZone.ForWrite` decides which zone the time is read in:

- **The time was entered or changed** on this save: it was typed in the zone the screen
  showed, the agency's current one. It is read in that zone, and the record's `TimeZoneId`
  and offset are set to it, because the time was entered now. This applies to the arrest
  time, the citation issue time and the incident's Occurred On. For an incident the UTC
  instant was already converted in the current zone, so only the zone and offset follow. If
  no agency zone is available, the record's zone and instant are cleared and the backfill
  reads the time in the agency's zone on the next start.
- **The time did not change** (a save that edits other fields): the record keeps its stored
  zone and offset, as decision 2 says.

Either way the old and new columns name the same instant at every write. Without this rule,
editing an old arrest after a `TimeZoneId` change read the new wall-clock time in the
arrest's old zone, so `ArrestedAtUtc` was an hour or more away from the instant the filing
deadline used. The citation's `CourtAppearanceTimeZoneId` keeps the zone it was first given.

A record whose stored zone the host does not recognise is read in the agency's zone (the
default zone only when no agency zone is given), not in `America/Chicago`. The record keeps
the id it has, and `RecordTimeZoneLogging` logs a warning.

`TimeDisplayFormat` is done: `24h` (default) or `12h`, through `IAgencyClock.TimePattern` and
`DateTimePattern` on screen and in prints, the filing packet, and the daylight-saving prompts. It does not change
the Texas citation's AM and PM boxes or the browser's date-and-time entry boxes. Still to do: step 5. Done in
step 4: the readers, the `Ask` and `Reject` prompts with their settings, "time unknown" on
the create screens, and the settings page's warning that a zone change applies to new records
only.

## Questions for the owner

1. **Convention.** Adopt option A (a UTC instant plus offset and zone for past events, and
   wall-clock plus zone for future appointments)? Or B or C?
2. **Zone per record.** Should each record keep the zone it was entered in, so a later
   `TimeZoneId` change affects new records only? The alternative is that every record
   follows the agency's current zone, as incidents do today.
3. **Ambiguous and nonexistent times.** Are `Ask` and `Reject` the right defaults? Should
   agencies be allowed to change them at all?
4. **Time on create.** Should the arrest and citation create screens require a time
   (`datetime-local`, defaulting to now), with an explicit "time unknown" choice in place
   of midnight?
5. **24-hour or 12-hour by default**, and should it be a per-agency setting?
6. **The Texas citation.** Should the printed citation show the zone? If so, where on the
   form?
7. **Old demo data.** Should incidents entered before 2026-11-02 be shifted to correct the
   pre-#95 server-zone bug, or left as they are? Or should the demo database be reseeded
   instead?
8. **Windows zone ids.** Should `TimeZoneId` accept IANA ids only, with existing Windows
   values converted on save?
9. **Order of work.** Ship step 1 (the bug fixes and labels) now, ahead of the decision on
   the rest?
