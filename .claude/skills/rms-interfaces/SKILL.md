---
name: rms-interfaces
description: How a law enforcement RMS connects to other systems and to field hardware - CAD, the state message switch (NCIC, Nlets, TLETS), state and FBI crime reporting, jail and booking, Livescan fingerprint stations and AFIS, courts and prosecutors, electronic citations, crash reporting, property and evidence, crime labs, body-worn camera and digital evidence systems, licence plate readers, N-DEx and regional data sharing, GIS and geocoding - and the standards behind them (NIEM, EBTS and ANSI/NIST-ITL, the AAMVA driver licence barcode, MMUCC, NENA EIDO, LegalXML ECF), plus barcode scanners, signature pads, mobile printers, cameras and in-car computers. Use this whenever a task involves importing, exporting, syncing or exchanging records with another system or agency, parsing a driver licence or registration barcode, generating a submission file or message, designing an API, webhook, file drop or message queue for an agency system, connecting a device to the web application, or deciding how outside data should match the master name, vehicle and location indices. Read it before designing any integration, adapter, import job or device feature, even a small one.
---

# RMS interfaces and devices

An RMS sits in the middle of an agency's systems. Dispatch feeds it, officers in cars
and on foot feed it, and it in turn feeds the jail, the courts, the prosecutor, the
state and the FBI. Most of the re-keying, most of the data-quality problems and most of
the project risk in an RMS deployment are at these boundaries.

## Which reference to read

| You are working on | Read |
|---|---|
| What a given outside system is, what flows each way, what triggers it and what goes wrong | `references/interface-catalog.md` |
| The data standards and message formats: NIEM, N-DEx, NIBRS XML, EBTS, Nlets, the AAMVA licence barcode, MMUCC, EIDO, ECF, GeoJSON | `references/standards-and-formats.md` |
| Scanners, signature capture, printers, cameras, fingerprint devices, in-car and handheld computers, and how a browser-based application reaches them | `references/devices-and-field-hardware.md` |
| Architecture: adapters, the outbox, idempotency, identity matching on inbound data, error handling, security, testing and certification | `references/integration-patterns.md` |

Related skills: `ncic-cjis` for NCIC transactions and the security rules every
interface carrying criminal justice information must meet; `nibrs-ucr-reporting` for
the content of crime-reporting submissions; `rms-data-entry` for the master indices
that inbound data must be matched against; `modern-policing-practices` for release
rules and Texas reporting duties.

## Ground rules

1. **The other side's specification is the contract.** Standards such as NIEM give a
   vocabulary, not a wire format you can assume. Every state switch, court system, jail
   system and CAD vendor has its own interface control document, and most require
   testing or certification before production. Get the document first; do not design
   from this skill's summaries.
2. **Every interface is an adapter behind a port.** The application and domain layers
   know an abstraction (`ICrashReportSubmitter`, `IStateMessageSwitch`). The vendor or
   state specifics live in infrastructure and are swappable per agency. Two agencies on
   the same RMS will have different CAD, court and jail systems.
3. **Outbound messages leave through the outbox.** A record change and the intent to
   notify another system commit together. Delivery is asynchronous, retried and
   idempotent. Never call an outside system inside the transaction that saves an
   officer's work, and never let its downtime block entry.
4. **Inbound data is a proposal, not a fact.** Match incoming people, vehicles and
   addresses against the master indices with the same rules as manual entry, keep what
   the source said, and route uncertain matches to review. Automatic creation of
   duplicates is the classic interface failure.
5. **One owner per fact.** Decide which system is authoritative for each data item
   (CAD for call times, the court for dispositions, the jail for custody status) and
   make the other side read-only for it.
6. **Keep what was sent and what came back.** Store each message with its timestamp,
   destination, payload hash or body, response and correlation identifier. Regulators,
   courts and support staff all ask "what did we send, and when".
7. **Criminal justice information changes the rules.** Anything carrying NCIC, III or
   criminal history data must meet the CJIS Security Policy end to end: encryption in
   transit with validated modules, authenticated endpoints, audit and agreements with
   every party that touches it. Do not put such data in logs, queues or dead-letter
   stores without the same protection.
8. **Tenant scope is part of every message.** In a multi-agency deployment each
   interface endpoint, credential, mapping table and queue belongs to one agency. A
   misrouted message is a disclosure.
9. **Codes are mapped explicitly.** Every code list that crosses a boundary has a
   mapping table with an owner, a default and a report of unmapped values. Silent
   fallback to "other" or "unknown" hides problems until the state rejects a month of
   data.
10. **Plan for the paper fallback.** Officers must be able to keep working when the
    interface is down, and the data must reconcile afterwards.

## Interface map

| System | Typical direction | Typical carrier |
|---|---|---|
| Computer-aided dispatch (CAD) | CAD to RMS (call and incident data); RMS to CAD (premise history, flags) | Vendor API or message queue; NIEM-based exchanges; EIDO in NG911 environments |
| State message switch, NCIC, Nlets | Query and response; entry of wanted, missing and stolen records | State-defined formats over the state network; certified interface software |
| State UCR program | RMS to state, monthly | NIBRS flat file or XML, plus state segments |
| State criminal history repository | Arrest fingerprints and data out; identifiers back | EBTS transactions from a Livescan device through the state AFIS |
| Jail management system | Booking data both ways; custody status back | Vendor API, NIEM, database views, flat files |
| Courts and prosecutors | Citations and case filings out; dispositions and warrants back | Court vendor API, ECF e-filing, file exchange |
| Electronic citation devices | Device to RMS and to court | Vendor API or file |
| Crash reporting | RMS or crash application to the state transportation agency | State web service or portal |
| Property and evidence, crime lab | Items and chain of custody out; lab results back | Vendor API, barcode labels |
| Digital evidence and body-worn cameras | Incident metadata out; links back | Vendor API |
| Licence plate readers | Hits and search references in | Vendor API |
| N-DEx and regional sharing | RMS out, on a schedule | NIEM-based N-DEx submission, often through a state hub |
| GIS and geocoding | Address in, coordinates and areas back | Web service; agency GIS layers |
| Pawn and secondhand dealers | Transactions in, matched to stolen property | Vendor service or file |
| Notifications and victim services | Custody and case events out | Vendor service |

