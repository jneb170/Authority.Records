# NIBRS offense codes

Source: FBI 2025.0 NIBRS Technical Specification (document date 06/16/2025), Appendix A.
The same table is in `../assets/nibrs-offense-codes.json` for seeding and tests.

NIBRS has 81 three-character UCR offense codes: 71 Group A offenses in 28 categories and
10 Group B offenses. An asterisk marks offenses that only federal and tribal agencies report;
a state or local agency should not offer them for selection.

## Contents

- [What the columns mean](#what-the-columns-mean)
- [Offense table](#offense-table)
- [Retired codes](#retired-codes)
- [Things that are easy to get wrong](#things-that-are-easy-to-get-wrong)
- [Mapping statutes to offense codes](#mapping-statutes-to-offense-codes)

## What the columns mean

- **Group A**: a full incident report is submitted (administrative, offense, property,
  victim, offender and, when there is an arrest, arrestee segments).
- **Group B**: only an arrest is reported, in a Group B Arrest Report. A Group B offense
  with no arrest is not reported to the FBI. State programs can require more (Texas does
  for some sex offenses, see `texas-reporting.md`).
- **Crime against** drives counting and validation:
  - Person: one offense is counted per victim. Victim type must be Individual or Law
    Enforcement Officer.
  - Property: one offense is counted per distinct operation (except motor vehicle theft,
    counted per stolen vehicle). A property segment is required.
  - Society: one offense is counted per violation. Victim type must be Society/Public.
  - Not a Crime: 09C Justifiable Homicide is reported but is not a criminal offense.
- **SRS Part I** is not part of NIBRS. It shows which legacy Summary Reporting System Part I
  category the code rolls up to, for trend comparison with pre-2021 data
  (see `srs-and-other-collections.md`).

## Offense table

| Code | Offense | Category | Crime against | Group | SRS Part I |
|---|---|---|---|---|---|
| 09A | Murder & Nonnegligent Manslaughter | Homicide Offenses | Person | A | Criminal Homicide |
| 09B | Negligent Manslaughter | Homicide Offenses | Person | A | Criminal Homicide |
| 09C | Justifiable Homicide | Homicide Offenses | Not a Crime | A |  |
| 100 | Kidnapping/Abduction | Kidnapping/Abduction | Person | A |  |
| 101 | Treason * | Treason | Society | A |  |
| 103 | Espionage * | Espionage | Society | A |  |
| 11A | Rape | Sex Offenses | Person | A | Rape |
| 11B | Sodomy | Sex Offenses | Person | A | Rape |
| 11C | Sexual Assault With An Object | Sex Offenses | Person | A | Rape |
| 11D | Criminal Sexual Contact | Sex Offenses | Person | A |  |
| 120 | Robbery | Robbery | Property | A | Robbery |
| 13A | Aggravated Assault | Assault Offenses | Person | A | Aggravated Assault |
| 13B | Simple Assault | Assault Offenses | Person | A |  |
| 13C | Intimidation | Assault Offenses | Person | A |  |
| 200 | Arson | Arson | Property | A | Arson |
| 210 | Extortion/Blackmail | Extortion/Blackmail | Property | A |  |
| 220 | Burglary/Breaking & Entering | Burglary/Breaking & Entering | Property | A | Burglary |
| 23A | Pocket-picking | Larceny/Theft Offenses | Property | A | Larceny-Theft |
| 23B | Purse-snatching | Larceny/Theft Offenses | Property | A | Larceny-Theft |
| 23C | Shoplifting | Larceny/Theft Offenses | Property | A | Larceny-Theft |
| 23D | Theft From Building | Larceny/Theft Offenses | Property | A | Larceny-Theft |
| 23E | Theft From Coin-Operated Machine or Device | Larceny/Theft Offenses | Property | A | Larceny-Theft |
| 23F | Theft From Motor Vehicle | Larceny/Theft Offenses | Property | A | Larceny-Theft |
| 23G | Theft of Motor Vehicle Parts or Accessories | Larceny/Theft Offenses | Property | A | Larceny-Theft |
| 23H | All Other Larceny | Larceny/Theft Offenses | Property | A | Larceny-Theft |
| 240 | Motor Vehicle Theft | Motor Vehicle Theft | Property | A | Motor Vehicle Theft |
| 250 | Counterfeiting/Forgery | Counterfeiting/Forgery | Property | A |  |
| 26A | False Pretenses/Swindle/Confidence Game | Fraud Offenses | Property | A |  |
| 26B | Credit Card/Automated Teller Machine Fraud | Fraud Offenses | Property | A |  |
| 26C | Impersonation | Fraud Offenses | Property | A |  |
| 26D | Welfare Fraud | Fraud Offenses | Property | A |  |
| 26E | Wire Fraud | Fraud Offenses | Property | A |  |
| 26F | Identity Theft | Fraud Offenses | Property | A |  |
| 26G | Hacking/Computer Invasion | Fraud Offenses | Property | A |  |
| 26H | Money Laundering * | Fraud Offenses | Society | A |  |
| 270 | Embezzlement | Embezzlement | Property | A |  |
| 280 | Stolen Property Offenses | Stolen Property Offenses | Property | A |  |
| 290 | Destruction/Damage/Vandalism of Property | Destruction/Damage/Vandalism of Property | Property | A |  |
| 30A | Illegal Entry into the United States * | Immigration Violations | Society | A |  |
| 30B | False Citizenship * | Immigration Violations | Society | A |  |
| 30C | Smuggling Aliens * | Immigration Violations | Society | A |  |
| 30D | Re-entry after Deportation * | Immigration Violations | Society | A |  |
| 35A | Drug/Narcotic Violations | Drug/Narcotic Offenses | Society | A |  |
| 35B | Drug Equipment Violations | Drug/Narcotic Offenses | Society | A |  |
| 360 | Failure to Register as a Sex Offender * | Sex Offenses | Society | A |  |
| 36A | Incest | Sex Offenses | Person | A |  |
| 36B | Statutory Rape | Sex Offenses | Person | A |  |
| 370 | Pornography/Obscene Material | Pornography/Obscene Material | Society | A |  |
| 39A | Betting/Wagering | Gambling Offenses | Society | A |  |
| 39B | Operating/Promoting/Assisting Gambling | Gambling Offenses | Society | A |  |
| 39C | Gambling Equipment Violations | Gambling Offenses | Society | A |  |
| 39D | Sports Tampering | Gambling Offenses | Society | A |  |
| 40A | Prostitution | Prostitution Offenses | Society | A |  |
| 40B | Assisting or Promoting Prostitution | Prostitution Offenses | Society | A |  |
| 40C | Purchasing Prostitution | Prostitution Offenses | Society | A |  |
| 49A | Harboring Escapee/Concealing from Arrest * | Fugitive Offenses | Society | A |  |
| 49B | Flight to Avoid Prosecution * | Fugitive Offenses | Society | A |  |
| 49C | Flight to Avoid Deportation * | Fugitive Offenses | Society | A |  |
| 510 | Bribery | Bribery | Property | A |  |
| 520 | Weapon Law Violations | Weapon Law Violations | Society | A |  |
| 521 | Violation of National Firearm Act of 1934 * | Weapon Law Violations | Society | A |  |
| 522 | Weapons of Mass Destruction * | Weapon Law Violations | Society | A |  |
| 526 | Explosives * | Weapon Law Violations | Society | A |  |
| 58A | Import Violations * | Commerce Violations | Society | A |  |
| 58B | Export Violations * | Commerce Violations | Society | A |  |
| 61A | Federal Liquor Offenses * | Commerce Violations | Society | A |  |
| 61B | Federal Tobacco Offenses * | Commerce Violations | Society | A |  |
| 620 | Wildlife Trafficking * | Commerce Violations | Society | A |  |
| 64A | Human Trafficking, Commercial Sex Acts | Human Trafficking | Person | A | Human Trafficking |
| 64B | Human Trafficking, Involuntary Servitude | Human Trafficking | Person | A | Human Trafficking |
| 720 | Animal Cruelty | Animal Cruelty Offenses | Society | A |  |
| 90B | Curfew/Loitering/Vagrancy Violations | Curfew/Loitering/Vagrancy Violations | Society | B |  |
| 90C | Disorderly Conduct | Disorderly Conduct | Society | B |  |
| 90D | Driving Under the Influence | Driving Under the Influence | Society | B |  |
| 90F | Family Offenses, Nonviolent | Family Offenses, Nonviolent | Society | B |  |
| 90G | Liquor Law Violations | Liquor Law Violations | Society | B |  |
| 90J | Trespass of Real Property | Trespass of Real Property | Society | B |  |
| 90K | Failure to Appear * | Bond Default | Society | B |  |
| 90L | Federal Resource Violations * | Federal Resource Violations | Society | B |  |
| 90M | Perjury * | Perjury | Society | B |  |
| 90Z | All Other Offenses | All Other Offenses | Person, Property, or Society | B |  |
\* Federal and tribal law enforcement agency reporting only.

## Retired codes

Do not offer these for new records, and expect the FBI to reject them. Keep them readable
in historical data.

| Code | Former offense | Status |
|---|---|---|
| 90A | Bad Checks | Removed effective January 1, 2021 |
| 90E | Drunkenness | Removed effective January 1, 2021 |
| 90H | Peeping Tom | Removed effective January 1, 2021 |
| 90I | Runaway | Elimination approved December 2008; no longer accepted |

Conduct that used to fall under a retired code still has to be classified. Look it up in
`offense-lookup-table.md` (for example a worthless-check or public-intoxication arrest)
instead of assuming a destination code.

## Things that are easy to get wrong

These come up whenever someone builds a charge table from memory.

- **13A, 13B and 13C are three different offenses.** 13A is Aggravated Assault, 13B is
  Simple Assault, 13C is Intimidation. A misdemeanor assault with minor injury is 13B.
- **23A is Pocket-picking, not generic theft.** Larceny has eight codes, 23A through 23H.
  A theft that fits none of the specific types is 23H All Other Larceny. A statute such as
  "Theft under $100" maps to several codes depending on what happened (shoplifting is 23C,
  theft from a vehicle is 23F), so the larceny type is chosen per incident, not per statute.
- **11A is "Rape".** The word "Forcible" was dropped from the name. 11D is "Criminal Sexual
  Contact" as of the 2025.0 specification; it was "Fondling" before.
- **Robbery (120) is a crime against property**, even though it involves force against a
  person. Victims of a robbery are still entered, and Texas family-violence rules look at
  robbery victims too.
- **90J Trespass of Real Property is a crime against society**, as is every Group B
  offense except 90Z, which can be person, property or society.
- **09C Justifiable Homicide is "Not a Crime"** and must be the only offense in its
  Group A Incident Report (error 266). The crime the person was committing when killed is
  submitted as a separate incident report.
- **Felony or misdemeanor does not decide the code.** Charge level and state class come
  from the statute; the NIBRS code comes from the conduct as defined by the FBI
  (`offense-definitions.md`).
- **"UCR code" and "NIBRS code" are the same three characters.** The specification calls
  Data Element 6 the "UCR Offense Code". "Part I / Part II" is a separate, legacy concept.

## Mapping statutes to offense codes

An RMS charge table normally stores the state statute and a default NIBRS code. Two cases
need more than a default:

1. **One statute, several codes.** Theft, assault and fraud statutes cover conduct that
   NIBRS splits. Store the default, and let the officer or records clerk pick the specific
   code on the incident offense. Validation should check the chosen code is in the set
   allowed for that statute.
2. **Statute with no NIBRS offense.** Traffic infractions and most ordinance violations
   are not reported at all. Anything arrestable that fits no other definition is 90Z.
   The FBI's guidance for where common offenses go is `offense-lookup-table.md`.

In this repository the charge reference data is the `Charge` aggregate
(`Modules.Records.Domain/Entities/Charge.cs`), seeded from `Documents/charges.tx.json`.
Its `UcrCode` property holds the NIBRS offense code, `NibrsGroup` the group, and
`CrimeAgainst` the category. Validate any change to the seed against the table above; a
quick check is to compare each row's code, group and crime-against with
`assets/nibrs-offense-codes.json`.
