# Post-MVP 12 PR 1: what kind of narrative it is, and who wrote it

**Spec:** none yet: this PR writes `Documents/specs/narrative-kinds.md` (new) from this packet, with an "As built" section; PR 2 adds to it. Queue item P12
**Base:** `b3d467c2` (24 December 2026)
**Risk, model, effort:** one nullable column on narratives, their read model and their history; author names on a screen that hides protected ones → Fable 5.2 `high` (the owner's plan of 24 December); if built after that, Opus 5.6 `high`
**Review:** up to three rounds (a migration): round 1 Opus 5.6 `xhigh`, one round not on Opus
**Size:** S to M
**Depends on:** nothing unmerged
**Collides with:** `web/src/components/NarrativesSection.tsx`: 4.13 PR 4 (narratives as reading text) and PR 6 (editing); whichever comes second re-applies its lines. 1.12 PR 6 changes `ArrestScreen.tsx` and `IncidentScreen.tsx`, not the section. The rest: the [index](README.md#post-mvp-items-11-12-14-and-17)

## Scope
A kind on each narrative and the author on screen. Not: the affidavit (PR 2), signatures (PR 3).

## Owner rulings
The owner answered every question about this item on 24 December: [rulings](../rulings/narrative-kinds.md). No question is open.

## What master has
The incident and arrest prints already name each narrative's author. The screen says only "Written" and a time. No narrative says what kind it is: `NarrativeLink.IsSupplement` is the only difference, and it is about the report, not the text. Templates by region, role, agency and person exist (3.11 PR 13), with no kind.

## Decided for the builder
1. **Kind** is a picklist, `NarrativeKind`, that each agency can change and a region can publish as other lists: Report, Arrest narrative, Statement, Follow-up, Other. The affidavit is **not** one of its items: it is a document with rules of its own (PR 2). It is stored on the narrative as the item's id.
2. **Nullable, never guessed.** A narrative written before this shows no kind, and nobody is asked for one. No backfill, no reading of titles. A new one starts as "Report" on an incident and "Arrest narrative" on an arrest while those items are on, and as nothing on a citation or where they are off; the writer can change or clear it.
3. A **supplement** may have a kind too and stays a supplement: badge "Supplement", then the kind.
4. Kind is content: changing it needs the narrative's lock, is refused under review or after approval like its title (`ArrestReviewFreeze`, `IncidentReviewFreeze`), makes the editor a contributor and is a named change in history ("Kind: Report to Statement").
5. A template may name a kind, **by the item's `Value`, never its id**: a region's template serves many agencies, and each has its own items. Using it fills an empty kind with this agency's active item of that value, never replaces one, and does nothing where the agency has none. A region's, role's and person's templates are rows of another table (`LayerNarrativeTemplate`), so both tables get the column.
6. **Author on screen:** "Written by R. Morales (4127), 24 Dec 2026 14:05" and, where another person changed it last, "changed by …". The name as the prints read it today and the badge from the person's current assignment, as `OfficersOfRecordWriter` reads it. A person no longer in the agency still shows by name; with none on file, "Unknown". A narrative the engine or an import made says so, as other places word it.
7. On prints and in filing packets the kind replaces the word "Narrative" in the heading ("Statement: …"); "Supplement" stays first. **Release copies stay as they are** ("Narrative 1"): a kind chosen from an agency's own list could say something about a person.

## Must hold
- An author's name is a staff name, shown to whoever reads the narrative today. It does not pass through the pseudonym screen as text, and nothing else about the person is sent (no e-mail, no id beyond `createdBy`, already in the answer).
- Text shown with a victim's details replaced still refuses a save (`textWithheld`); a change of kind alone on such a narrative is refused the same way, because the save sends the text.
- The read model carries the kind, its rebuild gives the same row, and a row written by the previous image has none.

## Read first
- `Modules.Records.Domain/Entities/Narrative.cs:17-90` (`Narrative`, `UpdateContent`, `AcquireLock`) and `Modules.Records.Domain/Entities/NarrativeLink.cs:14-60` (`NarrativeLink`, `IsSupplement`).
- `Modules.Records.Application/Narratives/Queries/GetNarrativesByOwner/GetNarrativesByOwnerHandler.cs:25-68` (`Handle`, `IncidentsOfNarrativesAsync`); `Modules.Records.Application/DTOs/NarrativeDto.cs` (`Screened`).
- `Modules.Records.Application/Printing/Reports/PrintArrestReportCommand.cs:244-253` (`GetNarrativesByOwnerQuery`, `NamesAsync`).
- `Modules.Records.Application/Officers/OfficersOfRecordWriter.cs:246-303` (`MayWriteReportsAsync`, `BadgesAsync`).
- `web/src/components/NarrativesSection.tsx:285-400` (`NarrativeView`), `:400-538` (`AddNarrative`), `:993-1077` (`NarrativeFields`).
- A list added lately end to end: `git log -S FilingChecklistItem -- Modules.Records.Domain/Common/PicklistTypes.cs`.

## Files
**Change**
- `Narrative`, `NarrativeDto`, `Modules.Records.Application/Narratives/Commands/CreateNarrative/`, `Modules.Records.Application/Narratives/Commands/UpdateNarrativeContent/`, the two queries, `Modules.Records.Application/Narratives/DomainEventHandlers/` (the read model's writer)
- `Shared.Infrastructure/Persistence/Configurations/NarrativeConfiguration.cs` and the read model's configuration beside it
- `Modules.Records.Domain/Common/PicklistTypes.cs`, `PicklistDefaults.cs`, `Modules.Records.Application/Picklists/PicklistAdminMetadata.cs` (items are switched off, never removed, so there is no "in use" check; a narrative keeps showing an item that is off)
- `NarrativeTemplate` and `LayerNarrativeTemplate`, their configurations and requests, `Modules.Records.Application/Narratives/Templates/`
- the incident and arrest prints and `Modules.Records.Application/Cases/Filing/FilingPacketBuilder.cs` (headings; a stored packet is not rewritten, and its fingerprint must not change for a narrative with no kind)
- `Modules.Records.UI/Api/NarrativeApiEndpoints.cs`, the three owners' "add a narrative" routes, `ApiContracts.cs`, `web/openapi/v1.json` (regenerated)
- `NarrativesSection.tsx` and the narrative templates' screens

## Permissions, audit, settings
No new permission: `records.write` and the owner's own. Audited as today; the kind is a code, `[AuditKeep]` where a search or list carries it. No setting: the picklist is the choice. No state rule.

## Tests
- `Infrastructure.IntegrationTests/Narratives/NarrativeFlowTests.cs`: each owner; a supplement with a kind; a kind of another agency refused; a switched-off item stays on old narratives and is not offered; a review in progress and an approved report refuse the change; rebuild.
- `Infrastructure.IntegrationTests/Printing/RecordPrintFlowTests.cs`, `IncidentPrintSupplementsTests.cs`: headings with and without a kind. A release copy of the same report is unchanged, byte for byte in `TextReleaseCopyRenderer`'s text.
- `Modules.Records.UI.Tests/Api/NarrativeApiTests.cs`, `web/src/components/NarrativesSection.test.tsx`, `web/e2e/incident-narratives.spec.ts`: author, badge, a person who left, no kind.

## Migration
One records migration: a nullable column on `Narratives` and on `NarrativeReadModels`, and one on `NarrativeTemplates`. No default value, no data step. The previous image ignores them.

## Not in this PR
The affidavit (PR 2). Kinds required by type of report (item 9). A kind in search or reports.

## Also update
This packet and its index row go.
