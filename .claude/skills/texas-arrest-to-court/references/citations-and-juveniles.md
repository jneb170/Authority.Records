# Citations, municipal court and juveniles

Tags: **SC** = search-confirmed in late 2026 from the named source, exact wording not
read. **R** = recalled, unconfirmed. Verify before relying on any statement.

## Contents

- [Citation in place of arrest](#citation-in-place-of-arrest)
- [What a citation must contain](#what-a-citation-must-contain)
- [Traffic: notice to appear](#traffic-notice-to-appear)
- [Municipal and justice court](#municipal-and-justice-court)
- [Juveniles: the basics](#juveniles-the-basics)
- [Juveniles: custody](#juveniles-custody)
- [Juveniles: fingerprints, photographs and records](#juveniles-fingerprints-photographs-and-records)
- [Juveniles: fine-only offenses](#juveniles-fine-only-offenses)
- [Design consequences](#design-consequences)

## Citation in place of arrest

| Rule | Source | Tag |
|---|---|---|
| For a Class C misdemeanor an officer may issue a citation in place of taking the person before a magistrate. Public intoxication is excluded | CCP art. 14.06(b) | SC (statute mirror summary) |
| For certain Class A and Class B misdemeanors an officer may issue a citation in place of arrest when the person lives in the county where the offense occurred | CCP art. 14.06(c) and (d) | SC (statute mirror summary; a county cite-and-release flyer) |
| The eligible offenses are listed in the statute. Entries seen: contraband in a correctional facility when a Class B misdemeanor, and driving while licence invalid | Same | SC for those two. The rest of the list is recalled as low-level marijuana possession, criminal mischief, graffiti and theft in the lower value ranges, and theft of service: R |
| Whether to use cite and release for A and B misdemeanors is agency and county policy | County programs | SC |

A cited Class A or B misdemeanor is still a criminal case headed to county court and is
reportable to criminal history, but there is no booking at the time of the citation.
Fingerprinting then happens later, typically at the court appearance (R). The RMS must
not treat "citation" as meaning "Class C".

## What a citation must contain

| Rule | Source | Tag |
|---|---|---|
| A citation under art. 14.06(b) contains written notice of the time and place to appear before a magistrate, the name and address of the person charged, and the offense charged | CCP art. 14.06(b) | SC (search summary of the statute; TMCEC summaries list the same items for traffic notices) |
| It also contains a statutory admonishment, in prescribed form and wording, that a conviction for a misdemeanor involving family violence may make it unlawful to possess or purchase a firearm or ammunition under federal law and Penal Code 46.04(b) | CCP art. 14.06(b) | SC (H.B. 1644, 81st Legislature, bill text and analysis). A 2023 bill proposed changing "purchase" to "acquire"; whether it was enacted is unconfirmed, so take the wording from the current statute |
| Other statutes add required notices to citations for particular situations | TMCEC publishes a list, "Citation Requirements" (2025 edition seen) and an earlier "What does the law require be printed on a citation" | SC that the list exists; contents not read |

The Texas Municipal Courts Education Center list is the practical checklist for printed
citation content. Obtain the current edition and reconcile the printed citation against
it line by line; do not assemble the notices from memory. The repo already holds a
form-fidelity review of the printed Texas citation in
`Documents/texas-citation-fidelity-review.md`, which is about layout, not legal content.

## Traffic: notice to appear

Transportation Code Chapter 543, Subchapter A.

| Rule | Tag |
|---|---|
| For speeding (and the other offenses the section lists), the officer must issue a written notice to appear if the person makes a written promise to appear. Those are the only offenses where issuing the notice is mandatory | SC (legislature's statute page for sec. 543.004, amended effective September 1, 2023) |
| The written notice contains the time and place to appear, the offense charged, the name and address of the person charged and, if applicable, the licence number of the vehicle | SC (TMCEC summary of sec. 543.003) |
| The appearance time must be at least 10 days after the date of arrest unless the person demands an earlier hearing | SC (sec. 543.006(a) quoted in search results) |
| The place must be before a magistrate with jurisdiction of the offense in the municipality or county where the offense is alleged to have occurred | SC (sec. 543.006(b) quoted) |
| The person secures release by signing the promise to appear; signing is not an admission of guilt | R (sec. 543.005) |
| In some situations the officer must take the person before a magistrate instead | R (sec. 543.002) |

## Municipal and justice court

| Rule | Tag |
|---|---|
| Fine-only offenses are filed in municipal court (offenses in the city, including ordinance violations) or justice court | R |
| A citation can serve as the charging instrument for the purpose of a plea; if the defendant pleads not guilty or does not appear, a sworn complaint is filed | R (CCP art. 27.14(d)); a search did not surface the text |
| The complaint's requirements are in CCP art. 45A.101, which was art. 45.019 before 2025 | SC (search summary of the revision) |

What the court needs from a citation, whether by paper, export or interface: citation
number, defendant identity and address, driver licence number, state and class,
commercial licence and commercial vehicle indicators, vehicle and plate, offense with
statute or ordinance citation, date, time and location, speed and zone for speeding,
school zone, construction zone with workers present, crash involvement, proof of financial
responsibility shown or not, officer name and ID, court date and location, and the
defendant's signature (R; reconcile with the court's own intake specification).

Much of this is already modelled in `Citation`, `CitationOffenseDetails`,
`CitationTexasDetails`, `CitationVehicle` and `CitationViolationFlag`.

## Juveniles: the basics

| Rule | Source | Tag |
|---|---|---|
| A "child" for juvenile law is a person 10 or older and under 17 at the time of the conduct (and those under 18 still under juvenile court jurisdiction for earlier conduct). A 17-year-old is an adult for criminal law | Family Code 51.02(2) | SC (bill drafts from 2024 and 2025 show "under 17" as the existing text being amended) |
| Bills to raise the age to 18 were filed in 2025 | H.B. 2234, 89th Legislature | SC that it was filed; outcome unconfirmed. Make the age a setting |
| Children under 10 are not prosecuted | Penal Code 8.07 | R |
| Juvenile matters are "delinquent conduct" or "conduct indicating a need for supervision", not crimes; a child is "taken into custody", not arrested, and "referred" to juvenile court, not charged | Family Code 51.03, 52.01 | R |

The age test uses the date of the conduct, not the date of contact. A 17-year-old picked
up for something done at 16 is handled as a juvenile.

## Juveniles: custody

| Rule | Source | Tag |
|---|---|---|
| A person who takes a child into custody must act without unnecessary delay and without first taking the child anywhere other than a juvenile processing office, choosing among options the statute lists: release to a parent or guardian, bring before the designated juvenile court office, a detention facility, a medical facility, and others | Family Code 52.02 | SC (older statute compilations; one secondary source placed the phrase in 52.01) |
| The parent or guardian must be notified promptly, with the reason | Family Code 52.02(b) | R |
| A child may be held in a juvenile processing office for no more than six hours | Family Code 52.025(d) | SC (2005 and 2009 compilations and secondary guides agree) |
| The office may be used only for listed purposes: returning the child to a parent, completing essential forms and records, photographing and fingerprinting where authorised, issuing warnings, receiving a statement | Family Code 52.025(b) | SC (same) |
| A child may not be left unattended there and may be accompanied by a parent, guardian or attorney | Family Code 52.025(c) | SC (same) |
| A child's statement is admissible only under strict conditions, generally including warnings by a magistrate outside the presence of officers | Family Code 51.095 | R |

## Juveniles: fingerprints, photographs and records

| Rule | Source | Tag |
|---|---|---|
| A child may not be photographed or fingerprinted without the juvenile court's consent unless an exception applies | Family Code 58.002 | SC (statute opening words quoted; the exception list was cut off) |
| The main exception is a child taken into custody or referred for conduct that is a felony or a misdemeanor punishable by confinement | Family Code 58.002 | R |
| Temporary fingerprints or photographs taken only to identify a child must be destroyed immediately once identity is determined or cannot be | Family Code 58.0021 or 58.001 | SC (statute excerpt) |
| Law enforcement records about a child are confidential and may be inspected only by listed parties, including juvenile justice agencies | Family Code 58.008 | SC (statute excerpt) |
| Those records must be kept separate from adult records, and electronic records must be kept separately or under controls that limit access | Family Code 58.008 | R; the same statement is in `modern-policing-practices` also tagged recalled |
| Juvenile referrals are reported to the state Juvenile Justice Information System, not the adult criminal history file, on form CR-43J or electronically | Family Code ch. 58 subch. B; DPS | SC (DPS decks) |
| Juvenile records are sealed automatically or on application when conditions are met, and law enforcement must act on a sealing order | Family Code ch. 58 subch. C-1 | R |

## Juveniles: fine-only offenses

| Rule | Source | Tag |
|---|---|---|
| A child accused of a fine-only offense (other than public intoxication) is handled in municipal or justice court, not juvenile court, though the court may transfer some cases | Family Code 51.08; CCP ch. 45A | R |
| Records of a child's fine-only case are confidential | CCP former art. 45.0217 and 44.2811, renumbered in 2025 | R |
| Courts must have a youth diversion plan for children accused of fine-only offenses, effective January 1, 2025 | H.B. 3186, 88th Legislature | R; a search did not confirm it |
| Custody rules for a child held on a fine-only offense appear in CCP art. 45A.453, formerly art. 45.058 | Statute mirror titles | SC that the article exists at that number; content not read |
| DPS does not collect Class C referrals of juveniles | DPS material | SC |

## Design consequences

1. **Compute "juvenile" from date of birth and offense date** using a configurable age
   range, at the time a person is given a suspect or arrestee role. Show it prominently.
   Recompute if either date is corrected, and log the change.
2. **A juvenile event is a different workflow, not a flag on an adult arrest.**
   Vocabulary (custody, referral), required fields (parent notified: who, when, how;
   time brought to the processing office; time released and to whom), forms and reporting
   all differ.
3. **Clock the processing office.** Record time in and time out; show elapsed time
   against a configurable limit.
4. **Gate fingerprints and photographs.** Before a mugshot or print record is attached to
   a juvenile, require the basis (qualifying conduct, court consent, identification only).
   Identification-only images get a destruction task.
5. **Separate and restrict the records.** Juvenile events and the child's master record
   entries arising from them carry the Juvenile restriction described in
   `agency-structure-and-permissions`, and are excluded from public release, blotters and
   ordinary exports.
6. **Never send a juvenile event down the adult reporting path.** No adult TRN queue, no
   adult filing packet. Route to the juvenile queue.
7. **Support sealing.** Be able to find every record, image, narrative, audit entry and
   export concerning one juvenile matter and apply the order. Design this with
   `modern-policing-practices` open.
8. **Citations to juveniles** keep the citation workflow but add the confidentiality
   restriction and whatever the court's diversion process requires.
9. **Printed citation text is versioned content,** stored with an effective date, and the
   citation keeps the version it was printed with.
