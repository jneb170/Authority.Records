# Class C traffic and common offenses in the charge catalog

Post-MVP queue item 8 (`/channel_private/post-mvp-queue.md` in project memory): the Patrol review's finding 11. A
traffic stop is the most frequent patrol contact, yet "speeding" and the Transportation Code sections for speeding and
no insurance found nothing in the charge picker: the DPS offense code list (version 20) codes no Class C offense, only
43 generic codes by subject, and the Texas seed (`Documents/charges.tx.json`) had a few Class C rows, none citing a
statute. One PR.

## Decisions

Made by the builder on 20 December 2026, following the owner's earlier rulings for Class C rows (#210, and the
detained driver's refusal on 2026-11-26); the owner can change them:

1. **Agency-defined rows in the Texas seed, without a DPS code.** As for the two Failure to Identify refusal rows, a
   row without a code is preferred to the generic DPS code for its subject (`54999999 TRAFFIC OFFENSE CLASS C`,
   `13999999 ASSAULT CLASS C` and so on), which the Texas UCR table leaves to the agency.
2. **Base grade.** Each row is the statute's base grade. Fine-only offenses outside the Penal Code are Class C under
   PC 12.41(3). Grades raised by facts shown at trial (earlier convictions, an injury) are on the DPS list.
3. **Citation eligible**, under CCP 14.06(b), every row but public intoxication, which that article excludes.
4. **Statute codes as the DPS list writes them**: PC, HSC, ABC, and TRC for the Transportation Code (the list's TC is
   the Tax Code). The section is the one that states the conduct, or the grade where the grade is what tells two rows
   apart (theft and criminal mischief under $100).
5. **Traffic rows carry no NIBRS code**, as the seed's existing traffic rows do: the UCR Program does not collect
   traffic offenses other than DUI, hit and run of a person and vehicular manslaughter.
6. **School zone and work zone speeding are rows of their own** citing TRC 545.351, the offense: no statute sets a
   school zone fine, and TRC 542.404 doubles the fines in a work zone with workers present. Separate rows let a court's
   fine schedule and the agency's counts tell them apart.

## As built

- `Documents/charges.tx.json` gains 22 rows: 18 traffic rows (speeding, speeding in a school zone, speeding in a
  construction or maintenance work zone with workers present, failure to control speed, ran red light, ran stop sign,
  failure to yield turning left, failure to drive in a single lane, unsafe lane change, following too closely, failure
  to signal, expired registration, failure to display a driver's license, driving while license invalid, two seat belt
  rows, child passenger safety seat, and texting while driving with `effectiveFrom` 2017-09-01), and assault by threat
  (PC 22.01(a)(2), NIBRS 13C), assault by contact (PC 22.01(a)(3), 13B), criminal mischief under $100
  (PC 28.03(b)(1)(A), 290) and consumption of alcohol by a minor (ABC 106.04, 90G).
- The nine Class C rows already in the seed now cite their statutes: Bad Checks (PC 32.41), Public Intoxication
  (PC 49.02), Disorderly Conduct (PC 42.01), Theft Under $100 (PC 31.03(e)(1)), Possession of Drug Paraphernalia
  (HSC 481.125(a)), Minor in Possession of Alcohol (ABC 106.05), Open Container (PC 49.031), Driving Without License
  (TRC 521.021) and No Insurance (FMFR) (TRC 601.191). Their names and NIBRS codes are unchanged, so a re-seed matches
  them and updates them in place (`SeedChargesHandler`); records linked to them keep their links.
- Every Class C row of the seed now cites a statute, so a statute search ("TRC 545.351", "545.351") finds them, the
  picker lists them with the rows that cite one, and a citation whose own section is blank prints theirs
  (`CitationChargeStatutes`).
- The demo's stop sign citation (Morales) carries Ran Stop Sign beside driving without a license and no insurance.
  The demo seeds charges once per database, so the live demo has the rows after its next nightly reset.
- Where each statute was read is in the seed file's comments and, with a tag per rule, in the `texas-arrest-to-court`
  skill (`references/statutes-and-deadlines.md`, "Class C traffic and common offenses"). The official text was read
  for most; eight sections in long chapters (TRC 502.407, 502.471, 521.457, 521.461, 545.412, 545.413, 545.4251 and
  HSC 481.125) came from a copy of the code, because the session could not reach the statute site's whole chapter.
- Tests: `Infrastructure.IntegrationTests/Charges/ClassCChargeSeedTests.cs`.

## Not in this PR

- Patrol shorthand ("TC 545.351", "FTMSL", "DWLI") and ranking: post-MVP item 11.
- A fine-only attribute apart from the level, and the agency's cite-and-release list for the Class A and B offenses
  CCP 14.06(c) allows (`texas-arrest-to-court`, `authority-records-mapping.md`).
- Statutes on the seed's Class A and B generic rows, which have DPS rows of their own.
