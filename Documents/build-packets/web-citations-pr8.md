# web-citations PR 8: narratives, print and export

**Spec:** [Citations in the React app](../specs/web-citations.md), Progress line "PR 8. Narratives, print and export", then "Item finished"
**Base:** `b3c335b` (9 December 2026)
**Risk, model, effort:** the state's printed citation is a legal document, and a narrative is part of the charging record → Opus 5.5 `xhigh`, as `Documents/core-wrapup-2026-12.md` ("The Opus queue", item 7) says (the spec's header says `high`; the queue is the later, stricter line)
**Review:** up to three rounds (`xhigh` list): round 1 Sonnet 5.5 `high`, at least one round Opus 5.5 `xhigh`; `security-review` in self-review; the spec's independent review of every slice
**Size:** S to M (the export is already built)
**Depends on:** PR 5 and PR 7 (same files; narratives are changed only while the citation is edited, which PR 5 and 7 reshape). No server change.
**Collides with:** web-citations PR 5 and PR 7 (`web/src/features/citations/CitationScreen.tsx`, `web/src/features/citations/CitationEditing.tsx`); the Incidents (web) work on `web/src/features/incidents/LinkedRecordsSections.tsx` (tell that session first, as the Progress line says); `web/src/api/deletedRecords.ts` and `web/src/features/locations/api.ts` unless PR 7 already moved the gate; 1.3R PR 10 (the restriction screens) and 1.8 PR 6 both change the narratives embed in `web/src/features/citations/CitationScreen.tsx` (see their packets): whichever merges second re-applies; "Item finished" edits `ARCHITECTURE.md` and possibly `.claude/skills/frontend-conventions/SKILL.md`

