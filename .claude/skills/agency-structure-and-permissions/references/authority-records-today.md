# Authorization in Authority.Records today, and how to move it

Verified against the code when this file was written. The project is moving; re-check
with the greps below before relying on any line.

```bash
grep -rn "Authorize(Policy" --include=*.razor --include=*.cs Modules.Records.UI
grep -rn "RequiresPermission(" --include=*.cs Modules.Records.Application
grep -rn "AuthorizeView Policy" --include=*.razor Modules.Records.UI
grep -rn "HasPermission\|IsInRole(" --include=*.cs --include=*.razor .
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
The user's jurisdiction and primary (home) agency are claims added by
`RecordsUserClaimsPrincipalFactory`; additional agencies come from `UserAgencies`. Since
classic B0 (`Documents/specs/classic-B0-active-agency.md`) the agency a signed-in session
works in is the server's: `UserSession.ActiveAgencyId`, chosen with
`PUT /api/v1/auth/active-agency` (`ActiveAgencySwitcher`, audited in both agencies) and
checked on every request against the account's agencies now (a membership, active, in its
jurisdiction: `ActiveAgency.Resolve`), so an agency the account has left is never acted in.
Requests under `/api` read it (`HttpTenantProvider`, `HttpCurrentUserContext`: an agency
permission is the active agency's version of the user's roles, a jurisdiction-level one
follows the home agency). The classic pages work on the same value (D19): the header's
`ActiveAgencyContext` loads the session's agency, switches it through the same
`ActiveAgencySwitcher`, and the layout reloads a page whose session has moved since;
`BlazorTenantProvider` supplies it inside circuits, where `HttpContext` is unavailable.

**Roles (flat, editable per agency).** Nine ASP.NET Identity roles, constants in
`Modules.Records.Application/Abstractions/RoleNames.cs`: `Super`, `Admin`, `Command`, `Supervisor`,
`Officer`, `Investigator`, `Dispatcher`, `Records`, `Analyst` (`RoleNames.Agency` is all but `Super`). Ensured on every start by `SuperUserBootstrapper`
(and by the development seeding in `Modules.Records.UI/Program.cs`). Users get them
through one copy of the rule, `UserRoleAssignment` (roadmap 1.3 PR 7b: D27, D37, the warning row of restricted access
given), written by the role writer `IUserRoleStore` (`Shared.Infrastructure/Identity/UserRoleStore.cs`): `SetUserRolesCommand`
at `PUT /api/v1/users/{id}/roles`, and the create and update requests under `Modules.Records.Application/Users` behind
`/api/v1/users`, whose other fields `UserManagementService` saves (classic B1a, through `IUserAccountAdministration`), from
the React Users screen at `/app/admin/users` (classic B1b; the classic Users page is removed and its address redirects
there). User administration reaches only the agencies where the caller holds `admin.users`; a role taken away, a
deactivation or a deletion that would leave an agency with no administrator is refused (`LastAdministratorRule`), and so
is deactivating or deleting oneself or a user who holds more (the owner's rulings of 13 December), and reactivating or
taking a role away from a user who holds more, or changing a demo account's roles while the demo runs (the ruling of
about 14:29, 1.3 PR 7b-2), or its agencies (the ruling of about 16:09, 1.3 PR 7c). The agency's separation rules (1.3 PR 7c,
`SeparationRules`, `ISeparationOfDuties`) hold on every role and user save. A Super user resets an
agency's role to its default (`POST /api/v1/agencies/{agencyId}/roles/{role}/reset`). `Records` was added for records
unit staff; today it can reach exactly what `Officer` and `Dispatcher` can, and nothing
gives it the merge, release or sealing duties the permission model assigns to it.

**Permissions (fixed catalogue; which role holds each is per-agency data).** `Permissions`
(`Modules.Records.Application/Abstractions/Permissions.cs`) is the catalogue, named `area.action`:
`incident.read`/`write`/`delete`/`reopen`/`archive`/`void`/`approve`/`clear` (`reopen`: reopen a closed report in one
step, and approve or decline a request to reopen one that a writer of the report without it made, 1.1 PR 8; `approve`:
approve or return a report submitted for review, roadmap 1.1; `clear`: the NIBRS exceptional clearance, roadmap 1.2), `arrest.approve` (the same for
arrest reports, 1.1 PR 7, where the agency reviews them; granted by the `AddArrestReview` migration to every edited role
holding `arrest.delete`, each grant audited), the same read, write and delete for
arrests, citations, names and locations, `name.merge`, `records.read`/`write`/`delete` for what hangs off
any record (narratives, people on reports, mugshots, related records, the home page),
`records.print` and `records.export` for printing a record and exporting a list (1.7; each one is also
logged in the output log, `RecordOutput`), `records.pseudonym` for recording a victim's pseudonym on an incident, seeing the victim's true name where the screens show the pseudonym, each view audited, reading the audit log's rows tied to such an incident, and its rows about name records while a pseudonym is in force, in full, and changing text that names the victim, which the screens offer to correct to the pseudonym, and, beside `name.merge`, comparing, merging and unmerging names while a pseudonym hides any victim's name in the agency from the user (1.19 and 1.27, core), `release.read`, `release.write`,
`release.prepare` and `release.issue` for the records request log and release copies (1.19, module `release`; Records holds all four,
Supervisor and Admin read and log, Command reads; prepare and issue are restricted access), `court-order.read`,
`court-order.write`, `court-order.confirm` and `court-order.carry-out` for the court order register (1.20 and 3.3, core
module `court-orders`; Records holds all four and nobody else does, the administrator included: all four are
restricted access, because the register names people a court has ordered the agency to forget or to shield),
`retention.read`, `.hold`, `.write`, `.approve` and `.carry-out` for the records schedule (1.20R PR 2, module `retention`,
switchable; approve and carry-out are restricted access; Records holds all but approve, the records management officer
read, hold and approve, Admin read, hold and write, Command and Supervisor read and hold; the schedule's settings take
`retention.approve` beside `admin.config`),
`nibrs.report` (record the state's acceptance or deletion of a NIBRS report, the work queue) and `nibrs.submit` (the
monthly NIBRS submission: prepare, download, send, load the state's responses; 1.15 PR 3; restricted access and
agency-wide only, since the file carries every reported record's data whoever may open it; held by Records and the
records supervisor, and given once to edited records roles holding `nibrs.report` by the start-up step
`EditedRecordsRoleNibrsSubmitGrant`), the interface engine's `interface.read`, `.configure`, `.activate`, `.keys`,
`.review`, `.replay`, `.content` and `.audit` and the calls' `call.read` and `call.remarks` (1G.0 PR 1, module
`interfaces`, switchable: Admin holds every `interface.*` and `call.read`; Command, the records supervisor and the auditor
read connections and what left; Records, the records supervisor and the patrol supervisor work the review queue; most
roles read calls; `call.remarks`, a call's remarks and its caller, is restricted access, held by Records, the records
supervisor, the patrol supervisor and the investigator; edited roles get what nobody could otherwise give them from the
start-up step `EditedRoleInterfaceGrant`), the field contacts' `fieldcontact.read`, `.write`, `.review`, `.delete` and
`.manage` (1.17 PR 2, module `field-contacts`, switchable: officers and investigators read and write; the patrol supervisor
reviews and deletes as well; Records and the records supervisor hold contacts past their retention and dispose of them;
Command and the analyst read; Admin holds all five; the dispatcher, the evidence technician, internal affairs and the auditor
hold none; edited roles got the same as their default from the start-up step `EditedRoleFieldContactGrant`; since 1.17 PR 3
a contact is a restrictable record like a report, and all but `.manage` take a scope; since PR 4a `.write` lets an officer
write contacts and change their own until the review (since PR 5 also record the stop a citation or an arrest they can read came from), `.review` changes any draft, reviews, returns, and changes a reviewed one
with a reason, `.delete` deletes and restores, and nothing asks `.manage` before the retention queue), `case.read`,
`case.work` and `case.supervise`, `charge.read`, `charge.seed`, `picklist.read`, `config.read`, the
`admin.*` set (charges, picklists, code tables, config, name index, maintenance, users, agencies, roles, and since 1.12 PR 5a
`admin.geofile`: the agency's beats, districts and other area layers; Admin only by default, requires `location.read`, given once
to edited Admin roles holding it by the start-up step `EditedAdminGeofileGrant`),
`audit.read`, `audit.manage` (1.4 PR 5c: the audit settings, and the audit-read and integrity rows of the log; Admin
only by default, not Command), `super.audit-read`, `super.audit-manage` (the same for the Super log)
and `super.jurisdictions` for the Super role, and
`jurisdiction.agency-setup` (1.26) and `jurisdiction.settings` (3.11: the region's own setting values and locks, the
picklists it publishes to its agencies, its narrative templates, name auto-linking and the Google Maps key) for a jurisdiction admin: the Admin role of a user with no home agency,
whatever agency they are working in (`RolePermissions.IsGrantedInJurisdiction`). The jurisdiction-level ones
(`Permissions.IsJurisdictionLevel`: `super.*` and `jurisdiction.*`) are in no module and no agency role.
`RolePermissions` is the default role set: since 1.3 PR 6, thirteen agency roles (Admin, Command, Supervisor, Officer,
Investigator, InvestigationsSupervisor, Dispatcher, Records, RecordsSupervisor, EvidenceTechnician, InternalAffairs,
Analyst, Auditor) and, since 1.20 PR 7a, a fourteenth, CustodianOfRecords, each with a display name (`RoleNames.DisplayName`) and some grants narrower than agency
(`RolePermissions.ScopeFor`: Officer writes `@own`, Investigator's incidents, arrests and citations `@assigned`, Supervisor's
acts on records `@unit`, case work `@assigned`, the investigations supervisor's cases `@unit`). Cases are screened and supervised by the
investigations supervisor, not the patrol supervisor; a dispatcher reads the indices but no report; internal affairs holds
`record.restrict` with `restricted.internal` and `restricted.sensitive`, so it can lift Internal and Sensitive and mark
Internal on a sensitive record (the owner's decision of 8 December 2026), while Command sees Internal records and marks
nothing; the records supervisor decides a court order's sensitive and internal candidates (3.3 Q11); the auditor reads the
audit log only, and evidence audits since 1.11; the evidence technician is the evidence custodian (1.11 PR 2: `evidence.read`,
`intake`, `custody`, `manage`; see "Evidence custody" in `Documents/architecture/property-and-evidence.md` for every role's evidence grants, the three
restricted-access ones and the officer's `evidence.read@own`). The custodian of records (3.3 D18) holds
`restricted.sealed` and the four `court-order.*` and reads no record type by itself, so it is given beside another role; it has
no members by default, and no other role can hold `restricted.sealed` (`RolePermissions.HeldOnlyBy`: refused on every write of a
role, dropped from a stored one). Since 1.20R PR 2 there is a fifteenth, RecordsManagementOfficer ("Records management officer": `retention.read`,
`retention.hold` and `retention.approve`), which reads no record type by itself either and has no members by default. An agency that had data before PR 6 keeps each of
its eight older roles it had not changed on the legacy basis (`AgencyRole.Basis` = `Legacy`, D26, set by the one-time
start-up step `LegacyRoleBasis`): the role holds what it held by default then (`RolePermissions.Legacy`, frozen,
agency-wide) together with its current default, and the role's screen shows it as changed until it is reset. A permission is
held only with what it requires (`PermissionCatalog.Requires`, D34): every write, delete and act on a record needs its
area's read, and the roles requests and the import refuse a role without. Before PR 6: for the six roles that predate
permissions it reproduced exactly the access the old role lists gave (migration step 2); `Command` (the reads and
`audit.read`) and `Analyst` (the reads) were added with step 4. `records.print` is in every role's reads; `records.export`
goes to Admin, Command, Supervisor, Records and Analyst. The 1.7 migration `AddRecordOutputLog` added
`records.print` to every role an agency had already edited that held `incident.read`, `arrest.read`,
`case.read` or `name.read` (its data step was folded away when the 1.6D cutover replaced the SQLite and SQL Server
migration sets with one PostgreSQL set built from the model): a migration may grant a new permission to stored roles only
where it keeps what they could already do. `records.export` was not added to edited roles. The 1.21 PR 4 migration
`GrantNewPermissionsToEditedRoles` (`EditedRoleGrant`, approved by the owner on 1 December 2026) gave every edited Admin
role the permissions its default gained since roles became editable (`reports.run`, `records.export` and 26 others), but
none the agency's audit trail shows it removed from that role, so an edited Admin can still give every default role; and
every edited Command role `reports.public`. `audit.manage` (1.4 PR 5c) reaches edited Admin roles by a one-time start-up
step instead, `EditedAdminAuditManageGrant` (the owner's ruling of 6 December 2026), on the same rule (not to a role the
trail shows it removed from), writing each role's change row through the application so the row is MAC'd. 1.3 PR 6's
`EditedRoleDefaultsGrant`, on the same pattern, gives edited Command roles `restricted.internal`, edited Supervisor roles
`record.restrict`, and edited Supervisor, Admin and Records roles that hold `records.write` the `records.route` of D38; and
`StrayContributorGrantCleanup` ends, once, the contributor grants that only opening a narrative had written (#512). From 1.7 PR 4 the
name print (a PDF from the React name since classic retirement B10, `POST /names/{id}/report`) needs `records.print` as well as `name.read`; the citation form prints
with `citation.read` alone (printing it is part of issuing it), and is logged all the same. A record print
checks the record's read permission in its handler and each section's own permission, leaving out and naming a
section the viewer may not see. `RequestPermissionBaselineTests` checks every request against
`RequestRolesBaseline.tsv`, the roles each request admits by default, so changing who may send a request
is a visible edit to that file.

**Per-agency roles (migration step 4).** Each agency can change which permissions any of its roles
holds on Administration > Roles (`/app/admin/roles`, React since 1.3R PR 6; `admin.roles`, Admin by default). A changed
role is one `AgencyRole` row in the records database (`GetAgencyRolesQuery`, `SetAgencyRoleGrantsCommand`);
a role never changed has no row, and a row whose `Permissions` is null (the agency chose the default
again) follows the default, including permissions later added to it. Since 1.3R PR 3a's first part roles are data:
a row has a `Kind` (`Default`, or `Custom` for a role the agency made, keyed `custom-` and twelve letters and digits,
which always stores its grants and never follows a default), a name and description of the agency's own, a `BasedOn`
default, `RetiredAtUtc` (a retired role grants nothing) and `DefaultsSeen`; the checks walk the agency's active roles
(`IAgencyRolePermissions.ActiveRoles`), not `RoleNames.All`. A custom role is held by a dated assignment only (1.3R PR 5b). The order of the roles (`RoleOrder`) and what an agency gives a role of the settings of how the product
starts (`AgencyRoleSettings`, roadmap 3.11 PR 10) decide nothing about access: `SettingsTableAccessTests` lists who may read them. The grants and reset requests over the API take custom roles and refuse a change that gives
restricted access, or a permission of a module limited to units, without `confirmRestrictedAccess` (R10). Since its second part an administrator creates a role (empty, or a copy, which is a grant held to D37,
the separation rules and R10), names and describes any role (R4: no default's key or code name nor `Super`, unique in
the agency, no quote nor control character), retires one (never `Admin`, nor while anyone holds it or a setting names
it) and reinstates it (a grant to whoever holds it), all through `AgencyRoleWriter`; the demo seeds "Reserve officer".
`IAgencyRolePermissions` answers every check for the user's active agency from a cache that the command clears; the UI's
`BlazorCurrentUserContext`, `HttpCurrentUserContext` and the page policies'
`PermissionAuthorizationHandler` all ask it (`IsGrantedToUser`, which settles a jurisdiction-level permission
from the user's home agency instead), so the screens and the server agree. Which roles the user holds there is
`IUserAgencyRoles.RolesOf` (1.3R PR 5a): the account's roles as stored, in the agencies it belongs to, without the agency's
retired ones, so a role given or taken counts at the next check of an open session; only `Super` and jurisdiction-level
powers go by the sign-in's claims, and `RoleMembershipCoverageTests` fails for code that asks them for anything else.
Safeguards: `super.*` and
`jurisdiction.*` cannot be given to an agency role, `Super` is not editable, and `Admin` always keeps `admin.users`,
`admin.roles` and the `config.read` the last needs (`RolePermissions.LockedFor`); `admin.org` and `admin.roles` require
`config.read` (1.3R PR 4a). Each change is audited with what was added and removed, and marked when the editor holds the role
(1.3R PR 4b). Since 1.3R PR 4b a permission a release adds to a default shows as pending on a role the agency edited, and is
accepted at the default's scope (`PendingDefaults`; the one exception to D37: outside restricted access, administration and
audit, into a role the editor does not hold), and `POST /api/v1/roles/preview` says in plain words what a role can see and do.
Since 1.3 PR 5 a stored grant may carry a scope (`permission@scope`); the role's screen sets
them through `/api/v1/roles`, and creates, copies, renames, retires and reinstates roles, accepts what a default gained, and
warns before taking away what the editor could not give back, naming who could (1.3R PR 6).

**Role assignments with dates (1.3R PR 5b).** Beside a user's standing roles (Identity roles, the same in every agency
they belong to), a role, default or the agency's own, can be given in one agency from today or a later day, until a last day or for
good (`RoleAssignment` in the accounts database). `UserRoleAccount.RolesIn(agency, day)` holds both, and every check answers from it for
the agency's own day (`IUserAgencyRoles`), so a role starts and ends by itself. It is ended (only nearer), revoked at once or
cancelled before it starts; a role given or taken today also ends the person's sessions. Nobody gives what they do not hold on every
day they give it for, nor puts into a role what they hold only until a date. Leaving an agency ends what was given there. Set on the
person's screen (PR 7, `/app/admin/personnel/{userId}`). Not yet: standing roles are not per agency (PR 8a).

**Agency or non-agency personnel (1.3R PR 5c, CJIS IA-4(4)).** Each agency marks each of its people as its own personnel or not
(`IUserAffiliations`, `UserAgencyAttributes` in the accounts database; unset until somebody says). `admin.users` sets it on the person's screen,
never one's own; it shows with a person's roles and effective access, in the personnel list (`admin.org` with `admin.users`) and in the
access review's list of people (`audit.read`). It decides nothing about access: do not read it in a check. It
goes when the person leaves the agency.

**The last administrator, over time (1.3R PR 5b).** An agency that has an administrator on a day, today or later, keeps one on it
(`LastAdministratorRule`): whatever takes away a standing role, an assignment, an account, a membership or what a role grants asks it,
a Super user's changes and the configuration import included, and is refused with the first day that would have none. Such changes take
turns in each agency by a lock in the accounts database, so a new path that takes access away enters the turn (`EnterAsync`) before it
reads what it compares. An assignment that reaches its last day asks nothing.

**Reviewing who may do what.** With `audit.read` alone somebody reads the roles, who holds each, the agency's people, and each person's
roles and effective access (`/api/v1/access-review`, 1.3R PR 5b), and changes none of it. The reads show a role given from a later day,
with its days, as not in effect yet.

**Modules (1.3, the first build slice).** `ModuleCatalog` (`Modules.Records.Application/Abstractions`) groups the
permissions into modules by area: incidents, arrests, citations and cases can be switched off per agency; names,
locations, records, reference data, administration and audit are core. Protection orders (`protection-orders`, roadmap 1.18) can be switched off too: `protection-order.read` is in every role's reads, `.serve` with the writes, `.write` for supervisors and records, `.confidential` (the protected people's addresses and places) for records only, `.delete` with supervision; a role an agency edited gets none of them, since they guard nothing it could already do. Warrants (`warrants`, roadmap 1.16) likewise: `warrant.read` in every role's reads, `.serve` with the writes, `.recall` for dispatchers, records, supervisors and admins, `.write` and `.validate` for records, supervisors and admins, `.confidential` (sealed warrants) for records only, `.delete` with supervision. A switched-off module is an `AgencyModule`
row in the records database (`GetAgencyModulesQuery`, `SetAgencyModuleCommand`, `GET`/`PUT /api/v1/modules`, `admin.roles`).
`IAgencyModules` answers from a per-agency cache that the command clears; `IAgencyRolePermissions.IsGranted` asks it, so
a module switched off, or one its module depends on (cases needs incidents), takes its permissions from everyone in
the agency, and every guard (requests, page policies, nav links, the sign-in response's permission list) agrees. Rows
for a core or unknown module are ignored. `Demo:DisabledModules` (comma-separated keys) switches modules off for the
demo agency on each start, and a bad key stops the start; `DemoModules.WithoutScreens` (server-built modules whose screens
have not merged: `field-contacts` now) are off whatever it says. A new permission area must join a module:
`ModuleCatalogTests` fails otherwise, and `RequestRolesBaseline.tsv` records each request's module. A module can also
be limited to units (`SetAgencyModuleUnitsCommand`, `PUT /api/v1/modules/{key}/units`, `admin.roles`): only members of a
listed unit, or of a unit beneath one, hold its permissions, so `IsGranted` names the user.

**Reports (1.21 and 1.28, PR 2 of the spec).** The switchable module `reports` holds four permissions (spec D27):
`reports.run` (every default role that reads records: all but Dispatcher and Auditor), `reports.build` (Admin, Command,
Supervisor, Records, the records supervisor, Analyst),
`reports.officer` (figures per officer or investigator; Command and Supervisor) and `reports.public` (the media blotter
and public statistics; Command). The last two are restricted access. None of them widens what a user can open: a run
counts only the records its reader may open, through the lists' `WhereVisibleTo` (D10). Roles an agency edited got
none of them when they were added (D28), so an edited Admin role, lacking `reports.run`, could no longer give the default
roles that hold it, nor reset their users' sign-in (`UserRoleAssignmentRule`). PR 4's data step
(`GrantNewPermissionsToEditedRoles`, above) gave edited Admin roles `reports.run` and `reports.build` with the other
permissions their default gained, and edited Command roles `reports.public`. The standard reports, drill-down, daily
activity and the analytics tiles and map (PR 4) need `reports.run`; officer and investigator figures also need
`reports.officer`. A report's PDF needs `records.print` and its CSV `records.export` as well (PR 5, D32), checked in
`ExportReportResultCommand`'s handler beside `reports.run`; the daily activity CSV withholds a juvenile's rows whatever
the exporter holds, as 1.7's list exports do. The builder's back end (1.28, PR 7) uses `reports.build` to save, share and
delete custom reports and code groups, and to run a definition that is not saved; a saved report shared with a reader runs
on `reports.run` alone. It runs under the reader's own permissions: a dimension or filter that needs one they lack
(`location.read`, `reports.officer`, `restricted.juvenile`, `case.read`, the reads a field derived from another record
needs) is refused naming it, and a row-level column is left out and named. Reading a saved report withholds the
values of a filter whose field the reader may not use (an officer's badge or name record, an investigator's user id,
without `reports.officer`) and names it in `notIncluded`. The officers and investigators a builder filter may choose
(`GET /reports/officers` and `/reports/investigators`, Q2) need `reports.officer`, `reports.build` and the source's reads
beside `reports.run`, each refused naming it, and list only those on the citations and cases the reader may open (D10);
with `keys` they name only those values and need no `reports.build`, so a sharee holding `reports.officer` sees the names a
saved report's filter holds (the owner's ruling of 6 December 2026 on #496; the standard reports already show that reader
the same names). Each read is audited as a List naming every value listed (an officer's name record, or the citation a
badge-only officer's label is read from; an investigator's user). Sharing is the definition's only, never
results: private, with units (members of the listed units and those beneath them, by
`IUserOrganization.UnitsAndAncestors`) or with the agency; `admin.config` may make any report private or delete it, and
may not share one. A builder report's files (PR 7b) follow D32: its figures print on `records.print` and export on `records.export`, naming no record; its list of records needs `records.export` as a CSV or a PDF, names every record it holds, and withholds, whatever the exporter holds, every row of a juvenile-restricted record, of an arrestee or defendant under the adult age, and of a victim under the larger of that and the state's child victim age. Public outputs (PR 9 over HTTP, PR 10's
React screens at `/app/reports/public`, the navigation's "Public outputs" for `reports.public`): the media blotter and public statistics are prepared by a holder of `reports.public`,
`restricted.juvenile`, `restricted.sensitive` and the reads they need, in a role the agency names in
`PublicOutputPreparerRoles` (Command by default), and issued by another such holder (`PublicOutputIssueSeparation`); the
three settings need `reports.public` as well as `admin.config`. The prepare is audited as a List (blotter) or Report
(statistics), the issue and every download of the stored file as an Export naming the output and its records. The demo gives its Supervisor
role `reports.public` and the two restricted permissions agency-wide, and names Supervisor beside Command as a preparer
(`DemoPublicOutputs`), so one visitor prepares and another issues.

**Agency structure (1.3).** Units form a tree per agency (`OrgUnit`, kinds `Division` and `Unit`, a materialised
`Path`), with shifts (`Shift`) and dated assignments (`Personnel` with owned `UnitAssignment`: member or supervisor,
primary or temporary, start and inclusive end dates in the agency's calendar, at most one primary on any day, ended
or cancelled but never rewritten). Units are deactivated, never deleted. Commands and queries live in
`Modules.Records.Application/Organization` (`admin.org`, Admin only by default; reading units and shifts needs
`config.read`), with endpoints under `/api/v1/units`, `/shifts`, `/personnel` and `/assignments`; every change is
audited. `IUserOrganization` answers, for a user on a date, their units, supervised units, the unit and division
subtrees and the primary unit, from a cache the commands clear. A new incident, arrest or citation is stamped with its
author's primary unit that day (`IUnitOwned.OwningUnitId`, copied to the read models); `SetRecordOwningUnitCommand`
(`PUT /api/v1/records/{type}/{id}/owning-unit`) moves it, refused while someone else has it open. Cases are routed to
units: the `InvestigativeUnit` picklist is retired, its items became top-level units with the same ids, and
`SeedDefaultOrgUnitsCommand` creates the six defaults for an agency with none. The `OrganizationScope` setting
(`AgencyWide` default, or `Units`) is stored now and read by scopes (1.3 PR 5). The structure has React screens at
`/app/admin/units` (the tree, a unit's panel, its default restriction for `record.restrict` holders, members on a date,
the unit-scope readiness panel), `/app/admin/shifts`, `/app/admin/personnel` and a person's unit assignments
(`/app/admin/personnel/{userId}`: add, end, cancel; read-only on one's own; beside their roles, marker and effective access since
PR 7, each to its own permission), on `admin.org`, and `/app/admin/modules`
(switch, limit to units) on `admin.roles` (1.3R PR 2, `web/src/features/admin/`). What the structure opens is confirmed as a
role edit is (R10, 1.3R PR 4a, `StructureConfirmation`): a module switched on, its limit widened or lifted, a unit moved or
a person assigned under a unit it is limited to, a later last day, and `OrganizationScope` back to `AgencyWide` are refused
without `confirmRestrictedAccess` when they give restricted access or a limited module to somebody. Shared master-index records (names,
locations, property) stay jurisdiction-wide; only their links to agency records are filtered (spec D29).

**Restricted-access permissions (1.3, D27, D37).** A permission that opens records or details the rest of the agency
may not see (`protection-order.confidential` and `warrant.confidential` now; `restricted.*`, sealing and release later) goes in
`RolePermissions.RestrictedAccess`, deliberately: it is the only exemption `AdminRoleDefaultsTests` allows from "the
Admin role holds by default every permission another default role holds", Admin never holds it by default, nobody adds
it to a role without holding it, and giving a user a role that holds it, or reactivating one, is recorded in the access
audit (`RestrictedAccessGiven`) under D27's default mode, Warn. The agency's `UserAdminRestrictedMode` (1.3 PR 7c,
`user-admin-restricted`: Off, Warn, Enforce) decides: Enforce refuses that grant, and any role or user save that would
leave someone holding `admin.users` or `admin.roles` together with restricted access; Off writes no row.

**What a user may see in queries (1.3).** `IApplicationDbContext.Access` is a `RecordAccess` snapshot: the active
agency, the user, and which record types the user can read (a case needs `case.read` and `incident.read`). Every query
over incidents, arrests, citations, cases and involvements applies it with `WhereVisibleTo`
(`Common/Extensions/AgencyScopeExtensions.cs`), writes included (a write that links another record needs its read
permission); `WhereAgencyScoped` is gone. A protective check that decides from a record the caller may not read (an
export's juvenile withholding, a print's JUVENILE marking) reads through `ReadToDecide(access)` in the same file
instead: the active agency (the jurisdiction for names), whatever the caller's read permissions and module switches,
deleted rows included, its values used only to decide, never shown, and failing closed when it cannot decide (spec D36). Names and locations shown on another record's page (relationships,
involvements) are limited by `name.read` and `location.read`. So a record type the user cannot read is absent from
lists, counts, relationships, the name profile, name links and merge preview, report persons, the analytics map and
the case queues (the classic home's counts, map and activity feed went with it in classic retirement A1b). `AgencyRecordAccess.CanAccessOwnerAsync` asks the owner's read permission too, so
narratives, mugshots, involvements and charge links follow their owner; a narrative linked to no record is visible
only to its author, a photo linked to no record only to its agency. Writes follow the same rule: linking people,
uploading photos, linking an arrest or citation to an incident and relinking a name's records need the owner's read
permission, so `records.write` (a core permission) never reaches a switched-off module's records. The Blazor record
pages only load and show the record types the user can read. **A count, section, list or link for a
record type the user cannot read is withheld, never shown as zero or none** (QA on 1.3): `IncidentDto.ArrestCount`
and `CitationCount` are null for such a reader; the incident list drops its Arrests column
(on screen and in the export); the incident page leaves out its Arrests or Citations section, an arrest or citation
page its Linked Incidents section (and an arrest its Primary Incident field); `GetIncidentsByArrestQuery` and
`GetIncidentsByCitationQuery` refuse a reader who cannot read incidents (403 on `/api/v1/arrests/{id}/incidents`);
the React name's linked records (classic B8c) and the React Relationships screen (classic B3) name only the types the user can read when they find none; a
record print leaves out and names the section (`NotIncluded`) rather than print "none"; and the warrants on a person
(1.16 PR 6: the React name profile's section, the name list's marker, the arrest screens' warning; the classic
arrest page's line went with that page in classic retirement B11b) render nothing and ask nothing without both `warrant.read` and `name.read` (only the arrest page's list
of the warrants a finalized arrest served needs `warrant.read` alone, as its route does), while a reader
with it who meets no active warrant is told D21's sentence ("No warrant shown from this agency's file…"), the same
whatever is sealed. Record restrictions and scopes extend
`RecordAccess` in later slices.

**Deleted records and cross-agency hygiene (1.3 PR 4a).** A deleted record is visible only to a holder of its type's
delete permission beside its read (`incident.delete`, `arrest.delete`, `citation.delete`, `records.delete` for
narratives, `name.delete`, `location.delete`, `property.delete` jurisdiction-wide; a case follows its incident; a photo is
removed for everyone), and is "not found" for anyone else: `RecordAccess.CanSeeDeleted…`, applied by `WhereVisibleTo` and
`AgencyRecordAccess`, so its narratives, people, charges and related records go with it. `DeletedRecordCatalog` lists
every soft-deletable entity and `DeletedRecordCatalogTests` fails for a missing one. A report keeps a person whose name
record was deleted, from its own copy, without that record's number. Only draft arrests and citations can be deleted
(D31, as incidents); charges link only from the agency's own catalog (D32); a name merge's link counts are the caller's
agency's, with one audit row per agency whose links moved (D35). `ParentIdQueryGuardTests` sends every query that takes a
parent id with another agency's ids and expects nothing back; a new one is covered automatically. Two rulings: a NIBRS
report state outlives its deleted source in the NIBRS queue, and its deletion at the state is recorded by whoever could
read the source were it not deleted (D42, `WhereReadableDeletedOrNot`); a deleted record's actions are not found for a
reader who may not see it (D43).

**Record restrictions (1.3 PR 4b, first part).** A record with a juvenile subject is restricted in the save that makes
it so (`RecordRestrictionStamper`, in the save's transaction), and from then on is visible only to a holder of
`restricted.juvenile` or to a user with a grant on it (its author, a contributor who could see it at the time, the
case's investigator, an open task's assignee); anyone else gets "not found". Enforced by the `Visibility` global filter
on incidents, arrests, citations and cases, and by the same test inside `WhereVisibleTo` for their read models,
involvements and NIBRS report states, so a new aggregate query is covered without doing anything, and a new read-model
query is covered by calling `WhereVisibleTo` as before. Work for the system (event dispatch, the outbox, the rebuild,
the seeder) runs inside `SystemAccess.Begin()`; never show a user anything read inside it. Default holders: Command
and Supervisor (`restricted.juvenile` and `restricted.sensitive`), Records (`restricted.juvenile`); Admin holds
neither, so an administrator sees a juvenile record only where they took part. Every open of a restricted record (a view
marked `OpensRecord`, a print, an export) writes a `RestrictedRecordOpened` row and fails without it, and every refused
attempt writes `RestrictedRecordRefused` (D22, `IRestrictedRecordAccessLog`), after the answer: the "not found" row saves a
`RestrictedRefusalCheck` and `RestrictedRefusalProcessor` decides it in the background, so the request does the same
work for a hidden record as for one that does not exist (#505); a new view that answers with a whole incident,
arrest, citation or case must be marked (`OpensRecordCoverageTests`). `RecordVisibilityCoverageTests` fails on a bare
`IgnoreQueryFilters()` and on a restrictable read model read without `WhereVisibleTo`, unless listed with its reason.
Since 4c's first part a holder of `record.restrict` marks a record they can see Sensitive or
Internal, with a reason, through the ledger (`RecordRestriction`), and sets its access list of users and units (a unit
covers its members and the units beneath); `restricted.internal` is Command's by default, and `record.restrict`
(Supervisor) is restricted access. Nobody lifts a category without its permission, or marks a record or sets
its list without holding, by role, every category it carries (D37); a list exists only while a person's restriction is on
the record. The audit viewers keep the
time, user, type, action and number of a row about a restricted record the reader may not see, and withhold its text.
Since 4c's second part a change to a record's restrictions or list releases the lock of a holder who may no longer see
it (`IUserRecordAccess` answers for a user other than the one signed in), every grant written or ended has its own audit
row (`RecordAccessGranted`, `RecordAccessGrantEnded`), and a protection order whose restrained person was a juvenile
withholds their date of birth and address from a reader without `restricted.juvenile` (the order itself stays).
Since 4c's third part a unit can carry a default restriction (Sensitive or Internal, set by a holder of `record.restrict`
and of the category, `PUT /api/v1/units/{unitId}/default-restriction`): each record created with it as the owning unit is
restricted in the creating save, through the ledger, with the unit on its access list for that category only
(`RecordAccessListEntry.LimitedTo`: a juvenile's record in the unit stays hidden from members without `restricted.juvenile`;
an entry a person set still covers every category). Each audit row names, when written,
the restrictable record it is about (`AuditLogReadModel.RestrictedRecordId`), and the audit viewers withhold the row by it
too, and by the record a part it names is on, worked out when read (a row from before #583 naming a release copy or
a pseudonym, and no incident in its payload, carries no stamp). Since 4c's fourth part a name of the shared index that is
only a juvenile subject (D15: on records only as the person who made them Juvenile) is hidden in every read of the
index from a user who does not qualify for Juvenile and can see none of its records: the Visibility filter on `Name`,
and `WhereVisibleTo` on the name read model (`WhereNameAllows` for a read that keeps its own permission check), both
reading `JuvenileOnlyNameRecords`, which the stamper keeps in the save. A new read of the name read model or the
duplicate queue must apply one of them (`RecordVisibilityCoverageTests`);
a duty that must reach every name (a business merge's employer rows) lifts the filter by name, and the duplicate scan runs
in system mode. Since 1.14 PR 3b every lookup of the name index by what the caller typed (the search box's person and
organization groups, the Names search and list with its export and pickers, the jurisdiction's names) also leaves out,
in the query, each victim with a pseudonym in force whom the caller's `records.pseudonym` grant does not cover
(`ScreenPseudonyms.ForNameSearchAsync`, `NameSearchScreen.Findable`; a new such lookup applies it or is listed with its
reason in `RecordVisibilityCoverageTests`), and a caller working in no agency finds no name; the possible-matches check and
a name's own page are not lookups of that kind. A protection order and a warrant name their people to all their readers alike, past D15, and a court
order's candidate search matches the whole index. The warrant and order checks on a name look past D15 (the owner's decision
6c, `HiddenNameMatches`): the active warrants and orders in force on a hidden name that the duplicate check on create would
have held the name on are one restricted item on its warrant section, marker and order section, naming neither. Since 1.3 PR 5's first part a role's grant carries a scope (own, assigned,
unit, division or agency; stored as `permission@scope`, the permission alone being agency, so every role stored before is
agency-wide): `ICurrentUserContext.ScopeOf` answers the widest among the user's roles, and the read of incidents, arrests,
citations, field contacts and cases at a narrower scope narrows the `Visibility` filter and `WhereVisibleTo` record by record (own: an author
or officer-of-record grant, the latter an incident's or field contact's reporting or an arrest's arresting officer's since post-MVP item 1; assigned: those, or an
investigator or task assignee grant; unit and division: those, or an owning unit in the user's
unit or division subtree, or none, and only once `OrganizationScope` is `Units`). Since its second part `restricted.juvenile`,
`restricted.sensitive` and `restricted.internal` take unit, division or agency scope (not own or assigned, which a part in the
record covers already): held at unit or division scope, a category qualifies the user only on the records owned within their
unit or division subtree, or by none, in the `Visibility` filter, `WhereVisibleTo`, D15's names, the audit viewer, the access
log, the stamper's contributor grant and the lock release (`RecordAccess.UnqualifiedOn`, `RestrictedScopeExtensions`); a case
is covered by its incident's unit or by the unit it is assigned to (`RecordAccess.UnqualifiedOnCase`, owner's ruling of 6
December 2026), its incident by its own unit only (a reader who sees the case but not its incident may not name
themselves to it or a task on it, `CaseVisibility.EnsureNotSelfGrantedAsync`, owner's ruling of 7 December 2026), while
whatever decides without a record (`RecordAccess.Qualifies`: a report's juvenile parts, the protection-order mask, a public
output) still needs it agency-wide. `restricted.nondisclosure` (1.20 PR 6a; Records and Records supervisor by default,
agency scope only) opens a record a court ordered restricted from the public, and only where the agency's
`NondisclosureAccess` setting is `PermissionOnly`: then nobody's part in the record opens it, its writer's included. At the
default, `AllReaders`, everybody qualifies for the mark (`IUserOrganization.NondisclosureByPermissionOnly`). `restricted.sealed` (1.20 PR 7a; the custodian of
records alone, agency scope only) opens a record a court sealed; nobody's part in the record, no access list and no other
permission does, and what was learned from such a record (a name's details, a vehicle's people, its photographs) is hidden with
it. Since its third part every other scopable permission but `records.read` and
`records.export` takes a scope too (`records.route` and `record.restrict` unit, division or agency only): a request on existing
records implements `ITargetsRecords`, and `RecordScopeBehavior` refuses it unless the scope of its permission covers each
record it names (a record the user cannot see is "not found" first), except the incident an arrest or citation is linked
to, unlinked from or reported as the arrestee of, which needs only to be readable (`RecordTarget.ReadSuffices`, the owner's
decision of 8 December 2026: a second officer, or the case's investigator, makes the arrest on another officer's report;
`RecordScopeCoverageTests` pins the requests that do this); a queue applies its permission's scope itself
(`[ScopeCheckedInHandler]`); a handler that asks a second permission on a record asks its scope too
(`RecordScopeCheck.HoldsForAsync`); and `RecordScopeCoverageTests` fails for a request that does none of these. A new
command on a record names its targets; a new queue filters with `WhereInScope(access, access.ScopeFor(permission), ...)`.
Moving a record needs `records.route` (D38); setting `OrganizationScope` back to `AgencyWide` needs `admin.roles` as well.
A query that reads one of these records, or
what hangs off one, outside `WhereVisibleTo` and the aggregates applies `ReadScopeExtensions.WhereInReadScope` beside the
restrictions. The roles are listed and changed with their scopes at `/api/v1/roles` (`SetAgencyRoleGrantsCommand`,
`ResetAgencyRoleCommand`), and nobody gives a grant wider than they hold it (D37). When a new feature reads a record another record points at only to decide
something (a count that blocks, a marking, a check), read it with `ReadToDecide` and word the answer so it does not
say a hidden record exists, as the incident close check does.

**Page guards.** `Pages/_Imports.razor` applies `[Authorize]` to every page, so any
signed-in user can reach any page that does not narrow it. Pages narrow with
`[Authorize(Policy = Permissions.X)]`; `PermissionPolicyProvider` makes every permission name a policy,
and a name of several joined by `|` (`PermissionPolicyProvider.AnyOf`) is met by any of them (the
Charges page's redirect, classic B5b, and the nav menu's sections). The incident, arrest and citation list and detail pages, and the
Relationships screen's routes and their classic addresses' redirects (B3), narrow to their read permission, as the case pages do. A signed-in user a page refuses is told why
(`Authorization/PageRefusal`): a page of a module the agency switched off, or of one that depends on a
switched-off module (cases on incidents), answers "{Module} is switched off for this agency", never the role message
and never the page's own heading or filters; a page of a record type the user's role cannot read at all is a plain
not-found page; anything else keeps the role message. The interactive router renders `Components/PageNotAuthorized`;
a full page load gets the same answer from `PageRefusalResultHandler` (a redirect to
`/account/access-denied?module=…`, which checks the key against the agency's modules, or a 404). The name
page does not narrow: any signed-in user can open it, and its queries refuse a user without the area's read
permission. The site's root (the classic home's address) asks only for a signed-in user too, and redirects: a
Super user to `/super/jurisdictions`, everyone else to the React home (`Endpoints/ClassicRedirects.cs`). The React
home sends a `super.jurisdictions` holder with no React screen to the same page (`homeBeforeLoad`, `web/src/layout/areas.ts`),
so a sign-in on the React screen lands there too. The location
addresses (`/locations`, `/locations/{n}` since A4 and `/locations/{n}/relationships`, to React routes that ask for
`location.read`) and the name relationships address ask only for a signed-in user as well; the removed create forms' and the case list's
addresses keep their pages' policies (`location.write`, `name.write`, `case.read` with `incident.read`).
The menu (`web/src/layout/navigation.tsx`, drawn by `NavMenu.razor` too) guards each link with the permission of the page it opens, or for those record pages
with the area's read permission. `NavMenuAuthorizationTests` checks both ways: every role that sees a
link can open its page, and every role a narrowed page admits sees its link.
`PagePermissionBaselineTests` records the roles each page admits in `PageRolesBaseline.tsv`, as the
request baseline does for requests.

**Request guards (every command and query).** `AuthorizationBehavior` runs first in the
MediatR pipeline and enforces `[RequiresPermission(...)]` on request types (issue #125) through
`ICurrentUserContext.HasPermission` (`demo.test-data` and the `[DemoOnly]` check went with the Test Data page, classic A3
and A3b; `Permissions.Retired` keeps a retired name out of stored and imported roles). Every command and query carries
`RequiresPermission`, and `CommandAuthorizationCoverageTests` fails the build's tests when a new one
does not, names an unknown permission, or admits `Super` to agency records. The exceptions, a closed list in that test,
are a person's own theme, density, shortcuts, starting screen and lists (`GetMySettingsQuery`, `SetMySettingsCommand`): `[OwnAccountRequest]` asks only
that somebody is signed in; and what an outside system sends with its connection's key (`PingInterfaceQuery`): `[InterfaceCallerRequest]`, which no person may send.

`Dispatcher` holds only the reads. `Super` and users with no role are refused every command and
every records query, their own theme, density, shortcuts, starting screen and lists aside. The record pages hide what the server would refuse, asking the same permission:
`<AuthorizeView Policy="@Permissions.X">` in markup, and `ICurrentUserContext.HasPermission` (injected as
`CurrentUser`) in code paths (shortcuts, `?autoModify`, the list actions column). Never ask the
`ClaimsPrincipal` or `RolePermissions` directly: only the roles held in the agency (`ICurrentUserContext.Roles`, `IUserAgencyRoles`) give the right answer. Hiding is a convenience; `AuthorizationBehavior` remains the guard. Never branch on a
role name in a component or handler: case handlers ask `HasPermission(Permissions.CaseSupervise)`.

Role names remain where a role, not a permission, is the subject: assigning users, the
`LockTakeoverRoles` and `PublicOutputPreparerRoles` settings, and the Super checks that choose the tenant
context. A setting names any active role of the agency, its own included, by key, shown by name (1.3R PR 3b),
and is still bounded by the agency's roles: the takeover setting can only be saved with roles that hold
`records.write` in the agency and the "Take over lock" button also needs the record's write permission.
Who can be made primary investigator is no role name: anyone active in the agency who holds `case.work` there.

**Aggregate policies (lifecycle, not identity).** `DefaultAuthorizationPolicy<T>` and its
per-aggregate subclasses check lock ownership and record status. `IModificationContext`
carries `CanOverrideLocks` and `CanModifyClosedRecords`, but `DependencyInjection.cs`
constructs `UserModificationContext(userId)` with neither set, so nobody can amend a closed
record through the domain. Lock override exists only as an explicit takeover (#127): the
`TakeOver*Lock` handlers check the agency's `LockTakeoverRoles` setting (default Supervisor and
Admin), grant `CanOverrideLocks` for that one call, require a reason, and audit the previous
holder. A shared name or location locked by another agency's user cannot be taken over.

**Sessions.** A server-side session row behind the cookie (roadmap 1.5): a 12-hour ticket that does not slide, the
agency's absolute limit and idle lock (PR 2, PR 3a), and `ActiveUserSecurityStampValidator` and
`RevalidatingIdentityAuthenticationStateProvider` ending sessions and circuits when a user is deactivated.

**Audit.** Domain events are written to an audit trail and shown in the Admin and Super
log viewers. Since roadmap 1.4 every MediatR request is audited as well (`AuditBehavior`,
outermost in the pipeline): views with the record viewed, searches with their redacted
criteria and the records they returned, lists, prints, exports, administration, audit
reads, and every refused or failed attempt, a refused change naming the record it was about
(#500's follow-up). Each request declares its kind with
`[Audited]`, and `RequestAuditCoverageTests` fails without it. Sign-ins are audited too, each
row of a session carrying its `sid` (PR 4a), and so are account changes and every call to the
user, agency and jurisdiction management services (PR 4b). Since PR 4c a refusal decided before
any request runs is a `Denied` row as well: a page's or endpoint's `[Authorize]` policy, and the
router refusing a page (`PageRefusalAuditRecorder`). A new page, endpoint or file stream loads its
data through an audited request; `UiDataAccessArchitectureTests` lists the only UI code that may
take a database context. Tamper evidence (1.4 PR 5a), the retention of access rows behind
checkpoints (PR 5d), alerting (PR 5e), the audit search over `/api/v1/audit` (PR 6a to 6b2) and the
Logs pages' viewer (PR 6c) are built (`Documents/specs/1.4-complete-audit.md`). Who sees what of the
log: `audit.read` reads it (Command, Auditor and Admin by default) and sees the integrity status and
the alert banner; only `audit.manage` (Admin; Super: `super.audit-manage`) sees the `AuditRead` and
`Integrity` rows, a break's or an alert's detail, acknowledges an alert and changes the audit
settings (D20, CJIS AU-9(4)).

## Gaps against an agency's needs

| Gap | Consequence |
|---|---|
| Standing roles are the same in every agency a user belongs to; only a role given for dates is one agency's | A multi-agency user has the same standing roles everywhere (1.3R PR 8a) |
| Scopes set through the API only (1.3 PR 5) | Reads, restricted access and every command on a record take a scope, but the pages and React screens still offer most commands by permission alone (the server refuses one outside the user's scope), and there is no screen for roles and scopes until 1.3R |
| No organisation structure | No routing of approvals, no unit queues |
| Separation of duties is a catalogue, enforced where it is listed (1.3 PR 7c) | `SeparationRules` lists no-self-assignment (fixed), author versus approver and closure requester versus approver (the self-approval settings), user administration versus restricted access (Off, Warn, Enforce) and the agency's own permission pairs (`/api/v1/permission-conflicts`); there is no screen for them until 1.3R, and evidence custody (1.11) and release (1.19) pairs come with those items |
| Closed-record amendment is unreachable | A closed record can only be reopened, not corrected in place (lock takeover now exists, #127) |
| No alerting or audit search yet (1.4 PR 5e and 6) | Every request, refusal, sign-in and account change is recorded and MAC-chained, and access rows are kept for the agency's retention, but a break is found only in the logs and the Integrity rows, with no banner, alert or search screen yet |
| `Admin` doubles as "sees everything" only where an agency lets it | The Admin default holds no restricted access, and `user-admin-restricted` lists (Warn) or refuses (Enforce) a role or user that administers users or roles and holds restricted access |
| Evidence custody is built | 1.11 has the `evidence.*` permissions, the `EvidenceTechnician` role's custody grants, the `evidence` module, the evidence item with its chain, holds and retention, and a disposal asked for, signed off, approved and carried out with the separation rules of D15 (by user id, with no exception for a role: `EvidenceSeparation`, `EvidenceDispositionRequest.CarryOutProblems`), the state's rules and the return to the owner included; whoever may not see the person an item goes back to (`EvidenceRecipients`) neither changes, approves nor carries out the request. The screens offer only the steps the reader may take (`offeredSteps.ts`); the server decides |

The demo signs visitors in as `Supervisor`. Any change here must keep the public demo
usable: seed the demo role bundle with enough permissions to explore, and none of the
`admin.*` or `restricted.*` ones except `admin.picklists`, which supervisors held before
permissions existed.

## Migration path

Each step leaves the app working and the demo unchanged in behaviour.

1. **Close the request-guard gap with roles first.** *(Done for commands and queries, then replaced by step 2: `RoleGroups`,
   `CommandAuthorizationCoverageTests`.)* Add `[RequiresRole]` to every
   mutating command, using today's role names, so the server refuses what the UI already
   hides. Add an architecture test that fails when a command in
   `Modules.Records.Application` has neither a `RequiresRole` nor an explicit
   `[AllowAnyRole]` marker. This is the cheapest large improvement and needs no schema
   change.
2. **Introduce permissions behind the roles.** *(Done: `Permissions`, `RolePermissions`,
   `[RequiresPermission]`, `ICurrentUserContext.HasPermission`, the UI's permission policies, and
   `RequestPermissionBaselineTests`.)* Add a `Permissions` constants class and a
   `[RequiresPermission]` attribute; map the six roles to permission sets in code.
   `ICurrentUserContext` gains `HasPermission(permission)`. Convert attributes from roles
   to permissions. Behaviour is identical; names are now right.
3. **Wire the override flags.** Build `UserModificationContext` from the current user's
   permissions (`lock.override`, `incident.amend`) and require a reason on the commands
   that use them.
4. **Make role-to-permission mapping data.** *(Done for the bundles: `AgencyRole`, `IAgencyRolePermissions`, the Roles page, and the `Command` and `Analyst` defaults; `Records` and `Investigator` already existed. Evidence custodian waits for 1.11.)* Tables for roles and their permissions per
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

**Blazor UI.** Keep `[Authorize]` on pages and `AuthorizeView` in menus as conveniences. They use
named policies (`[Authorize(Policy = Permissions.IncidentWrite)]`) backed by `PermissionPolicyProvider`,
which maps policy names to permission requirements. Buttons ask the same map the handlers use. Never
branch on role names in components.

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
- Separation of duties: author cannot approve; relaxed only when the agency setting is on. Today:
  case closure approval, the direct exceptional clearance by the case's own investigator
  (`CaseExceptionalClearanceFlowTests`), and incident reports (roadmap 1.1): `incident.approve`
  (Supervisor, Admin), authors are the creator, submitter and anyone who changed the report since
  its last approval, and `ReportApprovalMode` = `SelfApproval` is the agency setting; arrest reports the same with
  `arrest.approve` (Supervisor, Admin) where the agency reviews them (off by default). Scope is
  the record's unit since 1.3 PR 5: the approve permission's scope narrows the queues and is checked on each decision, while
  `IReportReviewerScope` (the authors' rule) stays agency-wide.
- Deactivated user and changed role take effect on a live circuit within the validation
  interval.
- Demo account: can do what the demo script needs and is refused `admin.*`.
