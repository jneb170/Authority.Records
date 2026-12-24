# Area map: locations and GIS

**Checked at `edcd79b18c0d717230c2d6012752ba4fb783d1ce` (master, 9 December 2026).** Line numbers drift; member names do not: `grep -n '<member>' <file>` and read about 60 lines from there. Update the ranges here in the PR that moves a member by more than a screen.

## What it covers

Roadmap 1.12: the Location master index, structured addresses, coordinates, geocoding, areas (beats, districts). Specification `Documents/specs/1.12-location-index.md`; its `## Progress` ticks PR 1, the specification, PR 2, the location kinds and their fields, and PR 3, latitude and longitude as numbers ("As built"; no screen shows the new fields until PR 8). Unbuilt (packets below): server-side matching, the geofile, areas on reports, hazard notes, the review queue. No type, table or setting is a beat or district. Not in 1.12: merging locations, server-side geocoding (D29). No field contacts yet (1.17). React screens: `Documents/specs/web-locations.md`. Skills: `rms-data-entry`, `rms-interfaces`, `police-analytics`.

Flow: `/api/v1/locations` → `CreateLocationCommand`, `SaveLocationCommand` (a body with `kind`) or `UpdateLocationDetailsCommand` (one without) → `Location` → event → `LocationReadModelSync` → reads from `LocationReadModels`. A report holds a `LocationId`; 1.21's facts copy its ZIP, city and hundred block.

## Key types

