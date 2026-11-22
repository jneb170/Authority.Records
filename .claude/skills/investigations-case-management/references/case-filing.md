# Filing a case with the prosecutor

## Contents

- [What filing is](#what-filing-is)
- [The filing packet](#the-filing-packet)
- [Discovery: everything means everything](#discovery-everything-means-everything)
- [The filing record](#the-filing-record)
- [Clocks](#clocks)
- [Export format](#export-format)
- [What comes back](#what-comes-back)

## What filing is

Police do not charge people; prosecutors do. "Filing a case" means the agency sends its
investigation to the prosecutor's office (in Texas, the county attorney for most
misdemeanors and the district attorney for felonies; some counties have one combined
criminal district attorney) and asks for charges. The prosecutor accepts, declines or
sends it back for more work. Fine-only offenses on a citation go to municipal or justice
court instead and are not covered here.

An agency in two counties files with two sets of prosecutors, each with its own intake
rules and often its own portal. Make the receiving office a property of the filing, chosen
from an agency-maintained list, defaulted from the county of the offense location.

The statutes behind the Texas rules mentioned in this file, with article numbers and
their verification status, are in the `texas-arrest-to-court` skill. Check there before
quoting a deadline or an article number; several were renumbered in 2025.

## The filing packet

Every prosecutor's office publishes its own checklist. They vary in order and form, not
much in substance. A complete packet normally has:

| Part | Source in the RMS |
|---|---|
| Case summary or cover sheet: defendant, charges with statute and level, offense date and place, arresting and filing officer, in custody or at large, co-defendants | Generated from the case, the arrest and the charge catalog |
| Probable cause affidavit, and the arrest or search warrants with their affidavits and returns | Attached documents |
| The incident report and every approved supplement, in date order | Incident and narratives |
| Arrest report and booking information, with the state tracking number that ties the arrest to criminal history reporting | Arrest record |
| Defendant identifiers: name, date of birth, state ID number, driver licence, photo | Master name record and the as-of-arrest snapshot |
| Victim and witness list with contact details and a line on what each can testify to | Incident involvements |
| Statements: written, and the index of recorded ones | Attachments and activity log |
| Evidence list with item numbers, where each is stored and chain of custody | Property and evidence module or the external system's reference |
| Lab submissions and results, or a note that results are pending | Activities and attachments |
| Media index: body-worn and in-car video, 911 audio, photos, surveillance video, with where each is held | Links to the digital evidence system |
| Criminal history of the defendant | Never stored in the RMS as a document without the controls in `ncic-cjis`; usually the prosecutor runs it |
| Victim impact and restitution information, protective order details | Attachments |
| Offense-specific forms: DWI paperwork, family violence forms, lineup forms, juvenile forms | Attachments, by offense type |
| The disclosure statement that the agency has turned over everything | Generated; see the next section |

Design points:

- **Build the packet from the record, not by hand.** The cover sheet, lists and indexes are
  generated; the investigator only attaches what the RMS does not hold and confirms
  completeness.
- **A checklist per offense type**, editable by the agency, drives a completeness check
  before the case can be marked filed. Missing items warn or block according to a setting,
  because prosecutors accept "lab pending" on some items.
- **Charges come from the charge catalog** so the statute citation, level and state
  offense code are exact. A free-text charge on a filing is a rejected filing.
- **The packet is a snapshot.** Keep exactly what was sent, with the date, so a later
  dispute over what the prosecutor received can be answered. Later material goes as a
  dated supplemental filing.

## Discovery: everything means everything

Texas discovery law (the Michael Morton Act) obliges the state to give the defence the
materials in the case and to keep disclosing as more turns up, and it specifically reaches
anything that tends to help the accused. A later law puts a duty on the law enforcement
agency itself: when it files a case it must give the prosecutor a written statement that
everything required to be disclosed has been turned over, and it must hand over anything
discovered afterwards promptly. Article numbers are in `texas-arrest-to-court`.

Consequences for the RMS:

- **No private stash.** Investigator notes, activity entries, draft supplements that were
  never approved, struck-through entries and media indexes are all potentially
  discoverable. Do not build a "personal notes" feature that sits outside the case, and do
  not let anything be hard-deleted from a case.
- **Know what was sent.** Each item in the case carries "disclosed in filing N on date" or
  "not yet disclosed". The list of undisclosed items is the investigator's to-do list
  after every new supplement, lab report or video upload.
- **Generate the disclosure statement** from that list, naming the filing, the date and
  the certifying officer, and store the signed copy.
- **Protected information is flagged, not withheld by the RMS.** Victim pseudonyms,
  addresses of protected victims, informant identities and juvenile information travel
  under rules the prosecutor applies. The packet marks them so they are not released
  onward by accident; see `modern-policing-practices`.

## The filing record

One case can be filed more than once (two defendants, two counties, a refiling after a
return). Each filing is a child record of the case:

| Field | Notes |
|---|---|
| Filing number | System assigned within the case |
| Defendant | One per filing; a co-defendant gets a separate filing that references this one |
| Receiving office | From the agency's list |
| Charges filed | From the charge catalog, each with offense date and count |
| Custody status at filing | In custody, on bond, at large with warrant, at large no warrant |
| Filed by, filed on, method | Portal, email, hand delivery |
| Prosecutor's case or cause number | Entered when known |
| Status | Draft, filed, returned for more work, accepted, declined, disposed |
| Decision, decision date, reason | For declined: the prosecutor's reason, from a picklist plus text |
| Court disposition and date | Entered when the court case ends, if the agency tracks it |
| Disclosure statement | Reference to the stored document |

## Clocks

Two clocks make "in custody, not yet filed" the queue a supervisor must never ignore:

- A person held without the state being ready for trial within statutory periods must be
  released on bond they can make. The periods depend on offense level and start at
  detention.
- Prosecutors set their own intake deadlines for in-custody cases, usually a few days.

Store the arrest date and custody status so the system can show days in custody against
the agency's and the prosecutor's limits. Take the statutory periods from
`texas-arrest-to-court`; do not hard-code them from this file.

## Export format

- **Start with a PDF bundle**: cover sheet, table of contents, then the documents in the
  prosecutor's order, plus a media index. Every office accepts it, and it needs no
  integration. This satisfies the rule in `Documents/personas.md` that features must work
  without integrations.
- **Offer a structured export beside it** (JSON or XML of defendants, charges, persons
  and item lists) for offices with an intake portal or case management system. The
  national vocabulary for this exchange is NIEM; see `rms-interfaces`. Do not invent a
  bespoke schema where the office already publishes one.
- **Media is referenced, not embedded.** Video stays in the digital evidence system and
  is shared from there; the packet carries the index.
- The export contains criminal justice information. Generating one is an audited
  dissemination: log who, when, for which filing and to whom.

## What comes back

| Prosecutor's answer | Effect on the case |
|---|---|
| Accepted | Case status stays pending prosecution. Record the cause number. The investigator remains the contact for trial |
| Returned for more work | Filing status returned; the request becomes tasks on the case; case goes back to Active |
| Declined | Filing status declined with reason. The case may be closed. It qualifies as an exceptional clearance only if the reporting conditions are met; a decline for insufficient evidence does not |
| Reduced or changed charges | Record the charges as accepted alongside the charges as filed; do not overwrite |
| Court disposition | Recorded for the agency's own knowledge. Reporting it to the state repository is the prosecutor's and clerk's duty, not the agency's |

A declined or returned filing is feedback on the investigation. Counts of declines by
reason, by unit and offense type, are one of the few direct quality measures an
investigations commander has.
