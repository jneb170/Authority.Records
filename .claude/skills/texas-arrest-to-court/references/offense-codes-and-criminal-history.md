# DPS offense codes and criminal history reporting

Tags: **V** = verified: read in the current text on the official statute site or the DPS
site on 2026-11-22. **SC** = search-confirmed in late 2026 from the named source, exact
wording not read. **R** = recalled, unconfirmed.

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
mapping state statutes to NIBRS, updated alongside the offense code list (V: the "Texas UCR
Offense Code Table" on the DPS NIBRS Technical Documentation page. It was updated 5/4/2026 for
Version 20 and has one row per DPS code; a copy is in `Documents/dps/`, and its README describes
the cell values `999`, `LAD` and `LOTR`).

## The DPS offense code list

| Fact | Tag |
|---|---|
| DPS Crime Records publishes the offense codes on its "Appendix K - Offense Codes" page as a spreadsheet and as PDFs in alphabetical, code and statute order, with a statute abbreviations file | V (DPS page) |
| Each code is eight digits: the first four are the NCIC classification of the offense and the last four are the Texas-specific identifier. Codes exist for offenses at Class B and above that are not fine only | V (DPS page, citing CCP art. 66.052(a)) |
| Each code is tied to the specific Texas statute and citation where the level and degree are stated | V (DPS page) |
| The Version 20 spreadsheet (`v20offensecodes.xls`, Excel 97-2003) has three sheets with the same 2,704 rows in code, alphabetical and statute order; columns Code, Literal, Citation, Statute, L/D. L/D values: FX, F1, F2, F3, FS, F*, MA, MB, MC, M*. The 43 generic Class C codes (statute `X`, citation `CLASS C`) are included in it. No effective date and no NIBRS code per row | V (file read 2026-11-22; copy in `Documents/dps/`) |
| The 43 generic codes are the list's only `MC` rows, so no Class C offense has a code of its own. A Class C statute is either an agency-defined row without a DPS code or reported under the generic code for its subject, which the Texas UCR Offense Code Table marks `LAD`, a local agency decision | V (UCR table, which has the same rows, read 2026-11-26) |
| PC 38.02, Failure to Identify, has four codes: 48990015 FAIL TO IDENTIFY GIVING FALSE/FICTITIOUS INFO, 38.02(c)(2), MB; 48990008 FAIL TO ID FUGITIVE FRM JUSTICE REFUSE TO GIVE, 38.02(d)(1), MB; 48990009 FAIL TO ID FUGITIVE INTENT GIVE FALSE INFO, 38.02(d)(2), MA; 48990031 FAIL ID INTENT REFUSE GIVE ACCURTE ID INFO IAT, 38.02(d-1), MB. None for the Class C grades, (a) and (b-1); the generic choice is 48999999 OBSTRUCT POLICE CLASS C. The UCR table maps 48990008 and 48990031 to 90Z, and 48990015 and 48990009 to "26A, 26C". The seed's three Failure to Identify rows (Class B, and the Class C refusals under (a) and (b-1)) all stay 90Z: the owner decided in #196 that 26A and 26C are fraud codes and need something of value obtained | V (UCR table and Version 20 list read 2026-11-26). Statute text in `statutes-and-deadlines.md` |
| The list is reissued after every legislative session. Version 20 is effective 9/1/2025 (files dated 12/04/2025); Version 19 was effective 9/1/2023. A workbook lists the changes in each version | V (DPS page). Check for a newer version; most new laws take effect September 1 of odd-numbered years |
| Class C charges on adults can be reported using generic "MC" offense codes, published as a separate spreadsheet. DPS also lists offenses for which the victim's age must be reported (CCP art. 66.102(h)) | V (DPS page) |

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
| NIBRS offense code | From the Texas UCR Offense Code Table (one or several candidate codes, `999` not reportable, `LAD` agency decision); see `nibrs-ucr-reporting` |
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
| Chapter 66 establishes the criminal justice information system, which covers each arrest for a felony or a misdemeanor other than a fine-only misdemeanor | V (CCP art. 66.053). That the tracking number and suffix link a charge from arrest to adjudication is SC (DPS guide) |
| The arresting agency prepares a uniform incident fingerprint card and starts the reporting process for each offender charged with a felony, a misdemeanor for which confinement may be imposed, or a fine-only misdemeanor involving family violence | V (CCP art. 66.252(b)) |
| The card is serially numbered with an incident number, has space for each charge, travels with the offender through the process, and can be replaced by electronic submission | V (CCP art. 66.251(b), (c)) |
| Arrests are reported one of two ways: a Livescan device, or on paper with form CR-43 (CR-43J for juveniles) and a fingerprint card | SC (DPS reporting deck) |
| An arrest is reported to DPS not later than the seventh day after the arrest. Other required information is reported promptly and not later than the 30th day after the reporting agency receives it. The court clerk reports the disposition | V (CCP art. 66.252(c), (d), (e)). One DPS form for clerks showed 5 days after a disposition is final: SC, seen once |
| The arresting agency passes the tracking number and suffix to the prosecutor, who passes them to the court. A disposition that cannot be matched by those numbers goes to a holding file awaiting the arrest report | SC (DPS CCH guide) |
| DPS monitors each county's reporting completeness | SC (art. 66.353 named in DPS material; DPS publishes compliance reports) |
| Before a county receives state or federal criminal justice grant money, the granting agency must certify the county is providing its criminal history records to DPS | V (CCP art. 66.402). A specific completeness percentage is R |
| Each person in the file has a state identification number (SID), eight digits padded on the left with zeros, issued on the first reported arrest and established by fingerprints | V 2026-12-22 (DPS CCH Data Dictionary 1.8; Adult Training Manual) |
| Electronic disposition reporting has its own DPS specification (CR-50B and related forms) | SC (DPS forms listing) |

