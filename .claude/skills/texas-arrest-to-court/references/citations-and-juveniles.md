# Citations, municipal court and juveniles

Tags: **V** = verified: read in the current text on the official statute site or the DPS
site on 2026-11-22. **SC** = search-confirmed in late 2026 from the named source, exact
wording not read. **R** = recalled, unconfirmed.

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
| For a Class C misdemeanor an officer may issue a citation in place of taking the person before a magistrate. Public intoxication (Penal Code 49.02) is excluded. The subsection expressly includes a child | CCP art. 14.06(b) | V |
| For listed Class A and Class B misdemeanors an officer may issue a citation in place of arrest when the person lives in the county where the offense occurred | CCP art. 14.06(c) | V |
| The list: Health and Safety Code 481.121 and 481.1161 when punishable under subsection (b)(1) or (2) of each (the lowest possession ranges); criminal mischief (Penal Code 28.03(b)(2)); graffiti (28.08(b)(2), (3)); theft (31.03(e)(2)(A)); theft of service (31.04(e)(2)); tampering with a temporary tag (37.10); contraband in a correctional facility as a Class B (38.114); driving while licence invalid (Transportation Code 521.457) | CCP art. 14.06(d) | V. The list is by punishment subsection, so store it as catalog rows, not statute sections |
| If a person cited under art. 14.06(c) fails to appear, the magistrate issues an arrest warrant | CCP art. 15.17(g) | V |
| Whether to use cite and release for A and B misdemeanors is agency and county policy | County programs | SC |

A cited Class A or B misdemeanor is still a criminal case headed to county court and is
reportable to criminal history, but there is no booking at the time of the citation.
Fingerprinting then happens later, typically at the court appearance (R). The RMS must
not treat "citation" as meaning "Class C".

## What a citation must contain

| Rule | Source | Tag |
|---|---|---|
| A citation under art. 14.06(b) contains: (1) written notice of the time and place to appear before a magistrate; (2) the name and address of the person charged; (3) the offense charged; (4) information about alternatives to full payment of any fine or costs for a person unable to pay; (5) the admonishment below | CCP art. 14.06(b) | V |
| The admonishment must be in boldfaced or underlined type or in capital letters. Text on 2026-11-22: "If you are convicted of a misdemeanor offense involving violence where you are or were a spouse, intimate partner, parent, or guardian of the victim or are or were involved in another, similar relationship with the victim, it may be unlawful for you to possess or purchase a firearm, including a handgun or long gun, or ammunition, pursuant to federal law under 18 U.S.C. Section 922(g)(9) or Section 46.04(b), Texas Penal Code. If you have any questions whether these laws make it illegal for you to possess or purchase a firearm, you should consult an attorney." | CCP art. 14.06(b)(5) | V. Re-read 2026-11-25 (tcss.legis.texas.gov, CR.14): unchanged. Printed word for word, in bold, on the Texas citation (`StateProfile.CitationFirearmAdmonishment`). Still copy it from the statute, not from here, when putting it on a form |
| Art. 14.06(b)(4) prescribes the subject, not the wording. For a justice or municipal court, art. 45A.252(b) lists the alternatives when a defendant cannot pay immediately: pay later or in portions at intervals (art. 45A.253), discharge by community service (art. 45A.254, 45A.459, 45A.460), waive in full or part (art. 45A.257), or a combination | CCP art. 14.06(b)(4); art. 45A.252(b) | V (read 2026-11-25). The citation's default notice summarises 45A.252(b); agencies word their own with `CitationFineAlternativesNotice` |
| A citation under art. 14.06(c) contains written notice of the time and place to appear, the name and address of the person charged, and the offense charged | CCP art. 14.06(c) | V |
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
| An officer must issue a written notice to appear when the offense is speeding, use of a wireless communication device (sec. 545.4251) or an open container violation (Penal Code 49.031) and the person makes a written promise to appear. Those are the only offenses where issuing the notice is mandatory | V (sec. 543.004) |
| The written notice shows the time and place to appear, the offense charged, the name and address of the person charged and, if applicable, the licence number of the vehicle | V (sec. 543.003) |
| The appearance time must be at least 10 days after the date of arrest unless the person demands an earlier hearing | V (sec. 543.006(a)) |
| The place must be before a magistrate with jurisdiction of the offense in the municipality or county where the offense is alleged to have occurred | V (sec. 543.006(b)) |
| The person secures release by signing the written promise to appear. The signature may be captured on a duplicate form or an electronic device that can produce a copy; the officer keeps the original and gives the person the copy | V (sec. 543.005). That signing is not an admission of guilt is R |
| The officer must take the person before a magistrate immediately when the charge is failure to stop after a collision causing property damage, or when the person demands it or refuses to sign the promise to appear | V (sec. 543.002(a)) |

