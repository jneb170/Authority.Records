# Arrest to court: tracking numbers, charge counts, the custody section and arrest types

Post-MVP queue item 5. It answers three review findings of 19 December 2026: H4 of the Records Administrator review
(an arrest carries no TRN, TRS, booking number or SID, and a charge on it is a bare link), P8 of the Patrol review (no
custody section) and P9 (the arrest types mix ideas). Not a roadmap core item, so the core figures do not change.

Items 6 ([juvenile custody](juvenile-custody.md)) and 12 (probable cause affidavit) build on this one, and the interface engine's PR 20
(1G.4, criminal history) reads the TRN and TRS built here.

## Progress

- [x] **PR 1: charges and tracking numbers, on the server.** Counts, order, offense date and family violence on each
      charge; the same charge on more than one line; booking number, TRN, SID and a TRS per charge, entered after the
      report too; the arrest print and the filing packet. One additive migration. Opus `xhigh`, 3 rounds.
- [x] **PR 2: the screens for PR 1.** Each charge's counts, order, offense date and family violence on the arrest and
      the new-arrest form; the "Booking and tracking numbers" section; "tracking number missing", by a setting of days;
      finding an arrest by its numbers; the filing form's counts; the demo's numbers. Opus `high`, 2 rounds.
- [x] **PR 3: the custody section and the arrest types, on the server.** Where the arrested person went, the jail,
      magistrate, release and consulate, kept beside the arrest; the clocks that run from it, by the agency's limits; two
      list filters; the arrest types a new agency starts with. One additive migration. Opus `xhigh`, 3 rounds.
- [x] **PR 4: the custody and arrest type screens.** The custody section with its clocks and warnings; the list's two
      filters; where the person went on the new-arrest form and in "Custody now" on a new filing; what each arrest type is;
      the demo's custody records. Opus `high`, 2 rounds.
- [x] **After PR 4: the default arrest types an agency lacks.** A button on the agency's arrest type list that adds them.
      Opus `high`, up to 2 rounds.

The order: PR 2 needs PR 1. PR 3 needs PR 1 (its table stands beside the tracking numbers) and may start before PR 2
merges. PR 4 needs PRs 2 and 3.

## What the sources say

Read on 22 December 2026. DPS documents were read on www.dps.texas.gov; the statutes through a fetch tool that
summarizes and quotes short passages of published copies, because the state's statute site cannot be reached from a
session.

| Fact | Source |
|---|---|
| The TRN (Tracking Incident Number) is ten characters: nine digits and a check digit, 0 to 9 or X. The digits are weighted 10 down to 2 and added; the sum plus the check digit (X counts as ten) divides by 11 | DPS CCH Data Dictionary 1.8 (7 January 2026), Section III, "Tracking Incident Number"; DPS "TRN Generation" |
| The TRN is assigned at the time of arrest, pre-printed on form CR-43 or assigned by DPS for the agency's electronic (Livescan) reporting, and follows the arrest to the prosecutor and the court. A juvenile's (CR-43J) has the same ten digits | DPS Adult Training Manual (07/2024), CR-43 field 1; Juvenile Training Manual (12/2023), field 1 |
| The TRS (Tracking Incident Suffix) is a letter and three digits, 001 to 999. Arrest charges are A001, A002 and on; C and D are charges a county or district attorney adds later. It tracks "multiple charges and/or counts per arrest" | DPS CCH Data Dictionary 1.8, "Tracking Incident Number Suffix" (arrest and prosecutor segments) |
| The charge with the greatest penalty goes on the CR-43 as A001; each further charge has its own CR-44 | DPS Adult Training Manual, "Reporting multiple charges" |
| The SID is eight digits, padded on the left with zeros, issued on the person's first reported arrest | DPS CCH Data Dictionary 1.8, "DPS/SID"; Adult Training Manual, CR-43 field 3 |
| DPS takes a date of offense and a family violence flag (Y or blank) for each charge | DPS CCH Data Dictionary 1.8, "Date of Offense", "Domestic Violence Indicator" |
| The arresting agency starts the report for a felony, a misdemeanor with possible confinement, and a fine-only misdemeanor involving family violence; the arrest is reported not later than the seventh day after it | CCP art. 66.252(b), (e): texas.public.law (copy of 26 May 2025) and FindLaw ("current as of January 01, 2026") |
| DPS strongly encourages, and does not require, reporting other Class C arrests | DPS Adult Training Manual, "Misdemeanor Class C arrests" |
| A person arrested, with or without a warrant, is taken before a magistrate "not later than 48 hours after the person is arrested" | CCP arts. 14.06(a), 15.17(a): texas.public.law (copy of 26 May 2025) and FindLaw ("current as of January 01, 2026"), read 23 December 2026 |
| A person arrested without a warrant and held, for whom no magistrate has found probable cause, is released on bond "not later than the 24th hour" after the arrest for a misdemeanor and the 48th for a felony. A magistrate may postpone it, on the State's application, to at most 72 hours. If the person was taken to a hospital before a magistrate saw them, the hours count from the documented medical release | CCP art. 17.033(a) to (d): the same copies, read 23 December 2026 |
| An officer tells an arrested foreign national without delay that their consulate can be told, and tells it if they ask. For some countries it is told whether or not they ask | U.S. State Department, "Consular Notification and Access" (travel.state.gov), read 23 December 2026; its page of those countries carries no date |
| NIBRS data element 43: O, on view; S, summoned or cited, "not taken into custody"; T, taken into custody "based on a warrant and/or previously submitted incident report" | FBI NIBRS User Manual, data element 43 |

