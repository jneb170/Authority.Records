# web-citations PR 5: charges and incidents, under the lock

**Spec:** [Citations in the React app](../specs/web-citations.md), Progress line "PR 5. Charges and incidents, under the lock, staged and sent in the one save"
**Base:** `b3c335b` (9 December 2026)
**Risk, model, effort:** React screens over existing routes, no rule of their own, size M → Opus 5.5 `high`, as the spec's header and `Documents/core-wrapup-2026-12.md` ("The Opus queue", item 7) say
**Review:** up to two rounds (tier 1, size M), no reviewer below Sonnet 5.5 `high`; the spec asks the rule book's independent review on every slice (a citation is a charging instrument)
**Size:** M
**Depends on:** PR 4 (merged, ticked). Nothing on the server: every route exists.
**Collides with:** web-citations PR 7 and PR 8 (same folder: `web/src/features/citations/CitationEditing.tsx`, `web/src/features/citations/CitationScreen.tsx`, `web/src/features/citations/citationForm.ts`; build PR 5 first, as the queue orders them); the Arrests (web) work on `web/src/features/arrests/links.ts` and `web/src/features/arrests/IncidentLinks.tsx` if a staging helper is moved out for both (tell that session first, spec "Build on what exists"); 1.3R PR 10 and 1.8 PR 6 also change `web/src/features/citations/CitationScreen.tsx`

