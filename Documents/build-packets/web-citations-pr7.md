# web-citations PR 7: issue and delete

**Spec:** [Citations in the React app](../specs/web-citations.md), Progress line "PR 7. Issue and delete"
**Base:** `1e9daa9` (9 December 2026)
**Risk, model, effort:** issuing makes the citation the charging document the defendant holds (a legal document) → Opus 5.5 `xhigh`, as `Documents/core-wrapup-2026-12.md` ("The Opus queue", item 7) says. The spec's header says `high` for the item; the queue's line is the later and stricter one, and matches the `next-steps` rule.
**Review:** up to three rounds (`xhigh` list): round 1 Sonnet 5.5 `high`, at least one round Opus 5.5 `xhigh`; `security-review` in self-review; the spec's independent review of every slice
**Size:** M
**Depends on:** PR 5 (same folder and the same save; build it first, as the queue orders them). No server change.
**Collides with:** web-citations PR 5 and PR 8 (`web/src/features/citations/CitationEditing.tsx`, `web/src/features/citations/CitationScreen.tsx`, `web/src/features/citations/CitationListScreen.tsx`, `web/src/features/citations/listSearch.ts`); `web/src/api/deletedRecords.ts` and `web/src/features/locations/api.ts` (the gate's move, PR 8's line, recommended here), which the Incidents (web) screens use too; 1.3R PR 10 and 1.8 PR 6 also change `web/src/features/citations/CitationScreen.tsx`

