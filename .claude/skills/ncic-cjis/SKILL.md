---
name: ncic-cjis
description: Knowledge of the FBI National Crime Information Center (NCIC), the Interstate Identification Index, Nlets and state message switches (TLETS and TCIC in Texas), NCIC code tables for person, vehicle, gun and article descriptors, the rules for entering, confirming, validating and clearing wanted, missing and stolen records, ORIs, and the FBI CJIS Security Policy as it applies to RMS software and hosting. Use this whenever work touches warrants, wanted or missing persons, stolen vehicles, plates, guns or property, "run a name or plate", hit confirmation, criminal history, person or vehicle descriptor picklists (race, sex, eye, hair, height, vehicle make, model, style, colour), or anything about authentication, MFA, session timeout, audit logging, encryption, password rules, background checks, cloud hosting or vendor obligations for criminal justice information. Read it before choosing code values for descriptors or designing a security control, even if NCIC or CJIS is not named in the request.
---

# NCIC and CJIS for RMS work

Two different things share this skill because they arrive together in practice:

- **NCIC** is the FBI's national index of wanted and missing persons, stolen property and
  related files. An RMS produces the data that gets entered there and consumes the
  answers. Its code tables are the de facto national vocabulary for describing people,
  vehicles and guns.
- **The CJIS Security Policy** is the FBI's security standard for anyone who stores,
  processes or transmits criminal justice information (CJI). An RMS and its hosting are
  in scope the moment they hold NCIC responses or criminal history, and agencies and
  auditors expect the whole product to meet it.

## Which reference to read

| You are working on | Read |
|---|---|
| What NCIC holds, who may do what, entry, modify, locate, clear and cancel, inquiries, hit confirmation, validation, timeliness, criminal history handling, Nlets, the state switch | `references/ncic-files-and-transactions.md` |
| Picklist values and field formats for person, vehicle, plate, gun, article and boat descriptors | `references/ncic-code-tables.md` |
| Authentication, sessions, audit, encryption, media, personnel, cloud responsibility, what the application must implement | `references/cjis-security-policy.md` (digest of the v6.1 requirements companion document) |

Related skills: `rms-interfaces` for how an RMS connects to the state switch;
`rms-data-entry` for warrant and descriptor capture; `modern-policing-practices` for
records law, retention and public release.

## Ground rules

These are the points that get RMS projects into trouble. Hold to them unless the
agency's CJIS Systems Agency (CSA) has said otherwise in writing.

1. **An RMS does not talk to NCIC directly.** Agencies reach NCIC through their state
   CSA's message switch (in Texas, DPS and TLETS, with TCIC as the state file). Every
   state has its own transaction formats, certification and interface agreement. Build
   NCIC features as an adapter behind an interface and treat the state's interface
   specification as the contract.
2. **A hit is not probable cause.** A positive NCIC response must be confirmed with the
   agency that entered the record before arrest or seizure. The software must not present
   an unconfirmed hit as an active warrant, and must record the confirmation.
3. **The entering agency owns the record** and is the only one that can modify, clear or
   cancel it. It must keep the supporting document (the warrant, the theft report),
   answer hit confirmations around the clock, and validate records on schedule. An RMS
   that helps with entry therefore has to help with the upkeep too.
4. **NCIC and criminal history responses are CJI.** Do not persist them in the RMS, log
   them, or include them in exports unless the design has been cleared with the CSA. If
   they are stored, access is need-to-know, every view is audited, and every
   dissemination outside the agency is logged with who received it and why.
5. **Use NCIC codes as the stored values** for descriptors that will ever be sent to the
   state or NCIC. Translation tables between a home-made list and NCIC codes are a
   permanent source of rejected entries.
6. **Load code tables from the current NCIC Code Manual**, which the agency obtains from
   its CSA. The tables in this skill are for design and for seeding a demo. Vehicle make
   and model, article type and several other tables are long and change with technical
   updates.
7. **CJIS requirements are minimums.** The CSA and the agency can add to them, never
   subtract. When a design choice depends on the policy, cite the control ID from
   `references/cjis-security-policy.md` so a reviewer can check it.

## Applying this in Authority.Records

Check the current code before relying on this list.

