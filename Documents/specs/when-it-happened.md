# When it happened

Post-MVP queue item 2 (`/channel_private/post-mvp-queue.md` in project memory): the Records Administrator review's H2
and the Patrol review's P4. An incident kept one time, `OccurredOn`. A burglary found at opening happened at some point
overnight, and the report has to say from when to when; and every report has to say when the agency was told, which
NIBRS DE 3 reports (with Report Date Indicator R) when the occurrence date is not known, and which the open records and
crime analysis work reads as the report date.

Two PRs. PR 1 ("As built: PR 1") adds the times to the incident, the API, the create and edit screens, NIBRS DE 3 and
the demo. PR 2 ("As built: PR 2") shows them where a report is read: the print, the release copy, the filing packet,
the incident list, the exports, search and the reports.

## Decisions

The owner was asked four questions on 19 December 2026 (about 8:35 AM CST); with no answer in fifteen minutes the
recommendations stand under the project's rule, and the owner can change them:

1. **Names.** "Occurred on" becomes **Occurred from**; **Occurred to** and **Reported on** are added beside it, in that
   order, in the "When and where" card. The stored `OccurredOn` stays the start (no rename in the database or the API),
   so every reader of it, NIBRS DE 3 among them, keeps reading the start.
2. **Old reports.** No backfill: a report from before this has no Reported on until someone enters one. NIBRS and the due
   counts read its creation date as before.
3. **Impossible combinations are refused**, on the server and on the screen, in the same words: an end without a start,
   an end before the start, a report time before the start, and an end or a report time in the future. A report taken
   while the incident was still going on is allowed (the end may be after the report time), and all three may be the
   same minute. A consequence: a report's Reported on starts as the minute the report is started, so its Occurred from
   cannot be later than that.
4. **Split.** PR 1 as above; PR 2 the readers. A "time of day unknown" flag for incidents (1.2 Open questions, 1) is a
   follow-up, not in either PR.

## As built: PR 1

- **Incident.** `Incident.OccurredToUtc` and `Incident.ReportedOnUtc` (UTC instants), each with its #134 offset column
  (`OccurredToOffsetMinutes`, `ReportedOnOffsetMinutes`), in the zone the incident keeps (`TimeZoneId`). The order is
  `Incident.EnsureTimesInOrder` (domain), checked on every `UpdateDetails` and compared to the minute, as the times are
  entered (so a start sent with seconds in the minute a report was started is not after it): `incident.occurred-to.needs-start`,
  `incident.occurred-to.before-start`, `incident.reported-on.before-start` (a `DomainException`, 422 over HTTP). So a save
  that leaves the two out but moves Occurred from past a stored end or report time, or clears the start of a span, is
  refused rather than leaving them out of order.
- **Offsets.** Every time's offset is taken in the zone the incident keeps, on every save. The zone moves only when
  Occurred from is entered or changed, as before (`RecordTimeZone.ForWrite`: it was typed on a screen showing the
  agency's current zone); a save that enters only the end or the report time, or nothing, leaves Occurred from's offset,
  which NIBRS DE 3 and the juvenile restriction read, as it was. The #134 backfill (`RecordTimeBackfill`) fills only the
  occurrence's offset; a reader of the new times with no offset converts in the agency's zone (`RecordTimes.Incident`),
  as for any time stored before #134.
- **Create.** `CreateIncidentCommand.ReportedOn` (the API's `CreateIncidentRequest.reportedOn`, not in the future):
  left out, `CreateIncidentHandler` takes the minute the report is created. `IncidentFactory` stores it through
  `CreateIncidentRequest.ReportedOnUtc` with its offset, and `IncidentCreatedDomainEvent` carries it for the create's
  audit row.
- **Save.** `SaveIncidentPageCommand.When` (`IncidentWhen(OccurredTo, ReportedOn)`; the API's `UpdateIncidentRequest.when`,
  `IncidentWhenRequest`). Left out (null), both stay as they are, as a client written before them expects (the officers'
  precedent); given, both are replaced and either left out of it is cleared. `SaveIncidentPageCommandValidator` refuses
  the order and the future as 400 validation errors naming `When.OccurredTo` and `When.ReportedOn` (the rules shared in
  `Incidents/IncidentTimeRules.cs`); `CreateIncidentCommandValidator` refuses a future `ReportedOn`. Both read the
  clock through `TimeProvider`.
- **Read.** `IncidentDto` (and the read model, `IncidentReadModel`, copied in `Refresh`) carries `occurredTo`,
  `occurredToOffsetMinutes`, `reportedOn` and `reportedOnOffsetMinutes`. Migration `IncidentWhenItHappened` adds the
  eight nullable columns to `Incidents` and `IncidentReadModels`; nothing is dropped or renamed, so the previous image runs.
- **NIBRS DE 3.** With no Occurred from, DE 3 is the date of Reported on in the zone it was entered in, with Report Date
  Indicator R (`IncidentNibrsSupport.ReportDate`, read by `IncidentNibrsContext`); a report with neither falls back to
  its creation date as before. The submission's window (`NibrsDueReports.DatedBetween`, `DatedBefore`) reads
  `OccurredOn ?? ReportedOnUtc ?? CreatedAt` to match, and so does the arrestee loader's date of a linked incident
  (`NibrsArresteeLoader`, which picks the counted incident). Changing Reported on raises the same
  `IncidentDetailsUpdatedDomainEvent`, so `NibrsReportTracker` re-checks an accepted report as for any detail change.
- **Audit.** The event carries the two new times and their offsets (`OccurredToUtc`, `ReportedOnUtc`, ...), so the
  save's change row shows them as it shows `OccurredOn`; older payloads read them as null.
- **Screens.** `web/src/features/incidents/WhenFields.tsx` draws the three times, one under the other in the "When and
  where" card of Start a report and of the editor, each with the zone as its description, an (i) help in edit mode, and
  its own "that time happens twice" choice when the agency asks. Start a report fills Reported on with the minute it
  opened, and which of a repeated hour it is (`nowValues`); it sends Reported on with the POST only when the officer
  changed it (untouched, the server takes the minute it creates the report by its own clock, so a device clock ahead of
  the server's is not refused), and the span with the follow-up save (`createIncident.ts`); the editor
  sends untouched times back exactly as stored (`toUpdateRequest`). The form's checks (`incidentFormSchema`) mirror the
  server's order and future rules in its words (`timeOrderMessages`), the future with five minutes for a device clock
  behind the server's (a stored Reported on is the server's minute); the error summary and the server's field names
  map through `whenLabels` and `whenServerFields`. A partly saved create hands the span to the editor (`handover.ts`).
- **Demo.** Seeded incidents get a Reported on twenty minutes after they occurred; the burglary at Walgreens
  (26-004512) occurred from 02:47 to 02:58 and was reported at 06:40, on its seeded day (`DemoDataset.SeedTimes`).
  The release demo's incident is reported an hour after it occurred (`DemoRelease`).
- **Not changed in PR 1.** The juvenile restriction still reads Occurred from, else the creation date
  (`RecordRestrictionStamper`); readiness still asks only for Occurred from (queue item 10, offense-aware readiness);
  report facts read the creation date when the occurrence is unknown until PR 2.

## As built: PR 2

Not built yet.

## Not in either PR

- A "time of day unknown" flag for incidents (1.2 Open questions, 1): an exact local midnight is still reported to
  NIBRS as an unknown hour.
- Reported on for old reports (no backfill, decision 2).
