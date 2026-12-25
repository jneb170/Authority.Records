# Media blotter and public statistics: release documentation for agencies

This is the agency's documentation of what Authority.Records releases outside the agency, and how. It covers the two
public outputs, the **media blotter** and **public statistics** (roadmap 1.21). The design and every decision behind it
are in `Documents/specs/1.21-reports.md` (D37 to D43, and the owner's rulings of 30 November, 4 December and
6 December 2026). Read this before your agency issues either output, and give it to whoever approves what the agency
publishes.

## What each output releases

**The media blotter** is one agency-local day.

- *Incident rows:* reports approved that day with at least one NIBRS Group A offense that is not unfounded. A full row
  prints the incident number, when it occurred (at `BlotterTimePrecision`), each offense by its FBI name, the location
  cut to the hundred block (only the area, for a crime against a person: the ZIP code, or the beat or other area that
  `PublicAreaLayer` names), and Open or Closed.
- *Arrest rows:* custodial arrests made that day. A full row prints when the arrest was made (at `BlotterTimePrecision`),
  the most serious charge with its level, the number of a linked incident that has a full row on the same blotter, and,
  where every charge is against property or society, the arrest location cut to the hundred block. The charge prints by its
  NIBRS offense name (`BlotterChargeWording`), or by the agency's neutral label (`BlotterNeutralChargeLabel`) where its
  kind can reveal family violence or a child, or its offense is not settled.
- *Never printed:* a name, age, sex, race, date of birth, identifier, free text, description or narrative.
- *Reduced rows* give only the kind of crime and the date: a sensitive offense (the fixed list, and
  `PublicSensitiveOffensesExtra`, which holds pornography, 370, by default), family violence, a bias motivation, a child
  in any role but an offender's, or a victim with a pseudonym.
- *Left out:* a juvenile offender's, arrestee's or cited person's record, and one restricted Juvenile or Sensitive.
- *Never on it, and never counted as left out:* a Sealed or Internal record, or one carrying a court-order mark the
  public rules do not classify yet.

**Public statistics** are a fixed catalogue of tables, each for a complete calendar month, quarter or year whose
blotters have all closed.

- They count what the agency's NIBRS submission counts (Sealed and Internal records included unless
  `PublicStatisticsRestrictedRecords` says `LeaveOut`). The area table is the exception: it counts only the incidents
  the media blotter shows with a place, so it is smaller than the offense counts. The table of offenses by category and
  month gives the totals the agency submits.
- Demographic tables (victims or arrests by one demographic) are for a calendar year only. A figure under
  `PublicMinimumCellCount` prints as "fewer than" it, and other figures, or the total, are withheld so it cannot be
  worked out, against earlier issues of the table and the other tables of the year that print the same total. Each line
  is checked against a reader who knows these rules and has the line's total from anywhere (the arrest tables' total is
  the arrests table's, which prints it), and who replays the rules to see what their choices say. The figure withheld
  beside a "fewer than" figure is the next-smallest; where that reader could see through it, a larger one, which stays at
  or above `PublicMinimumCellCount` whatever the "fewer than" figures add up to, is withheld in its place if the line has
  one and that reader cannot see through it either. Where that reader could still give a figure back, or the line's total is under
  `PublicMinimumCellCount`, every figure of the line prints as "withheld", none as "fewer than"; and a few fixed shapes
  of line are always withheld whole, so that a line withheld whole never stands alone.

Every output is prepared by one person and, by default, issued by another (`PublicOutputIssueSeparation`). The issued
copy is stored as it left, with every record a blotter printed and every figure a table printed.

## Known limits

These are accepted, and an agency should know them before it publishes.

1. **The FBI's incident-level data can be matched against full blotter rows** (the owner's ruling of 6 December,
   ruling 4). The FBI publishes the agency's NIBRS submission incident by incident, about a year later: the date and
   hour, the offenses, each victim's age, sex, race and relationship to the offender, and the arrestees. A full blotter
   row matches its FBI record by date, hour and offenses, which ties those victim and arrestee details to the row's
   incident number and hundred block. The records left on a date after the matches are the reduced, left-out and
   dropped ones, with their offenses and victims. That the public statistics agree with the FBI's figures reveals
   nothing (D37); that guarantee is for totals only, not for an incident-level release. An agency that finds this too
   much can give the blotter's times by four-hour block or by date only (`BlotterTimePrecision`), give locations by area
   only (`PublicLocationPrecision`), or add offenses to `PublicSensitiveOffensesExtra`.
2. **A correction can be worked out where every other figure is unchanged** (the owner's ruling of 4 December,
   ruling 3). An issued output cannot be recalled; a correction is a new issue. Where a correction's total and other
   figures are those an earlier issue printed, the changed figure can be worked out by assuming the rest unchanged,
   whatever is withheld.
