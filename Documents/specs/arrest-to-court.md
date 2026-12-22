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
- [ ] **PR 2: the screens for PR 1**, "tracking number missing", finding an arrest by its numbers, the demo's
      numbers. Packet [arrest-to-court-pr2.md](../build-packets/arrest-to-court-pr2.md). Opus `high`, 2 rounds.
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
| D10 | **The filing packet carries the numbers to the prosecutor**: booking number, TRN and SID on the cover, the TRS and offense dates with each charge. The filing form's charges start from the arrest's counts. A packet already sent keeps the copy that was sent |

## Design

Later PRs' design is in their packets. PR 1's is what was built, below.

## As built

### PR 1: charges and tracking numbers