Under `Modules.Records.Domain/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `Entities/Location.cs` | 16-156 | `Location`, `JurisdictionId` (21), `RecordNumber` (24), `Kind` (27), `StreetAddress` (38), `CrossStreetName` (51), `Latitude` (80), `Coordinates` (98), `CoordinatesUnreadable` (101), `CommonPlaceName` (107), `PlaceNames` (113), `AllPlaceNames` (116), `Address` (130), `VerificationStatus` (138), `LockedByAgencyId` (156) | Lockable aggregate of a jurisdiction, not an agency. Directions, street type, state, country: picklist ids. `Latitude`, `Longitude` with `CoordinateSource`, `CoordinateAccuracyMeters`, `GeocodeQuality`; `Coordinates`, the same point as text, written from the numbers by every save; `CoordinatesUnreadable`, old text that is no point. |
| `Entities/Location.cs` | 171-514 | `Location` (171), `Save` (203), `UpdateDetails` (227), `WithPointOf` (326), `WithPointFrom` (342), `ChangesAddress` (427), `AcquireLock` (477) | The constructor is internal: `LocationFactory.Create` calls it. `Save` replaces everything from a `LocationContent`; `UpdateDetails` changes a street address's first fields and keeps the rest. Both under the lock, both raise `LocationDetailsUpdatedDomainEvent` (every field) and clear a confirmation when where the location is changes. The point: `WithPointOf` (a full save: the numbers) and `WithPointFrom` (the older form: text it changed is read). |
| `Common/LocationRules.cs` | 14-153 | `LocationRules`, `Check` (25) | What each kind needs and refuses, by field: the validators report it, the aggregate throws it. Codes in `Common/LocationCodes.cs` (`LocationKinds`, `LocationUnitTypes`, `LocationVerificationStatuses`, `CoordinateSources`, `GeocodeQualities`); `Common/GeoCoordinates.cs`: the one reader and writer of a point (`TryReadPoint` for a location, `TryRead` for telling an address part, `Text`). |
| `Entities/LocationPlaceName.cs` | | `LocationPlaceName`, `List` | A location's names in order. `CommonPlaceName` always is the first; a location never saved since 1.12 PR 2 has no rows. |
| `Common/HundredBlock.cs` | 23-166 | `Mask` (34), `MaskIntersection` (50), `WithoutUnit` (106), `BlockOf` (154) | "1200 block of N Main St"; no number: the street alone; an intersection: "15th St & K Ave", or nothing when either name can't be read. |
| `Entities/Incident.cs` | 46-362 | `LocationId` (47), `SetLocation` (354) | A report points at a location by id, no copy; `Arrest.cs` and `Citation.cs` have the same pair. A place's role on a report: `LocationInvolvement.cs`. |
| `Entities/Name.cs` | 94-414 | `PrimaryLocationId` (94), `SecondaryLocationId` (97), `SetLocations` (383) | A person's addresses; dated ones in `NameAddress.cs`, an organization's premises among them (the `Premises` address type, always on: `PicklistItem.IsAlwaysOn`, roadmap 1.13 D7). |

Under `Modules.Records.Application/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `Locations/Commands/CreateLocation/CreateLocationHandler.cs` | 19-34 | `Handle` (19) | Creates what `CreateLocationCommand.cs` sends: **no duplicate check**. A create that sends `Kind` is asked for the agency's `LocationRequiredFields`. |
| `Locations/Commands/SaveLocation/SaveLocationHandler.cs` | 15-44 | `Handle` (15) | The whole save: every field replaced, under the lock and the version. Asks for `LocationRequiredFields` only when the kind, an address part or the coordinates change. |
| `Locations/Commands/LocationContents.cs` | 12-122 | `LocationContents`, `OfAsync` (61), `EnsureRequiredFieldsAsync` (102) | A command as `LocationContent`; an intersection's one-line address, written here. |
| `Locations/Commands/UpdateLocationDetails/UpdateLocationDetailsHandler.cs` | 24-55 | `Handle` (24) | The older form's save: its own fields replaced, the ones it does not know kept, under the lock, then the version. Refuses a location that is not a street address. Goes in PR 10. |
| `Locations/LocationFieldRules.cs` | | `AddLengths`, `AddKindRules` | The rules `CreateLocationCommandValidator`, `SaveLocationCommandValidator` and `UpdateLocationDetailsCommandValidator` share. The point as numbers is checked for every kind; text alone is a point for a create only. |
| `Locations/Queries/GetLocationsPage/GetLocationsPageHandler.cs` | 22-86 | `Handle` (22), `Sort` (67) | The list: lower-cased contains on street, "number street", place, city; ZIP prefix. |
| `Locations/Queries/SearchLocations/SearchLocationsHandler.cs` | 22-56 | `Handle` (22) | Classic modal: plain `Contains`, **case-sensitive on PostgreSQL**; 100 rows. |
| `Locations/LocationAddressFormatter.cs` | 20-159 | `StreetLine` (23), `Intersection` (40), `PlaceText` (49), `ShortAddress` (91), `FullAddress` (94), `ToDtosAsync` (106) | The one way an address is written, for the agency's own readers. A place that is not found by its street leads with its name, description or coordinates. |
| `Common/LocationAddressText.cs` | 13-76 | `LocationAddressText`, `Format` (18), `PlaceLabel` (26) | The same from the record alone, without picklist labels: copies on reports, pins, lists. |
| `Locations/DomainEventHandlers/LocationReadModelSync.cs` | 14-55 | `SyncAsync` (16) | The row copied from the record as it stands; none for a deleted one. |
| `ReadModels/LocationReadModel.cs` | 7-159 | `ContentVersion` (68), `From` (76), `Refresh` (87), `ToDto` (133) | The one mapping, to `LocationDto.cs`. The read-model rebuild skips locations. |
| `Names/DriversLicenseScan/AddLicenseAddressToNameHandler.cs` | 33-122 | `Handle` (33), `FindExistingAsync` (99) | **The only server-side match** (number, street, directions, type, unit, city, 5-digit ZIP; case ignored; street addresses only); else creates a `Location` through `LocationFactory` (66). |
| `Common/Queries/GetMapMarkers/MarkerCoordinates.cs` | 9-25 | `TryParse` (11) | Reads the `MapStartCoordinates` setting for the hot spots, and nothing else; no range check. |
| `Reports/Facts/ReportFactBuilder.cs` | 790-836 | `FactPlace` (790), `ReadAsync` (794) | A report's ZIP, city, hundred block; `Version` (49) is 5. |
| `Reports/Public/MediaBlotter.cs` | 752-757 | `Area` (752), `Masked` (755) | Public place: hundred block or ZIP, by `PublicLocationPrecision`. |