## Scope
- **Narratives** ([Narratives (PR 8)](../specs/web-citations.md#narratives-pr-8)): the shared `NarrativesSection` with a citation owner, as `arrestNarratives.ts`: list (`records.read`), add and edit under the narrative's own lock (`records.write` and `citation.write`), delete (`records.delete` and `citation.write`), offered while the citation is being edited; nothing read again once it is deleted. Routes exist: `GET`/`POST /citations/{id}/narratives` and the shared `/narratives/{id}` (edit, delete, restore, lock).
- **Print** ([Print and export (PR 8)](../specs/web-citations.md#print-and-export-pr-8)): the header's Print, for `citation.read` and only where `hasStateCitationForm`, offers letter and 4-inch as links to the classic print page `/citations/{recordNumber}/texas-print?size=letter|4`, in a new tab, as the classic header does; never to `/texas-pdf` (every load is a logged print). **No `/api/v1` print route exists for a citation** (`OutputApiEndpoints` prints incidents, arrests and cases only; [API gaps](../specs/web-citations.md#api-gaps), 3, still open), so the link is the spec's decision, not a workaround; the screen assembles no legal text.
- **Export**: built (`ExportCsvButton` with the list's filters and sort, `POST /citations/export`); check it against the spec and tick it.
- The incident screen's "Add citation (classic view)" becomes the React create (`/app/citations/new?incident=<id>`), as "Add arrest" did; its rows already open `/app/citations/{id}`. The location screen's own `unlessDeleted` moves to `web/src/api/deletedRecords.ts`, unless PR 7 did it.
- **Item finished**: `ARCHITECTURE.md` and the conventions skill if a pattern changed; report to the conductor with the API gaps still open (3, 6, 7, 9's roles, 14, and the spec's stale 8 and 12 if PR 5 did not correct them).

## Read first
- `web/src/components/NarrativesSection.tsx:102-140` (`NarrativeOwner`, `isEditing`, `enabled`, `offersModify`): what an owner supplies.
- `web/src/features/arrests/arrestNarratives.ts:1-51` (`arrestNarrativeOwner`): the closest model; and its wiring at `web/src/features/arrests/ArrestScreen.tsx:1112-1129` (`mayChange`, `isEditing`).
- `web/src/features/citations/CitationScreen.tsx:486-494` (`NarrativesSection`) and `:569-580` (`readOnlyNarratives`): today's read-only owner, to replace; `:224-238` (`actions`): where Print goes.
- `web/src/features/citations/api.ts:174-185` (`citationNarrativesQuery`, `addCitationNarrative`): the routes, already typed.
- `Modules.Records.Application/Narratives/IncidentNarrativeGuard.cs:248-285` (`EnsureMayWriteOwnerRecordAsync`): the server's rule (citation.write at a scope covering it; refused once deleted). A citation stays `Draft` when issued, so the server lets an issued citation's narratives change too.
- `Modules.Records.UI/Pages/Citations/CitationDetails.razor:66-87` (`texas-print`, `_hasTexasCitationForm`): the classic Print, its two sizes and its new tab; `Modules.Records.UI/Pages/Citations/CitationTexasPrint.razor:99-142` (`Size`, `ViewUrl`): what the print page loads once.
- `Modules.Records.UI/Api/OutputApiEndpoints.cs:55-96` (`Report`, `Export`): the outputs that exist; no citation print.
- `web/src/features/citations/CitationListScreen.tsx:158-176` (`ExportCsvButton`) and `web/src/features/citations/outputRequests.test.ts:28-47` (`exportCitationList`): the built export and its test.
- `web/src/features/incidents/LinkedRecordsSections.tsx:150-162` (`Add arrest`) and `:214-228` (`Add citation`): the model link and the one to change.
- `web/src/features/locations/api.ts:76-84` (`locationDeletion`, `unlessDeleted`) and `web/src/api/deletedRecords.ts:1-12` (`unlessDeleted`): the two gates to merge, if PR 7 left it.

## Files
**Create**
- `web/src/features/citations/citationNarratives.ts` (new), modelled on `web/src/features/arrests/arrestNarratives.ts`.
**Change**
- `web/src/features/citations/CitationScreen.tsx:486-494` (`NarrativesSection`), `:569-580` (`readOnlyNarratives`, removed), `:224-238` (`actions`: Print); the header comment and the classic-view note.
- `web/src/features/incidents/LinkedRecordsSections.tsx:214-228` (`Add citation`): a router `Link` to `/citations/new` with `incident`.
- If PR 7 left it: `web/src/features/locations/api.ts:76-84` (`unlessDeleted`), `web/src/api/deletedRecords.ts:1-12` (`unlessDeleted`), and the location screen's use.
- The spec's Progress lines (PR 8, "Item finished"); `.claude/skills/frontend-conventions/references/as-built.md` (the React citations line) if a pattern changed.

## Owner rulings
- Print links to the classic print page, which gates on the state and logs the print once ([Decisions taken](../specs/web-citations.md#decisions-taken), "Print"); state-specific parts only where the API says the state has them ("State-specific fields").
- 1.27 (#508, `Documents/core-wrapup-2026-12.md`, 6 December 15:05 UTC): the true name stays on the citation; internal screens use pseudonyms. The print page is the classic one, so nothing changes here; do not add a name to the link.

## Tests
- Vitest: `web/src/features/citations/citationNarratives.test.ts` (new), after `web/src/features/arrests/arrestNarratives.test.ts` (writes with citation.write and records.write, deletes with records.delete; no "Press Modify" where Modify is not offered; nothing read once the citation is deleted). `web/src/features/citations/CitationScreen.test.tsx`: Print offered only with `hasStateCitationForm`, two links to `/citations/{n}/texas-print` in a new tab, none to `/texas-pdf`; no Narratives without `records.read`. `web/src/features/incidents/LinkedRecordsSections.test.tsx`: "Add citation" opens the React create with the incident.
- Playwright: `web/e2e/citations.spec.ts`, after `web/e2e/arrests.spec.ts` ("a narrative is added to the arrest in Modify, edited under the narrative's own lock, and deleted"); a narrative on a citation the test creates.
- Axe crawl: no new route; the record with Print shown is crawled already (`scripts/demo-browser/a11y.js`, "issued citation").

## Migration
None.

## Open for the owner
- Narratives of an **issued** citation: the server allows a change while the citation is being corrected, but a narrative change asks for no correction reason and is not listed in "Corrections after issue". Recommended: offer it as the server does (a narrative is not on the defendant's copy, and the audit trail records each change), and say so in the correction warning; the alternative is to offer narrative changes on a pending citation only.