## Municipal and justice court

| Rule | Tag |
|---|---|
| Fine-only offenses are filed in municipal court (offenses in the city, including ordinance violations) or justice court | R |
| A written notice of a fine-only offense that has been filed with the court, with a legible copy given to the defendant, serves as a complaint to which the defendant may plead. On a plea of not guilty or a failure to appear, a complaint conforming to Chapter 45A is filed | V (CCP art. 27.14(d)) |
| The complaint's requirements are in CCP art. 45A.101, which was art. 45.019 before 2025 | V for the current article; SC for the old number |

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
| A "child" is a person 10 or older and under 17, or 17 and under 18 who is alleged or found to have engaged in delinquent conduct or conduct indicating a need for supervision by acts committed before turning 17 | Family Code 51.02(2) | V |
| Bills to raise the age to 18 were filed in 2025 | H.B. 2234, 89th Legislature | SC that it was filed; outcome unconfirmed. Make the age a setting |
| A person may not be prosecuted in criminal court for an offense committed before 17 unless the juvenile court certifies them, except for perjury, traffic offenses, fine-only misdemeanors and ordinance violations. For fine-only and ordinance offenses: no prosecution for conduct under 10, and a child of 10 to 14 is presumed incapable unless the state proves otherwise | Penal Code 8.07(a), (b), (d), (e) | V. This corrects an earlier note that said only "under 10 are not prosecuted" |
| Juvenile matters are "delinquent conduct" or "conduct indicating a need for supervision", not crimes; a child is "taken into custody", not arrested, and "referred" to juvenile court, not charged | Family Code 51.03, 52.01 | R |

The age test uses the date of the conduct, not the date of contact. A 17-year-old picked
up for something done at 16 is handled as a juvenile.

## Juveniles: custody

| Rule | Source | Tag |
|---|---|---|
| A person who takes a child into custody must, without unnecessary delay and without first taking the child anywhere other than a juvenile processing office, do one of: release to a parent, guardian, custodian or other responsible adult on a promise to bring the child to court; bring the child to the office designated by the juvenile board; to a designated detention facility; to a secure detention facility; to a medical facility; dispose of the case under sec. 52.03; or, in school hours, return the child to their campus if the school agrees | Family Code 52.02(a) | V |
| The person must promptly notify the parent, guardian or custodian, and the office designated by the juvenile board, of the custody and the reason. No number of hours is given | Family Code 52.02(b) | V; read again 2026-12-23 |
| A child may not be detained in a juvenile processing office for longer than six hours. The office is designated by the juvenile board and may not be a cell or holding facility used for other detentions | Family Code 52.025(a), (d) | V |
| The office may be used only for: returning the child to a parent or other person; completing essential forms and records; photographing and fingerprinting if otherwise authorised; issuing warnings; receiving a statement under sec. 51.095 | Family Code 52.025(b) | V |
| A child may not be left unattended there and is entitled to be accompanied by a parent, guardian, custodian or attorney | Family Code 52.025(c) | V |
| A child's written statement is admissible only if it shows the child first received warnings from a magistrate; other conditions follow in the section | Family Code 51.095(a) | V for the magistrate warning; the remaining conditions were not read |
| The juvenile court holds a detention hearing by the second working day after the child is taken into custody, and must find probable cause within 48 hours | Family Code 54.01(a), (o) | V 2026-12-23. The court's and the facility's to meet, not the arresting agency's |
| A child is held only in a processing office, nonsecure custody, a certified or secure juvenile facility, or a county jail the juvenile board has designated: the last only for a child who used, possessed or exhibited a firearm, in a county outside a metropolitan statistical area with no such facility in it or next to it, apart from adults | Family Code 51.12(a), (l), 53.02(f) | V 2026-12-23 |
| A person of 18 or more can be a respondent for what they did as a child; if not released, the juvenile court has them held in a juvenile facility, kept apart, or in the county's facility for adults | Family Code 54.02(o) to (r) | V 2026-12-23 |

