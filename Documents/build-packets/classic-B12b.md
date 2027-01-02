# Classic B12b: the audit trail's protection in the app, and the older page removed

**Spec:** [Retiring the classic Blazor pages](../classic-retirement-plan.md#group-b-ports-each-removes-its-page-ordered-by-queued-packets-unblocked), row B12 (second half). **Steps every port shares:** [classic-admin-ports](classic-admin-ports.md): read it first
**Base:** `a6116fe` (2 January 2027)
**Risk, model, effort:** audit integrity and its settings → Opus `xhigh`
**Review:** up to three rounds: round 1 Sonnet `high`; round 2 Opus `xhigh`, whose brief is "can a break or an alert be missed, or acknowledged by the wrong person"
**Size:** M. **Depends on:** [B12a](classic-B12a.md). **Collides with:** as B12a; B13 (the Super pages), which takes what is left of the viewer

## Scope
On the audit log's screen: whether the trail is intact, when it was last checked, "Check now", open alerts with their acknowledgement, and the audit
settings. All over endpoints that exist. Then `/admin/logs` is removed and redirects. The Super user's page keeps the Blazor viewer until B13.

## Read first
- `Modules.Records.UI/Components/AuditIntegrityPanel.razor`: the panel, whole.
- `Modules.Records.UI/Api/AuditApiEndpoints.cs:50-84` (`GetAuditStatusQuery`, `VerifyAuditIntegrityCommand`, `AcknowledgeAsync`) and `:156-190` (`GetAuditSettingsQuery`), with the class's remarks at `:19-45` (`audit.manage`): who may do what.
- `Modules.Records.UI/Components/AuditAlertBanner.razor`: the banner whose link leads here.

## Files
**Create:** `web/src/features/audit/AuditProtection.tsx` (new), `web/src/features/audit/AuditSettingsForm.tsx` (new), with tests
**Change:** `Modules.Records.UI/Components/AuditLogViewer.razor` and the panel lose their agency half; `Modules.Records.UI/Components/AuditAlertBanner.razor` and the menus link to the new address; `ClassicRedirects` gains `/admin/logs` under `audit.read`; the tests and scripts that name the page: `git grep -l "admin/logs"`
**Delete:** `Modules.Records.UI/Pages/Admin/Logs.razor`

## Defaults, for the PR text
1. One line when all is well ("The log is intact. Checked 2 January, 3:10 AM."). Alerts come first and open, in the warning colors, when there are any.
2. Settings are a section read only when opened, as now: reading them writes an audit row.
3. A reader without `audit.manage` is told that there is a break or an alert, not what was found nor who acknowledged it.
4. The Super user's log stays where it is: there is no Super area in the app yet.

## What must hold
- Acknowledging is a privileged change: it asks for the password again when due (the `unwrap(() => api.POST(...))` pattern), needs a reason, and the reason is never in an address or a log.
- An acknowledgement lost to a check at the same moment says to try again; a refused check says when the next may run; a status that can't be read never reads as intact.
- Only the settings that were changed are sent. A shorter retention says that it applies 30 days later.
- After a check or an acknowledgement, the banner follows at once.

## Tests
- `Modules.Records.UI.Tests/Admin/AuditLogViewerTests.cs:334-662` (`An_audit_reader_without_audit_manage_sees_no_acknowledge_and_no_settings`, `A_shorter_retention_saved_says_it_applies_thirty_days_later`): each by name in Vitest; the file keeps what Super's page needs (`Supers_panel_reads_supers_status_offers_no_verification_and_acknowledges_as_super`).
- `Modules.Records.UI.Tests/Navigation/NavMenuTests.cs`, `Modules.Records.UI.Tests/Admin/AuditAlertBannerTests.cs`, `web/e2e/classic-redirects.spec.ts`, `scripts/demo-browser/a11y.js`: the new address.

## Migration
None.
