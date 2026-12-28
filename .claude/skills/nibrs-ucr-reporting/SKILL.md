---
name: nibrs-ucr-reporting
description: FBI Uniform Crime Reporting knowledge for RMS work, covering NIBRS (the National Incident-Based Reporting System) in depth - Group A and Group B offense codes, all 58 data elements and their allowed values, mandatory elements by offense, the flat-file segment layouts, every FBI error and warning number, classification and counting rules, offense definitions, clearances and updates - plus the Texas DPS Texas-centric addendum (family violence, drug seizure and sexual assault segments), the retired Summary Reporting System, and the related hate crime, LEOKA, cargo theft and use-of-force collections. Use this whenever work touches offense or charge codes, crime classification, victim, offender, arrestee, property, weapon, bias, injury or relationship fields, exceptional clearance, a state or FBI crime-reporting export, a submission file, a rejected incident or an error number, crime statistics definitions, or seed data that carries a UCR or NIBRS code. Read it before adding or changing any coded field on an incident, offense, victim, property or arrest record, and before writing any validation that claims to be a reporting rule, even if NIBRS is not named in the request.
---

# NIBRS and UCR reporting

Every US law enforcement agency is expected to report crime to the FBI's Uniform Crime
Reporting (UCR) Program, almost always through its state UCR program (in Texas, the
Department of Public Safety). Since 1 January 2021 the national collection is
NIBRS-only. An RMS that cannot produce a clean NIBRS submission is not usable by an
agency, and the NIBRS data elements are also the closest thing to a national standard
for what an incident report must capture.

This skill is built from the FBI *NIBRS Technical Specification* version 2025.0
(16 June 2025), the *NIBRS User Manual* version 2023.0 (30 June 2023) and the Texas DPS
*Uniform Crime Reporting Texas-Centric Technical Specifications and Error Codes*
(revised July 2026). Most reference files are close transcriptions, with section numbers
so they can be checked. Before building against them, confirm that the agency's state
program has not moved to a newer version.

## Which reference to read

| You need to | Read |
|---|---|
| Pick or check an offense code, its group, crime-against category, or whether a code is retired | `references/offense-codes.md`, or load `assets/nibrs-offense-codes.json` for seeding and tests |
| Classify a statute, a common crime name or an odd fact pattern | `references/offense-lookup-table.md` (crime name to code), then `references/offense-definitions.md` (official definitions and examples) |
| Decide what counts as one incident, how many offenses and victims, which agency reports, how clearances and updates work, how certification works | `references/classification-rules.md` |
| Know which fields an offense requires | `references/mandatories.md` |
| Get the format, allowed values and edits of a data element | `references/data-elements-1-22.md` (header, administrative, offense, property), `references/data-elements-23-52.md` (victim, offender, arrestee, Group B, zero report) |
| Understand what a value means and when to choose it (location types, weapon, bias, injury, relationship, property description and so on) | `references/data-value-guidance.md` |
| Build or read a submission file | `references/record-layouts.md` (positions and lengths), `references/submission-specifications.md` (action types, justification, zero reports) |
| Interpret or implement an error or warning number | `references/error-codes-structure-admin-offense-property.md`, `references/error-codes-victim-offender-arrestee.md`, `references/data-quality-warnings.md` |
| Add Texas requirements: Segment Levels 8 and 9, family violence, drug seizures, sexual assault, T- errors | `references/texas-reporting.md` |
| Deal with legacy Summary (Part I and Part II) statistics, the hierarchy rule, or the hate crime, LEOKA, cargo theft, use-of-force and other collections; NIBRS XML | `references/srs-and-other-collections.md` |

The data-element and error files are long. Search them for the element number
(`## DE 25`) or the error number rather than reading them end to end.

## The model in one page

- **Incident.** One or more offenses committed by the same offender, or group of
  offenders acting in concert, at the same time and place. One incident number, one
  administrative segment. See `classification-rules.md` for the tests.
- **Group A offenses** (71 offenses in 28 categories) are reported as full incident
  reports whether or not anyone is arrested. **Group B offenses** (10) are reported only
  when someone is arrested, as a Group B Arrest Report.