## Scope
- In Modify, the Charges section adds with the charge picker (citation-eligible only, searched as in effect on the issue date's date part) and stages removes with Undo; the Incidents section links with the incident search (no voided or archived incident offered) and stages unlinks with Undo ([Record](../specs/web-citations.md#record-appcitationscitationid), "Charges" and "Incidents" bullets; "Staged incident and charge changes" under Editing).
- Everything staged goes in the one `PUT /citations/{id}` (`incidentIdsToAdd`, `incidentIdsToRemove`, `chargeIdsToAdd`, `chargeIdsToRemove`), reconciled with the newest read of the citation and its links (an add already linked, a remove no longer linked, dropped). No primary incident: citations have none.
- A refusal about a linked incident (`incident.review.pending`, `incident.link.voided`, `incident.link.archived`) shows on the Incidents section, naming the incident, with everything staged kept; `charge.not-in-effect` on the Charges section.
- Staged links count as unsaved work (Release asks, `useBlocker`, the edit's base version); renewal on input in either search.
- [Permissions](../specs/web-citations.md#permissions): Charges only with `charge.read`, Incidents only with `incident.read`; nothing rendered for a type the user cannot read.

## Read first
- `web/src/features/citations/CitationEditing.tsx:101-300` (`useCitationEditing`, `save`): the save reads the newest citation, builds the body and ends the edit; extend it to read the links too and send what is staged.
- `web/src/features/citations/CitationEditing.tsx:404-418` (`useShortcuts`, `useBlocker`): what counts as unsaved.
- `web/src/features/citations/citationForm.ts:550-630` (`toUpdateCitationRequest`): today sends empty link lists ("No incident or charge changes (spec, PR 5)").
- `web/src/features/citations/CitationScreen.tsx:660-695` (`ChargesSection`) and `:727-753` (`IncidentsSection`): the read-only sections this PR replaces; `:521-526` (`asideNote`): the "classic view for now" note to shorten.
- `web/src/features/arrests/links.ts:34-168` (`StagedLinks`, `reconcileLinks`, `stageChargeAdd`, `stageChargeRemove`): the staging model, closest of all; drop the arrestee and the primary.
- `web/src/features/arrests/ArrestCharges.tsx:51-100` (`ArrestCharges`, `useChargesInEffect`): the charges section model, with the server's in-effect answer.
- `web/src/features/arrests/IncidentLinks.tsx:46-60` (`IncidentLinks`) and `:233-250` (`IncidentSearch`): the incidents section model and the shared search the new-citation form already uses.
- `web/src/features/arrests/ArrestScreen.tsx:415-438` (`reconcileLinks`, `arrestIncidentsQuery`): reading the record and its links together before the save; `:498-512` (`linkOnlyCodes`, `setLinkRefusal`): where a link refusal goes; `:1080-1110` (`ArrestCharges`, `IncidentLinks`): how the sections are wired.
- `web/src/features/citations/CitationCreateScreen.tsx:523-625` (`IncidentSearch`, `ChargePicker`, `citationEligibleOnly`): the citation's own pickers on New.
- `Modules.Records.Application/Citations/Commands/SaveCitationPage/SaveCitationPageHandler.cs:222-326` (`IncidentLinkRules`, `EnsureInEffectAsync`): what the server refuses on these lists.

## Files
**Create**
- `web/src/features/citations/CitationCharges.tsx` (new), modelled on `web/src/features/arrests/ArrestCharges.tsx`.
- `web/src/features/citations/CitationIncidents.tsx` (new), modelled on `web/src/features/arrests/IncidentLinks.tsx` without the primary; reuses its `IncidentSearch`.
- `web/src/features/citations/citationLinks.ts` (new): the citation's staged links and their reconciliation, reusing the staging functions of `web/src/features/arrests/links.ts`.
**Change**
- `web/src/features/citations/CitationEditing.tsx:101-300` (`save`) and `:404-418` (`unsaved`): staged state, the fresh read of the links, the refusals, unsaved; return the two sections (the hook's `CitationEditing` interface, `:70-99`, `parts`).
- `web/src/features/citations/citationForm.ts:550-630` (`toUpdateCitationRequest`): take the reconciled lists.
- `web/src/features/citations/CitationScreen.tsx:484-485` (`ChargesSection`, `IncidentsSection`), `:521-526` (`asideNote`), `:1-9` (the file's header comment): the editing sections in place; the note keeps only what is still classic (removing the defendant, issue, print).
- The header comments of `web/src/features/citations/CitationEditing.tsx:1-13` (`PR 4`) and the spec's Progress line (ticked).

## Owner rulings
- Delete, issue and narratives are not in this PR (PR 7, PR 8). The issue checklist is re-read after every save ([Decisions taken](../specs/web-citations.md#decisions-taken): "Issue requirements").
- The conductor's ruling of 27 November 2026 (#317, [API gaps](../specs/web-citations.md#api-gaps), 8; `IncidentLinkRules`): a link added to or removed from a voided or archived incident is refused; a link already there stays.

## Tests
- Vitest: extend `web/src/features/citations/CitationEditing.test.tsx` (`describe('editing a citation')` is the model): add a charge and link an incident in Modify, saved together with every other part as read; a staged add someone else linked meanwhile is dropped, a remove no longer linked is dropped; Undo of a staged remove; Release with only staged links asks first; `incident.link.voided` shown on the Incidents section naming the incident, everything kept; no Charges section without `charge.read`, no Incidents section without `incident.read`; axe on the sections in Modify. `web/src/features/citations/citationForm.test.ts`: the body carries the reconciled lists, and empty ones when nothing is staged. `citationLinks.ts`: after `web/src/features/arrests/links.test.ts`.
- Playwright: `web/e2e/citations.spec.ts`, after `web/e2e/arrests.spec.ts` ("adds a charge and sets the location in Modify", "links an incident and changes the arrestee in Modify"): a charge added and an incident linked in Modify, saved together and read back. The demo seeds issued citations only, so use a citation the test creates (or the correction path).
- Axe crawl: a record in Modify already in `scripts/demo-browser/a11y.js` ("citation correcting"); no new route.

## Migration
None.

## Open for the owner
- The spec says the screen does not judge whether a charge is in effect and that the save does not check it (Record, "Charges"; API gaps 8 and 12). At the base both are stale: the save applies `IncidentLinkRules` and `ChargeAvailability.EnsureInEffectAsync`, and `GET /charges/in-effect` gives the server's answer that the arrest screen shows (`useChargesInEffect`). Recommended: show that warning as arrests do (the server decides, nothing compared on screen) and correct the spec's text in this PR.
