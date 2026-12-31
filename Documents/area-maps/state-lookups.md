# Area map: state and national lookups

**Checked on top of `a2136d9ab0aad962f98a2c26eead6ae08c4fcccb` (master, 31 December 2026).** Line numbers drift; member names do not: `grep -n '<member>' <file>` and
read about 60 lines from there.

Roadmap 1G.1, built as PRs 18a, 18b and 19 of 1G.0: `Documents/specs/1G.1-state-and-national-lookups.md` (its "As built" sections say what stands and
what waits). The connection, its status, its live check and its screens are the interface engine's: [interfaces](interfaces.md). The words here: a
*lookup* is one ask by one person; a *source* is one of the files or systems that answers it; an *asker* is a connector that carries an ask.

**What must stay true.** No ask leaves without its log row and its audit row committed (D17). Nothing of an answer is written anywhere: no table, event,
log line or error (D11, D12). Only a signed-in person asks (D5). No product connector asks anything yet: `LookupGuardTests` and
`InterfaceConnectorGuardTests` say what one must declare, and `LookupAskerContract` (the integration tests) is the contract it must pass.

## The act: `Modules.Records.Domain/`

| File | Lines | Members | What it is |
|---|---|---|---|
| `Entities/Lookups/Lookup.cs` | 33-295 | `Lookup` (33), `Ask` (88), `Refused` (107), `HandOver` (120), `StoppedBeforeHandOver` (128), `End` (139), `LookupSource` (196), `LookupToken` (275) | The row of the log, its sources and the tokens of what was asked. Raises `LookupAskedDomainEvent`. |
| `Entities/Lookups/LookupKinds.cs` | 4-116 | `LookupKind` (4), `LookupOutcome` (28), `LookupRefusal` (65), `LookupSourceState` (78), `LookupLabels` (96) | The kinds and how a lookup, a refusal and a source end. |
| `Entities/Lookups/LookupOperator.cs` | 26-188 | `LookupOperator` (26), `RefusalOn` (102), `LookupOperatorChange` (166) | The person's record as an operator of the state system (D7): dates, level, history. |
| `Common/LookupFiles.cs` | 7-65 | `LookupAnswerClass` (7), `LookupFile` (22), `LookupFiles` (29) | The classes and the product's closed list of NCIC files; the state's own files are in `StateProfile` (D13). |
| `Entities/Interfaces/InterfaceConnection.Asking.cs` | 18-37 | `NameDevice` (18) | The device name the state gave the connection (D8). |

## Asking and reading: `Modules.Records.Application/Lookups/`

| File | Lines | Members | What it is |
|---|---|---|---|
| `RunLookup.cs` | 30-295 | `RunLookupCommand` (30), `RunLookupValidator` (55), `ILookupDesk` (100), `RunLookupHandler` (110), `IsRepeatedAsync` (198), `EnsureNamedAsync` (217), `LogAsync` (231), `RefusedAsync` (257) | The ask, in the order of D17; the three answers to an id used before (D10). |
| `LookupFields.cs` | 17-269 | `LookupFields` (17), `LookupAskedText` (114), `LookupFieldRules` (130) | What is typed for each kind, what is stored of it (encrypted) and its rules. |
| `LookupConnections.cs` | 12-44 | `LiveSwitch` (12), `LookupConnections` (23) | The one live switch, with the checks shared with the delivery worker (D33). |
| `IInterfaceAsker.cs` | 17-96 | `IInterfaceAsker` (17), `LookupAsk` (38), `LookupPart` (45), `LookupStateRefusal` (51), `LookupReading` (70), `LookupAnswer` (86) | The port. No message key, tag or layout of a switch appears above it (D2). |
| `LookupHold.cs` | 8-446 | `LookupOwner` (8), `LookupClocks` (11), `HeldLookup` (60), `LookupHold` (406) | The answers in memory, for one person, session and agency; the clocks (D12, D25). |
| `GetLookup.cs` | 24-193 | `GetLookupQuery` (24), `LookupAnswersDto` (32), `GetLookupHandler` (57), `RecordShownAsync` (125), `LookupWords` (183) | Reading one's own; "shown at" and the view's audit row come first (D17). |
| `GetLookupSetup.cs` | 16-51 | `GetLookupSetupQuery` (16), `LookupSetupDto` (24) | What the form needs before anything is typed. |
| `LookupOperatorRequests.cs` | 18-201 | `GetLookupOperatorsQuery` (18), `RecordLookupOperatorCommand` (28), `ChangeLookupOperatorCommand` (36), `EndLookupOperatorCommand` (44), `LookupOperatorRules` (99) | The operator records; never one's own. |
| `LookupReasonRecords.cs` | 13-38 | `LookupReasonRecords` (13) | The kinds of record a lookup can be for, and whether the person sees it. |
| `LookupRefusedException.cs` | 11-64 | `LookupRefusedException` (11), `LookupNotLoggedException` (53), `LookupEndedException` (60) | The refusals in words; `ApiProblems` gives each its code. |
| `NameInterfaceDevice.cs` | 15-27 | `NameInterfaceDeviceCommand` (15) | Beside the other connection requests. |

