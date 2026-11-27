# NCIC descriptor codes and field formats

Sourcing and confidence: these tables are compiled from public material (state CJIS
training documents, missing-person and fingerprint-card forms, FBI guidance) and are
suitable for designing fields and seeding a demo. They are not a copy of the NCIC Code
Manual. The Code Manual is distributed to agencies by their CJIS Systems Agency and is
revised through technical updates; production code tables must be loaded from the
agency's current copy. Tables marked "sample" are deliberately incomplete.

## Contents

- [How NCIC fields are named](#how-ncic-fields-are-named)
- [Person fields](#person-fields)
- [Sex, race, ethnicity](#sex-race-ethnicity)
- [Eye and hair colour, skin tone](#eye-and-hair-colour-skin-tone)
- [Scars, marks and tattoos](#scars-marks-and-tattoos)
- [Miscellaneous numbers](#miscellaneous-numbers)
- [State and country codes](#state-and-country-codes)
- [Vehicle fields](#vehicle-fields)
- [Vehicle colour](#vehicle-colour)
- [Vehicle style](#vehicle-style)
- [Vehicle make and model](#vehicle-make-and-model)
- [Licence plate type](#licence-plate-type)
- [Gun fields](#gun-fields)
- [Article fields](#article-fields)
- [Boat fields](#boat-fields)
- [Using these in the RMS](#using-these-in-the-rms)

## How NCIC fields are named

Every field has a three-character field code (NAM, DOB, VIN). Messages are built from
field codes and values, and state interface specifications use the same codes. Using the
field codes as names in the adapter layer makes the specification and the code line up.

General conventions: upper case only; no punctuation unless the field allows it; dates
are `YYYYMMDD`; unknown is an explicit code, never blank, where the field is mandatory.

## Person fields

| Code | Field | Format and notes |
|---|---|---|
| NAM | Name | `LAST,FIRST MIDDLE SUFFIX`: surname, comma, first name, space, middle name or initial, space, suffix. No space after the comma. Up to 30 characters. Hyphens are allowed in surnames |
| SEX | Sex | One character |
| RAC | Race | One character |
| ETN | Ethnicity | One character |
| POB | Place of birth | Two-character state or country code |
| DOB | Date of birth | `YYYYMMDD` |
| HGT | Height | Three digits: feet then two digits of inches. 5 ft 10 in is `510`, 6 ft 0 in is `600` |
| WGT | Weight | Three digits, pounds, zero-filled: `095`, `180` |
| EYE | Eye colour | Three characters |
| HAI | Hair colour | Three characters |
| SKN | Skin tone | Three characters |
| SMT | Scars, marks, tattoos and other characteristics | Coded, see below |
| FBI | FBI number (Universal Control Number) | Assigned by the FBI |
| SID | State identification number | Two-letter state prefix and number |
| SOC | Social Security number | Nine digits |
| OLN, OLS, OLY | Operator's licence number, state, year of expiry | |
| MNU | Miscellaneous number | Two-letter type prefix, hyphen, number |
| CTZ | Citizenship | Country code |
| FPC | Fingerprint classification | Legacy; rarely populated now |
| OCA | Originating agency case number | The agency's own report number |
| ORI | Originating agency identifier | Nine characters |
| MKE | Message key | Transaction type |
| NIC | NCIC number | Assigned by NCIC on entry |
| DTE, DOW, DLC | Date of entry, date of warrant, date of last contact | `YYYYMMDD` |
| OFF | Offense | NCIC uniform offense code (a four-digit classification, not the NIBRS code) |
| EXL | Extradition limitation | Coded |
| CMC | Caution and medical conditions | Coded |
| MIS | Miscellaneous | Free text remarks |

### Wanted person codes (EXL, CMC, OFF)

Read on 2026-11-27 in NIEM 6.0's public `xsd/codes/ncic.xsd` (niemopen/niem-model, `main`).
The agency's current NCIC Code Manual is the authority. Roadmap 1.16 stores them
(`Documents/specs/1.16-warrants.md`).

EXL (`EXLCodeSimpleType`, "Warrants Extradition Limitation (EXL) Field Codes"). The code depends
on whether the warrant is for a felony or a misdemeanor:

| Felony | Misdemeanor | Meaning |
|---|---|---|
| 01 | A | Full extradition |
| 02 | B | Limited extradition, see MIS |
| 03 | C | Extradition surrounding states only |
| 04 | D | No extradition, in-state pick-up only (felony: see MIS for limits) |
| 05 | E | Extradition arrangements pending (see MIS) |
| 06 | F | Pending extradition determination |

CMC (`CMCCodeSimpleType`, "Caution and Medical Conditions (CMC) Field Codes"): 00 armed and
dangerous; 01 other; 05 violent tendencies; 10 martial arts expert; 15 explosive expertise;
20 known to abuse drugs; 25 escape risk; 30 sexually violent predator, contact ORI for
detailed information; 35 sex offender; 40 international flight risk; 50 heart condition;
55 alcoholic; 60 allergies; 65 epilepsy; 70 suicidal; 80 medication required; 85
hemophiliac; 90 diabetic. There is no 45, 75 or 95.

OFF (`OFFCodeSimpleType`, "Offense Code"): a long table of four-digit codes, not the NIBRS
codes. Examples: 1299 robbery; 5001 bail, secured bond; 5002 bail, personal recognizance;
5005 contempt of court, see MIS; 5011 parole violation, see MIS; 5012 probation violation, see
MIS; 5013 conditional release violation; 5014 mandatory release violation; 5015 failure to
appear, see MIS; 8100 juvenile escape from custody; 8101 juvenile abscond while on parole;
8102 juvenile abscond while on probation. Not yet in `NcicCodeTables`.

## Sex, race, ethnicity

| SEX | Meaning |
|---|---|
| M | Male |
| F | Female |
| U | Unknown (NCIC person files). The Interstate Identification Index uses X for unknown |

Check the current Code Manual for any additional values before fixing this list in code.

| RAC | Meaning |
|---|---|
| A | Asian |
| B | Black |
| I | American Indian or Alaskan Native |
| P | Native Hawaiian or Other Pacific Islander |
| W | White |
| U | Unknown |

Older material combines Asian and Pacific Islander under A with no P. NIBRS uses the same
six letters for victim, offender and arrestee race, so one picklist with these values
serves both systems. Neither system has a "Hispanic" race: Hispanic origin is ethnicity.

| ETN | Meaning |
|---|---|
| H | Hispanic or Latino |
| N | Not Hispanic or Latino |
| U | Unknown |

## Eye and hair colour, skin tone

| EYE | Meaning |
|---|---|
| BLK | Black |
| BLU | Blue |
| BRO | Brown |
| GRY | Gray |
| GRN | Green |
| HAZ | Hazel |
| MAR | Maroon |
| MUL | Multicolored |
| PNK | Pink |
| XXX | Unknown |

| HAI | Meaning |
|---|---|
| BLK | Black |
| BLN | Blond or strawberry |
| BLU | Blue |
| BRO | Brown |
| GRY | Gray or partially gray |
| GRN | Green |
| ONG | Orange |
| PNK | Pink |
| PLE | Purple |
| RED | Red or auburn |
| SDY | Sandy |
| WHI | White |
| XXX | Unknown or completely bald |

`BLD` (bald) is seen in criminal history records and on some state forms. Whether it is
accepted in a given NCIC file is a Code Manual question; do not assume.

| SKN | Meaning |
|---|---|
| ALB | Albino |
| BLK | Black |
| DRK | Dark |
| DBR | Dark brown |
| FAR | Fair |
| LGT | Light |
| LBR | Light brown |
| MED | Medium |
| MBR | Medium brown |
| OLV | Olive |
| RUD | Ruddy |
| SAL | Sallow |
| YEL | Yellow |

## Scars, marks and tattoos

SMT codes combine a type abbreviation with a body location, separated by spaces, for
example `SC R ARM` (scar, right arm), `TAT L ARM` (tattoo, left arm), `TAT CHEST`. The
same field carries other characteristics such as eyeglasses, missing or artificial body
parts, deformities, piercings, medical devices and drug-use indicators, each with its own
code. The list runs to hundreds of entries.

Design: store SMT as (type code, location code, free-text description, optional photo).
Free text is where the useful detail goes ("eagle with banner reading MOM"); the code is
what NCIC searches on. Load the code list from the Code Manual.

## Miscellaneous numbers

MNU values are a two-letter prefix, a hyphen and the number. Sample of prefixes:

| Prefix | Number type |
|---|---|
| AF | Air Force serial number |
| AR | Alien registration number |
| AS | Army serial number |
| CG | Coast Guard serial number |
| MC | Marine Corps serial number |
| MD | Mariner's document number |
| NS | Navy serial number |
| OA | Originating agency police or identification number |
| PI | Personal identification number (state-issued non-driver ID) |
| PP | Passport number |
| SS | Selective Service number |
| VA | Veterans Administration claim number |

This maps directly onto an identifier table of (type, value): use the prefix as the type
code.

## State and country codes

NCIC has its own two-character table for states, territories, provinces and countries.
It mostly matches US postal abbreviations but not entirely (Nebraska is `NB` in NCIC and
`NE` in postal usage), and it is not ISO 3166 for countries. Keep the NCIC code as a
separate attribute on the state and country picklist rows instead of assuming the postal
code can be sent.

## Vehicle fields

| Code | Field | Format and notes |
|---|---|---|
| LIC | Licence plate number | Up to ten characters, no spaces, hyphens or symbols |
| LIS | Licence plate state | NCIC state code |
| LIY | Licence plate year of expiry | Four digits; a code exists for non-expiring plates |
| LIT | Licence plate type | Two characters |
| VIN | Vehicle identification number | As on the vehicle. 17 characters from 1981 |
| VYR | Vehicle year | Four digits (model year) |
| VMA | Vehicle make | Up to four characters, coded |
| VMO | Vehicle model | Three characters, coded per make |
| VST | Vehicle style | Two characters |
| VCO | Vehicle colour | Three characters, or two colours as `XXX/XXX` |
| OAN | Owner-applied number | |
| DOT | Date of theft | `YYYYMMDD` |

## Vehicle colour

| VCO | Colour | VCO | Colour |
|---|---|---|---|
| AME | Amethyst | LGR | Green, light |
| BGE | Beige | MAR | Maroon or burgundy |
| BLK | Black | MVE | Mauve |
| BLU | Blue | MUL or COL | Multicolored |
| BRO | Brown | ONG | Orange |
| BRZ | Bronze | PNK | Pink |
| CAM | Camouflage | PLE | Purple |
| COM | Chrome or stainless steel | RED | Red |
| CPR | Copper | SIL | Silver or aluminum |
| CRM | Cream or ivory | TAN | Tan |
| DBL | Blue, dark | TEA | Teal |
| DGR | Green, dark | TPE | Taupe |
| GLD | Gold | TRQ | Turquoise |
| GRN | Green | WHI | White |
| GRY | Gray | YEL | Yellow |
| LAV | Lavender | LBL | Blue, light |

Two-tone vehicles are entered top or front colour first: `BLK/WHI`. Confirm the
multicolour code in the Code Manual.

## Vehicle style

Sample of the automobile and light-truck styles officers use most:

| VST | Style |
|---|---|
| 2D | Sedan, two-door |
| 4D | Sedan, four-door |
| CV | Convertible |
| SW | Station wagon |
| LL | Carryall (the usual code for sport utility vehicles) |
| PK | Pickup |
| VN | Van |
| LM | Limousine |
| MC | Motorcycle |
| BU | Bus |
| MH | Motor home |

Trucks, trailers, construction and farm equipment and cycles each have their own style
lists.

## Vehicle make and model

VMA is a two to four character code per manufacturer. Sample:

| VMA | Make | VMA | Make |
|---|---|---|---|
| ACUR | Acura | LEXS | Lexus |
| AUDI | Audi | LINC | Lincoln |
| BMW | BMW | MAZD | Mazda |
| BUIC | Buick | MERZ | Mercedes-Benz |
| CADI | Cadillac | MERC | Mercury |
| CHEV | Chevrolet | MITS | Mitsubishi |
| CHRY | Chrysler | NISS | Nissan |
| DODG | Dodge | OLDS | Oldsmobile |
| FORD | Ford | PLYM | Plymouth |
| GMC | GMC | PONT | Pontiac |
| HD | Harley-Davidson | PORS | Porsche |
| HOND | Honda | SUBA | Subaru |
| HYUN | Hyundai | TOYT | Toyota |
| INFI | Infiniti | VOLK | Volkswagen |
| JEEP | Jeep | VOLV | Volvo |
| KIA | Kia | YAMA | Yamaha |

VMO is a three-character model code defined per make. The full make and model tables
have thousands of rows and gain entries every model year. Treat them as loaded reference
data with an effective date, not as an enum, and allow a make with an unknown or
unlisted model.

A VIN decoder (the first three characters identify the manufacturer, the tenth the model
year) can prefill make and year and catch mismatches. Prefill only; the officer confirms.

## Licence plate type

Sample:

| LIT | Type |
|---|---|
| PC | Passenger car |
| TK | Truck |
| MC | Motorcycle |
| TL | Trailer |
| DL | Dealer |
| CO | Commercial |
| BU | Bus |

Many more exist for exempt, government, farm, antique, disabled-person, temporary and
special-interest plates.

## Gun fields

| Code | Field | Notes |
|---|---|---|
| SER | Serial number | Upper case, no spaces or punctuation |
| MAK | Make | Three-character manufacturer code, for example `SW` Smith & Wesson, `CLT` Colt, `GLC` Glock, `RUG` Ruger, `REM` Remington, `WIN` Winchester, `MOS` Mossberg, `BER` Beretta. Confirm each against the Code Manual; the table is large and includes importers |
| CAL | Caliber or gauge | Digits only, no decimal point or unit: `9` for 9 mm, `22`, `357`, `40`, `45`, `12` for 12 gauge, `223`, `762` |
| MOD | Model | As marked on the weapon |
| TYP | Type | A code combining weapon type and action, for example `PR` revolver, `PI` semi-automatic pistol, `RB` bolt-action rifle, `SP` pump-action shotgun |
| OAN | Owner-applied number | |
| DOT | Date of theft or loss | |

Stolen, lost, recovered and felony guns are distinguished by the message key used to
enter them. A gun cannot be entered without a serial number. Record the importer and any
additional markings in remarks; mis-read serial numbers are the main reason a recovered
gun fails to match.

## Article fields

| Code | Field | Notes |
|---|---|---|
| TYP | Article type | A category letter followed by an abbreviation of the item. The category letter groups articles (bicycles, cameras, computer equipment, tools, household appliances, musical instruments, office equipment, radio and television and sound equipment, sports equipment and so on), with separate categories for public safety and critical infrastructure items |
| SER | Serial number | Required unless an owner-applied number is given |
| OAN | Owner-applied number | |
| BRA | Brand name | Coded for common brands, otherwise spelled out |
| MOD | Model | |
| DOT | Date of theft | |

The NIBRS Property Description code (what kind of property, for statistics) and the NCIC
article type (what kind of item, for matching) are different tables. A property record
needs both; neither can be derived reliably from the other.

## Boat fields

Registration number (REG), registration state (RES), year (RSY), hull identification
number (BHN), make (BMA), type (BTY), length (BLE), hull material (HUL), propulsion
(PRO), colour (BCO), model year (BYR). Outboard motors and trailers are entered as
parts or vehicles in their own files.

## Using these in the RMS

- Seed descriptor picklists so that `Value` is the NCIC code and `Label` is the meaning.
  In this project the picklist types `Race`, `Sex`, `HairColor` and `EyeColor` have no
  system defaults; the tables above are the right starting values.
- Add an "NCIC code" attribute where the agency wants friendlier values or where the
  code is not unique on its own (state versus NCIC state code, model within make).
- Keep the long tables (make, model, article type, gun make, SMT) as versioned reference
  data that an administrator imports from the Code Manual, with effective dates so
  retired codes still display on old records.
- Convert at the edge. Store height in inches and dates as dates; render `HGT` and
  `YYYYMMDD` in the interface adapter and test the conversion both ways.
- Validate on entry against the same tables the interface will use, so an entry cannot
  be saved in the RMS and then rejected by the state switch for a code problem.
