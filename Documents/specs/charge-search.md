# Finding a charge by what officers type

Post-MVP queue item 11 (`/channel_private/post-mvp-queue.md` in project memory). Every record that names a charge
(an offense on a report, an arrest's charge line, a citation, a filing, a warrant, a stop, a report filter) uses one
picker over one search. That search knew a statute's letters and a name's text and nothing else: BMV, UUMV, POM, FV,
DWLI, FSRA, "shoplift", "resisting arrest" and "speeding" found nothing, "PI" listed kidnapping first, "PC 31.03" also
listed 31.035, and "theft" started with burglary. One PR. Not in it: loading charges, bond or fines.

The owner answered every question on 24 December 2026: [rulings](../rulings/charge-search.md). The catalog and its
Class C rows are described in [class-c-charges](class-c-charges.md).

## Decisions

1. **Shorthand.** A supplied list per state, in code, reached through `StateProfile.ChargeSearch`; Texas has one, every
   other state none. An entry is the typed words and what they find: state offense codes, statute codes with a section,
   or both. The agency adds its own or switches a supplied one off; an agency's entry with the same words replaces the
   supplied one. Matching ignores case, dots and spaces at the ends, on the whole term, or on its first word when a
   later word narrows the result ("BMV rail"). Shorthand adds rows: the ordinary matches follow, none is hidden.
2. **A statute is matched on the section, not on its letters.** "PC 31.03", "31.03", "31.03(e)" and "Sec. 31.03" match
   a citation equal to it or followed by "(": never 31.035. Spaces do not count, in the search or in the citation (the
   DPS list writes "42.06 (b)" on some rows). If nothing matches, the earlier prefix search answers, so
   "PC 31.0" still works. In Texas "TC 545.351" is tried as the Transportation Code (the DPS list writes TRC; its TC is
   the Tax Code) when no Tax Code row matches, and 545.352 (what speed is evidence of speeding) leads to the 545.351
   rows. Both are in the Texas list, not in the handler.
3. **Order**, for pickers only: an exact statute or state code; shorthand; every word found at the start of a word of
   the name; the rest. Within a step: the agency's order (decision 4), then rows that cite a statute before those that
   cite none (with `NoStatuteReserve` kept), then name. A name ending in "IAT" (300 rows of the DPS list; what the
   letters stand for is not verified) goes after the others of the same use.
4. **The agency's order** has three parts, so a new agency has a good list on its first day and the list then keeps
   following its work:
   - **Its own use, once there is enough of it:** a charge named on at least 10 of its records in the last 12 months,
     compared in doubling steps (10, 20, 40, 80 and so on), the higher step first. Fewer than 10 count as none: a few
     early arrests do not reshuffle the list, and the order never tells that one rare, perhaps sealed, case exists.
   - **Then the charges the agency moved up**, in its order, on the Charges screen. Nothing asks for it.
   - **Then the supplied starting order:** the Texas list's common codes (the value ladders and the first row of each
     shorthand): a judgment of what patrol charges most, not a statistic. Outside Texas there is none.

   It moves gradually and never between two searches: the 12 months are whole days ending yesterday in the agency's
   time zone, worked out once per agency per day and kept in memory until its next day, so officers see the same order
   all day. A restart or a second instance works it out afresh; nothing is stored. Charges on one step never swap on
   their numbers. Use is counted from the agency's own incident, arrest and citation charge links, by state code, else
   by statute and name, never by row id (a new state list closes rows and adds others), and dated by the record's own
   date (arrested, issued, occurred), never by the moment of saving: an import of old records must not make ten years
   of charges look like this year's. The numbers are never returned. A record that is restricted in any way (juvenile,
   sensitive, sealed, internal, held for a court order, nondisclosed) is not counted, for anybody: with nine records a
   reader can count and a tenth they cannot see, a charge that moved up would tell them of the tenth.
5. **A value.** "theft 450", "shoplift $450" or "crim mischief 1,200": the words are searched without the number, and
   the row for that value comes first, marked "For a value of $450, by value alone" (both sections grade some cases
   without regard to value, and PC 31.03(f) raises a grade). A suggestion: nothing is chosen, and the officer's choice
   is not compared with it. Without a number the common ladder rows come first and the picker says "Add the value to
   see its grade, for example: theft 450.", unless one grade alone is offered, as on a citation. The amount is not stored. "Theft under 750" (or below, less than, <) puts the
   grade that ends there first, with no value marked. A number without a dollar sign that is the section or the state
   code of a row found ("theft 31.03") is that, not a value. Where no charge offered is for the value (a citation's
   picker offers Class C alone, and the value is $450; or the grade's own row is switched off), the charges of the other
   grades stay listed, each marked "Not for a value of $450": every charge can be found, and none is taken for the
   value's. An agency's own row, without a state code, is a grade's when it cites the paragraph that sets it (PC
   31.03(e)(2)(A)).