| Topic | Where to look | What to check |
|---|---|---|
| Descriptor picklists | `PicklistTypes.Race`, `Sex`, `HairColor`, `EyeColor`, `State` in `Modules.Records.Domain/Common`; items are agency-scoped `PicklistItem` rows | Seeded or default `Value`s should be the NCIC codes. NIBRS uses the same race letters, so one list serves both |
| Code tables | `Modules.Records.Application/Picklists/Ncic` (`NcicCodeTables`, data from NIEM 6.0 `ncic.xsd`, regenerated by `scripts/ncic-codes/extract_niem_ncic.py`) and the import on each picklist's admin page | Thirteen tables load from NIEM's public copy; the agency's current Code Manual is still the authority. State, country, SMT and vehicle model are not loaded (see the class comment) |
| Warrants (wanted persons) | `Warrant` in `Modules.Records.Domain/Entities`, values in `Modules.Records.Domain/Warrants` (roadmap 1.16) | EXL derived from the extradition meaning and the felony or misdemeanor level; CMC codes locked on `WarrantCaution`; OFF stored as entered on each charge line; descriptors read from the name (the pack check). No NCIC or TCIC message is sent: entries in the state file are recorded by hand (PR 3) |
| Lookups in NCIC, the state file and Nlets | `Modules.Records.Application/Lookups` (roadmap 1G.1; `Documents/area-maps/state-lookups.md`) | Only the asking is built, on the server, with no real or simulated switch behind it yet: the operator record, the ORI on every lookup, a log row before anything is sent, answers in memory only. The files an answer may come from, and the class of each, are closed lists (`LookupFiles`, `StateProfile`); a file on neither is treated as restricted |
| Height and weight | `Name.HeightInches`, `Name.WeightLbs` | Stored as integers; convert to NCIC's three-character forms only at the interface |
| Identifiers | `Name.FbiNumber`, `DriversLicenseNumber`, `DriversLicenseStateId`, `SocialSecurityNumber`, `LocalNumber` | SSN and licence numbers are personally identifiable; FBI and state ID numbers come from fingerprint processing |
| Authentication | ASP.NET Core Identity under `Shared.Infrastructure/Identity`, login pages under `Modules.Records.UI/Pages/Account` | MFA, password rules, lockout, session lock and system-use notification against the IA and AC controls |
| Audit | `Shared.Infrastructure/Audit` (`AuditLogEntryFactory` for change rows, `AppDbContextAuditWriter` for access rows; rows are `AuditLogReadModel`, table `AuditTrailEntries`, with `AuditEntrySubjects`), `AuditBehavior` and `[Audited]` in `Modules.Records.Application`, and the Logs pages | Reads, searches, prints, exports and refusals are audited by the pipeline (1.4 PR 3), sign-ins by `AuditingSignInManager` with a `sid` session id on every row (PR 4a), account changes and every administration-service call (PR 4b), and refusals decided before the pipeline (a page's or endpoint's permission policy, the router's refusal) by `PageRefusalAuditRecorder` (PR 4c); tamper evidence (PR 5a, AU-9): every row MAC'd as it is saved with a key protected by Data Protection in the accounts database, hash chains sealed in the background with their heads in the accounts database, and a daily verifier that records each break; identifiers in criteria and account rows only as keyed tokens, and each SSN- or phone-shaped run in typed text as its token (PR 5b, AU-3(3): an HMAC under an identifier key kept as the integrity key is, a user name under a key of its own that no lookup holds); `audit.manage` (AU-9(4): Admin only by default, not Command) and the audit settings, written only by `SetAuditSettingsCommand`, with the audit-read and integrity rows shown only to audit managers (PR 5c); retention behind checkpoints (PR 5d, AU-11); alerts, the integrity status and acknowledgement with a reason (PR 5e, AU-5); the audit search and status over `/api/v1/audit` (PR 6a, 6b, 6b2: outcome, source, session, request and address filters, an identifier lookup limited per user and hour); and the Logs pages' viewer (PR 6c, AU-6, AU-7): the entry detail, the integrity panel with "Verify now", "Acknowledge" and the audit settings, and an alert banner for audit readers on every classic page (`Documents/specs/1.4-complete-audit.md`) |
| Tenant isolation | EF Core global query filters, `ITenantProvider` | Agency separation is an access-control requirement, and one agency's CJI must not leak to another |
| Data at rest and in transit | `deploy/aws/`, `Dockerfile`, Caddy configuration, the PostgreSQL container and its volume, Data Protection keys, mugshot storage | Encryption with FIPS-validated modules, key handling, backups |
| Secrets and personal data in events | Outbox and domain events | Identifiers such as SSNs must not be written into event payloads or logs |
| Demo environment | `Modules.Records.UI/Demo` | The public demo must contain only synthetic data. Never load real CJI or real NCIC responses into it |

When reviewing or designing a security feature, work from the checklist at the end of
`references/cjis-security-policy.md` and state for each item whether the application
meets it, the hosting meets it, or it is the agency's procedural responsibility.

## Vocabulary

| Term | Meaning |
|---|---|
| CJI | Criminal justice information: data provided through FBI CJIS systems, such as NCIC responses and criminal history, and data derived from it |
| CHRI | Criminal history record information, a subset of CJI with extra restrictions |
| CSA, CSO | CJIS Systems Agency (one per state, usually the state police) and its CJIS Systems Officer |
| TAC | Terminal Agency Coordinator: the agency's point of contact for NCIC matters |
| LASO | Local Agency Security Officer |
| ORI | Originating Agency Identifier: the nine-character code identifying an agency in NCIC, Nlets and UCR |
| III | Interstate Identification Index ("Triple I"): the index of criminal history records held by the FBI and the states |
| NGI | Next Generation Identification: the FBI's biometric system |
| Nlets | The interstate network linking state switches, used for driver, registration and criminal history queries between states and for hit confirmation |
| MKE | Message key: the code that identifies an NCIC transaction type |
| NIC | The NCIC number assigned to a record on entry |
| OCA | Originating agency case number: the agency's own report number carried on the NCIC record. This is the join between an RMS incident and its NCIC entries |
| Hit | A positive response to an inquiry |
| Locate | A message placed on another agency's record saying the person or property has been found |
| TLETS, TCIC | Texas Law Enforcement Telecommunications System and Texas Crime Information Center |
