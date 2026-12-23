# When it happened

Post-MVP queue item 2 (`/channel_private/post-mvp-queue.md` in project memory): the Records Administrator review's H2
and the Patrol review's P4. An incident kept one time, `OccurredOn`. A burglary found at opening happened at some point
overnight, and the report has to say from when to when; and every report has to say when the agency was told, which
NIBRS DE 3 reports (with Report Date Indicator R) when the occurrence date is not known, and which the open records and
crime analysis work reads as the report date.

Two PRs. PR 1 ("As built: PR 1") adds the times to the incident, the API, the create and edit screens, NIBRS DE 3 and
the demo. PR 2 ("As built: PR 2") shows them where a report is read: the print, the release copy, the filing packet,
the incident list's export, search and the reports.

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

Every reader shows a time in the incident's own zone, with its stored offset (#134), as the print already showed the start.

- **Print.** The front page's "Occurred" row gives "start to end" when an end was entered (each with its zone label,
  `ReportPrinter.OccurredSpan`), and a new "Reported on" row follows it (`ReportPrinter.ReportedOn`); either says
  "Not recorded" when empty.
- **Release copy.** `incident.occurred` gives the same span, and a new basic-information element `incident.reported-on`
  ("Reported on") follows it (the 1.19 spec's element catalog). Both are included in a basic copy from the start. A
  copy started before the deploy has no decision on the new element, so it cannot be issued until the clerk includes or
  withholds it ("release.undecided"): nothing is released that nobody decided.
- **Filing packet.** `FilingPacketOffense` keeps `OccurredOn` as the start and gains `OccurredTo` and `ReportedOn`
  (optional, so a stored packet from before still reads); the PDF's "Occurred" row gives the span and a "Reported on" row
  follows when there is a report time. A disclosure is rendered again from its stored packet at each download, so one
  stored before this keeps its PDF as it was, with no "Reported on" row. The OpenAPI snapshot gains the two fields.
- **Export.** The incident list's export gains "Occurred from", "Occurred to" and "Reported on" columns after "Status",
  each as "2026-12-13 02:47" in the incident's own zone, empty when not recorded. The cells carry no zone label, so a
  spreadsheet reads them as dates and times; the print and the packet label each time. Its "Created" column stays the
  UTC date, which the list's created filter matches (the 1.7 spec), so beside an evening report time it can read a day
  later. The screen's list keeps its columns.
- **Search.** The date the search gives an incident is the day it occurred in its own zone, else the day it was reported.
  It was the UTC date, so an evening incident showed the next day.
- **Reports.** An incident with no occurred time counts on the day it was reported, in its zone, before the day it was
  entered (`ReportFactBuilder`, 1.21 D3). It is still "date estimated" with no hour, and the reports' note on such
  records says "dated by when it was reported, else entered" (the standard reports, their exports and prints, and the
  screen), as does each incident measure's "How this is counted" and the analytics map's list ("reported or entered"). `ReportFactBuilder.Version` is 4, so
  every agency's facts rebuild once after the deploy. Old reports have no Reported on and count as before. The public
  tables' check for drafts that would count in a period reads the same date (`PublicPeriods`).
- **Wording.** The offense picker's hint and its two charge warnings said "the occurred-on date", a label the screen no
  longer shows; they say "the date it occurred" (PR 1's last commit, found in the demo check).

## Not in either PR

- A "time of day unknown" flag for incidents (1.2 Open questions, 1): an exact local midnight is still reported to
  NIBRS as an unknown hour.
- Reported on for old reports (no backfill, decision 2).
- The juvenile restriction still dates an incident with no occurred time by its creation, not its report time
  (`RecordRestrictionStamper`). The two are minutes apart for a report started when the call came in. Moving it is an
  access-control change, so it needs its own PR (queue item 6, juvenile custody, left it alone too).
- The incident list on the screen and the case list still show the start only, and the case search still gives the
  start's UTC date (`CaseReadModel` keeps no offset or zone, so an evening incident's case is a day late there). The
  duplicate check still compares the start.
