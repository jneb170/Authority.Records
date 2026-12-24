# Post-MVP 14 PR 1: Records checks a report after a supervisor approves it

**Spec:** none yet: this PR writes `Documents/specs/records-review.md` (new) from "Decided for the builder", with an "As built" section. Queue item M1; ruled 19 December: an agency setting, off by default
**Base:** `b3d467c2` (24 December 2026)
**Risk, model, effort:** a new permission in the default roles, a list of reports with their visibility rules, one migration → Fable 5.2 `high` (the owner's plan of 24 December); if built after that, Opus 5.6 `xhigh` (access control)
**Review:** up to three rounds: round 1 Opus 5.6 `xhigh`, one round not on Opus; one reads only who sees and does what
**Size:** M, one PR
**Depends on:** nothing unmerged
**Collides with:** `web/src/features/incidents/IncidentScreen.tsx` and `StateBanners.tsx`: 4.13 PR 1 (#974, merged after this packet's base) put an approved review box below the header, and PR 4 lays the page out for reading: build on `master` as it is that day; 1.17 PR 6a (#976): `SettingsCatalog.cs`, `CourtOrderStoreCatalog.cs`, the records snapshot and `v1.json`. The rest: the [index](README.md#post-mvp-items-11-12-14-and-17)

## Scope
Records' own check of an approved incident report, and sending it back to the officer, off until an agency turns it on.

## Owner rulings
The owner answered every question about this item on 24 December: [rulings](../rulings/records-review.md). No question is open.

## What master has
Officer writes, supervisor approves or returns (1.1), an approved report is fixed: a change needs an amendment with a reason, an addition is a supplement with its own approval. Records can amend, fix a NIBRS answer and correct a number. Not built: any step, list or mark for Records' own check after approval, and any way back to the officer that keeps the report approved.

## Decided for the builder
1. **Setting `RecordsReviewFrom`:** a date, empty by default, which is off. Reports approved from that day (in the agency's zone) are listed; switching it on fills in today, and a day before today is refused: older reports are never listed. Switched off and on again, it starts from that day. A date held as `ReportPeriodAnchorDate` is. Agency layer. With approval of incident reports off (`ReportApprovalRequired`), nothing is ever approved, so nothing is listed: the setting says so.
2. **A row beside the report, never a state of it.** `IncidentRecordsCheck`: incident, outcome (`Checked`, `SentBack`, `Answered`), by, at, note, and *basis*: how far the report's changes went when the person looked. Rows are added, never changed. The report's review state, lock, version, amendments and contributors do not move; the save-time freeze exempts this type by name.
3. **The list is worked out, not stored.** A report is due when it is approved, open or closed (not a draft, archived, void or deleted), approved since the date, and its latest change is newer than the basis of its last row. A change is: an approval; a supplement approved, or, where supplements need no approval, added or its text changed later (the narrative's own last change); a change saved in an amendment. **Not "an amendment that ended":** `EndedAtUtc` stays null when a lock lapses and nobody takes the report again, and the same person may go on in that amendment days later. So `IncidentAmendment` gets a nullable `LastChangedAtUtc`, set by `NoteAmendmentChange` at every change (where null, `EndedAtUtc`, else `FirstChangedAtUtc`). While somebody holds a live lock under an amendment the report is not listed and cannot be checked. So a supplement next month brings the report back, and the page says what is new since the last check.
4. **"Records checked"** needs no note. The screen sends the basis it showed; if something newer is on the report, the save is refused with `records-review.changed` and the page is read again.
5. **"Send back for a correction"** needs a note (2,000). The report stays approved. It leaves Records' list, stands in "With the officer" there, and shows on the Home page of its reporting officer, its creator and whoever submitted it (the people `ReturnedReports` names), with the note. It comes back to Records by itself when a change of decision 3 is made, or when the officer answers "Nothing to change" or "Fixed" with a few words. A closed report is fixed by a supplement or a reopening, as today: the page says which. Records may take a request back by checking the report.
6. **Records can still fix it themselves,** as today, by an amendment. The change brings the report back to the list, and the same person may then check it.
7. **Who may check:** `incident.records-check` (new), over the report's scope. Not one of the report's writers or the submitter of its approved version, and not the person who approved it, unless the agency allows self-approval (`ReportApprovalModes.SelfApproval`), where a small agency has nobody else. An amendment after approval does not make its writer a writer in this sense (decision 6).
8. **Nothing waits for it:** not state reporting, a public copy, a filing, closing or archiving. Where Records prepares those, the report carries a plain mark, "Not yet checked by Records", or "Sent back 3 Jan, with the officer". Shown only while the setting is on, and only on the incident page, the NIBRS queue and the page that prepares a release copy; never on a print or copy.
9. **Two lists:** on Home for whoever holds the permission, oldest approval first, ten rows and a link; and a page, `/app/incidents/records-check`, with "To check" and "With the officer", by unit, officer and age. Counts are of what this person may see.
10. Incident reports only. Arrests and citations: not here.

## Permissions and audit
- `incident.records-check`: "Check approved reports for Records, or send them back". Default: Records and Records Supervisor (`RecordsWork`); Admin does not get it by default. In an agency that edited one of those roles it waits as a pending default (`PendingDefaults`), as every new permission does. It does not open a report: reading is `incident.read`, visibility and restrictions as always.
- The officer's answer needs `incident.write` over the report and to be one of the three people named above.
- Check, send back and answer are `[Audited(AuditKind.Change)]`, naming the incident; the lists are searches whose items implement `IAuditSubject`; the note is `[AuditRedact(AuditMask.FreeText)]`.

## Must hold
- **Hidden and restricted reports:** each list goes through `WhereVisibleTo` and `WhereInScope` for its permission, as `GetReopenRequestsAwaitingDecisionHandler` does. A report the officer may no longer see leaves their Home without a word.
- **Protected names:** the note is shown through `ScreenPseudonyms`, as review comments are, and a save by someone shown the text with a detail replaced is handled as a review comment's is.
- **Sealing and expunction:** a row in `CourtOrderStoreCatalog` as `IncidentReviews` has: part of the incident, its note a free text the review reads. A sealed report is on nobody's list but as `WhereVisibleTo` allows.
- **NIBRS:** no reading or writing of its facts; a check never clears or raises a finding.
- Off means off: no list, no mark, no button, no route result but `404` for the page; rows made while it was on are kept.

## Read first
- `Modules.Records.Application/Incidents/Review/Queries/ReopenRequestQueue.cs:14-101` (`ReopenRequestQueueItemDto`, `GetReopenRequestsAwaitingDecisionHandler`): the closest model.
- `Modules.Records.Application/Incidents/Review/Queries/ReviewQueues.cs:160-225` (`GetReportsReturnedToMeHandler`, `ReturnedReports`).
- `Modules.Records.Domain/Entities/Incident.Review.cs:12-160` (`ApprovedAtUtc`, `WritersOf`, `ApproveReport`); `Modules.Records.Domain/Entities/Incident.Amendment.cs:18-70` (`Amendments`, `StartAmendment`); `Modules.Records.Domain/Entities/IncidentAmendment.cs:9-48` (`FirstChangedAtUtc`, `EndedAtUtc`); `Modules.Records.Domain/Entities/NarrativeLink.SupplementReview.cs:10-40` (`ApprovedAtUtc`, `SupplementReviews`).
- `Modules.Records.Application/Incidents/Review/IncidentReviewSupport.cs:41-99` (`GetContributorsAsync`, `GetAllContributorsAsync`).
- `Shared.Infrastructure/Persistence/IncidentReviewFreeze.cs:40-60` (`InvolvementLink`, `NarrativeLink`) and `Infrastructure.IntegrationTests/Review/ReviewFreezeCoverageTests.cs`.
- `Modules.Records.Application/Abstractions/RolePermissions.cs:122-150` (`RecordsWork`); `Modules.Records.Application/Roles/PendingDefaults.cs:17-70` (`PendingDefaults`, `Read`).
- `Modules.Records.Application/Configurations/Settings/SettingsCatalog.cs:616-690` (`ReportApprovalRequired`, `ReportAmendmentMode`) and `:2352-2368` (`ReportPeriodAnchorDate`).
- `web/src/features/home/HomeScreen.tsx:254-420` (`ReviewQueues`); `web/src/features/incidents/review/ReviewSlot.tsx:95-200` (`reviewSteps`, `ReviewSlot`).
- Area map [audit and access](../area-maps/audit-access.md).

## Files
**Create**
- `Modules.Records.Domain/Entities/IncidentRecordsCheck.cs` (new); `Modules.Records.Application/Incidents/RecordsChecks/` (new): the three commands, the two lists, the state on one report, and one place that says when a report is due, used by all of them; `Shared.Infrastructure/Persistence/Configurations/IncidentRecordsCheckConfiguration.cs` (new), with an index for the list
- `web/src/features/incidents/review/RecordsCheck.tsx` (new), `web/src/features/incidents/RecordsCheckScreen.tsx` (new)

**Change**
- `Permissions.cs`, `PermissionCatalog.cs`, `RolePermissions.cs`, `RequestRolesBaseline.tsv`; `ConfigurationKeys.cs`, `SettingsCatalog.cs`; `IApplicationDbContext`, `AppDbContext`; the freeze's exemption; `CourtOrderStoreCatalog.cs`
- `Modules.Records.UI/Api/IncidentApiEndpoints.cs` (beside `/reviews/awaiting`), `ApiContracts.cs`, the snapshots
- `HomeScreen.tsx`, `IncidentScreen.tsx`, the incidents' routes, the navigation entry (then `npm run menu` in `web/`), the mark on the NIBRS queue and the release copy page

## Tests
- `Infrastructure.IntegrationTests/Review/IncidentRecordsCheckFlowTests.cs` (new): each way a report becomes due, once each, and does not (approved the day before; draft; void; amendment that changed nothing); an amendment whose lock lapsed with the page closed, and one continued after a check; checked, then a supplement; sent back, then an amendment, a supplement, an answer; a change between reading and checking; writer, submitter, approver, self-approval agency; Records amends and then checks; the setting off, on, off and on again, a past day refused; approval turned off.
- The same list for: another agency, a unit scope, a restricted report, a sealed one, a report with a pseudonym in the note.
- The report's version, review state and lock are the same before and after all three commands. A submission file and a release copy are the same with and without a check.
- Migration, freeze coverage, court order catalog, role baseline and pending default suites; `Modules.Records.UI.Tests/Api/IncidentReviewApiTests.cs`; `web/e2e/incident-review.spec.ts`, `web/e2e/home.spec.ts`; entries in `scripts/demo-browser/a11y.js`.
- The list with 100,000 approved reports answers in under half a second on PostgreSQL (`EXPLAIN` in the PR).

## Migration
One records migration: `IncidentRecordsChecks`, and `LastChangedAtUtc` (nullable) on `IncidentAmendments`. No row for old reports. The demo keeps the setting off.

## Not in this PR
"Records work" on Home (queue item S1) waits for this and item 15. Checking arrests, citations or attachments. Measuring people by corrections.

## Also update
`Documents/specs/1.1-report-approval.md` (one pointer), the audit and access area map, the Help page's records guide if it exists; strike item 14; this packet and its index row go.