Also there: the maps read latitude and longitude, never the text, in `Reports/Queries/GetAnalyticsMapQuery.cs:120-140` and `Reports/Queries/GetAnalyticsHotSpotsQuery.cs:130-152`; fact columns `Reports/Facts/ReportFacts.cs:78-88` (`AreaZip`, `AreaCity`, `HundredBlock`); `Abstractions/Permissions.cs:65-67` (`LocationRead`, `LocationWrite`, `LocationDelete`); `Common/Extensions/AgencyScopeExtensions.cs:143-144` and `:245-249` (`WhereVisibleTo`): deleted ones need the delete permission. Locations are not restrictable. For that file, `RecordAccess` and `AppDbContext`: `Documents/core-files-digest.md`.

Under `Shared.Infrastructure/` and `Modules.Records.UI/`:

| File | Lines | Members | What it is |
|---|---|---|---|
| `Persistence/Configurations/LocationConfiguration.cs` | 8-82 | `Configure` (10), `HasIdentityOptions` (17), `HasIndex` (58), `LocationPlaceNameConfiguration` (71) | Numbers from 20000; five indexes led by `JurisdictionId`. `LocationReadModelConfiguration.cs`: the same columns, and for 1.14's search `(JurisdictionId, RecordNumber)` and `text_pattern_ops` on `Zip` and `StreetNumber` (with trigram indexes on `lower()` of the address, city and place name in the `AddSearchIndexes` migration). |
| `Persistence/LocationCoordinatesBackfill.cs` | | `RunAsync`, `ReadTextOnceAsync`, `CopyToReadModelsAsync`, `CountDisagreeingAsync` | Once per start, in the background (`LocationBackfillService.cs`): old coordinate text into numbers (source `Legacy`) or marked unreadable, record and read model together, with a new version; never over a number. A mark whose text is gone is taken off. |
| `Api/LocationApiEndpoints.cs` | 29-185 | `MapLocationApi` (29), `ListAsync` (84), `CreateAsync` (111), `SaveAsync` (126), `Locked` (160), `LocationListParameters` (176) | Routes to 80 (`GET /locations/{id}/organizations`, roadmap 1.13 D16, among them); then thin handlers, writes under the lock. |
| `Api/ApiContracts.cs` | 471-598 | `LocationRequest` (471), `UpdateLocationRequest` (539), `ToSaveCommand` (579), `HasFieldsOfAWholeSave` (592) | The bodies. |
| `Demo/DemoDataset.cs` | 499-679 | `Places` (510), `RelocateLegacyPlacesAsync` (580) | Seeded places, with source `Geocoder`; old rows found by their point. `CreateLocationAsync` (1074). |

The server makes no call to Google (the Places client went with the test-data page, classic retirement A3).

## Entry points