- **Segments** of a Group A Incident Report: Administrative (1), Offense (1 to 10),
  Property (per type of loss), Victim (1 to 999), Offender (1 to 99), Arrestee (0 to 99).
  The **Zero Report** says an agency had nothing to report for a month.
- **Crime against** Person, Property or Society drives counting: one offense per victim
  for person crimes, one per distinct operation for property crimes (one per stolen
  vehicle for motor vehicle theft), one per violation for society crimes.
- **No hierarchy rule.** Every distinct offense in the incident is reported, up to ten,
  except that lesser included ("mutually exclusive") offenses against the same victim
  are not.
- **Offense attributes are conditional.** Which weapon, location, bias, entry, property,
  injury, relationship and circumstance fields are required depends on the offense code.
  `mandatories.md` is the map.
- **Clearance is per incident.** The first arrestee clears the incident. Exceptional
  clearance needs a reason code and a date, and cannot follow an arrest.
- **Submissions are monthly and incremental.** An incident is added, then modified or
  deleted by later submissions. The current FBI specification defines action types
  I (incident report), A (add arrest) and D (delete); older "time-window" and partial
  modify actions are legacy and should not be built.
- **Errors reject the incident; warnings do not.** The FBI returns an Error Data Set and
  a Warning Data Set keyed by error number. State programs add their own.
- **Texas** adds Segment Level 8 (family violence, drug seizures) and Segment Level 9
  (sexual assault), sent to DPS only, with T- prefixed errors.

## Working method

1. **Find the element or rule in the reference, and quote its number.** Refer to fields
   as "DE 25 Type of Victim" and rules as "error 461". Records staff, the state program
   and vendors all speak in those numbers, and they make a change traceable.
2. **Store NIBRS codes, not labels,** for every coded reporting field. Labels can be
   agency-friendly; the stored value is the code. Where the agency needs finer local
   values, keep an explicit mapping from each local value to exactly one NIBRS code.
3. **Capture reporting data as part of normal entry,** shown only when the selected
   offense needs it. Do not build a separate "NIBRS screen" that a clerk fills in later
   from the narrative.
4. **Keep validation in a rule table keyed by FBI error number,** each rule with its
   message, the segment and elements it reads, and unit tests named after the number.
   Run it when a report is submitted for approval and again at export. It reports
   problems back onto the incident; it never blocks an officer from saving a draft.
5. **Generate the submission from a projection** of the incident as it stands, compare
   with what was last accepted, and emit add, replace or delete accordingly. Keep every
   submitted file, the response, and per-incident submission state (never sent,
   accepted, rejected with errors, changed since acceptance).
6. **Use agency-local dates** for incident dates and for deciding the month of
   submission.
7. **When a classification is a judgement call, say so.** Give the code, the definition
   it rests on and the fact that would change the answer. Classification follows the
   FBI definition of the conduct, not the name of the state statute.

## Applying this in Authority.Records

Check the current code before relying on this table.