6. **A readable name** for the common rows ("Burglary of a vehicle" above BURGLARY OF VEHICLES), from the supplied
   list, as `readableName` on the search answer. The state's literal stays on the row, on prints, in filings and in
   state reports.
7. The admin catalog's order and search (`StatuteFirst` false) stay as they were.
8. **Ranking runs in memory** in a pure class over a light projection (id, name, codes, citation, level); an agency's
   catalog is under 3,000 rows. Then the first `MaxResults` rows are read whole. No new query per typed word.

**Must hold.** The state, active, citation-eligible and offense-date filters run first and unchanged: shorthand never
offers a row `ChargeAvailability` would refuse. `NibrsCandidateCodes` and the NIBRS mapping are not read for the order:
the order must not steer a state report. A term is literal text. No count, date or record leaves the handler.

**State.** Outside Texas the supplied list, the ladders and the TC rule are empty, and no DPS or Texas word is shown.
An agency's own list works in any state; a state code as a find is refused where the state has no offense code list.

## The Texas list

`TexasChargeSearch.Profile` (`Modules.Records.Domain/Common/ChargeShorthands.cs`). Section titles were read on the
official text (tcss.legis.texas.gov, 24 December 2026) and the rows on the DPS list, version 20. **The abbreviations
are common usage, not verified against any source**, so each is easy to switch off.

BMV, BOH, BOB, UUMV and UUV, CT and "criminal trespass", theft and shoplift (the PC 31.03 ladder), criminal mischief
and graffiti (the PC 28.03 ladder, and 28.08), POM, PCS, POP and paraphernalia, PI, DWI with "DWI 2nd" and "DWI 3rd",
FV, AFV and "family violence", resisting, evading, FTI, UCW, UPF, VPO and "protective order", "911", DWLI, speeding,
FSRA, FSGI, "hit and run" (as FSGI, then TRC 550.021, for one with an injury), MIP. "DWI" lists the later offenses
after the first, and "DWI 2" and "DWI 3" work as "DWI 2nd" and "DWI 3rd" do. The names for marijuana follow Health and
Safety Code 481.121(b)(1) and (2): exactly two ounces is the lower grade. `ChargeRankingTests` runs every one against the real DPS list and the Texas seed
together and fails when a code or section here finds nothing.

**Ladders** (PC 31.03(e) and 28.03(b); the steps are the same): under $100 Class C, $100 Class B, $750 Class A,
$2,500 state jail, $30,000 third degree, $150,000 second degree, $300,000 or more first degree. The DPS list has no
row of its own for the Class C grade. Where the agency has none either, a value under $100 puts the list's general row
first (THEFT CLASS C, or DAMAGE PROPERTY CLASS C), not the Class B row. "Criminal mischief" finds that general row too,
last: its name holds neither word. The paragraph that sets each grade by value was read on the official text on 27
December 2026, and `ChargeRankingTests` holds it to what the DPS list cites for the grade's code.

## As built

- **Table.** `ChargeSearchEntries` (`ChargeSearchEntry`, one records migration, no change to `Charges`): a shorthand
  (words, up to 60 characters; up to 10 finds; on or off) or a charge moved up (its state code, or its statute and
  name, never its row id; its place). Agency-scoped, hard-deleted, no person data (`CourtOrderStoreCatalog`:
  `NoPersonData`). At most 200 shorthand lines and 50 moved-up charges per agency.
- **Search.** `SearchChargesHandler.RankedAsync` (pickers) reads the light projection after the availability filters,
  and `ChargeRanking` orders it; `ChargeUse` counts the agency's use and `ChargeUseCache` (a singleton) keeps a day's
  steps per agency. The three reads of charge links lift the Visibility filter (listed in
  `RecordVisibilityCoverageTests`), so the order is the same for every reader and cannot tell one reader that a record
  is hidden from another; they leave out restricted records, and only steps of 10 or more records ever affect it.
