# Area map: NIBRS and state submission

**Checked at `ce2a4124985e5a91ec6c539dc26cb1a29dcab386` (1.15 PR 4b, 9 December 2026).** Line numbers drift; member names do not: `grep -n '<member>' <file>` and read about 60 lines from there. Update the ranges here in the PR that moves a member by more than a screen.

## What it covers

Roadmap 1.2 (segments, check, report status; done), 1.10N (Property Segment, Texas drug seizure; its two screen PRs not built) and 1.15 (the monthly file: writer, `NibrsSubmission` aggregate, the month's preparation in the background, the commands to ask for and discard one with the queries that read it, and its download, sent, withdrawn and outcomes by hand (PR 5b) built; the response reader (PR 5c) and the HTTP API (PR 6) to come). Specifications, by heading: `Documents/specs/1.2-nibrs-completion.md`, `Documents/specs/1.10N-nibrs-property-segment.md`, `Documents/specs/1.15-nibrs-submission.md`. Reporting rules: the `nibrs-ucr-reporting` skill.

Flow: record data → `NibrsCheckContext` → `NibrsIncidentCheck.Run` (findings) and `NibrsIncidentReport.Build` (projection) → `NibrsReportFingerprint.Of` → `NibrsReportState` (what the state accepted, kept current by `NibrsReportTracker`) → `INibrsSubmissionWriter` (file lines) → `NibrsSubmission` (a month's batch). The domain part is pure: no database, clock or setting.

## Key types

Under `Modules.Records.Domain/Common/Nibrs/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `NibrsIncidentReport.cs` | 13-36 | `ProjectionVersion` (24) | The version; its comment says when to raise it. |
| `NibrsIncidentReport.cs` | 263-404 | `NibrsIncidentReport`, `WhyNotReported` (290), `Build` (315) | Group A: when an incident is a report; the build (Texas segments only in the branch at 381). Segment records 38-262; Group B 471-525. |
| `NibrsReportFingerprint.cs` | 17-113 | `Of` (39), `Segments` (56), `ChangedSegments` (69), `SegmentOrder` (87) | One SHA-256 over every group's canonical text, as `v<version>:<hex>`; `ChangedSegments` compares the groups' texts. |
| `NibrsReportFingerprint.cs` | 277-398 | `Canonical` (277), `NibrsReportJson`, `TryRead` (357) | Canonical writer; the stored JSON. |
| `NibrsCheckContext.cs` | 20-96 | `NibrsCheckContext`, `Property` (50) | The one input. `Property` null: not loaded, no Property Segment. |
| `NibrsSegments.cs` | 10-84 | `All` (32), `WriterRules` (42), `OfRule` (53), `IsAboutArrestee` (57), `IsAboutProperty` (60), `OfLevel` (66) | What a rule or writer refusal is about: the rule catalogue's segment names and `Report`; the writers' rules the catalogue does not list; by level, unless a field says otherwise (Texas Segment 8's drug part, Segment 9's arrest numbers). |
| `NibrsRules.cs` | 30-60 | `NibrsRule`, `All` (56) | Rule catalogue: number, severity, segment, source (`Get`, 279, throws on an unlisted number). |
| `NibrsIncidentCheck.cs` | 12-157 | `NibrsFinding`, `Run` (111) | Entry and order; `texas` (117) switches the DPS rules (the property ones test the state themselves, 944 of the property file). Segments 1, 2, 4, 5 at 158-640; 6 in `NibrsIncidentCheck.Arrestees.cs`; a Group B report's own check is `NibrsArrestCheck.Run`. |
| `NibrsIncidentCheck.Property.cs` | 123-1014 | `CheckProperty`, `CheckPropertyWarnings` (545), `CheckPropertyRms` (714), `CheckPropertyTexas` (941) | Segment 3: errors, warnings, RMS checks, DPS edits. |
| `NibrsIncidentCheck.Texas.cs` | 19-269 | `CheckTexasSegments`, `CheckTexasFamilyViolence` (99), `CheckTexasSexualAssault` (128) | DPS rules; Segments 8, 9. |
| `NibrsApprehensions.cs` | 154-272 | `Group` (162), `Classify` (180), `ArresteesOn` (253) | A person's arrests and citations of one day as one apprehension: Group A arrestee or Group B. |
| `NibrsPropertySegments.cs` | 12-170 | `Build` (49), `DerivesNone` (121), `TexasDrugOverflow` (151) | Property entries to segments; drugs in `NibrsPropertyDrugs`. |
| `NibrsCodes.cs`, `TexasNibrsCodes.cs` | The code tables. |

Under `Modules.Records.Domain/Common/Nibrs/Submission/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `NibrsSubmissionWriter.cs` | 10-61 | `NibrsSubmissionFormat`, `INibrsSubmissionWriter` (24), `For` (56) | `For(StateProfile)` picks the writer from the state's format. |
| `NibrsSubmissionWriter.cs` | 123-289 | `NibrsAcceptedReport` (140), `NibrsFileEntry` (158), `NibrsWriteRefusal` (219), `NibrsSubmissionFile` (262) | Entry per report, refusal with its segment and rule, the file. |
| `FbiFlatFileWriter.cs` | 29-161 | `Write`, `WriteZeroReport` (66), `WriteFile` (78) | One report; the whole file (order, one entry per number, line ranges). |
| `FbiFlatFileWriter.cs` | 163-553 | `WriteIncident` (198), `PropertyLine` (339), `WriteGroupB` (405), `WriteDelete` (436), `CheckNumber` (524) | Levels 1 to 7 and the delete. |
| `TexasDpsFlatFileWriter.cs` | 11-173 | `WriteStateSegments` (17), `SetDrugSeizure` (53), `WriteSegment9Lines` (120) | Texas Levels 8 and 9 over the FBI writer. |
| `NibrsSegmentLayouts.cs`, `NibrsFileReadings.cs` | One position table per level; the readings the sources leave open, one constant each. |

Under `Modules.Records.Domain/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `Entities/Incident.Nibrs.cs` | 36-540 | `AddOffense`, `SetOffensePropertyLoss` (99), `MoveNibrsNameLinks` (347), `EnsureSegmentVersion` (533) | Owned segments; saves raise `IncidentNibrsSegmentChangedDomainEvent`. DE 2A, 4, 5: `Incident.NibrsAdministrative.cs`. |
| `Entities/NibrsReportState.cs` | 17-370 | `RecordAcceptance` (104), `RecordDeletion` (245), `ApplyCurrent` (294), `WithoutArresteeDetail` (348) | One agency-owned row per accepted report; writes only itself. |
| `Entities/NibrsSubmission.cs` | 26-616 | `IncludedReports` (74), `AddItem` (179), `MarkPrepared` (216), `RecordSent` (314), `RecordOutcome` (458), `EnsureLinesFit` (562) | A month's batch, with the clerk's additions kept (1.15 PR 4b); transitions in the comment at 11-25. |
| `Entities/NibrsSubmission.cs` | 620-938 | `NibrsSubmissionItem`, `Held` (644), `HeldRules` (646), `NibrsSubmissionEntry` (912) | An item: written with lines, or held with reasons and no line. |
| `Common/AgencyStates.cs` | 51-100 | `StateProfile`, `HasTexasNibrsAddendum` (85), `NibrsSubmissionFormat` (91), `DefaultNibrsDrugPriority` (99) | The state switch. Settings: `NibrsSettings`, keys in `ConfigurationKeys` (`Modules.Records.Domain/Common/ConfigurationKeys.cs`, the `Nibrs` ones), declared in `SettingsCatalog`. |

Under `Modules.Records.Application/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `Incidents/Nibrs/IncidentNibrsContext.cs` | 10-53 | `BuildAsync` (12) | Builds the context; property through `IncidentNibrsProperty`. |
| `Configurations/AgencyNibrsSettings.cs` | 13-66 | `AgencyNibrsSettings`, `GetAsync` (41) | Every setting the projection reads. |
| `Incidents/Nibrs/Commands/IncidentTexasCommands.cs` | 18-42 | `TexasNibrsAvailability`, `EnsureAsync` (26) | **The Texas server gate**, called by every Texas handler (61, 150, 241, 254, 266). |
| `Incidents/Nibrs/Queries/GetIncidentNibrsQuery.cs` | 185-410 | `GetIncidentNibrsHandler`, `Redact` (278), `HasTexasNibrsAddendum` (328), `OpensProperty` (353) | The view, gated per reader and per state (the three calls at those lines). |
| `Nibrs/Reports/NibrsReportTracker.cs` | 51-388 | `NibrsReportTracker`, `SettingsEveryReportFollows` (198), `SettingAsync` (223), `TrackAsync` (239), `AffectedAsync` (330) | Event to report rows; a setting change queues the agency (`NibrsRecheckQueue`). Comment 16-50: idempotent, agency-pinned, another agency's share left to the outbox. |
| `Nibrs/Reports/NibrsReportSources.cs` | 17-158 | `ForIncidentAsync` (36), `CurrentAsync` (75), `NibrsReportDisclosure` (154) | A report built as the agency's; what one reader is told. |
| `Nibrs/Reports/NibrsReportCommands.cs` | 33-350 | `RecordNibrsAcceptanceCommand`, `EnsureNotPendingAtStateAsync` (246), `OpensProperty` (267), `LoadReadableSourceAsync` (283) | Acceptance against the fingerprint shown; deletion; both refused while the report waits at the state, or any while a submission is being prepared (D16, `nibrs.report.pending-at-state`). |
| `Nibrs/Reports/RecheckNibrsReportsCommand.cs` | 33-146 | `RecheckNibrsReportsCommand`, `NibrsReportRecheck` (71), `ApplyAsync` (94) | **The agency re-check**: rebuilds accepted reports, 50 a page. |
| `Nibrs/Reports/NibrsRecheckQueue.cs` | 16-171 | `NibrsRecheckQueueEntry`, `NibrsRecheckRetry` (56), `NibrsRecheckQueueWork` (94), `RunAsync` (100), `MarkFailedAsync` (129) | **The queued re-check** (1.15 PR 5a): an agency's row; one pass for it (rows read before the settings, exactly those deleted; kept, counted and delayed while a report can't be rebuilt). Worked by `Shared.Infrastructure/Nibrs/NibrsRecheckWorker.cs:38-213`. |
| `Nibrs/Reports/GetNibrsWorkQueueQuery.cs` | 26-101 | `GetNibrsWorkQueueQuery`, `GetAuditSubject` (46) | The queue: `WhereVisibleTo` and the `nibrs.report` scope. |
| `Nibrs/Arrestees/NibrsArresteeLoader.cs` | 62-300 | `ForIncidentAsync` (65), `ForRecordAsync` (85), `ForWindowAsync` (99), `ClassifyAsync` (154) | Apprehensions loaded and classified inside one agency; `ForWindowAsync` every one of a date window, classified without the number checks (1.15 D3 (b)). |
| `Nibrs/Submissions/NibrsSubmissionPreparation.cs` | 77-767 | `RunAsync` (82), `Run` (238), `FindDueAsync` (250), `ArrestAwaitsApprovalAsync` (424), `Decide` (451), `WriteAsync` (568), `NibrsHoldReasons` (736) | **A month's build** (1.15 PR 4a): D19 re-check, what is due, each report built and held (an arrest awaiting review, 4b), the file, one save. System mode, pinned to the agency; the clerk's additions read from the row. |
| `Nibrs/Submissions/NibrsDueReports.cs` | 17-306 | `NibrsDueWindow` (17), `ReportableIncidents` (53), `LatestSentItemsAsync` (144), `ZeroReportConflictAtStateAsync` (187), `ZeroReportConflictDueAsync` (231) | D3 as queries, shared by the build, the due counts and Prepare; D20 over what the state holds and, before preparing, what is due. |
| `Nibrs/Submissions/NibrsSubmissionFacts.cs` | 9-40 | `CargoTheftLockedAsync` (17), `AwaitingOutcome` (29) | D8's lock; D16's reports at the state awaiting an outcome. |
| `Nibrs/Submissions/GetNibrsDueCountsQuery.cs` | 28-150 | `GetNibrsDueCountsQuery`, `CountGroupBAsync` (105) | Counts before preparing, by query, filtered to the reader as the queue is. |
| `Nibrs/Submissions/NibrsSubmissionCommands.cs` | 31-238 | `PrepareNibrsSubmissionCommand`, `DiscardNibrsSubmissionCommand` (67), `PrepareNibrsSubmissionHandler` (101), `NibrsSubmissionCommandSupport` (227) | **Asking for a month** (1.15 PR 4b, `nibrs.submit`): the month's range, D17's one unsent (a prepared one never downloaded and a failed one of the month discarded in the same save), the zero report refused up front, the clerk's additions kept. |
| `Nibrs/Submissions/NibrsSubmissionQueries.cs` | 24-466 | `GetNibrsSubmissionsQuery`, `GetNibrsSubmissionQuery` (35), `GetNibrsSubmissionItemsQuery` (50), `OpensArresteesAsync` (269), `ItemsShown` (338), `NibrsHeldDetail` (378), `KindOf` (399) | Submissions, one's page and its items (`nibrs.report`): items filtered as report rows are, held rules and reasons about an arrestee or property reduced, a writer refusal by its segment (`NibrsHoldReasons.Refused`, `RefusalSegment` in `NibrsSubmissionPreparation.cs:780-790`). |
| `Nibrs/Submissions/NibrsSubmissionSending.cs` | 28-467 | `GetNibrsSubmissionFileQuery`, `RecordNibrsSubmissionSentCommand` (57), `WithdrawNibrsSubmissionCommand` (73), `RecordNibrsSubmissionOutcomeCommand` (90), `RecordNibrsStateCopyCommand` (110), `NibrsSubmissionSendingSupport` (389), `DrawnFrom` (446) | **Sending and outcomes by hand** (1.15 PR 5b, `nibrs.submit`): the file as stored, an Export naming every source and contributing arrest and citation (D23); sent (the agency's date, not before it was prepared); withdrawn (D16); an outcome by hand (D13) with resolve (D15); the state's copy on a 056 or 759. |
| `Nibrs/Submissions/NibrsSubmissionOutcomes.cs` | 34-255 | `RecordAcceptanceAsync` (42), `RecordReplacementReportAcceptedAsync` (61), `RecordDeletionAsync` (109), `RecordStateCopyAsync` (129), `NibrsReportStateWrite` (252) | **D14 on the report state**, for 5b's outcomes by hand and 5c's responses: the report as the file held it, then the current one applied (system mode); a delete (an accepted one, or a rejected replacement's D half only); a rejected replacement's report half; a copy; idempotent (D16); then `MarkReportStateUpdated`. |
| `Nibrs/Arrestees/NibrsArresteeViews.cs` | 88-172 | `CanOpen` (91), `Redact` (126), `Neutral` (159) | An arrestee the reader may not open: sequence number only. |
| `Abstractions/Permissions.cs` | 197-210 | `NibrsReport` (202), `NibrsSubmit` (210) | `nibrs.submit` is restricted access, agency-wide only. |

Report rows are filtered by `Modules.Records.Application/Common/Extensions/AgencyScopeExtensions.cs:213-246` (`WhereVisibleTo`, `NibrsReportState`).

## Entry points

- **MediatR.** Incident segments: `Modules.Records.Application/Incidents/Nibrs/Commands/` (`incident.write`; clearance `incident.clear`). Arrestees: `ArresteeCommands.cs` and `ArresteeQueries.cs` in `Modules.Records.Application/Nibrs/Arrestees/` (the arrest's or citation's own permissions). Reports: the table above (`nibrs.report`). Submissions: `GetNibrsDueCountsQuery` and the three submission queries (`nibrs.report`), `PrepareNibrsSubmissionCommand` and `DiscardNibrsSubmissionCommand`, and PR 5b's download, sent, withdrawn, outcome by hand and state copy (`nibrs.submit`); loading the state's responses comes with 1.15 PR 5c. Background: `Shared.Infrastructure/Nibrs/NibrsSubmissionWorker.cs:34-200` (`NibrsSubmissionWorker`, `RunOnceAsync`) and `Shared.Infrastructure/Nibrs/NibrsRecheckWorker.cs:38-213` (`NibrsRecheckWorker`, the agency re-check a setting change queues; options `NibrsRecheck`), registered in `Modules.Records.UI/Program.cs` beside `ReportFactsWorker`.
- **HTTP.** `Modules.Records.UI/Api/NibrsApiEndpoints.cs:61-163` (`MapNibrsApi`), `:165-231` (`MapSegments`), `:233-278` (`MapArrestee`), `:457-523` (`WriteAsync`, `SegmentWriteAsync`: writes under the record's lock and version). Routes: `/api/v1/incidents/{id}/nibrs` and below, `/api/v1/arrests/{id}/nibrs`, `/api/v1/citations/{id}/nibrs`, `GET /api/v1/nibrs/code-lists`, `GET /api/v1/nibrs/queue`, `POST /api/v1/nibrs/reports/recheck`. The Texas refusal is a 404 (`Modules.Records.UI/Api/ApiProblems.cs:255-256`).
- **Classic pages.** `IncidentNibrsSection.razor`, `ArrestNibrsSection.razor`, `NibrsReportStatusPanel.razor` and the two Texas panels in `Modules.Records.UI/Components/`; `Modules.Records.UI/Services/IncidentNibrsService.cs` and its neighbours.
- **React.** The work queue `web/src/features/nibrs/` (`/nibrs/queue`); the incident editor's section `web/src/features/incidents/nibrs/`.

## Tests

Under `Modules.Records.Domain.Tests/Nibrs/`:

| File | Covers |
|---|---|
| `NibrsIncidentCheckTests.cs`, `NibrsPropertyCheckTests.cs`, `NibrsTexasCheckTests.cs` | One test per rule number, as the other `*CheckTests.cs` here (enforced for property rules only). |
| `NibrsReportProjectionTests.cs`, `NibrsReportStateTests.cs` | Projection, fingerprint (pinned bytes), acceptance, `ApplyCurrent`. |
| `Submission/FlatFileWriterTests.cs`, `Submission/SubmissionFileTests.cs`, `Submission/NibrsSegmentLayoutsTests.cs`, `Submission/NibrsFileReadingsTests.cs` | The writer per report and per file; positions against the skill's layouts; open readings. |
| `Submission/NibrsSubmissionTests.cs` | Every transition, hold and event of the aggregate. |
| `Submission/WriteRefusalSegmentTests.cs` | Every writer refusal's segment (what it is about), matching the check's catalogue; the Texas fields that are not their level's. |

Under `Infrastructure.IntegrationTests/`:

| File | Covers |
|---|---|
| `Nibrs/NibrsReportStatusFlowTests.cs` | Tracker, queue, acceptance, agencies kept apart, outbox delivery. |
| `Nibrs/NibrsPropertyFlowTests.cs`, `Nibrs/NibrsPropertyDoneTests.cs` | Property loader, tracker on property and settings, the re-check, 1.10N's done test. |
| `Nibrs/NibrsRecheckQueueTests.cs` | The queued re-check (1.15 PR 5a): a setting change queues one row and returns, one agency re-checked and no other, two changes one pass, a row queued after the pass began left, a report that can't be rebuilt keeps the row with a doubling wait, a pass that stops counted failed. |
| `Nibrs/TexasNibrsFlowTests.cs`, `Review/IncidentReviewNibrsFreezeTests.cs`, `Nibrs/NibrsSubmissionPersistenceTests.cs` | The Texas gate; the freeze under review; the submission's tables. |
| `Nibrs/NibrsSubmissionPreparationTests.cs`, `Nibrs/NibrsSubmissionWorkerTests.cs` (over `Nibrs/NibrsSubmissionHarness.cs`), `Postgres/PostgresNibrsSubmissionTests.cs` | A month prepared: what is due, each hold, the listings, D16, D19, the zero report, the due counts; the worker with no user, agencies kept apart, a crash rebuilt; the volume test; two Prepares at once. |
| `Nibrs/NibrsSubmissionSendingTests.cs` | The download as stored and its Export audit (every source and contributing arrest; a restricted one's open row), sent and withdrawn, each outcome by hand on the report state with a change in between (D14), D15, the state copy on a 056, 1.2's manual commands refused while a report waits at the state (D16). |
| `Nibrs/NibrsSubmissionCommandTests.cs` | Prepare and Discard (D17, a failed month, the clerk's additions through a crash, the zero report up front), the queries' visibility and reduction, a Group B report held for its arrest's review. |

Elsewhere: `Modules.Records.Application.Tests/Nibrs/`, `Modules.Records.UI.Tests/Api/NibrsApiTests.cs` (every route), `Modules.Records.UI.Tests/Nibrs/` (classic components).

## Shared files

Several open packets change these; whichever merges second re-applies or regenerates.

- `NibrsApiEndpoints.cs`, `NibrsApiTests.cs`, `GetNibrsCodeListsQuery.cs`, `GetIncidentNibrsQuery.cs`: 1.15 PR 6, 1.13 PR 6.
- `IncidentNibrsPropertyView.cs`, `web/src/features/incidents/nibrs/`, `NibrsReportStatusPanel.razor`: 1.10N PRs 6 and 7, 1.13 PR 6, 1.15 PR 8.
- `Modules.Records.Application/Nibrs/Submissions/NibrsSubmissionFacts.cs`, `Modules.Records.UI/Program.cs` (the workers): 1.15 PRs 4 and 5.
- `Modules.Records.Application/Nibrs/Submissions/NibrsSubmissionOutcomes.cs`, `NibrsSubmissionSending.cs`: 1.15 PR 5c (its response loading records outcomes through the first).
- `web/openapi/v1.json` (regenerate, never hand-merge), `RequestRolesBaseline.tsv`, the records migration snapshot, `CourtOrderStoreCatalog.cs`, `DemoNibrs.cs`, `ARCHITECTURE.md`, the item's specification, the skill's "Applying this in Authority.Records" table.

## Review pack

Read with the saved diff when it touches anything above. Each item names what enforces it.

- [ ] **Every finding has a listed rule and a test named for its number.** A finding resolves its rule in `NibrsIncidentCheck.Add` (unlisted throws); numbers unique and well formed: `NibrsIncidentCheckTests.EveryRuleNumber_IsInTheRuleTable`. A test per number is enforced for property rules only (`NibrsPropertyCheckTests.Every_property_rule_has_tests_named_after_its_number`): check the others by hand.
- [ ] **Texas is gated on the server, through `StateProfile`.** Writes `TexasNibrsAvailability.EnsureAsync`, check `NibrsIncidentCheck.Run`, projection `NibrsIncidentReport.Build`, file `NibrsSubmissionWriters.For`. `TexasNibrsFlowTests.An_agency_outside_texas_is_refused_and_sees_no_texas_data`, `NibrsTexasCheckTests.AnotherState_GetsNoTexasRule`, `FlatFileWriterTests.The_state_profile_chooses_the_format_never_a_check_for_TX`. No `IsTexas` test where the rule is used.
- [ ] **The fingerprint is stable.** The pins: `NibrsReportProjectionTests.The_fingerprint_is_the_same_on_every_build_and_run`, `NibrsReportProjectionTests.The_property_groups_canonical_form_is_pinned`. A changed pinned value changed every accepted report.
- [ ] **Projection versioning.** Changing the canonical form of reports whose content did not change raises `ProjectionVersion`; a pure addition does not. Only the pins above catch a missed raise; after one, `NibrsReportStateTests.A_report_accepted_under_another_projection_version_is_resubmitted_whole`. The PR says to run the re-check after deploy.
- [ ] **Check and projection stay pure.** Nothing under `Modules.Records.Domain/Common/Nibrs/` reads a database, clock or setting; `IncidentNibrsContext.BuildAsync` supplies them.
- [ ] **The tracker is idempotent and agency-pinned.** `NibrsReportStatusFlowTests.The_tracker_on_replay_leaves_the_same_result`, `NibrsReportStatusFlowTests.On_outbox_delivery_another_agencys_arrest_of_the_same_person_is_never_grouped_in`. A new event or setting the projection reads is handled there (`SettingsEveryReportFollows`). Its test pins a hand-kept list (`NibrsPropertyFlowTests.Every_setting_the_projection_reads_but_the_ori_re_checks_the_agencys_reports`), so compare `AgencyNibrsSettings` by hand.
- [ ] **Built as the agency's, shown as the reader's.** The stored status never depends on who asked; the view redacts: `NibrsArresteeViews.Redact`, `NibrsReportState.WithoutArresteeDetail`, `NibrsReportCommandSupport.OpensProperty`. `NibrsArresteeViewsTests.AFindingAboutAHiddenArrestee_KeepsNeitherItsRuleNorItsDetails`.
- [ ] **Queue and re-check reach only what the reader may read.** `NibrsReportStatusFlowTests.The_queue_lists_and_counts_only_reports_whose_source_the_caller_may_read`, `NibrsPropertyFlowTests.The_recheck_reaches_only_reports_the_callers_nibrs_report_scope_covers`.
- [ ] **Acceptance is against the report shown.** `NibrsReportStatusFlowTests.Acceptance_against_a_stale_fingerprint_is_refused_and_records_nothing`.
- [ ] **The agency re-check is queued, not run in the save.** A setting change adds a `NibrsRecheckQueue` row and returns; the worker re-checks only that agency, deletes only the rows it read, and keeps them while a report can't be rebuilt: `NibrsRecheckQueueTests` (all of it). A new setting the projection reads is added to `SettingsEveryReportFollows`, nothing else.
- [ ] **A held reason is told by its segment.** Every writer refusal names one of `NibrsSegments` (`WriteRefusalSegmentTests.A_refusal_is_filed_under_what_it_is_about`), is held as `"{segment}: {reason}"`, and `NibrsHeldDetail.KindOf` reduces by it, never by its words; a line naming no known segment is told only to a reader of arrestees and property (`NibrsSubmissionCommandTests.Held_rules_and_reasons_about_an_arrestee_or_property_are_reduced_for_a_reader_who_may_not_open_them`). A new refusal names its segment, and its rule, unless the check's catalogue lists it, goes in `NibrsSegments.WriterRules` under the same segment (`WriteRefusalSegmentTests.A_refusals_rule_is_about_what_the_check_or_the_writers_table_files_it_under`, for the refusals it samples); a held rule neither knows is told only to a reader of both. A new Texas field that is not its level's says so in `NibrsField.Segment`.
- [ ] **Held reports.** A held item has reasons and no line; items are added only while preparing (a correction is a new submission). `NibrsSubmissionTests.A_held_report_has_no_line_and_keeps_its_reasons_and_twenty_rules_with_the_count`, `NibrsSubmissionTests.A_report_appears_once_the_zero_report_once_and_items_are_added_only_while_preparing`.
- [ ] **File layout and open readings.** Positions only from `NibrsSegmentLayouts` (`NibrsSegmentLayoutsTests.Each_layout_has_the_skill_s_level_length_and_field_positions`); an open reading is a constant in `NibrsFileReadings` with its test.
- [ ] **Events and stored reasons carry no report value.** `NibrsSubmissionTests.No_submission_event_carries_a_value_from_a_report`; a stored or audited reason is `NibrsNotReported.Neutral`.
- [ ] **Frozen with the report under review**, the Texas addendum included. `IncidentReviewNibrsFreezeTests.A_pending_reports_texas_addendum_is_frozen` and its neighbours.
- [ ] **Permissions and settings.** `NibrsSubmissionSettingsAndPermissionTests.Nibrs_submit_is_held_agency_wide_only_because_it_acts_on_the_whole_submission`; every request carries `RequiresPermission` and `Audited` and names its record ([audit and access](audit-access.md)).
- [ ] **A month's preparation is complete, the agency's, and names nothing it holds back.** It reads every record in system mode, pinned to the submission's agency: `NibrsSubmissionWorkerTests.The_worker_builds_with_no_user_and_carries_restricted_juvenile_and_sealed_records`, `NibrsSubmissionWorkerTests.Another_agencys_records_never_enter_a_submission`. A report at the state is never sent again before its outcome (D16): `NibrsSubmissionPreparationTests.A_report_at_the_state_waits_for_its_outcome_and_a_rejected_unchanged_one_is_listed_until_added`. The approval hold follows the agency's policy and never holds a voided incident's delete: `NibrsSubmissionPreparationTests.Approval_holds_a_report_while_the_agency_requires_it_and_never_a_voided_incidents_delete`. Dates are the agency's days: `NibrsSubmissionPreparationTests.The_month_and_the_start_month_are_the_agencys_days_not_utcs`. A stored hold reason or failure is a fixed text (`NibrsHoldReasons`, `NibrsSubmissionWorker.FailedReason`) or the writer's refusal, never a value.
- [ ] **Asking for a month and reading it (1.15 PR 4b).** Prepare and Discard are `nibrs.submit` with `[ScopeCheckedInHandler]`; D17's one unsent submission per agency holds under a race (`PostgresNibrsSubmissionTests.On_PostgreSQL_two_prepares_at_once_leave_one_and_a_prepared_one_is_replaced_until_its_file_is_downloaded`); a request refused is refused whole, nothing discarded (`NibrsSubmissionCommandTests.A_zero_report_is_refused_up_front_when_the_month_has_a_report`); the clerk's additions survive a crash (`NibrsSubmissionCommandTests.Prepare_needs_nibrs_submit_and_the_clerks_additions_survive_a_crash`). The items query shows an item only where the reader may read its source and their scope reaches it, and reduces a held rule or reason about an arrestee or property (`NibrsSubmissionCommandTests.Held_rules_and_reasons_about_an_arrestee_or_property_are_reduced_for_a_reader_who_may_not_open_them`); a new writer refusal names the segment it is about (`NibrsWriteRefusal.Segment`), by which `NibrsHeldDetail` reduces it (see "A held reason is told by its segment").
- [ ] **Sending and outcomes by hand (1.15 PR 5b).** Every request is `nibrs.submit` with `[ScopeCheckedInHandler]` and reads only the caller's agency's submission. The download is an Export naming the submission, every written item's source and every contributing arrest and citation, its bytes `AuditRedact(Omit)`, so a restricted record in the file gets its open row (`NibrsSubmissionSendingTests.The_download_is_the_stored_file_audited_as_an_export_naming_every_source_and_contributing_arrest`). An acceptance is recorded as the file held it, then the current report applied, idempotently (`NibrsSubmissionSendingTests.An_acceptance_by_hand_records_the_report_as_sent_so_a_change_made_since_shows_at_once`), built as the agency's whoever records it (`An_acceptance_by_hand_builds_the_report_as_the_agencys_whoever_records_it`); a deletion only from an accepted delete or a rejected replacement's D half (`A_rejected_replacements_halves_are_recorded_apart_and_nothing_else_records_a_deletion`); a held report is not named by the download (`A_held_report_is_not_in_the_file_and_its_download_does_not_name_it`); a rejection never touches the report state and one after acceptance leaves it accepted (D15); a state copy only on a rejected first report with 056 or 759, never one rejected after acceptance (`nibrs.report.copy-on-file`). 1.2's manual acceptance and deletion refuse a report at the state, after the caller's read checks (`NibrsReportCommandSupport.EnsureNotPendingAtStateAsync`).
- [ ] **The demo still passes the rules.** `DemoPropertyNibrsTests`.
