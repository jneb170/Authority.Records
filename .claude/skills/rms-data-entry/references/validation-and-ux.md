# Field formats, validation and entry ergonomics

## Contents

- [Warn, then block](#warn-then-block)
- [Field formats](#field-formats)
- [Algorithms](#algorithms)
- [Cross-field rules](#cross-field-rules)
- [Unknown, none and not applicable](#unknown-none-and-not-applicable)
- [Dates and times](#dates-and-times)
- [Entry ergonomics](#entry-ergonomics)
- [Error messages](#error-messages)
- [Where rules live in this codebase](#where-rules-live-in-this-codebase)
- [Test cases every entry feature should cover](#test-cases-every-entry-feature-should-cover)

## Warn, then block

Officers must be able to save incomplete work. A rule that blocks saving a draft at 3 am
produces fake data typed to get past it. Tie each rule to the earliest point where bad
data would hurt someone else:

| Kind of rule | Draft save | Submit, issue or finalize | Reporting export |
|---|---|---|---|
| Format (a date is a date, a VIN has legal characters) | Block | Block | n/a |
| Completeness (victim has an age, offense has a location type) | Warn | Block | Block |
| Consistency (arrest date before incident date) | Warn | Block | Block |
| Plausibility (victim aged 99, value of $1) | Warn | Warn, require acknowledgement | Warn |
| Reporting-only edits (NIBRS rules with no local meaning) | Silent or warn | Warn | Block that incident, keep the rest moving |

Show warnings beside the field and in a summary panel that lists everything outstanding
before submit. A reviewer should see the same panel.

## Field formats

| Field | Rule |
|---|---|
| Person name parts | Letters, spaces, hyphens, apostrophes. Preserve what was entered; search on a normalised form. Suffix in its own field. A single-name person goes in the last name |
| Business name | As registered, plus trade names as aliases |
| Date of birth | Not in the future, not before a sanity floor (1900 is common). Unknown date of birth is allowed with an age or age range |
| Age | 0 to 120 or so for entry. Reporting standards have their own coded values for newborns, infants and the oldest ages, and accept a range with the lower age first |
| Height | Enter as feet and inches, store inches. Accept "510", "5-10", "5'10" and "70". Plausible range roughly 12 to 96 inches for the record, tighter with a warning for adults |
| Weight | Pounds, integer. Warn outside roughly 50 to 500 for adults |
| SSN | Nine digits. Reject an area of 000, 666 or 900-999, a group of 00 or a serial of 0000. Mask on display, reveal on demand with an audit entry |
| Driver licence | Number plus state. Formats vary by state; validate loosely unless a per-state pattern table is maintained. Upper-case, no spaces |
| Phone | Store digits in E.164 form with any extension separate; display formatted |
| Email | Syntax only |
| Postal code | US: five digits or ZIP+4. Do not apply US rules to foreign addresses |
| State and country | Standard two-letter codes from a picklist |
| Plate | Upper-case, strip spaces and hyphens, one to ten characters. Plate needs a state (or "unknown") |
| VIN | Upper-case. 17 characters for model year 1981 and later, excluding I, O and Q, with a valid check digit. Accept shorter pre-1981 or non-conforming VINs with a warning and an explicit override |
| Serial number | Upper-case, strip spaces and punctuation |
| Currency | Whole dollars for property values. Reject negatives |
| ORI | Nine characters: the state's two-letter abbreviation followed by seven letters or digits assigned by the FBI |
| Incident, arrest and citation numbers | System-assigned from the agency format. Never typed for a new record |
| Free text | Trim, limit length generously, keep line breaks. No text field silently truncates |

## Algorithms

### VIN check digit (position 9)

Applies to North American vehicles from model year 1981.

1. Transliterate letters to numbers: A=1 B=2 C=3 D=4 E=5 F=6 G=7 H=8, J=1 K=2 L=3 M=4 N=5
   P=7 R=9, S=2 T=3 U=4 V=5 W=6 X=7 Y=8 Z=9. Digits keep their value.
2. Multiply each of the 17 positions by its weight:
   8, 7, 6, 5, 4, 3, 2, 10, 0, 9, 8, 7, 6, 5, 4, 3, 2.
3. Sum the products and take the remainder modulo 11.
4. A remainder of 10 means the check character is X; otherwise it is the digit.

A failed check digit is usually a keying error (S and 5, B and 8, Z and 2). Tell the user
which position is the check digit and let them correct or override with a reason.

### Height conversion

`inches = feet * 12 + inches`. NCIC-style three-digit height is the feet digit followed
by two inch digits (5 ft 10 in is `510`), which is not a number of inches. Convert
explicitly in both directions and test `600`, `511` and `410`.

### Age at event

Compute from date of birth and the event date, not today's date. Juvenile status, victim
age and arrestee age all depend on the event date. Store the computed age on the event
link so that a later date-of-birth correction is visible as a change.

### Name normalisation for search

Upper-case; remove punctuation; collapse whitespace; produce both joined and split forms
of hyphenated and compound surnames (DE LA CRUZ, DELACRUZ); drop suffixes; then compute a
phonetic key. Keep the entered form for display.

## Cross-field rules

| Rule | Level |
|---|---|
| Occurred-to is not before occurred-from | Block |
| Report date is not before occurred-from | Warn (late entry of an old report is legitimate; a typo is more likely) |
| Arrest date is not before the incident's occurred-from date | Block at finalize |
| Exceptional clearance date is not before the incident date, and a clearance reason is present when a date is | Block at close |
| Recovery date is not before the theft date | Block |
| Date of birth is not after the event date | Block |
| Juvenile-only fields (guardian, juvenile disposition) present when age at event is under the state's adult age, absent otherwise | Block at finalize |
| Victim of a crime against a person is an individual or an officer, not a business | Block at submit |
| A victim is connected to at least one offense, and every offense has at least one victim | Block at submit |
| Each victim of a person crime has a relationship entry for each offender, or the offender is recorded as unknown | Block at submit |
| A property offense has a property row | Block at submit |
| Stolen vehicle count matches the vehicle rows marked stolen | Warn |
| Burglary has a method of entry | Block at submit |
| Citation appearance date is after the issue date and falls on a day the court sits | Warn |
| Speeding violation has alleged and posted speeds, alleged greater than posted | Block at issue |
| A deceased person is not arrested, cited or made the subject of a new warrant after the date of death | Warn |
| Same person is not added twice to one report in the same role | Block |

The full set of reporting edits is in the NIBRS skill (`error-codes-*.md`). Do not copy
them here or into hand-written `if` statements one at a time: implement them as a rule
table keyed by the FBI error number so each rule can be traced, tested and updated when
the specification changes.

## Unknown, none and not applicable

Three different facts, and police data needs all three:

- **Unknown**: there is a value but we do not have it (suspect's age).
- **None**: we know there is nothing (no injury, no weapon, no bias).
- **Not applicable**: the question does not apply (method of entry for a robbery).

Rules:

- Put explicit Unknown and None entries in picklists where the reporting standard has
  them, using the standard's code.
- Leave a field null only for not-applicable or not-yet-answered. At submit, required
  fields that are still null block.
- Never use a magic value such as 01/01/1900 or 999-99-9999 for unknown. They end up in
  statistics and in other agencies' systems.

## Dates and times

- Store instants in UTC. Convert using the agency's time zone, not the server's or the
  browser's. This project has `AgencyTimeZone` for that.
- Officers enter and read 24-hour local time. Accept `1430`, `14:30` and `2:30p`.
- Reporting months, daily logs and "incidents on the 5th" all use agency-local dates. A
  23:30 local incident must not land on the next day because of UTC.
- Daylight-saving transitions: a local time that does not exist or occurs twice needs a
  defined resolution. Test both.
- Occurrence is a range; many dates are approximate. Keep a precision indicator instead
  of inventing a time of 00:00.
- Keep entered-at (system) separate from occurred-at and reported-at (user supplied).
  Late entry is normal and must stay visible.

## Entry ergonomics

- **Keyboard first.** Tab order follows the paper form officers know. Every action has a
  shortcut. No control requires a mouse. This project has agency-configurable hotkeys.
- **Type-ahead picklists by code and by label.** Typing `13A` or `agg` both find
  Aggravated Assault. Show the code beside the label.
- **Most-used first, then alphabetical.** Long code tables (vehicle makes, statutes)
  need search, not scrolling.
- **Defaults that are right most of the time**: today's date, the officer's own agency
  and state, the last court used. Never default a demographic or an offense attribute.
- **Search before create** on every index link, inline, with candidates and the evidence
  for each.
- **Scan instead of type** wherever a barcode exists: licences, registration, evidence
  tags. See the `rms-interfaces` skill.
- **Repeat sections fast.** Add another person, vehicle or property item without leaving
  the keyboard; copy an address from a person already on the report.
- **Autosave drafts** and survive a dropped connection. Blazor Server circuits disconnect
  on patrol-car networks; unsaved state in the circuit is lost. Save per page or section
  (this project has page-level save commands) and tell the user clearly when a save has
  not reached the server.
- **Show lock state.** If someone else holds the record lock, say who and since when, and
  offer read-only view.
- **Progressive disclosure.** Show the attributes the selected offense or role needs and
  hide the rest. Do not present every NIBRS field on every report.
- **Phones and tablets.** Citations and field interviews are entered on small screens,
  outdoors, one-handed. Large targets, numeric keyboards for numeric fields, minimal
  typing.
- **Accessibility.** Labels tied to inputs, errors announced, colour never the only
  signal. Public-sector software is generally held to WCAG AA.

## Error messages

Say which field, what is wrong and what would be accepted. Use the officer's vocabulary.

| Instead of | Write |
|---|---|
| Invalid input | VIN has 16 characters. A 1981 or newer VIN has 17 |
| Validation failed (error 404) | Victim 2 has no age. Enter an age, an age range or Unknown |
| Required | Burglary needs a method of entry: Force or No Force |
| Value out of range | Recovery date 03/02 is before the theft date 03/05 |

Keep the FBI error number available to records staff (a tooltip or detail line), because
that is what they will search for in the state's documentation.

## Where rules live in this codebase

| Rule type | Place |
|---|---|
| Format and required-on-command rules | FluentValidation validator beside the command (`Modules.Records.Application/<Area>/Commands/...Validator.cs`), run by `ValidationBehavior` |
| Invariants that must hold whatever the caller (lifecycle transitions, lock ownership, cannot issue twice) | The aggregate, or a domain invariant under `Modules.Records.Domain/DomainInvariants` |
| Transition gates (what must be complete to close or finalize) | Lifecycle and close policies in `Modules.Records.Domain/Common/Policies`; see `IncidentCloseDomainService` for the existing pattern |
| Immediate feedback | The Blazor component, mirroring the validator. Never the only check |
| Reporting edits | A dedicated validation component for the export, driven by a rule table. It reports problems back onto the incident for correction; it does not stop officers saving |
| Shared value rules (address, record number) | Value objects in `Modules.Records.Domain/ValueObjects` |

## Test cases every entry feature should cover

- Minimum valid record, and the same record with every optional field filled.
- Unknown offender; business victim; society as victim; officer as victim.
- Juvenile on the boundary: the day before and the day of the adult birthday, measured
  at the event date.
- Deceased person; person with no address; person with only one name.
- Date range spanning midnight, a month end, a year end and a daylight-saving change, in
  an agency time zone that is not UTC.
- Leading and trailing spaces, lower-case codes, pasted values with punctuation.
- Maximum repeats: ten offenses, many victims, many property items.
- Two users editing: lock held, lock expired, optimistic concurrency conflict.
- A second agency in the same jurisdiction cannot see the first agency's record but can
  use the shared location.
- Soft-deleted and restored records.