## Scope
- **Issue** ([Issue and delete (PR 7)](../specs/web-citations.md#issue-and-delete-pr-7)): offered for `citation.write`, on a pending citation, in Modify only (the server needs the caller's lock). With unsaved changes it saves first through the same save as Save (a failed save sends no Issue, the error shown, the edit kept); then reads `issue-check` again and asks "Issue citation {number}? …", listing that fresh check's problems. A 422 `citation.issue.incomplete` puts its `problems` in the checklist, in the server's words, with focus there. After it: "Issued.", the record and checklist read again, the lock released.
- **Delete**: for `citation.delete`, on a pending citation only, not while another user holds the lock; while editing, the lock is released first and the delete sent once it has left edit mode (the location screen's way); `citation.delete.not-draft` shown as worded. The list then says "Citation #n deleted." with Undo (`POST /citations/{id}/restore`), and no read of the deleted citation runs again.
- No allowed-actions route exists yet ([API gaps](../specs/web-citations.md#api-gaps), 6): the screen decides when Issue and Delete are offered, from `isIssued`, the lock and the permissions; the server still decides. No deleted-citations list (gap 7): Undo is the only way back, as for arrests.
- Renewal before these writes is automatic: the HTTP client confirms the lock before any write about a record edited under it (`lockEvents.confirmBeforeWrite`).
- [Decisions taken](../specs/web-citations.md#decisions-taken): "Issue requirements", "Issue with unsaved changes", "Delete".

## Read first
- `Modules.Records.UI/Api/CitationApiEndpoints.cs:89-100` (`DeleteAsync`, `IssueAsync`, `IssueCheckAsync`): the three routes and their refusals; `Modules.Records.Domain/Entities/Citation.cs:168-184` (`Issue`, `EnsureUserOwnsLock`) and `:487-501` (`SoftDelete`, `citation.delete.not-draft`): the rules the screen must not restate.
- `Modules.Records.Application/Citations/Commands/SoftDeleteCitation/SoftDeleteCitationHandler.cs:32-36` (`EnsureNotBeingEditedByAnother`): delete refused under another user's live lock, allowed under one's own.
- `web/src/features/citations/CitationEditing.tsx:212-300` (`save`): the save Issue must call first and whose failure stops it; `:340-346` (`release`) and `:662-668` (`ConfirmDialog`): the dialogs' pattern.
- `web/src/features/citations/CitationScreen.tsx:224-238` (`actions`) and `:586-643` (`IssueChecklist`, `FieldLink`): where the actions and the 422's problems go; `web/src/features/citations/issueTargets.ts:1-34` (`issueTargets`): each problem linked to its field.
- `web/src/features/arrests/ArrestActions.tsx:22-100` (`ArrestActions`, `markArrestDeleted`, `run`): the closest model for a lifecycle action, its confirmation, the refusal shown as worded and the delete leading to the list.
- `web/src/features/arrests/lifecycle.ts:99-156` (`arrestActions`, `restoreArrest`, `HistoryState`): which actions are offered when, the restore call, the deleted record in the history state (never the URL).
- `web/src/features/arrests/ArrestListScreen.tsx:336-396` (`DeletedNotice`): "deleted" with Undo, shown once.
- `web/src/features/locations/LocationScreen.tsx:216-285` (`deleteOnceReleased`, `sendDelete`): releasing the own lock before the delete, and why.
- `web/src/api/deletedRecords.ts:1-12` (`unlessDeleted`): reads `isDeleted` from the cached detail, which only `IncidentDto` carries; `CitationDto`, like `LocationDto` and `ArrestDto`, has none. `web/src/features/locations/api.ts:76-84` (`beingDeleted`, `locationDeletion`) and the arrests' mark, `web/src/features/arrests/api.ts:60-82` (`markArrestDeleted`), are the two ways around it. Recommended: do PR 8's last item here (move the location's being-deleted gate into `deletedRecords.ts`, keyed by record path, and use it for citations), since this PR is the first to need it; tick it in the spec.
- `web/src/locks/lockEvents.ts:21-63` (`confirmBeforeWrite`): the automatic renewal.
- `web/src/features/citations/listSearch.ts:54-61` (`HistoryState`) and `web/src/features/citations/CitationListScreen.tsx:158-176` (`PageHeader`): where the notice goes.

## Files
**Create**
- `web/src/features/citations/CitationActions.tsx` (new): Issue (in Modify) and Delete, their confirmations and results; modelled on `web/src/features/arrests/ArrestActions.tsx`.
- `web/src/features/citations/lifecycle.ts` (new): which actions are offered, the issue, delete and restore calls, the history state's `citationDeleted`; modelled on `web/src/features/arrests/lifecycle.ts`.
**Change**
- `web/src/features/citations/CitationEditing.tsx:212-300` (`save`): callable by Issue, saying whether it succeeded; the hook returns what Issue needs (`editing`, the lock).
- `web/src/features/citations/CitationScreen.tsx:224-238` (`actions`), `:586-643` (`IssueChecklist`): the actions; the 422's problems shown in the checklist with focus; every sub-read (`issueCheckQuery`, charges, incidents, corrections, narratives) gated with `unlessDeleted`; `:521-526` (`asideNote`): drop "issued" from the classic-view note.
- `web/src/features/citations/CitationListScreen.tsx:158-176` (`PageHeader`): the deleted notice with Undo, after the arrests' `DeletedNotice`.
- `web/src/features/citations/api.ts:52-62` (`citationKeys`): the issue, delete and restore calls if not in `lifecycle.ts`.
- `web/src/api/deletedRecords.ts:1-12` (`unlessDeleted`) and `web/src/features/locations/api.ts:76-84` (`locationDeletion`), with `web/src/features/locations/LocationScreen.tsx:243-262` (`sendDelete`): the shared being-deleted gate (recommended above).
- `scripts/demo-browser/a11y.js:116-122` (`citation correcting`): a pending citation's record with Issue offered, if the crawl can reach one (the demo seeds issued citations only).

## Owner rulings
- Draft-only delete is the owner's rule and the server's (`citation.delete.not-draft`, [Decisions taken](../specs/web-citations.md#decisions-taken)).
- An issued citation never goes back to pending; there is no void ([Decisions taken](../specs/web-citations.md#decisions-taken), "Void").

## Tests
- Vitest: extend `web/src/features/citations/CitationEditing.test.tsx` and `web/src/features/citations/CitationScreen.test.tsx`, with `web/src/features/arrests/ArrestActions.test.tsx` as the model: Issue only in Modify on a pending citation; Issue saves first and a failed save sends no Issue; the confirm lists the fresh check's problems, never the earlier ones; a 422 shows `problems` in the checklist in the server's words, focus there, nothing issued; after Issue the lock is released and the record read again. Delete hidden on an issued citation and under another user's lock; `citation.delete.not-draft` as worded; while editing the lock goes first (after `web/src/features/locations/LocationScreen.test.tsx`); no read of the deleted citation runs again. `web/src/features/citations/CitationListScreen.test.tsx`: the notice once, Undo restores and opens the citation. Axe on both dialogs.
- Playwright: `web/e2e/citations.spec.ts`, after `web/e2e/arrests.spec.ts` ("a draft is opened from its record, another deleted and brought back with Undo") and `web/e2e/locations.spec.ts` ("deleting a location returns to the list, where Undo restores it"): a citation created in the test, Issue refused with the checklist, completed, then issued; another deleted and brought back with Undo.

## Migration
None.