- **The answer** gains `readableName`, `suggestedForValue`, `notForValue` and `gradedByValue` (`ChargeDto`, `GET /api/v1/charges`).
- **The agency's list.** `GET /api/v1/admin/charges/search` (permission `charge.read`, a reference read), and with
  `admin.charges`, audited as `Admin` naming the line: `POST …/search/shorthands`, `PUT …/search/shorthands/{id}`,
  `POST …/search/moved-up`, `PUT …/search/moved-up` (the order), `DELETE …/search/{id}`. A line or charge that is not
  the agency's is a 404. A supplied shorthand is switched off or replaced by a line of the agency's with the same
  words; removing that line puts the supplied one back. A line that only switches one off has no finds of its own, so
  switching it on again puts the supplied one back, with whatever a later release supplies.
- **Audit.** Each line added, changed, removed or moved, on the screen or by a configuration file, is a change row in
  the audit log with what it was and what it became (`ChargeSearchChangeRows`): the list itself keeps no history.
  Saving a line as it already is writes nothing. The same line added by two people at once is refused for the later, and
  so is a change of a line that somebody else changed at the same moment (a 409).
- **A charge moved up follows its own row.** Renaming an agency's charge, or giving it another statute or code, keeps it
  moved up (`MovedUpCharges.FollowAsync`, in the save of the charge), unless another row still is what the line names or
  the charge it became is moved up already. Two charges moved up at the same moment may share a place: the page and the
  pickers list them by place, then by key, until somebody puts them in order.
- **A find** is a state code or a statute code and a section that holds a digit ("PC 30.04", "22990011"); a charge's
  name is refused unless it holds a number ("theft under 750" reads as a code and a section, as an ordinance's "LG Ord.
  12-3" must). A line whose finds match no row of the catalog is silent in pickers and marked "Finds no charge" on the
  Charges screen.
- **Screens.** `ChargePicker` shows the readable name with the state's literal under it, the value suggestion's tag,
  and the value hint as the field's note; its props did not change. The Charges screen has a panel, "How officers find
  a charge" (`ChargeSearchPanel`, behind the "Shorthand and order" button): the charges moved up, with Up, Down and
  Take off, and the shorthand table with Change, Switch off, Remove and "Use the supplied one". Changing a line that is
  switched off leaves it off. Both are in the accessibility and layout crawl. Keyboard focus stays on the line worked on, or goes to the list's heading when it is gone.
- **The configuration file** (roadmap 1.26) carries the list as the section `chargeSearch`, exported and imported with
  `admin.charges`, by words and by state code or statute, never by row id. The section is taken whole: a line or a
  moved-up charge the file leaves out is removed (the preview lists it). Into a state without an offense code list, a
  state-code find and a switched-off supplied shorthand are skipped and said so. A build from before this section
  refuses a file that lists it.
- **Setup.** The new-agency page's list of what is left to add says the agency may add its own shorthand and move
  charges up, and that it need not.
- **Tests.** `ChargeRankingTests` (pure, against the DPS list and the seed), `ChargeSearchAgencyOrderTests` (use,
  steps, days, agencies, states, shorthand lines), `ChargeSearchTransferTests` (the file), `ChargeAdminApiTests`,
  `ChargePicker.test.tsx`, `ChargeSearchPanel.test.tsx`, `web/e2e/charges.spec.ts`.

### Builder's choices the owner can change

1. A name is ordered without regard to case; a word finds a row by its NIBRS code or level, as before, but never
   orders by it.
2. A whole-term shorthand is tried before a state code or statute: "911" is the shorthand, not a code search.
3. The value is the last word that is a number, or any word with a dollar sign. When no ladder row is among the
   results ("burglary 30"), the number is searched as text, as before.
4. An incident's use is dated by when it occurred, else when it was reported.
5. The limits: 200 shorthand lines, 50 moved-up charges, 10 finds a line, 60 characters of words.
6. No restricted record is counted in the agency's use. An agency whose juvenile arrests are most of its arrests for a
   charge sees that charge lower than its real use.

## Not in this PR

- **Loading the seed's Class C rows for a real agency.** Only the demo loads `Documents/charges.tx.json`. Until a load
  path exists, PI, speeding, MIP and DWLI find nothing for a real Texas agency unless it adds those charges; the Charges
  screen marks those shorthand lines "Finds no charge". A theft or criminal mischief under $100 finds only the DPS
  list's general Class C row, which cites no statute.
- Defaults for bond or fines. Any suggestion made from a narrative's text.
- A screen for the configuration file: export, preview and import are the API's, as for the other sections.
