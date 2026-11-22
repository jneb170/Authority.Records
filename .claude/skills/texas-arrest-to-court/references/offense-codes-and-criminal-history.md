# DPS offense codes and criminal history reporting

Tags: **SC** = search-confirmed in late 2026 from the named source, exact wording not
read. **R** = recalled, unconfirmed. Verify before relying on any statement.

## Contents

- [Two state reporting streams](#two-state-reporting-streams)
- [The DPS offense code list](#the-dps-offense-code-list)
- [What a charge catalog row needs](#what-a-charge-catalog-row-needs)
- [Criminal history reporting](#criminal-history-reporting)
- [TRN and TRS](#trn-and-trs)
- [What is and is not reported](#what-is-and-is-not-reported)
- [Design consequences](#design-consequences)

## Two state reporting streams

An arrest feeds two different Texas DPS systems. They are easy to confuse and have
different codes, units and purposes.

| | Crime statistics (NIBRS) | Criminal history (CCH) |
|---|---|---|
| Purpose | Counting crime | A person's record: arrests, charges, outcomes |
| Unit | Incident and offense | Person, arrest and charge |
| Identified by | Agency ORI and incident number | Fingerprints, state ID number, tracking number |
| Code set | NIBRS offense codes (three characters, such as 13A) | DPS offense codes (eight digits) |
| Who reports | The law enforcement agency | Arresting agency, then prosecutor, then court clerk |
| Skill | `nibrs-ucr-reporting` | This file |

A charge catalog row needs both codes. DPS publishes a Texas UCR offense code table
mapping state statutes to NIBRS, updated alongside the offense code list (SC, DPS NIBRS
technical documentation page).

## The DPS offense code list

| Fact | Tag |
|---|---|
| DPS Crime Records publishes the list of offense codes used for criminal history reporting, on its website, as spreadsheet and PDF files in alphabetical, code and statute order | SC (DPS offense codes page) |
| Each code is eight digits: the first four are the NCIC classification of the offense and the last four are a Texas-specific identifier | SC (same) |
| Each code is tied to the specific Texas statute and citation where the level and degree are stated | SC (same) |
| The list is versioned and reissued after every legislative session. Version 20 was effective September 1, 2025; Version 19, September 1, 2023. DPS also posts a workbook of changes between versions | SC (same). Check for a newer version; regular sessions are in odd-numbered years, with most laws effective September 1 |
| Class C offenses are reported, where reportable, with generic "MC" offense codes; a table of them is in the DPS adult training manual | SC (DPS training manual and reporting material) |

Implications:

- The list is the authoritative seed for an arrest charge catalog in Texas. Import the
  DPS file; do not type charges by hand or generate them.
- Codes are added, retired and re-levelled each version. An arrest must keep the code and
  literal that were valid on the offense date. Keep catalog rows versioned with effective
  dates and never edit a row in place.
- The offense date, not the arrest date, decides which version of a statute applies.
- Municipal ordinance violations and many traffic offenses are not in the DPS list. The
  catalog needs a source attribute (Penal Code, Transportation Code, Health and Safety
  Code, Alcoholic Beverage Code, city ordinance and so on) and must allow agency-defined
  rows for ordinances.

## What a charge catalog row needs

| Attribute | Notes |
|---|---|
| Offense literal | The DPS text, kept exactly |
| Statute source and citation | Code and section, such as Penal Code 30.02(c)(2) |
| Level and degree | Class C, B, A; state jail; third, second, first degree; capital; unclassified |
| DPS offense code | Eight digits, where one exists |
| NIBRS offense code | From the DPS UCR mapping table; see `nibrs-ucr-reporting` |
| Fine-only | Decides citation eligibility and court |
| Reportable to criminal history | Derived from level, with the Class C exceptions |
| Effective from and to; DPS list version | Versioning |
| Agency-defined | True for ordinances and local rows |
| Active | For hiding from pickers without breaking history |

The charge on an arrest then adds instance facts: offense date, counts, family violence
flag, attempt or conspiracy, warrant reference, tracking suffix, and later the
prosecutor's and court's actions.

## Criminal history reporting

Governed by CCP Chapter 66 (formerly Chapter 60) and DPS Crime Records procedures.

| Fact | Tag |
|---|---|
| Chapter 66 sets the requirements for adult reporting to the state Computerized Criminal History system and creates the tracking number and suffix that link a charge from arrest to adjudication | SC (DPS CCH brief guide; DPS training decks) |
| The arresting agency starts the process: it prepares the uniform incident fingerprint card, or uses an electronic method DPS has approved, for each offender charged | SC (statute mirror excerpt of art. 66.252 and 66.251). The excerpt showed felonies explicitly; the misdemeanor wording was cut off |
| The card is serially numbered with an incident number | SC (art. 66.251 excerpt) |
| Arrests are reported one of two ways: a Livescan device, or on paper with form CR-43 (CR-43J for juveniles) and a fingerprint card | SC (DPS reporting deck) |
| Timeline for adults: arresting agency reports to DPS within 7 days of arrest; the prosecutor reports its action within 30 days of the decision; the court reports the disposition within 30 days. One DPS form for clerks shows 5 days to report after a disposition is final | SC (DPS decks from 2020 and 2024 agree on 7 and 30; the 5-day figure was seen once without its footnote). Statute text not read |
| The arresting agency passes the tracking number and suffix to the prosecutor, who passes them to the court. A disposition that cannot be matched by those numbers goes to a holding file awaiting the arrest report | SC (DPS CCH guide) |
| DPS monitors each county's reporting completeness | SC (art. 66.353 named in DPS material; DPS publishes compliance reports) |
| Counties must reach a set percentage of dispositions reported to stay eligible for certain state grants | R |
| Each person in the file has a state identification number (SID) established by fingerprints | R |
| Electronic disposition reporting has its own DPS specification (CR-50B and related forms) | SC (DPS forms listing) |

## TRN and TRS

| Fact | Tag |
|---|---|
| The incident tracking number (TRN) is assigned at arrest and identifies one arrest event of one person | SC (DPS guide) |
| The tracking number suffix (TRS) distinguishes each charge within that arrest. DPS material shows values such as A001 for the first charge and A002 for the next | SC (DPS decks) |
| The TRN is ten digits for adults | SC (DPS adult deck). A juvenile-focused deck described a different length; check the current forms |
| Additional charges added later by the prosecutor use other suffix series | R |

Design:

- Store the TRN on the arrest and the TRS on each arrest charge. Both are assigned by the
  Livescan device or printed on the form, not invented by the RMS. Provide typed entry
  with format validation taken from the current DPS specification, and an import path
  when a Livescan interface exists (`rms-interfaces`).
- The pair TRN plus TRS is the key the prosecutor and court need. Print both on the
  arrest report and the filing packet cover sheet.
- An arrest can be finalised without them only with a recorded reason (person released
  before booking, cited and released, juvenile handled without referral), and a queue
  should list reportable arrests that still lack them.

## What is and is not reported

| Fact | Tag |
|---|---|
| Reportable: arrests for felonies and for Class A and Class B misdemeanors | R |
| Class C misdemeanors are generally not reportable; Class C family violence assault is | SC for the exception (DPS has a Class C domestic violence reporting deck and MC codes); R for the general rule |
| Not reportable by law enforcement as new arrests: probation violations, parole violations, bond forfeitures | SC (DPS reporting deck) |
| Juvenile referrals are reported to the Juvenile Justice Information System under Family Code Chapter 58, on separate forms and timelines | SC that the juvenile process is separate (DPS decks); details R |
| DPS may not collect referrals of Class C charges against juveniles | SC (DPS material citing Family Code 51.03 and 58.104(a)) |

## Design consequences

1. **Replace the generic charge seed.** `Documents/charges.json` is organised by UCR
   category with no statute, degree or DPS code; see `authority-records-mapping.md`.
2. **Reportability is derived, then confirmable.** Compute it from the catalog row and
   the family violence flag; let records staff override with a reason.
3. **A "criminal history reporting" queue** for records staff: reportable arrests without
   TRN and TRS, arrests older than the agency's threshold with no confirmation of
   submission, and charges changed after submission.
4. **Do not store criminal history responses** from the state in the RMS as ordinary
   attachments. Returned rap sheets are criminal history record information with
   dissemination rules; see `ncic-cjis`.
5. **The agency's part ends at the arrest segment.** Prosecutor and court segments are
   theirs. The RMS helps by handing over clean identifiers, not by reporting dispositions.
6. **Corrections go to DPS as well.** A changed charge, a voided arrest or a wrong
   identity after submission needs a correction through the DPS process; record that it
   was sent.