## Carrying, sweeping and storing: `Shared.Infrastructure/`

| File | Lines | Members | What it is |
|---|---|---|---|
| `Lookups/LookupDesk.cs` | 23-226 | `LookupDesk` (23), `Carry` (39) | A singleton that carries the ask outside the request, files what comes in the hold and writes how each source ended. |
| `Lookups/LookupSweeper.cs` | 20-149 | `LookupSweeper` (20) | At a start, ends what the last run left open: "not sent" or "may have been searched" (D28). |
| `Persistence/EditedRoleLookupGrant.cs` | 24-57 | `EditedRoleLookupGrant` (24) | What a role an agency edited gets of the new permissions, once. |

The tables are configured in `Shared.Infrastructure/Persistence/Configurations/LookupConfigurations.cs`; the filtered unique index that allows an agency
one live switch is in `InterfaceConnectionConfigurations.cs`, on `SystemKind`.

## Around it

- Who may: `Permissions` (`lookup.*`), `RolePermissions` (seven of the eight are restricted access), the module `lookups` in `ModuleCatalog`.
- The general audit log leaves the lookups' rows out for a reader without `lookup.audit`: `AuditLogLookups.cs` beside `AuditLogQueryExecutor.cs` (D34).
- The hold is dropped with its session, its agency and its permission: `SessionStore.cs` tells `LookupHold`, and each read asks again.
- The routes: `Modules.Records.UI/Api/StateLookupApiEndpoints.cs` (`/api/v1/lookups`), with the enumerations' names in `AddJsonConverters`.
- The settings: `ConfigurationKeys.LookupReasonRequired`, `LookupWaitSeconds`, `LookupAnswerMinutes`, `LookupsPerHour`, `LookupExpiryWarningDays`.
- The demo's limit: `DemoRateLimitBehavior.cs` and `Demo:RateLimit:MaxLookupsPerDay`.
- A court order's list of stores has the tables in `CourtOrderStoreCatalog.cs`; what an order takes from them is the second part's (D20).

## Tests

- `Infrastructure.IntegrationTests/Lookups/`: `LookupHarness` (sessions, a clock moved by hand, saves that fail on request), `ScriptedSwitch` (the fake),
  `RunLookupTests`, `LookupConnectionTests` (each need of D33, at the ask and between the two saves), `LookupAnswerTests`, `LookupSweepTests`,
  `LookupOperatorFlowTests`, `AuditLogLookupTests`, `LookupAskerContract`. That a session's end, a change of agency and a clear drop what is held is
  `Identity/UserSessionTests`, with the real `SessionStore`.
- `Modules.Records.Domain.Tests/Entities/LookupTests.cs`; `Modules.Records.Application.Tests/Lookups/` (`LookupFieldRulesTests`, `LookupGuardTests`);
  `Modules.Records.Application.Tests/Authorization/LookupPermissionDefaultsTests` (which role holds which of the eight, written out);
  `Modules.Records.UI.Tests/Api/StateLookupApiTests.cs`.
- The harness shares one SQLite connection: wait for the desk (`FinishAsync`, `HearAsync`) before the next request, or the two saves collide.