- **MediatR** (`Modules.Records.Application/Locations/`). `location.write`: `CreateLocationCommand`, `SaveLocationCommand`, `UpdateLocationDetailsCommand`, `AcquireLocationLockCommand` and its `Renew`, `Release` and `TakeOver` siblings. `location.delete`: `SoftDeleteLocationCommand`, `RestoreLocationCommand`. `location.read`: `GetLocationByIdQuery`, `GetLocationByRecordNumberQuery`, `GetLocationsPageQuery`, `GetLocationsByJurisdictionQuery`, `SearchLocationsQuery`, `GetLocationMapSettingsQuery`. Elsewhere: `ExportLocationListCommand`, `LinkLocationInvolvementCommand`.
- **Search across indices** (roadmap 1.14): `Modules.Records.Application/Search/Sources/LocationSearchSource.cs` (`MatchAsync`, `WordTestsAsync`, `TextBranches`, `AddressItemsAsync`) is the location group of `SearchAllQuery`: every word in some field, a direction or street type resolved to the picklist ids first (`AddressWords.cs`). A change to the address fields, `LocationAddressFormatter` or the direction and street-type picklists can change what it finds (`Infrastructure.IntegrationTests/Search/SearchAllTests.cs`).
- **HTTP**, registered at `Modules.Records.UI/Api/RecordsApi.cs:301` (`MapLocationApi`): `GET` and `POST /api/v1/locations`; `POST /api/v1/locations/search` (the list, filters in the body, so no address in a URL); `GET /api/v1/locations/map-settings`; `GET /api/v1/locations/by-number/{recordNumber}`; `GET /api/v1/locations/by-number/{recordNumber}/relationships` (the related-records graph, `RelationshipApiEndpoints.cs`, 1.25 PR 13); `GET`, `PUT`, `DELETE /api/v1/locations/{id}`; `POST /api/v1/locations/{id}/restore`; `/api/v1/locations/{id}/lock` and, below it, `renew` and `take-over`. `POST /api/v1/locations/export`: `OutputApiEndpoints.cs`.
- **Classic pages**: none (the list and create form went in classic retirement A2, the related records in B3, the location page in A4: `/locations`, `/locations/create`, `/locations/{n}/relationships` and `/locations/{n}` redirect to the React screens, `Endpoints/ClassicRedirects.cs`; `/app/locations/by-number/{n}` opens a location by its number). The search modal, the mini map and the Google map interop that the classic arrest page still used went with it in B11b; `LocationService.cs` keeps the one read the Texas citation PDF makes.
- **React** (`web/src/features/locations/`, `routes.tsx`): `/app/locations` (`LocationListScreen.tsx`), `/app/locations/new` (`LocationNewScreen.tsx`), `/app/locations/$locationId` (`LocationScreen.tsx`; below the record, "Organizations here", `OrganizationsHere.tsx`, from `GET /locations/{id}/organizations`, roadmap 1.13 PR 5b). Form: `locationForm.ts:15-163` (`toLocationRequest`, `parseCoordinates`, `coordinatesHint`; `FieldsNotShownYet`, what the form does not send until PR 8). Map and **geocoding, in the browser by Google's Geocoder**: `map/LocationMap.tsx:58-69` (`fromGeocoder`), `map/placeFields.ts:31-71` (`formatCoordinates`). `PossibleMatches.tsx`: an advisory, client-side check over the list. On other screens: `LocationPicker.tsx`, `NewLocationDialog.tsx`. No geofile, area, note or review screen.

## Tests

- `Modules.Records.Domain.Tests/`: `Entities/LocationTests.cs`, `Entities/LocationKindTests.cs`, `Entities/LocationCoordinatesTests.cs`; the hundred block in `Common/ReportClassificationTests.cs`.
- `Modules.Records.Application.Tests/Locations/`; `Modules.Records.Application.Tests/Common/Queries/GetMapMarkers/MarkerCoordinatesTests.cs`; `Reports/PublicOutputRulesTests.cs`.
- `Infrastructure.IntegrationTests/`: `MasterIndices/LocationKindsFlowTests.cs`, `MasterIndices/LocationCoordinatesBackfillTests.cs`, `Postgres/PostgresLocationCoordinatesTests.cs`, `MasterIndices/LocationListPagingFlowTests.cs`, `MasterIndices/DriversLicenseScanFlowTests.cs`, `Projections/SoftDeleteRestoreProjectionTests.cs`, `Projections/ProjectionReplayTests.cs`, `AgencyIsolation/ParentIdQueryGuardTests.cs`, `Reports/PublicOutputTests.cs`.
- `Modules.Records.UI.Tests/`: `Api/LocationApiTests.cs`, `Api/IndexRecordLifecycleApiTests.cs`, `Api/ScreenSupportApiTests.cs`, `Postgres/PostgresQuerySweepTests.cs`.
- Web: tests beside the feature's files; `web/e2e/locations.spec.ts`.

## Shared files

See "Shared files" and "Order between items" in `Documents/build-packets/README.md`.

