# Agency settings

Detail moved from `ARCHITECTURE.md` on 12 December 2026, its text unchanged except that a "see … above/below" now names the file it points to: agency settings (`Configurations/Settings/`, roadmap 1.26). `ARCHITECTURE.md` is the map; it keeps every heading below with a pointer to it here. A feature's own detail goes in its specification's "As built" section and the area map (`Documents/area-maps/`); this file records the parts below as they stand.

## Agency settings (`Configurations/Settings/`, roadmap 1.26)

Each agency setting is declared once in `SettingsCatalog`, as a `SettingDefinition`. The definition holds:

- the key (a `ConfigurationKeys` constant whose value is its name);
- the area, title and description;
- the kind (whole number, choice, list, number format and so on), with its range or allowed values;
- the default, which can depend on the agency's state (`StateProfile`);
- the rules (`Check`, plus `CheckForAgency` for rules that need the state or the agency's roles);
- the canonical stored form;
- `Resolve`, which mirrors exactly what the key's reader does with a stored value;
- whether the setting is required (`AgencyState`, `TimeZoneId`: changed, never unset), a legal basis, the permission needed to change it, and a scope (`Agency`, or `System` for values the application writes).

`SetAgencyConfigurationCommandValidator` refuses keys the catalog does not declare and keys an agency may not hold (the region's alone, each person's own, or one held back for now: `SettingLayerRules.HeldByAgency`), and runs each definition's `Check`. `SetAgencyConfigurationHandler` runs `CheckForAgency` and refuses what the region's lock does not allow (roadmap 3.11). When the key's row was soft-deleted, the handler restores it (`AgencyConfiguration.RestoreWith`), because the unique index still holds the deleted row.

`ResetAgencySettingCommand` returns an optional setting to its region's value or its default by soft-deleting the row; a required setting can't be reset. `GetAgencySettingsQuery` lists every setting an agency may hold, by area, with its default, stored value, effective value and status (`Default`, `Changed`, `SetToDefault` or `Refused`), plus any stored keys the catalog does not know.

Code reads settings through `AgencySettings` (`ReadAsync`, or `Read` where the caller cannot wait, then `Effective(key)`), which throws for an undeclared key. A reader that asks about many agencies at once (the sign-in rules, the lock sweep, the record restriction stamper, the filing clock, the stolen notices) uses the bulk form, `ReadAgenciesAsync` or `ReadEveryAgencyAsync`, with the settings it wants, then `For(agencyId)`; it refuses a setting or an agency it did not read, and for a setting the agency's region may hold it must be told the region too, `For(jurisdictionId, agencyId)` (roadmap 3.11). `anyJurisdiction` lifts the jurisdiction filter, never the soft delete. Only the files listed in `SettingsTableAccessTests` may query `AgencyConfigurations` (the reader, the writers, the queries that return rows, the workers and start-up steps that list which agencies exist, the demo's seeding) or ask for the agency's own row (`StoredValue`). `SettingsCatalogTests` keeps the readers honest:

- every key is declared;
- no production code names a key by a string literal;
- every default is valid in every state;
- each reader returns what `Resolve` says.

**Export and import** (`Configurations/Transfer/`):

