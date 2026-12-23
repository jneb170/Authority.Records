# Arrest to court: tracking numbers, charge counts, the custody section and arrest types

Post-MVP queue item 5. It answers three review findings of 19 December 2026: H4 of the Records Administrator review
(an arrest carries no TRN, TRS, booking number or SID, and a charge on it is a bare link), P8 of the Patrol review (no
custody section) and P9 (the arrest types mix ideas). Not a roadmap core item, so the core figures do not change.

Items 6 (juvenile custody) and 12 (probable cause affidavit) build on this one, and the interface engine's PR 20
(1G.4, criminal history) reads the TRN and TRS built here.

## Progress

- [x] **PR 1: charges and tracking numbers, on the server.** Counts, order, offense date and family violence on each
      charge; the same charge on more than one line; booking number, TRN, SID and a TRS per charge, entered after the
      report too; the arrest print and the filing packet. One additive migration. Opus `xhigh`, 3 rounds.
- [x] **PR 2: the screens for PR 1.** Each charge's counts, order, offense date and family violence on the arrest and
      the new-arrest form; the "Booking and tracking numbers" section; "tracking number missing", by a setting of days;
      finding an arrest by its numbers; the filing form's counts; the demo's numbers. Opus `high`, 2 rounds.
- [ ] **PR 3: the custody section and the arrest types, on the server.** Packet
      [arrest-to-court-pr3.md](../build-packets/arrest-to-court-pr3.md). Opus `xhigh`, 3 rounds.
- [ ] **PR 4: the custody and arrest type screens.** Packet
      [arrest-to-court-pr4.md](../build-packets/arrest-to-court-pr4.md). Opus `high`, 2 rounds.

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

## Design

Later PRs' design is in their packets. PR 1's is what was built, below.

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
