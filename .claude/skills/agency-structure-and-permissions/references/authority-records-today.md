# Authorization in Authority.Records today, and how to move it

Verified against the code when this file was written. The project is moving; re-check
with the greps below before relying on any line.

```bash
grep -rn "Authorize(Roles" --include=*.razor --include=*.cs Modules.Records.UI
grep -rn "RequiresRole(" --include=*.cs Modules.Records.Application
grep -rn "AuthorizeView Roles" --include=*.razor Modules.Records.UI
grep -rn "IsInRole(" --include=*.cs --include=*.razor .
```

## Contents

- [What exists](#what-exists)
- [Gaps against an agency's needs](#gaps-against-an-agencys-needs)
- [Migration path](#migration-path)
- [Mechanics for each layer](#mechanics-for-each-layer)
- [Tests](#tests)

## What exists

**Tenancy (strong).** `AppDbContext` applies named global query filters to every
aggregate: soft delete, jurisdiction (`JurisdictionId == CurrentTenantId`), and for
`IAgencyOwned` types (incidents, arrests, citations) the active agency. Names and
locations are a shared index across agencies in a jurisdiction by design (issue #118).
The user's jurisdiction and primary agency are claims added by
`RecordsUserClaimsPrincipalFactory`; additional agencies come from `UserAgencies`, and
`ActiveAgencyContext` holds the one in use. `BlazorTenantProvider` supplies tenant ids
inside circuits where `HttpContext` is unavailable.

**Roles (coarse).** Six ASP.NET Identity roles, constants in
`Modules.Records.Application/Abstractions/RoleNames.cs`: `Super`, `Admin`, `Supervisor`,
`Officer`, `Dispatcher`, `Records`. Ensured on every start by `SuperUserBootstrapper`
(and by the development seeding in `Modules.Records.UI/Program.cs`). Users get them
through `UserManagementService` and the Admin Users page. `Records` was added for records
unit staff; today it can reach exactly what `Officer` and `Dispatcher` can, and nothing
gives it the merge, release or sealing duties the permission model assigns to it.

**Page guards.** `Pages/_Imports.razor` applies `[Authorize]` to every page, so any
signed-in user can reach any page that does not narrow it. Admin pages narrow to `Admin`
or `Admin,Supervisor`; Super pages to `Super`; a few print pages list the five agency
roles. The incident, arrest, citation, name and location pages do not narrow by role.
`NavMenu.razor` hides sections with `AuthorizeView Roles=...`.

**Request guards (every command and query, coarse).** `AuthorizationBehavior` runs first in the
MediatR pipeline and enforces `[RequiresRole(...)]` and `[DemoOnly]` on request types
(issue #125). Every command and query now carries `RequiresRole`, and
`CommandAuthorizationCoverageTests` fails the build's tests when a new one does not. The
attribute accepts comma-separated lists, and `RoleGroups` holds the shared ones:

| Group | Roles | Requests |
|---|---|---|
| `RoleGroups.RecordWriters` | Admin, Supervisor, Officer, Records | Create and edit: locks, open, close, archive, links, narratives, mugshots, record numbers. The five create pages carry the same group in `[Authorize(Roles = ...)]` |
| `RoleGroups.AdminOrSupervisor` | Admin, Supervisor | Every `SoftDelete*` and `Restore*` command, `VoidIncidentCommand` and `GetDeletedIncidentsQuery`; picklist item and setting changes, charge seeding, test-data generators |
| `RoleGroups.AgencyStaff` | Admin, Supervisor, Officer, Dispatcher, Records | Every other records query (records, dashboard, map, picklists, charges, configuration reads, mugshot content), plus picklist default seeding, which `GetPicklistItemsQuery` sends while any reader views a form. The `/mugshots/{id}` endpoint requires the same group |
| `RoleNames.Admin` | Admin | Charge catalog changes, agency configuration, jurisdiction hotkeys and maps key, read-model rebuild, the jurisdiction audit log query |
| `RoleNames.Super` | Super | The cross-jurisdiction audit log query only |

`Dispatcher` is read-only. `Super` and users with no role are refused every command and
every records query. The record pages hide what the server would refuse: Modify,
"+ Add" and the New links (dashboard, list headers, the New shortcut) need `RecordWriters`;
Delete, Delete draft, Void, Restore, "Show deleted", list-row actions and narrative Delete need
`AdminOrSupervisor`. Empty-state hints that tell the user to enter modify mode (or upload a
mugshot) are shown only to `RecordWriters`; a read-only user sees just the "No … linked/stored"
title. Markup uses `<AuthorizeView Roles="@RoleGroups.X">`; code paths (shortcuts,
`?autoModify`, the list actions column, `_canSupervise`) use `RoleGroupExtensions.IsInRoleGroup`
in `Modules.Records.UI/Helpers`. Both read the same `RoleGroups` constant as the request's
`[RequiresRole]`, so change the group in one place. Hiding is a convenience;
`AuthorizationBehavior` remains the guard.

**Aggregate policies (lifecycle, not identity).** `DefaultAuthorizationPolicy<T>` and its
per-aggregate subclasses check lock ownership and record status. `IModificationContext`
carries `CanOverrideLocks` and `CanModifyClosedRecords`, but `DependencyInjection.cs`
constructs `UserModificationContext(userId)` with neither set, so nobody can amend a closed
record through the domain. Lock override exists only as an explicit takeover (#127): the
`TakeOver*Lock` handlers check the agency's `LockTakeoverRoles` setting (default Supervisor and
Admin), grant `CanOverrideLocks` for that one call, require a reason, and audit the previous
holder. A shared name or location locked by another agency's user cannot be taken over.

**Sessions.** Cookie authentication with an eight-hour sliding expiry.
`ActiveUserSecurityStampValidator` and `RevalidatingIdentityAuthenticationStateProvider`
end sessions and circuits when a user is deactivated.

**Audit.** Domain events are written to an audit trail and shown in the Admin and Super
log viewers. It records changes. It does not record views, searches, prints or exports.

## Gaps against an agency's needs

| Gap | Consequence |
|---|---|
| Requests are checked by coarse role group only | Any agency user can read every record in the agency; the UI hides refused actions by the same role groups |
| Roles are hard-coded strings in attributes | An agency cannot tailor access; a new role means a code change in many files |
| No scope: no "own", no unit | A supervisor is a supervisor of the whole agency |
| No organisation structure | No routing of approvals, no unit queues |
| No record-level restriction | Juvenile, sensitive and internal records are visible to every user in the agency |
| No separation of duties | Nothing stops approving one's own work once approval exists |
| Closed-record amendment is unreachable | A closed record can only be reopened, not corrected in place (lock takeover now exists, #127) |
| No view, search or export auditing | Misuse cannot be investigated; falls short of the CJIS audit events in `ncic-cjis` |
| `Admin` doubles as "sees everything" | Privileged administration is not separated from record access |
| No records, investigator, evidence or analyst role | Personas in `Documents/personas.md` borrow `Admin` or `Supervisor` |

The demo signs visitors in as `Supervisor`. Any change here must keep the public demo
usable: seed the demo role bundle with enough permissions to explore, and none of the
`admin.*` or `restricted.*` ones.

## Migration path

Each step leaves the app working and the demo unchanged in behaviour.

1. **Close the request-guard gap with roles first.** *(Done for commands and queries: `RoleGroups`,
   `CommandAuthorizationCoverageTests`.)* Add `[RequiresRole]` to every
   mutating command, using today's role names, so the server refuses what the UI already
   hides. Add an architecture test that fails when a command in
   `Modules.Records.Application` has neither a `RequiresRole` nor an explicit
   `[AllowAnyRole]` marker. This is the cheapest large improvement and needs no schema
   change.
2. **Introduce permissions behind the roles.** Add a `Permissions` constants class and a
   `[RequiresPermission]` attribute; map the six roles to permission sets in code.
   `ICurrentUserContext` gains `HasPermission(permission)`. Convert attributes from roles
   to permissions. Behaviour is identical; names are now right.
3. **Wire the override flags.** Build `UserModificationContext` from the current user's
   permissions (`lock.override`, `incident.amend`) and require a reason on the commands
   that use them.
4. **Make role-to-permission mapping data.** Tables for roles and their permissions per
   agency, seeded from the code defaults, with an admin page. Add the `Records`,
   `Investigator`, `Evidence custodian`, `Analyst` and `Command` defaults.
5. **Add the organisation structure** (`organization-structure.md`) and stamp
   `OwningOrgUnitId` on new records.
6. **Add scope** to permission grants and resolve it in queries and checks.
7. **Add restrictions**, starting with Juvenile because the law requires it, then
   Sensitive with an access list.
8. **Add view, search and export auditing.**

Steps 1 to 3 are worth doing before any new module. Steps 5 to 7 are worth doing with the
first feature that needs them (review routing, case management, juvenile handling).

## Mechanics for each layer

**MediatR request.** Keep enforcement in a pipeline behaviour registered before
validation, as `AuthorizationBehavior` is in `AssemblyReference.cs`. A static permission
check needs only the request type. A record-scoped check ("may approve *this* incident")
needs the record: either have the request implement an interface that exposes the target
id and resolve it in the behaviour, or perform the check at the top of the handler through
one shared `IRecordAccessService`. Do not scatter ad hoc `IsInRole` calls in handlers.

**Queries.** Visibility must be part of the SQL. Options, in order of preference:

- Extend the global query filters with a restriction filter, the way the agency filter is
  written, reading the user's restriction permissions from the context. Filters apply to
  every query, including ones written later by someone who never read this file.
- For read models (which are what list pages query), copy `IsRestricted`, the
  restriction kind and `OwningOrgUnitId` onto the read-model row in the projection and
  filter there. Remember the rebuild path must set them too.
- Access lists need a join or a per-user materialised set; keep them out of the global
  filter and apply them through a shared extension method used by every list query.

`AppDbContext` is transient and created per handler, and background services run with no
user. A filter that reads user permissions must default to "system: sees all" only when
there is genuinely no user, never when the user lookup merely failed.

**Blazor UI.** Keep `[Authorize]` on pages and `AuthorizeView` in menus as conveniences,
switching to named policies (`[Authorize(Policy = "incident.approve")]`) backed by one
`IAuthorizationPolicyProvider` that maps policy names to permission requirements. Buttons
ask the same service the handlers use. Never branch on role names in components.

**Domain.** Separation-of-duties and state rules belong in aggregates and their policies
(`IncidentAuthorizationPolicy` and friends are the place). Pass facts in through
`IModificationContext`; do not give the domain a dependency on Identity.

**Identity and claims.** Put the user's permission set and unit ids in a per-circuit
cache keyed by user and security stamp, not in the cookie, so a change takes effect
without re-login and the cookie stays small. Rotating the security stamp when roles or
assignments change reuses the revalidation that already exists.

**Super.** `Super` operates across jurisdictions for provisioning. It should not imply
access to an agency's records. Keep its powers to jurisdiction and agency administration
and audit them.

## Tests

- Architecture test: every command has a permission attribute or an explicit opt-out.
- For each guarded request: a user without the permission is refused with
  `UnauthorizedAccessException`; a user with it succeeds.
- Tenant tests already exist in `Infrastructure.IntegrationTests`; extend them so each
  new list query is called as a user from another agency and returns nothing.
- Restriction tests per surface in "Where a restricted record can leak"
  (`permission-model.md`): list, count, search, involvement list, read model after
  rebuild, export, audit viewer.
- Separation of duties: author cannot approve; relaxed only when the agency setting is on.
- Deactivated user and changed role take effect on a live circuit within the validation
  interval.
- Demo account: can do what the demo script needs and is refused `admin.*`.