## TRN and TRS

| Fact | Tag |
|---|---|
| The TRN (Tracking Incident Number) is assigned at the time of arrest, pre-printed on form CR-43 or assigned by DPS for electronic (Livescan) reporting, and identifies one arrest event of one person | V 2026-12-22 (DPS Adult Training Manual, 07/2024) |
| It is ten characters: nine digits and a check digit, 0 to 9 or X. The digits are weighted 10 down to 2 and added; that sum plus the check digit (X is ten) divides by 11. A juvenile's, on CR-43J, is the same | V 2026-12-22 (DPS CCH Data Dictionary 1.8; "TRN Generation"; Juvenile Training Manual, 12/2023) |
| The TRS (Tracking Incident Suffix) is a letter and three digits, 001 to 999. An arrest's charges are A001, A002 and on, the greatest penalty first; it tracks "multiple charges and/or counts per arrest" | V 2026-12-22 (DPS CCH Data Dictionary 1.8; Adult Training Manual) |
| Charges a county or district attorney adds later take the C and D series | V 2026-12-22 (DPS CCH Data Dictionary 1.8) |
| Whether several counts of one charge are reported with one TRS each or one for all | Not found; the manual shows one per charge |

Design:

- The TRN is on the arrest and the TRS on each arrest charge (built 2026-12-22:
  `Documents/specs/arrest-to-court.md`). Both are assigned by the Livescan device or printed
  on the form, not invented by the RMS. They are typed, with the format and the check digit
  above enforced for a Texas agency (`ArrestTrackingRules`). Still to come: an import path when
  a Livescan interface exists (`rms-interfaces`).
- The pair TRN plus TRS is the key the prosecutor and court need. Print both on the
  arrest report and the filing packet cover sheet.
- An arrest can be finalised without them only with a recorded reason (person released
  before booking, cited and released, juvenile handled without referral), and a queue
  should list reportable arrests that still lack them.

## What is and is not reported

| Fact | Tag |
|---|---|
| Reportable: felonies and any misdemeanor for which confinement may be imposed (in practice Class A and B) | V (CCP art. 66.252(b)) |
| Fine-only misdemeanors are not reportable, except one involving family violence | V (CCP art. 66.053, 66.252(b)(3)) |
| Not reportable by law enforcement as new arrests: probation violations, parole violations, bond forfeitures | SC (DPS reporting deck) |
| Juvenile referrals are reported to the Juvenile Justice Information System under Family Code Chapter 58, on separate forms and timelines | SC that the juvenile process is separate (DPS decks); details R |
| DPS may not collect referrals of Class C charges against juveniles | V (DPS page, citing Family Code 51.03 and 58.104(a)) |

## Design consequences

1. **Replace the generic charge seed** (done 2026-11-22: DPS Version 20 is imported beside the generic rows; see `Documents/dps/README.md`). `Documents/charges.tx.json` (the Texas demo seed) is organised by UCR
   category and mostly has no statute, degree or DPS code; the two fraud rows added for issue #210 carry
   all three, and the generic "Fraud" row is retired. The two Class C Failure to Identify rows, for refusal
   after arrest (PC 38.02(a), also #210) and for a detained driver's refusal (PC 38.02(b-1)), have a
   statute and level but no DPS code, because the list has none for either. See `authority-records-mapping.md`.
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