## Juveniles: fingerprints, photographs and records

| Rule | Source | Tag |
|---|---|---|
| A child may not be photographed or fingerprinted without the juvenile court's consent unless the child is taken into custody, or is referred to juvenile court for conduct that is a felony or a misdemeanor punishable by jail. A parent or guardian may also consent in writing | Family Code 58.002(a), (c) | V |
| Fingerprints and other information on a child taken into custody are forwarded to DPS only if the child is referred to juvenile court within 10 days. Otherwise the agency destroys all of it, photographs and fingerprints included, unless the child is in a first offender program or on informal disposition | Family Code 58.001(c) | V |
| The head of each municipal or county agency certifies to the juvenile board by December 31 each year that the required destruction was done; the board may audit | Family Code 58.002(b) | V |
| An officer may take temporary custody of a child to obtain fingerprints or a photograph for comparison in an investigation, on probable cause. They are destroyed immediately if they do not lead to a positive comparison or identification, the parent is notified, and the event is not reported to the juvenile justice information system | Family Code 58.0021 | V |
| Law enforcement records concerning a child may not be disclosed to the public. They may be inspected or copied by a juvenile justice agency, a criminal justice agency, the child, the parent or guardian, and a school's chief executive for a threat assessment or safety plan | Family Code 58.008(b), (d) | V |
| Paper records are kept separate from adult records. Electronic records in the same system as adult records must be "accessible only under controls that are separate and distinct from the controls to access electronic data concerning adults". They are kept locally and not sent to a central state or federal depository except as the chapter allows | Family Code 58.008(b)(1)-(3) | V. The same statement in `modern-policing-practices` is tagged recalled there |
| The juvenile justice information system holds conduct that would be an offense other than a fine-only offense if committed by an adult. Reporting is on form CR-43J or electronically | Family Code 58.104(a); DPS | V for the statute; SC for the form |
| An entity receiving a juvenile sealing order must act on it: a law enforcement entity seals all records relating to the person and sends written verification to the issuing court not later than the 61st day after receipt; sealed records are accessible only by the entity's custodian of records; an inquiry is answered that no records exist; if the order's information does not identify the records, or there are none, the court is told by the 30th day. Gang records under CCP ch. 67 and sex offender registration records under ch. 62 are exempt. Inspection needs a juvenile court's order. Juvenile records are not subject to expunction | Family Code 58.252, 58.258, 58.259, 58.260, 58.265 | V 2026-11-29 for these sections; the conditions for sealing with and without application (58.253 to 58.257) were not read |

## Juveniles: fine-only offenses

| Rule | Source | Tag |
|---|---|---|
| A criminal court transfers a child's case to juvenile court unless the charge is perjury, a traffic offense, a fine-only misdemeanor or an ordinance violation, so those stay in municipal or justice court | Family Code 51.08(a) | V |
| Records relating to a child charged with a fine-only misdemeanor other than a traffic offense, including those held by law enforcement, are confidential and may not be disclosed to the public | CCP art. 45A.462 | V |
| Each justice and municipal court must adopt a youth diversion plan | CCP art. 45A.506 | V. The January 1, 2025 start date is R |
| A child in custody for a fine-only offense, if not released to a parent or taken to court, goes only to a designated place of nonsecure custody: unlocked, not a secure detention area, the child not secured to any stationary object, under continuous visual supervision, for no more than six hours | CCP art. 45A.453 | V |
| DPS is not allowed to collect referrals of Class C charges against juveniles | DPS offense codes page, citing Family Code 51.03 and 58.104(a) | V |

## Design consequences

1. **Compute "juvenile" from date of birth and offense date** using a configurable age
   range, at the time a person is given a suspect or arrestee role. Show it prominently.
   Recompute if either date is corrected, and log the change.
2. **A juvenile event is a different workflow, not a flag on an adult arrest.**
   Vocabulary (custody, referral), required fields (parent notified: who, when, how;
   time brought to the processing office; time released and to whom), forms and reporting
   all differ.
3. **Clock the processing office.** Record time in and time out; show elapsed time
   against a configurable limit. The same applies to nonsecure custody on a fine-only
   offense.
   Track the 10-day referral window too: a child taken into custody and not referred
   creates a destruction task for the prints, photographs and information held.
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