## Applying this in Authority.Records

Check the current code before relying on this table.

| Concern | What exists | How to use it |
|---|---|---|
| Asynchronous delivery | Outbox under `Shared.Infrastructure/Outbox` (`OutboxMessage`, `OutboxProcessor`, dead-letter queue, cleanup); the `Api` worker host runs outbox processing | New outbound interfaces subscribe to domain events through the outbox. Handlers must be idempotent because replay paths exist |
| Ports and adapters | Abstractions in `Modules.Records.Application/Abstractions` (for example `IMugshotStorageService`) with implementations in `Shared.Infrastructure` | Follow the same split: interface in Application, implementation in Infrastructure, registered in `DependencyInjection.cs`, with a fake for tests and for the demo |
| Geocoding and addresses | `Location` aggregate, the React `LocationMap` (`web/src/features/locations/map/`; the server makes no call to Google) | Agency GIS layers for beats and districts would sit beside it |
| File storage | `LocalMugshotStorageService`, `MugshotStorageOptions` | Model for attachments and interface payload archives. Storage must follow the record's retention and removal rules |
| Printing | `Modules.Records.UI/Printing` (Texas citation PDF, print sizes) | Field printing is PDF generation plus the browser's print path. See the devices reference for mobile printers |
| HTTP API (`/api/v1`, roadmap 1.25, partial) | `Modules.Records.UI/Api`: cookie sign-in with the web app's accounts and second factor, incidents, narratives, names, locations and lookups over the same MediatR requests the UI sends; the tenant comes from the principal. Conventions in `.claude/skills/http-api-conventions/SKILL.md` | An inbound interface uses this API or its own authenticated entry point (a background poller) that resolves the tenant from the interface credential and then sends the same MediatR commands. A system calls the interface engine's own routes with its connection's key (`/api/v1/systems`, 1G.0 PR 3; so far only `ping`, messages come with its PR 11); credentials that open the people's routes to a system are not built. Do not bypass validators or aggregates with direct database writes |
| Tenant resolution | `ITenantProvider`, `BlazorTenantProvider`, `HttpTenantProvider` | Background and inbound work has no user session. Resolve the agency from the interface credential or configuration, never from ambient state |
| Record locking | Pessimistic locks on aggregates | An inbound update to a record an officer has locked must queue or merge, not fail silently or overwrite |
| Read models | Projectors updated from domain events, with scheduled rebuilds | Outbound extracts (N-DEx, analytics) can read from projections. Rebuilds must not re-trigger outbound sends |
| Time | `AgencyTimeZone` | Interfaces exchange local times, UTC, or local with offset. Convert explicitly per interface and test across daylight-saving changes |
| Configuration and secrets | Environment variables (`deploy/aws/app.env`), user secrets in development | Per-agency interface credentials need encrypted storage. No credentials in tracked files |

**The interface engine (roadmap 1G.0) is specified, and its first PRs are built** (`Documents/specs/1G.0-interface-engine.md`,
23 December 2026; built so far: the connection with its agreement and history, the connector port and registry, the
loopback connector and the contract every connector's tests derive from, the settings and the live-traffic switch; the
field key ring, the message store and the inbound worker; mapping with the CSV, JSON and XML readers, the fixed list of
changes, the crosswalk store and the sample preview; calls for service from a file or from a dispatch system that calls in
with a key over HTTPS, with our own published contract, and the suggestions they make; the release table of Texas and the
decision whether a record may leave, the `arrest-for-booking` message and the ledger; sending by rule over signed HTTPS,
what a jail says back and the cancel message, against a simulated jail only (the demo's seed has one, with a rule), since live traffic is off;
the asking part of lookups in state and national files, which has its own port, `IInterfaceAsker`, and no connector yet;
`Documents/area-maps/interfaces.md`, `Documents/area-maps/state-lookups.md`): one message store, monitor, key scheme, release decision by kind of destination
and ledger for every interface. Design a new interface as a connector of that engine, not as a port of its own, and read the specification's
"Decisions taken" first: several of this skill's general patterns are narrowed there (a key is not a service identity
that sends commands; a value the other system owns is kept beside the record; a call for service is kept as
dispatch's record).

## Order of work for a new interface

1. Obtain the interface control document, sample messages and the test environment
   details. Find out whether certification is required and how long it takes.
2. Write down the trigger, direction, owner of each field, identity-matching rule,
   code mappings, error handling and reconciliation method on one page.
3. Define the port and a fake. Build the feature end to end against the fake.
4. Build the adapter with recorded sample messages as test fixtures.
5. Add monitoring: queue depth, age of oldest undelivered message, failure counts,
   last successful exchange per agency.
6. Add an operator screen to view, retry and resolve failed messages.
7. Test failure: timeouts, duplicates, out-of-order delivery, malformed input, the
   other system being down for a day.
8. Run the other party's certification or acceptance test.
