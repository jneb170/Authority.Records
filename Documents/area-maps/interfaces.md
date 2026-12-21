# Area map: the interface engine

**Checked at 1G.0 PR 1 (21 December 2026), on master `ccc2e29`.** Line numbers drift; member names do not: `grep -n '<member>' <file>` and read about 60 lines from there. Update the ranges here in the PR that moves a member by more than a screen.

## What it covers

Roadmap 1G.0, the shared layer every interface to an outside system uses, and the items built on it (4.6, 1G.2, 1G.7, 1G.3, 1G.6, 1G.1, 1G.4, 1G.5). Specification, by heading: `Documents/specs/1G.0-interface-engine.md` (decisions D1 to D39, the Progress list, "As built"); its attack and rulings: `Documents/build-packets/1G.0-attack-notes.md`, `Documents/rulings/1G.0.md`; the packets for PRs 2 to 5b: `Documents/build-packets/1G.0-pr2.md` and on. Integration knowledge: the `rms-interfaces` skill.

Built (PR 1): the module `interfaces` and its ten permissions, the connection (`InterfaceConnection`) and its history, the connector contract (`IInterfaceConnector`, `IInterfaceSender`, the descriptor and its `Problems`), the registry, the loopback connector, the seven interface settings, the host's `Interfaces:LiveTraffic` switch, the people's routes under `/api/v1/interfaces`, and the start-up step that gives edited roles the new permissions. Not built: messages, the field key ring, mapping, calls, suggestions, keys for systems, the release table, rules, the ledger, any screen (PRs 2 onward).

Flow (PR 1): `/api/v1/interfaces` route → MediatR request (`interface.read`, `.configure` or `.activate`) → handler reads the agency's settings and the registry → `InterfaceConnection` method (rules, event, history row) → `AppDbContext` save (the events become audit change rows in `AuditLogEntryFactory`; the history rows are added through the connection's collection).

## Key types

| File | Lines | Members | What it is |
|---|---|---|---|
| `Modules.Records.Domain/Entities/Interfaces/InterfaceKinds.cs` | 7-133 | `InterfaceDirection`, `InterfaceTransport`, `InterfaceSystemKind`, `InterfaceDestinationKind` (63, D18), `InterfaceKindLabels` (102) | The engine's enumerations and their plain-word labels. A new kind of destination needs a row in PR 12a's release table. |
| `Modules.Records.Domain/Entities/Interfaces/InterfaceConnection.cs` | 10-115 | `InterfaceConnectionStatus`, `InterfaceAgreement` (43, `Missing` 62), `InterfaceActivation` (93) | Status (D2); the agreement and what it lacks (D3); what an activation is decided on (D3, D5, D35). |
| same | 116-390 | `InterfaceConnection`, `Create` (163), `Rename` (189), `RecordAgreement` (208), `StartTesting` (241), `Activate` (257), `Pause` (281), `Retire` (290), `SoftDelete` (refuses), `Checked` (316: the agreement's dates bounded by the agency's today) | The aggregate. Every change raises an event and adds an `InterfaceConnectionChange` (405) carrying the version it made: the history's order. |
| `Modules.Records.Domain/DomainEvents/InterfaceConnectionDomainEvents.cs` | all | `InterfaceConnectionCreated`, `Changed`, `StatusChanged` | No handler; each is an audit change row. `ConnectionName` is scrubbed as typed text. |
| `Modules.Records.Application/Interfaces/InterfaceConnectors.cs` | 17-50 | `IInterfaceConnector`, `IInterfaceSender` (27), `IInterfaceConnectorRegistry` (37) | The port. A connector is code in `Shared.Infrastructure/Interfaces/Connectors/`; it decides nothing about release (D1). |
| same | 52-147 | `InterfaceConnectorDescriptor`, `Problems` (85) | What a connector declares: key, kind, direction, message types, transport, maximum (D19), kind of destination (D18), state (D6), `ReachesRealSystem` (D5), `NeedsAgreement` (D3). |
| same | 149-260 | `InterfaceMaximum`, `InterfaceMessageTypes` (168), `InterfaceDelivery` (190), `InterfaceSendContext` (195), `InterfaceOutcomeKind` (198), `InterfaceFailureCause` (211), `InterfaceDeliveryOutcome` (240) | The message type catalog (ours, versioned; PR 1 has only `loopback-test` v1) and a send's outcome by D27: delivered, will retry with a cause, or needs a person, each failure with a reason in plain words. |
| `Modules.Records.Application/Interfaces/InterfaceSettings.cs` | all | `InterfaceSettings.ReadAsync`, `From` | The seven settings of D34, read through `AgencySettings`. Read new ones here. |
| `Modules.Records.Application/Interfaces/InterfaceHostOptions.cs` | all | `LiveTraffic` | `Interfaces:LiveTraffic` (D5), off by default and in the demo. |
| `Modules.Records.Application/Interfaces/Connections/InterfaceConnectionRequests.cs` | 19-110 | the DTOs, `InterfaceAgreementInput` (100) | What the routes answer and take. |
| same | 111-226 | the eleven requests and their validators | Reads are `[Audited(Reference)]`, changes `[Audited(Admin)]`; every change carries `ExpectedVersion`. |
| same | 228-325 | `InterfaceConnectionRules`: `FindAtVersionAsync` (248), `OfferedIn` (258), `RequireConnector` (265), `OutstandingSteps` (277), `ReviewIsDue` (283), `AgencyToday` (287), `BeforeLive` (303) | Shared by the handlers. "Connection not found." is the 404 for another agency's. `OutstandingSteps` is empty until PR 4 adds the mapping step. |
| same | 327-538 | the handlers | One per request. Create refuses a connector the agency's state may not use (D6); Activate gathers the connector, the host switch, the agency's date and the second-person setting into `InterfaceActivation`. |
| `Shared.Infrastructure/Interfaces/InterfaceConnectorRegistry.cs` | 13-55 | `InterfaceConnectorRegistry`, `AddInterfaceConnectors` (45) | Every `IInterfaceConnector` in the container; refuses an incomplete descriptor or a key used twice, and `Program.cs` builds it right after the host, so either stops the host at start. **A new connector is registered here.** |
| `Shared.Infrastructure/Interfaces/Connectors/LoopbackConnector.cs` | 8-160 | `LoopbackAnswer`, `LoopbackStep` (33), `LoopbackConnector` (55), `Declared` (62), `Script` (84), `SendAsync` (102) | The test bench and every engine test's fake: answers inside the server, follows a script per connection, keeps a message once, logs ids only. |
| `Shared.Infrastructure/Persistence/Configurations/InterfaceConnectionConfigurations.cs` | all | | Tables `InterfaceConnections` and `InterfaceConnectionChanges` (one row per connection version, unique). |
| `Shared.Infrastructure/Persistence/EditedRoleInterfaceGrant.cs` | all | `Grants`, `KeptApart`, `RunAsync`, `EnforcingAgenciesAsync` | The one-time start-up step (in `Program.cs`) giving edited roles what nobody could otherwise give them; `call.remarks` not to a role that manages users or roles, nor in an agency that enforces "User administration and restricted access". |
| `Modules.Records.UI/Api/InterfaceApiEndpoints.cs` | all | `MapInterfaceApi`, `AddJsonConverters` | The people's routes; the engine's enumerations are strings over HTTP. |

