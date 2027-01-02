# Classic B7: agencies

**Spec:** [Retiring the classic Blazor pages](../classic-retirement-plan.md#group-b-ports-each-removes-its-page-ordered-by-queued-packets-unblocked), row B7. **Steps every port shares:** [classic-admin-ports](classic-admin-ports.md): read it first, and delete it if this port is the last
**Base:** `bc82faf` (2 January 2027)
**Risk, model, effort:** who may rename which agency: access → Opus `xhigh`
**Review:** three rounds at most: round 1 Sonnet `high`; round 2 Opus `xhigh`, whose brief is "can anyone read or rename an agency they could not before, or learn of one outside their region"; a third only for what round 2 changed
**Size:** M. **Depends on:** nothing. **Collides with:** the shared files named in the steps; 1.3R PR 8a and 8b (`web/src/features/agencies/`, `RequestRolesBaseline.tsv`)

## Scope
`/app/admin/agencies` (`admin.agencies`): the region's agencies, and changing the name and code of one's own. "Set up an agency" opens the guided
setup, which already does all the page's own form did. Two new requests and their routes. The classic page goes.

## Read first
- `Modules.Records.UI/Pages/Admin/Agencies.razor:183-224` (`_agencies`) and `:306-345` (`SaveAsync`, `ExecuteDeleteAsync`): the list, the change and the delete. The rest is the setup form.
- `Modules.Records.UI/Services/AgencyManagementService.cs:17-88` (`CallerBelongsToAsync`, `DeleteAsync`): who may change what today (#118).
- `Modules.Records.Application/Roles/UserRoleAssignmentRule.cs:122-132` (`Reach`): the agencies where the caller's stored roles grant a permission.
- `Shared.Infrastructure/Identity/AgencyDirectory.cs:12-76` (`AgencyDirectory`), its port `Modules.Records.Application/Abstractions/IAgencyDirectory.cs`.
- `Modules.Records.Application/Configurations/Setup/SetUpAgencyCommand.cs:66-76` (`SetUpAgencyCommandValidator`) and `:106-107` (`IsCodeInUseAsync`): a name's and a code's rules.
- `Modules.Records.Application/Users/Commands/UnlockUserAccount/UnlockUserAccountCommand.cs` whole: the shape of an administrator's command. `web/src/features/users/UsersScreen.tsx` and `UserDialog.tsx` beside it: of the screen.

## Files
**Create**
- `Modules.Records.Application/Agencies/GetAgenciesQuery.cs` (new): `admin.agencies`, `[Audited(AuditKind.Admin)]`; the region's agencies with name, code, active, created, and `canChange`
- `Modules.Records.Application/Agencies/ChangeAgencyCommand.cs` (new): `AgencyId`, `Name`, `Code`; `admin.agencies`, `[PrivilegedFunction]`, `[Audited(AuditKind.Admin)]` with the agency as its subject; validator and handler
- `web/src/features/agencies/AgenciesScreen.tsx` (new), `web/src/features/agencies/AgencyDialog.tsx` (new) and their tests; `Modules.Records.UI.Tests/Api/AgencyApiTests.cs` (new); `web/e2e/agencies.spec.ts` (new)

**Change**
- `Modules.Records.Application/Abstractions/IAgencyDirectory.cs:10-29` (`IAgencyDirectory`) and its class: every agency of a region, and the save of a name and code; its four fakes in the tests (`grep -rn ': IAgencyDirectory'`)
- `Modules.Records.Application/Roles/UserRoleAssignmentRule.cs:128-132` (`Reach`): takes the permission, `admin.users` where nothing is given
- `Modules.Records.UI/Api/AgencySetupApiEndpoints.cs:14-20` (`MapAgencySetupApi`): `GET /agencies` and `PUT /agencies/{id}`
- `Modules.Records.Application.Tests/Authorization/RequestRolesBaseline.tsv`: two rows
- `web/src/features/agencies/AgencySetupScreen.tsx:212` (`/admin/agencies`) and `:781` (`/admin/agencies`), `web/src/features/agencies/routes.tsx:9-16` (`setup`), `web/src/features/agencies/api.ts:15-17` (`agencyKeys`), `web/src/layout/navigation.tsx:407` (`Agencies`)
- `Modules.Records.UI/Services/IAgencyManagementService.cs:5-12` (`IAgencyManagementService`): `UpdateAsync` and `DeleteAsync` go; the two reads stay, for `UserAccountAdministration` and its tests

**Delete**
- `Modules.Records.UI/Pages/Admin/Agencies.razor`, `Modules.Records.UI/Services/AgencySetupService.cs` with its line in `Modules.Records.UI/Program.cs:253` (`IAgencySetupService`)
- `Modules.Records.UI.Tests/Account/AdminServiceAuditProxyTests.cs:181-203` (`An_out_of_agency_agency_rename_is_recorded_as_denied`): it calls `UpdateAsync`; its case moves to `AgencyApiTests`, and the row there names the new request
- `Modules.Records.UI.Tests/Admin/PasswordNeededTests.cs:153-188` (`/admin/agencies`) and `Modules.Records.UI.Tests/Admin/RegionValuePagesTests.cs:279-330` (`The_setup_form_lists_what_the_region_gives_a_new_agency`), with what only they used. The second's words have their test in `web/src/features/agencies/AgencySetupScreen.test.tsx`: check, and add what is missing

## Defaults, for the PR text
1. **No Delete.** On the page it could never work: it was offered for agencies one belongs to, and an agency somebody belongs to is refused ("has users assigned"). An agency's records outlive it in any case.
   An agency is not switched off here either: nothing in the application does that.
2. **Change is offered where the person's roles grant `admin.agencies` in that agency,** not wherever they are a member. An administrator of one agency who is an officer in another could rename the other.
   The owner ruled the same for users on 13 December (`Documents/rulings/1.3.md`, Q1). Stricter than today, so no one gains anything.
3. A code is required, and has setup's rules and its "already used" refusal, but only when it is changed: an agency with an old code, or none, can still correct its name.
4. Everyone with `admin.agencies` sees the region's whole list, as today, one's own first.
5. One agency is one card on a phone; no paging (a region has a handful).

## What must hold
- The list is the caller's jurisdiction's, taken from the session, never from the request. An id of another region's agency is the same 404 as one that does not exist.
- An agency of the region the caller may not change: `canChange` false, no button, and the `PUT` is a 403 with a `Denied` row that names the agency (today's `An_out_of_agency_agency_rename_is_recorded_as_denied`).
- `canChange` and the handler ask one function. The roles are read as stored, for the day it is in that agency, never from the sign-in.
- A region administrator who works in no agency gets what the page's policy gave them: find out which, and test it, before the redirect takes the policy over. One who set an agency up is a member of it and may change it.
- The password is asked for again on the change, as on the page; the typed name stays.
- A new name shows at once where this tab shows it: the agency switcher, the header and the session's agencies (`/auth/me`) are read again. What is printed from then on says the new name; a copy that was kept keeps the old one.
- The log entry says the old name and code and the new ones (the owner's ruling of 31 December, `Documents/rulings/1.4.md`). The accounts database has no capture of values (`RecordValueCapture` reads the records database), so the command has to say them;
  `Shared.Infrastructure/Audit/AuditLogEntryFactory.cs:559-573` (`AgencySetUpDomainEvent`) is how setup does. If that takes more than one small event, leave it out and say so in the PR.
- A name or code with only spaces is refused, both are stored trimmed, and the code in capitals, as setup stores it.
- "Set up an agency" is shown only with `jurisdiction.agency-setup`.

## Tests
- `AgencyApiTests`: the list by region; `canChange` for an administrator, an administrator who is an officer elsewhere, a region administrator and a role that ended yesterday; the change; 403, 404 (the two alike), 400 on each field, a code in use in other capitals, one's own code kept; no antiforgery token; the password asked for again; the log entry.
- Handler tests beside `Infrastructure.IntegrationTests/Configurations/AgencySetupFlowTests.cs`; `UserRoleAssignmentRule` unchanged for users (its tests pass as they are).
- `RequestPermissionBaselineTests`, `PrivilegedFunctionCoverageTests`, `RequestAuditCoverageTests`, `ClassicRedirectTests`, `PagePermissionBaselineTests`, `NavMenuTests`.
- `web/e2e/agencies.spec.ts`: change one's own agency's name, see it in the header, put it back.

## Migration
None.

## Split
None. If it runs long, ship the two requests and their routes first.