3. **Tables issued by an earlier version may show a small line the reader can work out.** Before the version that
   checks each line against a reader who knows the rules (Authority.Records pull request 561, December 2026), a line whose
   total was under `PublicMinimumCellCount` printed its "fewer than" marks (four "fewer than 5" figures and a "fewer
   than 5" total give each back as 1), and the rules did not check a reader who replays them. An issued table cannot be
   recalled; an agency that issued demographic tables with an earlier version should look at them.
4. **The blotter and the arrests table differ by what the blotter withholds.** A month's arrests table less that month's
   blotter arrests gives a count of withheld apprehensions, mixed with the citations and summonses the table also counts
   (the owner's ruling of 4 December, ruling 1). The area table no longer has this residue: it counts only what the
   blotter places (ruling 1 of 6 December).
5. **The area table follows the issued blotters.** For a day whose blotter was issued, it counts exactly the reports the
   blotter in force for that day (the last issued, a correction included) printed in full with a place, whatever happened
   to them since. For a day whose blotter was never issued, it
   follows the rules as they stand when the table is prepared, so a blotter issued for that day only later can differ
   from it where a report's protections changed in between. An offense later reclassified as sexual, or a report later
   found to have a child victim, leaves the areas of a later table, as it always has.
6. **The offenses table less the area table** gives, by kind of crime and with no area, the offenses of every report the
   blotter does not place: the sexual, family violence, hate crime and child-victim offenses, and the reports it leaves
   out, drops or reduces. The offense totals stay in the offenses table so that they match the NIBRS submission (the
   owner's ruling of 6 December, ruling 1).
7. **What a refusal tells the preparer.** A table is not prepared while its period is still being blottered. Of a record
   the preparer cannot open, the refusal says only that a record of the period is not finished yet (the owner's ruling of
   6 December, ruling 5). Trying again the next day still tells a record approved that day (it clears by itself) from a
   draft (it does not).

## Settings that decide what is released

All are on the agency's settings page, area Reports, with their defaults:

| Setting | Default | What it decides |
|---|---|---|
| `PublicLocationPrecision` | `HundredBlock` | Hundred block, or the area only |
| `PublicAreaLayer` | `Zip` | What an area is, on the blotter and in the table by place: the ZIP code, or the agency's own beat, district or other area, printed by its code ("Beat 11"). The ZIP code stands until exactly one layer of that kind is both marked usable in public outputs and in force, and has been matched to the agency's reports |
| `BlotterTimePrecision` | `Hour` | To the hour, a four-hour block, or the date only |
| `PublicSensitiveOffensesExtra` | `370` | Offenses reduced on the blotter and given only agency-wide, besides the fixed sexual and trafficking offenses |
| `BlotterChargeWording` | `NibrsOffense` | A charge by its NIBRS offense name, or by the catalog's description |
| `BlotterNeutralChargeLabel` | "Charge not described" | What prints for a charge whose name could say who was involved |
| `PublicMinimumCellCount` | 5 | The smallest figure a demographic table prints |
| `PublicStatisticsRestrictedRecords` | `Count` | Whether tables count Sealed and Internal records, as the NIBRS submission does |
| `PublicOutputPreparerRoles` | `Command` | Who may prepare an output |
| `PublicOutputIssueSeparation` | `AnotherUser` | Whether the preparer may also issue it |
| `BlotterMarking` | "Preliminary information from reports received. It may change as cases are investigated." | The line on every page |

**If your agency set `PublicSensitiveOffensesExtra` before 6 December 2026,** it keeps the list it set, without 370: a
pornography or obscene material report's blotter row then prints with its place, number and offense. Add 370 to the
list on the settings page to have such rows reduced, as an agency that never set it gets by default (the owner's ruling
of 6 December).

**Before you change `PublicAreaLayer`,** four things:

- An area should hold enough homes that naming it says nothing about one of them. A beat of a few streets does not.
- An area is printed by its code, as the boundary file has it but in capitals. Read the codes before you mark a layer usable in
  public outputs: a ranch's or a family's name is not a code to print.
- Outputs already issued by ZIP code stay issued. A reader who has both can place an old row where the ZIP code and the
  beat overlap, or, where the table by place counts it under "No beat recorded", in the part of the ZIP code that no beat
  covers, unless its place has no coordinates. An output prepared but not issued before the change has to be prepared again.
- A report outside every area of the layer prints no place where only an area may be given, and is then not in the table by
  place, unless a blotter issued before gave its place: what an issued blotter placed is always counted. So a table issued again after the change can have another total for the same reports.