## Where it plugs in elsewhere

- Permissions: `Permissions` (`interface.*`, `call.*`), `PermissionCatalog` (descriptions, and every `interface.*` but `.review` needs `interface.read`; `call.remarks` needs `call.read`), `RolePermissions` (`InterfaceOversight`, `InterfaceAdministration`; `call.remarks` is restricted access), `ModuleCatalog.Interfaces` (switchable).
- Settings: `ConfigurationKeys.Interface*`, `SettingsCatalog` (area `Interfaces`, after NIBRS submission; the helper `InterfaceWholeNumber`).
- Stores: `CourtOrderStoreCatalog` (both tables `NoPersonData`), `DeletedRecordCatalog` (`InterfaceConnection` is not a record: never deleted).
- Audit: `AuditLogEntryFactory` (record type `InterfaceConnection`).
- Tests: `Modules.Records.Domain.Tests/Entities/InterfaceConnectionTests.cs`; `Infrastructure.IntegrationTests/Interfaces/` (`InterfaceConnectorContract`, the base every sending connector's test class derives from, `LoopbackConnectorContractTests`, `InterfaceConnectorGuardTests`, `InterfaceConnectionFlowTests`); `Modules.Records.UI.Tests/Api/InterfaceApiTests.cs`; the edited-role step in `Infrastructure.IntegrationTests/Postgres/DefaultRoleSetStepsTests.cs`.

## Gotchas

- A connector that reaches a real system must declare `NeedsAgreement`; one over `HttpsOut` must declare `ReachesRealSystem`: the registry stops the host otherwise. A file import the agency uploads itself (PR 5a) reaches no outside system and needs no agreement.
- A connector registered in the container but missing from `AddInterfaceConnectors`, or a sending connector with no contract test class, fails `InterfaceConnectorGuardTests`.
- The history is ordered by `ConnectionVersion`, not by time: with a fixed test clock every row has the same time.
- `TestTenantProvider.GetUserId` throws; the handler tests use `MasterIndexHarness`, whose acting user is set.
