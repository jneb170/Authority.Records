# Citation race or ethnicity PR 1: ethnicity on the defendant, the combined category on the Texas form, the complaint line

**Spec:** [Race or ethnicity and the complaint line on the citation](../specs/citation-race-or-ethnicity.md), Progress line "PR 1: ethnicity on the citation's defendant, the combined category on the Texas form, the complaint line"
**Base:** `0935447` (20 December 2026)
**Risk, model, effort:** a printed legal document (the citation handed to the defendant and filed with the court) and a records migration → Opus 5.5 `xhigh`
**Review:** up to three rounds (a migration; the xhigh list): round 1 Sonnet 5.5 `high`, then Opus 5.5 `xhigh`, one reviewer briefed on the two statutes and on "Texas first, any state"; `security-review` in self-review
**Size:** S to M (the arrest's copy shares the contract)
**Depends on:** nothing unbuilt. Not one of 1.17's PRs, and needs none of them
**Collides with:** post-MVP item 5 (arrest to court) on `Modules.Records.Domain/Entities/ArrestNameSnapshot.cs` and the arrest screen; the settings catalog, its keys and its tests with every settings packet; `Modules.Records.Domain/Common/AgencyStates.cs` with any packet adding a `StateProfile` member (1.17 PR 5); `Modules.Records.UI/Api/ApiContracts.cs` and `web/openapi/v1.json` with every API packet; the records snapshot with every records migration; `web/src/features/citations/DefendantSection.tsx` with post-MVP item 5 (arrest to court) if it touches the citation form; `Modules.Records.UI/Demo/DemoDataset.cs` with any demo step

## Scope
The citation's defendant holds an ethnicity beside its race; where the state has a combined list for citations (Texas, Transportation Code 543.202(a)) the form's RACE box prints the combined category; an agency may require it before issue; three settings hold the compliment and complaint contact (art. 2B.0053(b)(4)) and the Texas form prints them when set. [Decisions 1 to 6](../specs/citation-race-or-ethnicity.md#decisions); [What the law says](../specs/citation-race-or-ethnicity.md#what-the-law-says-read-20-december-2026). No stop data: that is 1.17 PR 5's. The citation's NIBRS arrestee race and ethnicity (`Citation.NibrsRace`, `NibrsEthnicity`) are not touched. The three settings are offered only in Texas (`AppliesIn`).

**First step, before any code:** read Transportation Code 543.202(a) and (b)(1) and art. 2B.0053(b)(4) again and compare them with the specification's S1 to S3; if they differ, stop and ask the owner. Look at the form's master in `Documents/TexasCitation/` for the width of the RACE box and for room for one line, and say in the PR what was printed where.

## Read first
- `Modules.Records.Domain/Entities/CitationNameSnapshot.cs:16-30` (`SexId`, `RaceId`), `:62` (`Create`) and `:217` (`UpdateDetails`): where the new `EthnicityId` goes; `Modules.Records.Domain/Entities/Name.cs:100-101` (`EthnicityId`) is its source.
- `Modules.Records.Application/Citations/CitationNameSnapshotBuilder.cs:20-32` (`name.RaceId`): each of the builder's copies passes the race; the ethnicity goes with it in all of them (`grep -n RaceId` finds five).
- `Modules.Records.Application/Citations/Commands/SaveCitationPage/SaveCitationPageHandler.cs:415-425` (`PicklistTypes.Race`): the picklist check and the "kept" rule a stored value follows.
- `Modules.Records.UI/Printing/CitationTexasPrintModelBuilder.cs:44-70` (`RaceId`, `raceLabel`) and `:300-310` (`CompactRaceDisplay`): where the printed race is worked out today, the "Hispanic" branch for an agency-added item included; `Modules.Records.UI/Printing/CitationTexasPdfDocument.cs:269-281` (`Field(c, "RACE", _model.Race)`) and `:579-590` (`ComposeFooter`): the box and the footer.
- `Modules.Records.Domain/Common/AgencyStates.cs:157-200` (`MinimumCitationDaysToAppearanceAuthority`, `CitationFineAlternativesNotice`): the model for a citation rule and its authority that exist only in Texas.
- `Modules.Records.Application/Configurations/Settings/SettingsCatalog.cs:1120-1135` (`CitationFineAlternativesNotice`): a text setting in the Citations area with `AppliesIn` and a legal basis.
- `Modules.Records.Domain/Common/CitationIssueRequirements.cs:44-95` (`ViolationStatute`, `DefendantSignature`, `RecommendedOptional`): the agency-chosen elements; `Modules.Records.Domain/Common/CitationIssueRequirements.cs:242-250` (`CitationIssueFacts`) and `Modules.Records.Application/Citations/CitationIssueReadiness.cs:61-70` (`HasDriversLicense`): where a fact for a new element is declared and read.
- `Modules.Records.Domain/Common/PicklistDefaults.MasterIndices.cs:85-131` (`PicklistTypes.Race`, `PicklistTypes.Ethnicity`): the codes the category is worked out from.
- `web/src/features/citations/DefendantSection.tsx:360-376` (`sRaceId`): the field to put Ethnicity beside.
- `Modules.Records.UI/Api/ApiContracts.cs:954-990` (`NameSnapshotRequest`, `ToInput`), `Modules.Records.Application/DTOs/NameSnapshotInput.cs` and `Modules.Records.Application/DTOs/NameSnapshotDto.cs`: one contract for the citation's defendant and the arrest's person, so `Modules.Records.Domain/Entities/ArrestNameSnapshot.cs` and `Modules.Records.Application/Arrests/ArrestNameSnapshotBuilder.cs` take the same field (decision 1).

## Files
**Create**
- `Modules.Records.Domain/Common/CitationRaceOrEthnicity.cs` (new): the five categories and the rule that works one out from a race code and an ethnicity code (decision 2), reached through a new `StateProfile` member; no model, keep it a small static class beside `CitationIssueRequirements.cs`.
- One records migration (new): the nullable `EthnicityId` column on the citation's defendant table and on the arrest's person table.
**Change**
- `Modules.Records.Domain/Entities/CitationNameSnapshot.cs:16-30` (`RaceId`): `EthnicityId`, in `Create`, `UpdateDetails` and the equality the snapshot keeps.
- `Modules.Records.Application/Citations/CitationNameSnapshotBuilder.cs:20-32` (`name.RaceId`) and the save handler above: carry and check the ethnicity.
- `Modules.Records.Domain/Common/AgencyStates.cs:157-200` (`CitationFineAlternativesNotice`): the combined-list member and its authority ("Transportation Code sec. 543.202(a)", null elsewhere), and the complaint line's authority ("Code of Criminal Procedure art. 2B.0053(b)(4)").
- `Modules.Records.Domain/Common/CitationIssueRequirements.cs:44-95` (`DefendantSignature`): `DefendantRaceOrEthnicity`, agency-chosen, not recommended, with its fact in `CitationIssueFacts` and its read in `Modules.Records.Application/Citations/CitationIssueReadiness.cs:61-70` (`HasDriversLicense`).
- `Modules.Records.Domain/Common/ConfigurationKeys.cs:639-642` (`CitationFineAlternativesNotice`) and `Modules.Records.Application/Configurations/Settings/SettingsCatalog.cs:1120-1135` (`CitationFineAlternativesNotice`): the three contact settings.
- `Modules.Records.UI/Printing/CitationTexasPrintModelBuilder.cs:300-310` (`CompactRaceDisplay`), `Modules.Records.UI/Printing/CitationTexasPrintModel.cs:59` (`Race`) and `Modules.Records.UI/Printing/CitationTexasPdfDocument.cs:579-590` (`ComposeFooter`): the category in the box, the complaint line.
- `Modules.Records.UI/Api/ApiContracts.cs:954-990` (`NameSnapshotRequest`), `Modules.Records.Application/DTOs/NameSnapshotInput.cs`, `Modules.Records.Application/DTOs/NameSnapshotDto.cs`, `Modules.Records.Domain/Entities/ArrestNameSnapshot.cs`, `Modules.Records.Application/Arrests/ArrestNameSnapshotBuilder.cs` and the arrest save's picklist check (`Modules.Records.Application/Arrests/Commands/SaveArrestPage/SaveArrestPageHandler.cs`, `EnsureSnapshotChoicesAsync`): `EthnicityId`; regenerate `web/openapi/v1.json` (`scripts/regen-snapshots.sh`; the TypeScript types are generated from it and not committed).
- `web/src/features/citations/DefendantSection.tsx:360-376` (`sRaceId`) and `web/src/features/citations/citationForm.ts`: the field; the same beside Race on the arrest screen's person block (`web/src/features/arrests/`).
- `Modules.Records.UI/Demo/DemoDataset.cs`: an ethnicity on one seeded citation's defendant and the demo agency's made-up complaint contact.
- `Documents/specs/citation-race-or-ethnicity.md`: tick the Progress line and add "As built"; `.claude/skills/modern-policing-practices/references/texas-duties.md` if the reading of the statutes differs.

## Owner rulings
- The attack's question 2 (`Documents/build-packets/1.17-attack-notes.md`, "Open for the owner"), as answered in [`Documents/rulings/1.17.md`](../rulings/1.17.md): ethnicity on the defendant, the combined category on the Texas form, the three settings, not needed to issue unless the agency adds it.

## Tests
- `Modules.Records.Domain.Tests`: `Modules.Records.Domain.Tests/Common/CitationRaceOrEthnicityTests.cs` (new): each pair of codes, unknown, unanswered, an agency-added race item; the snapshot keeps the ethnicity.
- `Modules.Records.Application.Tests`: rows in its settings catalog tests for the three settings, modelled on its `CitationFineAlternativesNotice` rows; the issue requirement only when chosen.
- `Infrastructure.IntegrationTests`: under `Infrastructure.IntegrationTests/Citations/`, a save and read of the ethnicity, the copy from the name, an older row with none; the same for an arrest.
- `Modules.Records.UI.Tests`: `Modules.Records.UI.Tests/Printing/CitationTexasPrintModelBuilderTests.cs` and `Modules.Records.UI.Tests/Printing/CitationTexasPdfDocumentTests.cs`: the category, the complaint line only when set, nothing Texan for another state; the citation API tests for the new field.
- `web`: Vitest beside `web/src/features/citations/CitationEditing.test.tsx`; the citation Playwright flow.
- `MigrationSetModelTests` passes with the new column.

## Migration
One records migration (`Shared.Infrastructure/Persistence/Migrations/Postgres`): two nullable columns, expand only (runbook rule 1). No change to existing columns, no data step.
