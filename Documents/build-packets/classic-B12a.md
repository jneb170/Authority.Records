# Classic B12a: the agency's audit log in the app, with old and new values

**Spec:** [Retiring the classic Blazor pages](../classic-retirement-plan.md#group-b-ports-each-removes-its-page-ordered-by-queued-packets-unblocked), row B12 (first half), and [1.4](../specs/1.4-complete-audit.md), "Old and new values". **Steps every port shares:** [classic-admin-ports](classic-admin-ports.md): read it first
**Base:** `a6116fe` (2 January 2027)
**Risk, model, effort:** the screen of the audit trail; the server already decides what is shown → Opus `xhigh`, as the plan's row says
**Review:** up to three rounds: round 1 Sonnet `high`; round 2 Opus `xhigh`, whose brief is "what does this screen show, say or count that the server withheld"
**Size:** M to L. **Depends on:** [1.4-audit-log-fixes](1.4-audit-log-fixes.md) and the lookup log (#1170), both merged first. **Collides with:** lane 9's ports in the shared files the steps name (`web/src/layout/navigation.tsx`, `web/src/layout/dailyWork.ts`)

## Scope
A React screen at `/app/admin/logs` (`audit.read`) over `POST /api/v1/audit/entries/search`, which exists: filters, list, an entry's details, and
**a readable table of what each changed field held and holds now**. The older page stays for its protection panel until [B12b](classic-B12b.md), which removes it.
Not in it: status, alerts, verification and settings (B12b); the Super user's log (B13); an export of the log; any change to who sees what.

## Read first
- `Modules.Records.UI/Components/AuditLogViewer.razor:237-512` (`list-page-table`): the list and the details; `:561-760` (`RunSearchAsync`, `FilterOnAsync`, `LoadAsync`): filters that reset one another, and following a session or a request.
- `Modules.Records.UI/Components/AuditLogViewer.razor:887-945` (`CategoryLabel`, `OutcomeBadge`, `Indented`): the words used.
- `Modules.Records.UI/Api/AuditApiEndpoints.cs:86-90` (`SearchAuditEntriesBody`) and its description: every filter and flag in words.
- `Modules.Records.Application/Admin/Queries/GetAuditLogs/AuditLogEntryDto.cs:41-68` (`AuditLogEntryDto`): the item and its flags.
- `Modules.Records.Application/Admin/Queries/GetAuditLogs/AuditLogValues.cs:130-190` (`Listed`, `Shown`): the shape under `Changes` after withholding: `Entity`, `Id`, `Act`, `Fields` with `Field`, `Old`, `New` or `Withheld`; the specification's example has the rest.
- `Modules.Records.Application/Common/Audit/Values/AuditValueText.cs:28-66` (`AuditTextChange`): a long text keeps only the changed passage, with its lengths.

## Files
**Create**
- `web/src/features/audit/` (new folder): `web/src/features/audit/AuditLogScreen.tsx` (new), `web/src/features/audit/AuditEntryDetails.tsx` (new), `web/src/features/audit/ValueChanges.tsx` (new, the table), `web/src/features/audit/valueLabels.ts` (new), `web/src/features/audit/api.ts` (new), `web/src/features/audit/routes.tsx` (new), a CSS module and their tests
- `web/e2e/audit-log.spec.ts` (new)
**Change**
- `Modules.Records.Application/Admin/Queries/GetAuditLogs/AuditLogEntryDto.cs`: one added member, the values as typed records (kind, act, fields), filled from the **shown** payload after every rule ran, never from the row. `payload` loses nothing, so outside callers see no change. Then `scripts/regen-snapshots.sh`.
- The menu entry, the redirect of `/admin/logs` **not yet** (B12b), and a link each way between the two pages.

## Defaults, for the PR text
1. The list shows when, who, what was done, to which record, and the outcome; the rest (address, session, request, payload) is in the details, opened in a side panel, with Escape to close.
2. It opens on changes only, the newest first, as the page does. Filters sit in one row; "More filters" holds the rest. The theme: who, what, when and where seen at once, little scrolling.
3. The table has three columns, Field, Was, Is now, one block for each changed row ("Name", "Charge line added"). Empty reads "(empty)". On a phone the two values stack.
4. Field labels are made from the field's name ("LastOrBusinessName" reads "Last or business name"), with a short list of better words in `valueLabels.ts`. A code stays as stored.
5. A value kept as a code (`idt-…`) reads "Number kept as a code", with a mark when old and new differ. A link to another record reads "another record" with the first eight characters, never as a link.
6. A withheld field reads "Changed. Not shown to you." A whole entry withheld keeps the server's reason, in the page's words.
7. The raw payload stays, closed, under "Technical details".
8. Filters stay out of the address, unlike other lists: record numbers, sessions and identifiers must not be in a URL or the browser's history.

## What must hold
- The screen adds no rule of its own and hides none: each flag has its sentence, and no count, empty state or message tells how many entries were withheld beyond what the page says today (`It_says_that_some_entries_are_not_listed_to_every_reader`).
- A protected victim: while any is protected, an Auditor or Command reader gets no values. The table then says so once, the same for every name.
- An identifier typed in the search goes in the body only, is cleared from the field when the filters are cleared, and is never in the query key as text that devtools or an error report keeps longer than the page.
- Each search writes an audit row: no polling, no refetch on focus, no prefetch of the next page.
- 429 `audit-lookup-limit` says when to try again. 400s go to their fields.
- Times in the agency's zone with the date; the whole instant in the details.

## Tests
- Every behavior of `Modules.Records.UI.Tests/Admin/AuditLogViewerTests.cs:99-330` (`The_new_filters_reach_the_request`, `The_detail_of_a_restricted_entry_shows_no_payload`), by name, in Vitest; `ValueChanges` for each case of the defaults; axe on list and details.
- API: the typed values equal what the payload says for an administrator; empty for an Auditor while a name is protected; a closed field says only that it changed. Beside `Infrastructure.IntegrationTests/Audit/AuditValueScreenTests.cs`.
- `web/e2e/audit-log.spec.ts`: change a name, find the change, read the old and the new value.

## Migration
None.

## Split
B12a and [B12b](classic-B12b.md). If a build runs long, hand over after the server's typed values are tested, before the screen.