- `ExportAgencyConfigurationQuery` writes an `AgencyConfigurationDocument` (format `authority-records.agency-configuration`, version 1). It holds every stored `Agency`-scope setting the rules accept, and the required ones always, at their effective value. Its `inherited` part lists the values in use that came from the region, to compare and never to import. It never holds ids, users, records, `System` settings or secrets.
- `PreviewAgencyConfigurationImportQuery` compares a document with the caller's agency, row by row (`Add`, `Change`, `Unchanged`, `ResetToDefault`, `Skipped` or `Refused`), and returns a `BaseFingerprint` of the agency's stored settings and its region's values and locks. A setting the file leaves out means none of the agency's own (the region's value, or the default), unless a region may hold the setting and the agency's own value is in use, is what the file's agency had in use, and is not what the agency would otherwise have. A value the region's lock would keep out of use is skipped (roadmap 3.11, "As built: PR 7"). The file's state and time zone are taken only with `ChangeStateAndTimeZone`, and every value is checked against the state the agency will be in.
- `ImportAgencyConfigurationCommand` recomputes that plan (`ConfigurationImportPlan`, so the preview and the import run the same rules). It refuses with `configuration-changed` when the fingerprint moved, and with the reasons when any row is refused. Otherwise it applies every row in one `SaveChanges`, audited per setting through the usual domain events.
- The document's `source` never chooses the target: it is always the caller's agency.
- **Picklists and roles** (`ConfigurationImportPlan.Sections.cs`): with `admin.picklists`, the file carries every agency picklist with its items (official code tables, `OfficialPicklists`, marked and never imported; the retired organization lists of roadmap 1.13, `PicklistTypes.Retired.SwitchedOff`, left out, and skipped when an older file has them); with `admin.roles`, the customised roles. Items are matched by value without regard to case; an item the file leaves out is switched off, never deleted. A role follows the Roles page's rules, and an import never grants a permission the importer lacks (a reset to defaults included). Roles are planned first, so `LockTakeoverRoles` is checked against the roles the agency will have. `ConfigurationTarget` reads everything compared and hashes it, with the request, into the fingerprint.

**New-agency setup** (`Configurations/Setup/`, roadmap 1.26 PR 5):

- `jurisdiction.agency-setup` (`Permissions.AgencySetUp`) is a jurisdiction-level permission, like `super.*` and `jurisdiction.settings` (the region's own values: `Documents/specs/3.11-customization-layers.md`, "As built: PR 5"): no agency role can hold it. `RolePermissions.IsGrantedInJurisdiction` gives it to the Admin role of a user with no home agency (their `agency` claim is empty: a jurisdiction admin, which only a Super user can make, on `Pages/Super/JurisdictionAdmins.razor`), whatever agency they are working in, and never to a Super user. Only a Super user manages such a user in user administration (`UserRoleAssignmentRule.ManagedBySuperOnly`, the Permissions track's #300). Every check with a principal goes through `IAgencyRolePermissions.IsGrantedToUser(agency, homeAgency, user, ...)`; an agency's own Admin keeps `admin.agencies` (rename, delete) but cannot set one up.
- `GetAgencySetupDefaultsQuery` lists what setup asks for (state, time zone, clock, the three number formats) with the value each has where nothing is chosen (the region's, or the catalog's default), the state defaulting to the jurisdiction's, and what the new agency has from its region.
- `SetUpAgencyCommand` checks every value through the catalog against the chosen state (`AgencyDefaults.Check`) and refuses a code another agency of the jurisdiction uses. It writes the defaults in the records database first, under a new id (`AgencyDefaults.ApplyAsync`), then creates the agency, active, with the caller as a member, through `IAgencyDirectory` (`Shared.Infrastructure/Identity/AgencyDirectory`, over `AuthDbContext`). A failure part way leaves no agency, never one without defaults.
- `ApplyAgencyDefaultsCommand(agencyId)` applies the defaults an existing agency of the caller's jurisdiction is missing (another jurisdiction's is not found), and only what it already runs on: a missing state or time zone at its default, never a chosen one, so it never changes how an agency behaves. `AgencyDefaults` writes only missing rows: the required settings and, for a new agency, a chosen value the agency would not have anyway from its region, its state or the product (a soft-deleted setting counts as present), and the default items of every non-official picklist with no items yet. It stores no roles and loads no charges, and raises `AgencySetUpDomainEvent` on the state row, listing what it wrote.
- The settings, picklists and roles (`IAgencyAudited`) file their audit rows under their own agency, not the actor's (`AppDbContext.ResolveAuditAgencyId`), so an agency set up by a jurisdiction admin has its own trail from the first row.
- `DemoSeeder` applies the defaults to each other active agency of the demo jurisdiction with no state stored, so an agency set up on the demo survives the nightly reset of the records database.
- The Agencies page (`Pages/Admin/Agencies.razor`) sets agencies up through `IAgencySetupService`; `/api/v1/agencies` serves the same requests.