- **Within 1.12**: `Location.cs`, both configurations, `LocationReadModel.cs` (PRs 2, 3, 4, 10; `Location.cs` also 7); `ApiContracts.cs` (2 to 7, 10); `LocationApiEndpoints.cs` (2, 4, 5, 7, 10); `DemoDataset.cs` (3, 5, 7, 8); `Modules.Records.UI/Program.cs` (3, 5); `ReportFactBuilder.cs` `Version` (2, 6); `router.tsx`, `navigation.tsx`, `permissions.ts`, `a11y.js` (8, 9).
- **1.13** also changes `Locations`, `Names`, `LocationApiEndpoints.cs` and the React location screen (PR 8 against 1.13 PR 5): one item at a time.
- **1.14 PR 2** hand-writes `lower()` indexes on `LocationReadModels`; a migration regenerated after it keeps them.
- **PR 6** stamps areas on field contacts too (D19): 1.17 PR 4a, which writes them, was built first.
- **1.25 cleanup B (built) and PR 10**: B made `expectedVersion` required on `UpdateLocationDetailsCommand`, which PR 10 deletes; its replacement keeps the rule (`RecordVersionRules.RequiredRecordVersion`).
- **PR 11 only after PR 10 has deployed.**
- Every server PR: the records migration snapshot, `CourtOrderStoreCatalog.cs`, `RequestRolesBaseline.tsv`, `web/openapi/v1.json`, `ARCHITECTURE.md`. Also `SettingsCatalog.cs`, `ConfigurationKeys.cs` (2, 4, 6, 7), the three permission files (5), `AppDbContext.cs` (2, 5, 6, 7).

What the remaining packets add (`Documents/build-packets/1.12-*.md`, one per PR):

- **PR 4**: stored match keys, a matcher and its query, a duplicate-on-create setting; list filters by kind, block range, alias, distance; the classic search ignores case; the licence scan uses the matcher.
- **PR 5**: area layers, dated versions, GeoJSON and address-range import (no PostGIS), per-agency assignments, a worker, the `admin.geofile` permission, its routes.
- **PR 6**: area stamps on incidents, arrests and citations inside their save (`AppDbContext.SaveChangesAsync`), re-derive; 1.21's area dimension, a public area layer setting.
- **PR 7**: agency-owned hazard notes, a verify command, the review queue, three settings.
- **PR 8**: the React form by kind, numbers with a source, the server's matches, areas, notes, the review screen.
- **PR 9**: the React geofile screens; area filters on the React reports and analytics screens.
- **PR 10**: the coordinate text and `UpdateLocationDetailsCommand` leave the model and the contract (the classic edit page went in classic retirement A4); the columns stay.
- **PR 11**: one migration drops the two `Coordinates` columns.

## Review pack

The Review pack of [audit and access](audit-access.md) also applies; its items are not repeated.