**Not verified**, so nothing in PR 1 depends on it: any change to chapter 66 by a law effective in 2026, and how DPS
wants several counts of one charge reported (one TRS per count is the dictionary's own wording, "charges and/or
counts"; the manual shows only one per charge).

## Decisions

Builder decisions; the owner may change any of them.

| # | Decision |
|---|---|
| D1 | **A charge on an arrest is a line of its own**, with its place in the list, its counts (1 to 99, as on a prosecutor filing), its offense date and whether it involves family violence. The catalog charge may stand on several lines when the offense date or the family violence answer differs (two burglaries on two days are two lines); otherwise the counts say how many. The old rule was one line per catalog charge |
| D2 | **The offense date decides which version of the statute applies**, so a new line, and a line whose date changes, is checked to be in effect on its offense date, else on the arrest's date. An offense date is never after the arrest's date |
| D3 | **The order is the agency's**, most serious first by custom, and is the order of the TRS suffixes on DPS's forms. A line from before this PR has no place and is listed after those that have one, by name, as it was. The first save that changes the charges gives every line its place |
| D4 | **The numbers are not part of the officer's report.** The booking number, the TRN, the SID and the TRS suffixes come from the jail or the Livescan station, often after the report is approved or closed. They are kept beside the arrest (`ArrestTracking`), saved by their own command under `arrest.write` and its scope, without the arrest's lock, an amendment or a new approval, in every status but archived. The save names the version it read, so two clerks do not overwrite each other |
| D5 | **Typed, never made up.** The system does not assign a TRN or a TRS: the device or the form does. In Texas the format and the check digit are DPS's, so a wrong digit is refused when it is typed, not weeks later when DPS rejects a disposition. Spaces and hyphens are dropped, a SID is padded to eight digits |
| D6 | **A TRS for each count.** A line takes as many suffixes as it has counts, and a suffix is used once on an arrest. A line with fewer than its counts is fine: many forms give one suffix for the line. C and D suffixes are refused, with the reason: they are the prosecutor's |
| D7 | **State-neutral.** The names TRN and TRS and their formats are the Texas profile's (`StateProfile.ArrestTracking`). Elsewhere the fields are "State tracking number" and "Charge tracking number", take letters, digits and hyphens, and name no Texas form |
| D8 | **The same TRN on two arrests is shown, not refused.** One person's one arrest has one TRN, but two reports of it can exist, and refusing would tell a user that an arrest they may not see holds it. The answer lists the other arrests the reader may see |
| D9 | **What another system sends back stays an outside reference** (the interface engine's D24), shown beside these. When a jail or Livescan connection sends a number, a person still types or accepts it here |
| D10 | **The filing packet carries the numbers to the prosecutor**: booking number, TRN and SID on the cover, the TRS and offense dates with each charge. The filing form's charges start from the arrest's counts (the form does so from PR 2). A packet already sent keeps the copy that was sent |
| D11 | **Where the person went is one of five fixed answers**: taken to jail, cited and released, released without charges, held at a hospital, turned over to another agency. Not a picklist, because the message that tells a jail of an arrest reads it (1G.0, D26). Each answer takes its own fields, and a field it does not take is refused: a person cited and released has no jail. A record without an answer says nothing, so taking the answer back clears it |
| D12 | **The custody record is not part of the officer's report**, as the numbers are not (D4): no lock, no amendment, no new approval, its own version, in every status but archived. It raises its own event with the old and the new answer |
| D13 | **The limits are settings with the state's law as default.** An agency may set fewer hours than its state's law, not more. Where no law is on file there is no default, no law is cited and only the hours gone are shown. The clocks are worked out when asked for and never stored |
| D14 | **An arrest with no charge yet, or one whose level is not on file, counts as a misdemeanor**: the shorter limit is the safe one to be wrong by. Which arrest types were made on a warrant is a setting (`Warrant; WarrantOtherAgency`); a person who turned themself in is not among them, because not all are wanted on one, and a clock shown for nothing is seen while a missing one is not. An arrest on view cannot be named there |
| D15 | **Whom the clocks count**: a person in jail or at a hospital, not released. An arrest nobody has answered for counts for seven days, unless its type says that the agency holds nobody (a summons, another agency's arrest; an arrest on another agency's warrant is this one's, whoever reports it to NIBRS), so that a forgotten answer does not hide a person who waits. After that it is taken for one from before the custody record. A juvenile's arrest does not count (they have [clocks of their own](juvenile-custody.md)), nor does an archived one. Which arrest is a juvenile's goes by the record's own restriction, so by the age at the conduct: an adult arrested for what they did as a child is among them. One restricted only because the agency's `AdultCriminalAge` is above the law's was an adult for it by law, and counts as any adult |
| D16 | **Foreign nationals**: whether, of which country, and when the person and the consulate were told. The list of countries that must be told in every case is not stored, because it changes and carries no date: the general rule is shown with a link. The nationality is on the arrest report, which stays with those who work the case, and on nothing released to the public. The audit log and the event say that "Nationality and consulate" changed, never which of its parts, because only a foreign national has a country or a consulate to tell; a refused save is kept the same way (`CustodyRefusals`) |
| D17 | **The arrest's type and the answer can disagree** (a summons, and taken to jail). It is said, and nothing is changed or refused: only the officer knows which one is wrong |
| D18 | **Arrest types say how the arrest came about**, so a new agency starts with on view, warrant, warrant from another agency, turned self in, summons or citation, other agency. An agency that has "Custodial" and "Probable cause" keeps them; no row is changed or switched off |
| D19 | **A magistrate who saw the person does not stop the release clock; a finding of probable cause does.** Art. 17.033 asks whether a magistrate has determined probable cause, and an appearance recorded without a finding is either an incomplete record or a person who must be let go. Both are worth seeing. On a warrant, probable cause was found before the arrest, so that is the one time that may be older than it: a person who turned themself in on a warrant has it recorded and no release limit then runs, and where the arrest's type says nothing of a warrant the page warns that the time may be wrong |
| D20 | **A hospital stay moves the release limit only while no magistrate has seen the person.** Art. 17.033(d) is for a person taken there before they are taken to a magistrate. When they were taken there is not recorded, so a magistrate's time before the medical release, or with none yet, is read as the hospital coming after it, and the limit counts from the arrest. For a magistrate who came to the bedside that shows a limit too early, which D14 prefers to one not shown |

## Design

What was built is below.

## As built

### PR 1: charges and tracking numbers

**Charge lines.** `ArrestChargeLink` gained `Sequence`, `Counts` (default 1), `OffenseDate` and `FamilyViolence`
(yes, no or not answered). The create and save requests take `charges`, the whole list in order; the old
`chargeIds`, `chargeIdsToAdd` and `chargeIdsToRemove` still work for a client that has not moved, and a request may
not send both. `Modules.Records.Application/Arrests/ArrestChargeLines.cs` holds the rules for both commands:

- a line keeps its id when it is sent back with it, so its suffixes stay with it; a line left out is removed. One sent
  without an id is the arrest's line that says exactly the same (charge, date, family violence), else a new one, so
  a suffix never passes to another offense;
- the same charge twice needs another offense date or family violence answer (D1), and at most 100 lines;
- a new line, a changed charge and a changed offense date are checked to be in effect on the offense date, else the
  arrest's (D2). A line saved before and unchanged is never checked again;
- the lines are part of the report: they freeze under review, need the lock, move the arrest's version and are an
  amendment on a closed arrest, as before. Sending the same list back changes nothing;
- `charges` needs `charge.read`, because the list replaces lines a user without it was never shown.

There is no unique index over the lines. The old one, one line per charge and arrest, is dropped by the migration
because D1 allows two. One over charge, date and answer would refuse two lines trading their dates in one save, so
the validator refuses the repeat, and the arrest's version stops two saves from each adding one.

**Tracking numbers.** `ArrestTracking` is a row beside the arrest, with its suffixes in `ArrestChargeSuffixes`. A
suffix goes with its charge line when the line is removed. `GET` and `PUT /api/v1/arrests/{id}/tracking` answer and
save the numbers with the state's names for them (`labels`), the suffixes by charge line, and the other arrests the
reader may see with the same TRN (D8). The save has its own version (D4); a stale one is the `concurrency` conflict.
It holds the arrest's row while it runs, so the arrest cannot be archived or lose a line underneath it. `chargeNumbers`
null keeps the suffixes as they are and is the only thing a user without `charge.read` may send.

- **Not stopped, on purpose:** a report save that removes a line with a suffix, or lowers its counts below its
  suffixes. The next save of the numbers refuses the extra one. PR 2's screen warns first.
- **Two saves at once** end in the same conflict for the second, also where the database sees the collision first (its own
  first set of numbers, a suffix just given to another charge, a charge line just removed: `IsArrestTrackingRace`).
- **Read with `arrest.read`,** as the rest of the arrest, and opening them is audited as opening the arrest. In the
  audit log the SID is a token; the booking number and the TRN stay readable, because they name an event, not a
  person, and an auditor looks an arrest up by them. The token is of the SID as typed, so the lookup tries it with and
  without "TX" and the leading zeros (`AuditIdentifierTokens.Spellings`). The event names the fields that changed, not
  their values ("Arrest numbers changed: State ID number.").

**Prints.** The arrest report shows the numbers under the arrest. Its charge table has a counts column, and an offense
date and a TRS column where a charge has one; "(family violence)" follows a charge answered yes. Under a pseudonym the
numbers are withheld. The SID is not on it, as no other identifier of the person is: it is in the filing packet and in the
return package for a court order, which prints everything, each family violence answer included. A release copy names a
charge once, with its counts when there are more than one, and withholds the arrest's SID from free text, with
or without "TX" and its leading zeros.

**Juveniles.** An offense date is conduct the juvenile rules read, beside the dates of the arrest and of its
incidents: a person arrested as an adult for what they did as a child makes the arrest a juvenile's. It restricts the
record (`RecordRestrictionStamper`), marks the prints, the case report's filings and the filing packet, holds the row
back from exports (`LinkedRecordFacts.ConductOfArrest`), refuses a release copy, and makes a Texas expunction of it
need the adviser's instruction (`CourtOrderCandidateSearch`). A save that moves the earliest offense date is treated
as one that may make the arrest a juvenile's when it also names officers.

**Filing packet (D10).** The numbers are on the cover and the TRS with each charge. **One fix beside it:** the packet
named the user who entered the incident and the arrest as the reporting and arresting officer. It now names the
officers of record, and says "Not named" where there is none. A charge on two lines is offered once on the filing form,
with its counts added up (at most 99).

**Expunction.** Both tables are in the court order catalog as part of the arrest, so an order's Remove deletes them.

### PR 2: the screens for charges and tracking numbers

**Charges.** `ArrestChargeLines.tsx` is the charge list of both the arrest and the new-arrest form, over
`chargeLines.ts`, which holds the lines as typed. A line has its counts, an offense date when it is not the arrest's,
family violence (Not answered, Yes, No), Move up, Move down, "Add again" (the same charge on another date) and Remove.
A save sends the whole list as `charges`, or null when nothing changed, and never `chargeIdsToAdd` again.

- The whole list is sent, so it must have been changed from the charges the arrest has now: the save reads them again,
  and charges someone else changed meanwhile are the version conflict, not a merge.
- The counts, a date after the arrest and a repeated charge are checked on the line before anything is sent. A server
  error on `Charges[i]` goes on the i-th line sent, and into the error summary with the form's own.
- A charge taken off with a TRS says "A001 goes with this charge.", and counts lowered below the suffixes say so.
- The picker lists the charges in force on the arrest's date, or on the offense date typed beside it. "Not in effect"
  is asked for a line's own date when it has one.
- The new-arrest form still creates first and saves the type and charges in a second step.

**Booking and tracking numbers.** `ArrestTracking.tsx` is a section with its own Edit and Save, offered to `arrest.write`
on any arrest that is not archived, without Modify, also while the arrest is being edited (D4). What each number is
called and looks like comes from the answer's `labels` (three hints were added to it), so no Texas word reaches another
state. A stale save keeps what was typed, read only, until "Show the newest numbers". A charge added in Modify has its
TRS field once the report is saved. Other arrests with the same TRN are linked (D8).
What a connected jail says of the arrest (its booking number, the custody status) stands under them as "From other systems",
with its source and never copied into these numbers ([1G.0, PR 13b](1G.0-interface-engine.md#as-built-pr-13b)).

**Tracking number missing.** `ArrestsLackingNumber` is the one rule: not archived, no TRN, and a charge that is Class B or
above, or is answered yes on family violence. A misdemeanor whose class is not on file counts, so it is looked at. It is
a tag and a filter on the arrests list (`trackingMissing`, also in the export) and a line on the section with the day the
report is due. It stops nothing. It tells a reader without `charge.read` only that the arrest lacks a number.

- **Setting "Days to report an arrest"** (`ArrestReportDays`, 1 to 60): 7 in Texas (CCP art. 66.252(b)), which an agency may
  shorten and not lengthen. No other state has a default, so nothing is said to be missing there until the agency sets it.
  Only the agency holds it, no region or role. It is the first bounded setting that can have no value in a state, so
  `SettingDefinition.RegionCounts` now says for any such setting that a region's value counts there: any bound is
  stricter than none.

**Finding an arrest.** The search box finds one by its booking number, TRN or SID, whole, as typed with spaces, hyphens or
"TX"; the answer says which number matched. A match on the SID takes the typed term out of the audit row, which keeps a
token of it. **Limit:** a SID typed that matches no arrest stays readable in the log, as any other typed word.

**Filing form.** Each charge starts with the arrest's counts. **Demo:** every arrest has made-up numbers in the DPS forms, but
the newest, whose TRN is missing.

**Left for later items:** attempt or conspiracy (DPS's General Offense Character), the warrant and the bond of a charge,
the incident a charge belongs to when an arrest covers several, proposing the SID to the person's record, and the queue
of arrests waiting to be reported to DPS (1G.4).

### PR 3: the custody section and the arrest types, on the server

**The record.** `ArrestCustody` is a row beside the arrest (`ArrestCustodies`, one per arrest, deleted with it), made by the first
save that gives an answer. `ArrestCustodyAnswers.FieldsOf` says what each answer takes (D11). `GET` and
`PUT /api/v1/arrests/{id}/custody` read and save it whole: a field left out is cleared. Refusals are named for the field
(`arrest.custody.booked-at`). It is read with `arrest.read` and saved with `arrest.write` and its scope.

- Times are typed on the clock of the arrest's zone and stored as instants, by the agency's rule for a time that happens
  twice or never. None may be in the future, nor before the arrest but for a finding of probable cause (D19). One already
  saved is not measured again when the arrest's own time is corrected later, and one sent back as it was shown stays the
  same instant.
- A move to another jail is a change of the jail, not a release: the magistrate's clock still runs.
- The two new picklists are `BookingFacility` (the agency's own jails, no defaults) and `CustodyReleaseMethod`. The second
  fills itself with its defaults the first time an agency's empty list is read, as every list that has them does.
- `atFiling` says "in custody" for the filing form while the person is held, for PR 4 to start that form with.

**The clocks.** `ArrestCustodyClocks` works them out for one arrest; `ArrestsHeld` says which arrests count (D15), and asks the
same question in the database for the list. A test reads every kind of arrest at every edge both ways.

- **Seen by a magistrate**: from the arrest; stops at the magistrate or the release. Shown in every state.
- **Release, if no magistrate finds probable cause**: only without a warrant and only with a limit; stops at the finding or
  the release, not at a magistrate who only saw the person (D19). In Texas it counts from the medical release where there is
  one, and waits while the person is at the hospital without one, until a magistrate has seen them (D20;
  `StateProfile.ReleaseCountsFromMedicalRelease`). The magistrate's clock does not wait.
- **At the limit is in time, a second after is past.** "Due" starts the agency's warning hours before it (24 before the
  magistrate's limit, 6 before a release limit). Hours are elapsed hours, so a change to or from daylight saving time adds
  or takes none.
- **An arrest whose time of day is not known** counts from the start of its day and says so (`fromDayStart`): the hours shown
  are the most it can have been, so a screen says "up to". A release limit that counts from a medical release does not say so.
  (The packet said "at least", which is wrong.)
- **Known limit:** the 72-hour postponement a magistrate may grant (17.033(c)) is not recorded, so such a person shows as past
  the release limit.

**The settings** (area "Arrests"): hours to see a magistrate (48 in Texas), hours to release without probable cause for a
misdemeanor (24) and a felony (48), the two warnings, and the types made on a warrant. Client settings say whether any limit is
set (`arrestLimitsSet`) and whether the magistrate's is (`arrestMagistrateLimitSet`), for PR 4 to offer the two filters.

**The list.** `magistrateDue` (not seen, within the warning hours or past) and `pastCustodyLimit` (past the magistrate's or a release
limit) on `GET /arrests` and the export. Like `trackingMissing` they are not asked of deleted arrests, and they leave out
what the reader may not see.

**Arrest types and NIBRS (D18).** The default map gained `WarrantOtherAgency=T; TurnedSelfIn=T`, so each default type has a code. The map
is read for an agency that has set none, and its two new entries name values that no agency had by default. The demo's
"Probable cause" arrests are "On view" on a fresh database.

**Prints.** The arrest report prints what is recorded, without the clocks, and withholds the country under a pseudonym; a
protected victim's name in the hospital's or the magistrate's text is replaced as in any typed text. As the court order
return package holds the whole report, it holds the whole record. The table is in the court order catalog as part of the
arrest, and its two typed texts are among those the free-text review reads. A release copy has none of it.

### PR 4: the custody and arrest type screens

**The section.** `ArrestCustody.tsx` is on the arrest after "Booking and tracking numbers" and built as it is: its own Edit and
Save, offered to `arrest.write` on any arrest that is not archived, without Modify and while the arrest is being edited.
`custodyForm.ts` holds what is typed. The questions come from the read (`answers[].fields`, `alwaysAsked`), and the country and
the two consulate times are asked only for a foreign national.

- What a changed answer would clear is named beside the answer before the save. It stays typed until then, so changing the
  answer back loses nothing.
- The magistrate's time and the finding of probable cause stand side by side. With the first and not the second, a button gives
  the finding the magistrate's time, and a line says that the release limit still runs where there is one (D19).
- A refusal goes to its field by its code. A stale save keeps what was typed, read only, until "Show the newest record".
- An agency that has named no jail is told where to (the Booking Facility picklist, which has no defaults).

**The clocks.** `custodyClocks.ts` puts each in a sentence, with "Due soon" or "Past the limit" before it and the law under it. A
limit met in time is gone, and one met late stays as a plain line. Where the state has no limit on file there are only the hours
since the arrest: no due time, color or law.

- **The page counts on with its own clock and does not read the record again when a limit passes** (the packet said it would). A
  timer that called the API would keep an idle session alive, which the front end's rules forbid. What the server said is never
  taken back by a computer whose clock is slow, and coming back to the page reads the record again.

**The list.** "Magistrate due" is offered where the agency has that limit and "Held past a limit" where it has any, and the
export takes both. In a state with neither, a saved address that filters by one still filters and can be cleared.

**A new arrest** asks where the person went, and the jail or the hospital or agency (`custodyAnswers`, which tests on both
sides hold to the server's list through `custodyAnswers.json`; CI skips the server's on a PR that changes only `web/`). It is saved by itself after the arrest is created, whether or not the type and charges could be. If it could not
be saved, the arrest opens with the custody form filled in and the reason. The rest is recorded on the arrest.

**A new filing** starts "Custody now" as "In custody" while the record says the agency holds the person. When it says they were
released or never held, the question is left to be answered with what the record says beside it, since the record does not tell
bond from at large. It follows the arrest chosen until the user answers it. A draft and a refile keep what they say.

**Arrest types.** The field's help says what each of the agency's types is (`arrestTypes.ts`), for those that keep a standard code. A
type the agency made, or kept from before ("Custodial"), is not described. An agency gets the default types it lacks
with a button on the list ([after PR 4](#after-pr-4-the-default-arrest-types-an-agency-lacks)).

**The demo.** Every arrest has a custody record, with times counted from the seeding (`DemoDataset.Custody.cs`). The robbery's clocks
run. The burglary's were met: he is in jail, and a magistrate saw him the next morning. The juvenile's arrest shows a passed limit. The history covers the other answers, all released. Its
shoplifting and disorderly conduct arrests are now "Summons or citation", and a person no jail took has no booking number.

### After PR 4: the default arrest types an agency lacks

An agency gets a list's defaults when it first reads the list, so one that began before December 2026 has neither "Warrant from
another agency" nor "Turned self in". Its Arrest Type list (`/app/admin/picklists/ArrestType`) now names the default types it does
not have, with their codes, and "Add these items" adds them after its own.

- **What is missing** is worked out in one place (`Picklists/MissingPicklistDefaults.cs`), for the read
  (`missingDefaults` on `GET /admin/picklists`) and the change (`POST /admin/picklists/{type}/missing-defaults`, `admin.picklists`). A type
  is held when any item of the agency's has its code, switched off or not and in any letter case, so nothing is switched back on, renamed or
  doubled. Two types that mean the same under different codes ("Probable cause" and "On view") are the agency's to tell apart: the page says so.
- **Adding any item to the list still adds every missing default first**, as it does for every list (`CreatePicklistItemHandler`), and the
  page says so. That seeding compares codes with their case, so an agency with its own `ONVIEW` gets `OnView` beside it that way.
- **A region's list** (3.11 PR 12) is not added to: a locked one refuses with `picklist.region-locked`, and one the region publishes unlocked,
  or gave the agency before it stopped, has nothing missing, since what the region left out does not come back. An agency may still add an item of its own.
- **Only the arrest types.** Their defaults changed in PR 3 and agencies already running were not given the new ones. Another list needs one entry in
  `MissingPicklistDefaults.Lists`; one whose defaults follow the agency's state needs that state too.
- **The two settings that name arrest types** (`NibrsArrestTypeMap`, `ArrestWarrantTypes`) know the new codes by default. An agency that has
  changed either adds the codes itself, which the page says; nothing checks it.