| Topic | Where to look | What to know |
|---|---|---|
| Offense reference data | `Charge` aggregate in `Modules.Records.Domain/Entities/Charge.cs`: `UcrCode`, `NibrsGroup`, `CrimeAgainst`, `UcrCategory`, `ChargeLevel`, `StateClass` | `UcrCode` holds the three-character NIBRS offense code. A statute maps to one NIBRS code; many statutes share a code |
| Seed data | `Documents/charges.tx.json`, `SeedChargesHandler` | Check every seeded code, group and crime-against value against `assets/nibrs-offense-codes.json`. Reject retired codes (90A, 90E, 90H, 90I) and names from before the 2013 rape definition change |
| Offenses on an incident | `IncidentOffense`, owned by `Incident` (`Entities/Incident.Nibrs.cs`); `IncidentChargeLink` for the charges | One Offense Segment per NIBRS code (error 262), carrying DE 7 to 13. It is separate from the charge links because several statutes share a code and the code follows the conduct, not the statute; the linked charges' `NibrsCandidates` are offered as suggestions and `AddOffensesFromCharges` adds the unambiguous ones. The offense's property answer, `IncidentOffense.PropertyLoss` (1 = None or 8 = Unknown, roadmap 1.10N), with a 35A's drug types not seized (`DrugTypesNotSeized`), is set by its own command (`SetOffensePropertyLossCommand`), never by the offense save; the Property Segments are derived from the report's property and these answers by `NibrsPropertySegments` (`NibrsIncidentCheck.Property.cs` holds which offenses use property and the property rules, the FBI property errors and warnings of PRs 4a and 4b and the RMS checks RMS-012 to RMS-020 of 4c, whose findings a reader without `property.read` sees reduced to the rule), the drug entries by `NibrsPropertyDrugs`, past three ranked by the incident's choice (`SetIncidentDrugPriorityCommand`) and the agency's `NibrsDrugPriority` setting |
| Victims, offenders and roles | `IncidentVictim` and `IncidentOffender`, owned by `Incident`; `Name`, `ArrestNameSnapshot` | DE 23 to 35 and 36 to 39A with an optional `NameId`. Age, sex, race and ethnicity are a snapshot as of the incident, filled from the name record when blank (`IncidentNibrsSupport.PrefillAsync`). Relationships are DE 34/35 pairs on the victim. Offender 00 is the unknown offender |
| Validation | `Common/Nibrs/NibrsRules.cs` (rule table with each rule's source: FBI, DPS or RMS), `NibrsIncidentCheck` (runs it against a `NibrsCheckContext` built by `IncidentNibrsContext`), `NibrsOffenseFields` (which fields an offense uses), `NibrsCodeRules` (how many values an element takes, which stand alone); screens read all of it, and the code lists, from `GET /api/v1/nibrs/code-lists` (`GetNibrsCodeListsQuery`) and never copy them | Saves reject only impossible data (bad codes, duplicates, mutually exclusive values, missing references). Conditional rules are findings keyed by FBI error number, DPS T- number or `RMS-` id, tested one per number in `Modules.Records.Domain.Tests/Nibrs`. Not yet run at approval or export. Roadmap 1.2's plan and progress: `Documents/specs/1.2-nibrs-completion.md` |
| Administrative segment and clearance | `Incident.NibrsAdministrative.cs`; settings `AgencyOri` and `NibrsReportsCargoTheft` (`NibrsSettings`, `AgencyNibrsSettings`) | DE 1 is the agency's ORI setting, DE 2 the incident number, DE 3 its occurrence time (agency-local). DE 2A cargo theft is asked only for the offenses it applies to and only when the agency reports it. DE 4 and DE 5 (exceptional clearance) are set by `SetExceptionalClearanceCommand` (`incident.clear`, no lock, the four conditions confirmed) or by closing the case as "Cleared by exceptional means". A direct set is refused while the incident's case is open, and the case's own investigator changes it only under self-approval (`CaseClearance.EnsureDirectChangeAllowedAsync`). Clearance by arrest is derived from arrestees, not stored |
| Texas addendum | `Incident.Texas.cs`, `IncidentTexasSexOffense`, `Common/Nibrs/TexasNibrsCodes.cs`, `TexasFamilyViolence`, `NibrsIncidentCheck.Texas.cs`; `IncidentTexasCommands.cs` | Behind `StateProfile.HasTexasNibrsAddendum`, never a check for TX, and refused on the server for other states. Family violence (T2) is the officer's override, else the Yes or No of the incident's family violence section (`Incident.FamilyViolenceAnswer`, `Documents/specs/family-violence.md`), else derived from DE 35 (Family Code secs. 71.003, 71.0021; OK and CO need the officer's choice); only the first two are stored. Segment 9 lines are one per victim and offender; a line with 03, 06 or 08 carries its own demographics, prefilled from the NIBRS segments. Drug seizure (T4 to T9: `TexasDrugSeizure`, `IncidentTexasPrecursor`, `SetTexasDrugSeizureCommand`) and the drug overflow past three drugs (the projection's `TexasDrugSeizureSegment`) are 1.10N PR 5a's; their DPS edits T-842 and T-843, and T-825 where Segment 8 carries an entry of a duplicate 306 cannot see, are PR 5b's, and T-841 (X among a 35A's drug types not seized, which Segment 8 cannot carry) is 1.15 PR 7's (`CheckPropertyTexas` in `NibrsIncidentCheck.Property.cs`, in the Property segment so they are reduced without `property.read`); past three seized drugs the agency's order picks the entries Segment 8 carries and code order writes them. DPS rules are numbered T-xxx. On the incident (1.2 PR 7b, the React section since classic B4): `FamilyViolencePanel.tsx` and `SexualAssaultPanel.tsx` in `web/src/features/incidents/nibrs/`, shown only when the NIBRS view carries `Texas`, the first only while Segment 8 applies |
| Picklists | `PicklistTypes`, `PicklistDefaults`, agency-scoped `PicklistItem` (`Value`, `Label`) | Use the NIBRS code as `Value`. Race and sex letters are shared with NCIC (see the `ncic-cjis` skill) |
| Arrests | `Arrest` (DE 43, 45 to 52 as `NibrsArresteeDetails`), `ArrestChargeLink`, `IncidentArrestLink.ReportAsArrestee`; `Common/Nibrs/NibrsApprehensions.cs`, `NibrsArrestCheck`; `Application/Nibrs/Arrestees` | The arrest type maps to DE 43 through the setting `NibrsArrestTypeMap` (X: another agency reports it). Reportable records of one person on one agency-local day are one apprehension; its primary record (the earliest arrest, else the earliest citation) supplies DE 41 to 52. It is an Arrestee Segment on each linked Group A incident whose link reports it (DE 40 by arrest time, DE 44 C/M/N), else a Group B Arrest Report when DE 45 is Group B, else it waits (RMS-003). Clearance by arrest is derived, and an exceptional clearance on or after an arrest is refused (071). On the React arrest and citation: `ArresteeNibrsSection` (`web/src/features/nibrs/arrestee/`; the classic `ArrestNibrsSection` of 1.2 PR 8 went in classic retirement B6b and B11b), with the "report as arrestee" switch per linked incident and the Group B report status |
| Citations | `Citation`, `CitationChargeLink`, `IncidentCitationLink.ReportAsArrestee` | A citation for a reportable offense is an arrest for NIBRS (DE 43 S, "summoned or cited"), reportable once issued. A charge whose mapping is not reportable, such as an ordinary traffic infraction, gives no DE 45, so the citation is not reported |
| Lifecycle | `Incident` Draft, Open, Closed, Archived; close policies in `Modules.Records.Domain/Common/Policies` | Completeness rules gate the transition out of Draft or at approval. A closed incident can still need resubmission when an arrest or recovery is added |
| Agency identity and dates | `AgencyConfiguration`, `AgencyTimeZone` | The ORI is nine characters and is part of every segment. Dates in the file are agency-local |
| Submissions and responses | `NibrsSubmission` (roadmap 1.15 PR 3): a month's batch with its owned items, its file, the state's responses and their result lines; `NibrsReportState.RecordSentAcceptance` and `RecordStateCopy`; `nibrs.submit`; the settings `NibrsSubmissionStartMonth`, `NibrsHoldReportsWithErrors`, `NibrsSubmissionDueDay`; the month's preparation, `NibrsSubmissionPreparation` run by `NibrsSubmissionWorker` (PR 4a), with `NibrsDueReports` and `GetNibrsDueCountsQuery`; `PrepareNibrsSubmissionCommand`, `DiscardNibrsSubmissionCommand` and the submission queries (PR 4b); the file's download, sent, withdrawn, the outcome by hand and the state copy (`NibrsSubmissionSending.cs`) and `NibrsSubmissionOutcomes`, which records an outcome on the report state (PR 5b); the EDS and WDS reader (`NibrsResponseReader`, `NibrsResponseLayouts`) and loading, removing and accepting the rest (`NibrsSubmissionResponses.cs`, PR 5c) | A month carries every report due (never accepted and dated from the start month to M, changed, to delete), each built as the agency's in system mode; a report with check errors (by default), awaiting approval (its incident's, or an arrest's behind a Group B report), before the start month or refused by the writer is held with its reason, and one rejected and unchanged or deleted at the state is listed for the clerk to add. A report at the state waits for its outcome. A zero report only when nothing due, accepted or recovered is dated in the month. A batch is immutable once sent and a correction is a new one. Acceptance comes from a response or a clerk who saw it, recorded on the report as sent, so a change made since shows at once. A 056 or 759 means the state holds a copy the agency never recorded: it is recorded as such and replaced, not accepted by hand. While a report waits at the state for its outcome, 1.2's manual acceptance and deletion refuse it. Downloading the file is an export naming every record it draws from. A response file is matched to the submission's items only when every record's month, ORI and line fit the file sent; anything else is refused whole, since a line pinned on the wrong report records an outcome the state never gave. Errors reject; warnings only mark; the rest is accepted by the clerk once the EDS ending record is in. A replacement's D and report are judged apart by line. Once a sent file used the 0088 Administrative Segment, cargo theft cannot be switched off (178) |
| Changes after submission | Domain events and the outbox; `NibrsReportTracker`, `RecheckNibrsReportsCommand` | A change to a reportable field after acceptance marks the report for resubmission: the tracker handles the record, link and incident property events, and a change of a setting the projection reads (`NibrsDrugPriority`, `AgencyState`, `NibrsReportsCargoTheft`, `TimeZoneId`, `NibrsArrestTypeMap`) re-checks all the agency's accepted reports in the background (roadmap 1.10N D14; queued for `NibrsRecheckWorker` since 1.15 PR 5a); records staff run the re-check after a release that changes what is projected |
| Export | `Common/Nibrs/Submission/` (roadmap 1.15 PR 2): `NibrsSegmentLayouts` (one position table per segment), `FbiFlatFileWriter` and `TexasDpsFlatFileWriter` chosen by `StateProfile.NibrsSubmissionFormat` (`NibrsSubmissionWriters.For`), `NibrsFileReadings`; the submission is 1.15 PR 3 (the next row); its preparation is PR 4, sending PR 5b and the response reader PR 5c (`NibrsResponseReader`, `NibrsResponseLayouts`; `Documents/specs/1.15-nibrs-submission.md`) | The writer is pure and in the domain, beside the projection it reads, not in an infrastructure adapter (the specification's D6): what varies by agency is the channel, which PR 5 makes the adapter. It takes a report and its action (first, replacement, deletion) and returns the lines or refusals naming the rule; the preparation holds what it refuses. Every position is read from the layout tables, and a strict reader of the same tables proves each segment round-trips. Level 3 (from 1.10N's Property Segments) and Segment 8's drug part (from `TexasDrugSeizureSegment`, one Segment 8 with the family violence indicator, T2 blank without it) are written since 1.15 PR 7; the Texas file refuses X in Level 3 without Segment 8's overflow and the reverse (T-840, T-841). The open readings (header month, a D and its I in one file, the long forms, CR LF and the file name, Segments 8 and 9's action) are one constant each in `NibrsFileReadings` |

## Mistakes that keep turning up

- Using the statute title to choose the code. "Assault" in a penal code can be 13A, 13B
  or 13C depending on weapon and injury; "theft" is one of eight larceny codes, or
  fraud, embezzlement or motor vehicle theft.
- Treating 13B Simple Assault and 13C Intimidation as the same, or coding a misdemeanor
  assault with serious injury as 13B.
- Counting one offense per victim for property crimes, or one per incident for person
  crimes.
- Recording a business or "society" as the victim of a crime against a person.
- Leaving victim-to-offender relationship blank when the offender is known, or filling
  it in when the only offender is unknown (offender sequence 00).
- Reporting property value for drugs seized in a drug offense, or omitting quantity and
  measurement for them.
- Sending a Group B Arrest Report for an arrest that clears a previously reported
  Group A incident.
- Reporting the date the report was taken as the incident date without setting the
  report-date indicator.
- Hard-coding values from an older specification. Check `offense-codes.md` and the data
  element files for 2025.0 changes (for example Criminal Sexual Contact replacing
  Fondling, Unfounded as a DE 7 value, new relationship and injury codes).
- Building SRS-style monthly tallies (Return A, hierarchy rule) as the primary output.
  They are legacy; derive them from NIBRS data only if an agency still needs them.

## Related skills

`rms-data-entry` for how the fields are captured; `ncic-cjis` for descriptor codes and
security; `rms-interfaces` for delivering the file to the state; `police-analytics` for
turning NIBRS data into counts and rates; `modern-policing-practices` for Texas
reporting duties outside UCR.