- [ ] **One way in.** `CreateLocationHandler.Handle` and `AddLicenseAddressToNameHandler.Handle` create through `LocationFactory.Create`. The constructor is internal (`LocationKindTests.A_location_is_made_by_the_factory_only`). A create rule (the kinds; PR 4's keys) covers both.
- [ ] **Shared in the jurisdiction, never beyond.** `LocationApiTests.Locations_AreSharedAcrossTheJurisdictionsAgencies_ButNotWithAnotherJurisdiction`. An agency's own data (areas, hazard notes: D8, D17, D18) stays off the shared record: nothing enforces it yet (PRs 5, 7).
- [ ] **Parent-id guard.** A query by a `LocationId` shows nothing of another agency's records (the location itself is jurisdiction-wide): `ParentIdQueryGuardTests.Every_parent_id_query_sent_with_another_agencys_ids_returns_nothing`.
- [ ] **Records at a location are filtered as themselves**: `GetRecordRelationshipsHandler.LoadLocationAsync`; `RestrictedRecordSurfaceTests.The_map_shows_a_juvenile_reports_marker_only_to_those_who_qualify`. An area stamp is read only through its report (D20): no code yet (PR 6).
- [ ] **A kind holds what it needs, whoever saves.** `LocationKindTests`, `SaveLocationCommandValidatorTests`, `LocationKindsFlowTests`; the older form's save cannot clear a field it does not know, or touch another kind: `LocationApiTests.ABodyWithoutAKind_LeavesTheNewFieldsAsTheyAre_AndIsRefusedForAnotherKind`. A new field joins `LocationContent`, both events, `LocationReadModel`, `LocationDto`, the two bodies and `HasFieldsOfAWholeSave`.
- [ ] **Edits under the lock and the version read.** `LocationTests.UpdateDetails_WhenLockedByOtherUser_Throws`, `LocationApiTests.WhileAnotherUserHoldsTheLock_SaveAndReleaseReturn409NamingTheHolder`, `RecordVersionApiTests.TheVersion_MovesWithASave_NotWithTheLock_AndAStaleSaveIsRefused`.
- [ ] **One way to write an address; nothing is standardised on save.** `LocationAddressFormatterTests.StreetLine_DoesNotRepeatAStreetTypeAlreadyInTheName`. Stored match keys: PR 4 (D31). Create and save share their field rules: `UpdateLocationDetailsCommandValidatorTests.CreateAndUpdate_RefuseTheSameOverlongValues`.
- [ ] **The projection writes the record as it stands.** `ProjectionReplayTests.A_location_details_event_delivered_again_after_a_newer_save_leaves_the_newer_content`, `LocationSoftDeleteProjectionTests.Restore_RebuildsLocationReadModel`. A backfill writes the read model itself (D11).
- [ ] **Duplicates.** Only the licence scan's rule: `DriversLicenseScanFlowTests.LicenceAddress_AlreadyInTheIndex_IsReused`. Create checks nothing (PR 4); no merge exists.
- [ ] **Search ignores case.** The list: `LocationListPagingFlowTests.LocationsPage_FiltersIgnoringCase_AndSortsByCity`. `SearchLocationsHandler` does not on PostgreSQL; no test says so (PR 4).
- [ ] **Typed search text is masked in the audit trail**: `GetLocationsPageQuery.cs:20-26` (`AddressContains`, `City`, `Zip`, `CommonPlaceName`; `SortField` is kept) and `SearchLocationsQuery`. `RequestAuditCoverageTests.Every_text_of_a_search_is_masked_or_kept_on_purpose`.
- [ ] **A point is a point, and nobody loses one.** Whoever saves, both numbers or neither, on the earth, with a known source: `LocationCoordinatesTests`. The older form's unchanged text changes nothing and its new unreadable text is refused; a full save refuses a point given as text alone: `LocationKindsFlowTests.A_full_save_refuses_a_point_given_as_text_alone`. The fill never writes over or clears a number and a save from before it is refused: `LocationCoordinatesBackfillTests`. A protected home is found by its point, whatever kind of place it is and however its decimal degrees are written: `ReleaseSpanFinderTests.A_home_known_by_its_point_is_found_however_its_numbers_are_written`, `ReleaseCopyFlowTests.A_protected_persons_home_known_by_its_point_is_withheld_however_the_point_is_written`, `ReleaseCopyFlowTests.A_protected_persons_home_with_no_street_is_found_by_its_text_and_by_its_numbers`, `ReleaseCopyFlowTests.A_protected_persons_home_with_a_street_is_found_by_its_point`, `PseudonymPrintTests.The_point_of_a_victims_street_address_is_withheld`.
- [ ] **The geocoder** is Google's, in the browser, with the jurisdiction's key (`ScreenSupportApiTests.MapSettings_GiveEachJurisdictionItsOwnKey`); the server geocodes nothing (D29). Not a per-agency setting; no packet makes it one.
- [ ] **No Texas assumption.** State is a picklist id; a new location defaults to the agency's state. No test enforces it.
- [ ] **Public output gives a hundred block or an area**, never a unit, place name or coordinates (1.21 D42). `ReportClassificationTests.A_location_is_masked_to_its_hundred_block`, `PublicOutputTests.A_blotter_prints_only_its_allow_list_with_locations_masked_and_names_no_one`, `PublicOutputTests.A_place_prints_its_area_only_and_an_intersection_its_two_streets`. A release copy: `ReleaseCopyFlowTests.A_place_with_no_street_is_decided_as_typed_text_and_a_name_beside_a_street_is_left_out`. A change to `Mask` raises `ReportFactBuilder.Version`.
- [ ] **A migration lets the previous image run**: expand only; a column is dropped a release after it stops being mapped (PR 10, then PR 11; D10; "Migrations", rules 1 to 3, in `production-operations/references/runbook.md`). `MigrationSetModelTests.The_records_migrations_match_the_model`; a person checks the release gap.
