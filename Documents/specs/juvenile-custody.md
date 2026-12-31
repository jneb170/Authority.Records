# Juvenile custody on the arrest

Post-MVP queue item 6. It answers finding P7 of the Patrol review (19 December 2026): a juvenile's arrest is an adult's arrest
with a restriction on it. Nothing asks for the processing office, the parent, or what became of the case. Built on the custody
record of [arrest to court](arrest-to-court.md) (its D15 left juveniles out for this item). Not a roadmap core item, so the core
figures do not change.

## Progress

- [x] **PR 1: the record, its rules and clocks, on the server.** A juvenile's own answers and parts on the custody record, three
      clocks, five settings, two picklists, the list's filter, the arrest report print, the court order package. One additive
      migration. Opus `xhigh`, 3 rounds.
- [x] **PR 2: the screens.** The custody section for a juvenile, with its clocks and warnings; "Juvenile needs someone" on the
      arrest list; where the juvenile went on the new-arrest form; the demo's juvenile
      arrest and its two lists. And, on the server, a parent who is a protected victim is shown by their pseudonym (D12). No migration.
      Opus `high`, 2 rounds, one of them by an Opus `xhigh` reviewer.

## What the law says

Read on 23 December 2026 in the state's own copy (tcss.legis.texas.gov, the source of statutes.capitol.texas.gov).

| Fact | Source |
|---|---|
| A child is a person of 10 to 16, or of 17 for what they did before 17 | Family Code 51.02(2) |
| Taking a child into custody is not an arrest, but for deciding whether it was lawful | Family Code 52.01(b) |
| Without unnecessary delay, and without first taking the child anywhere but a juvenile processing office, the officer: releases them to a parent, guardian, custodian or other responsible adult who promises to bring them to court; brings them to the juvenile board's office, a designated detention facility, a secure detention facility or a medical facility; disposes of the case under 52.03; or returns them to their school while it is in session | Family Code 52.02(a) |
| The officer promptly tells the parent, guardian or custodian, and the office the juvenile board names, that the child was taken and why. No number of hours is given | Family Code 52.02(b) |
| No more than six hours in a juvenile processing office, and never left unattended there | Family Code 52.025(c), (d) |
| The same six hours in nonsecure custody for a fine-only offense; a citation may be given instead | CCP 45A.453(f), (h) |
| A child's statement in custody needs a magistrate's warnings first | Family Code 51.095(a) |
| If the child is not referred to juvenile court on or before the tenth day after the day they were taken into custody, the agency destroys all information about it, photographs and fingerprints included, unless the child is in a first offender program (52.031) or on informal disposition (52.03) | Family Code 58.001(c) |
| The juvenile court's own times: a detention hearing by the second working day, and a finding of probable cause within 48 hours | Family Code 54.01(a), (o) |
| A child is held only in a processing office, nonsecure custody, a certified or secure juvenile facility, or, in a county outside a metropolitan area with none near, a county jail that the juvenile board has designated and that keeps children apart from adults, and then only for a child who used, possessed or showed a firearm | Family Code 51.12(a), (l), 53.02(f) |
| A grown person can still be a respondent for what they did as a child. If not released, they are held in a juvenile facility, kept apart, or in the county's facility for adults | Family Code 54.02(o) to (r) |

**Not verified**, so nothing depends on it: the federal limits on holding a juvenile securely (34 U.S.C. 11133), any local plan of a
juvenile board, and what a 2027 session changes.

## Decisions

Builder decisions; the owner may change any of them. Questions 1 to 4 were put to the owner on 23 December 2026 with the
recommendations below, which stand because no answer had come: D3, D6 and D7 twice.

| # | Decision |
|---|---|
| D1 | **The same custody record.** A juvenile's parts are columns of `ArrestCustody`, empty on an adult's. So what holds for that record holds here: no lock, no amendment, its own version, every status but archived, saved whole |
| D2 | **Whose arrest is a juvenile's custody**: one restricted as a juvenile's, of a person who was a child for the conduct by the law's age (17 in Texas; the agency's own where the state has none on file) and was under 18, or that age where it is higher, when taken. Every linked incident and every charge's offense date counts, as for the restriction. **A person of 18 or more arrested for what they did as a child** keeps the restriction, has the adult's answers, the jail among them, and no clocks: the juvenile court decides their detention, not a magistrate. They may be held in a juvenile facility: that is "Turned over to another agency", with its name. An agency that keeps older persons' records as a juvenile's (`AdultCriminalAge` above the law's) does not make children of them: their arrests stay restricted, with the adult's answers and the adult's clocks, because by law the jail and the magistrate are theirs and no setting takes a legal limit away |
| D3 | **A juvenile has answers of their own**: juvenile processing office, released to a parent or other adult, juvenile facility, returned to school, hospital, cited and released, turned over to another agency. **Jail and "released without charges" are not offered and are refused.** The Family Code names where a child may be taken, and the ordinary jail is not among them; a child is released to somebody. The rare county jail that a juvenile board has designated is a juvenile facility on the agency's own list, which also keeps the message that tells a jail of an adult's arrest from being sent. A child booked as an adult before anybody knew their age is answered with where they went then |
| D4 | **An adult's answer already on a juvenile's record stands and is pointed out.** It happens when a date of birth or an offense date is corrected after the save. It is never changed or hidden, because it says where the child really was; the page says that it cannot stand. The other way round is the same: a juvenile's parts on an arrest that proves to be an adult's are shown, may be cleared, and take no more. By then the arrest is open to everybody who reads arrests, so the relatives' names and the note are shown only to those who may see juveniles' records; anybody else is told that they are withheld, and their save leaves them: it may not name anybody, right or wrong, nor take the whole record back. Only whom the juvenile was released to goes, as for everybody, when another answer is given that does not ask it (but a protected victim's name, D12). The same names are kept from them in a court order's free-text review. An adult's clocks do not run under a juvenile's answer that says the agency holds nobody, so the page points that answer out too. What only an adult is asked under an answer both have (a magistrate at a hospital) is still shown and kept |
| D5 | **The adults are named by a fixed relation**: parent, guardian, the adult they live with (the law's custodian), other responsible adult. The first three are those who must be told; the fourth may take the child home and is not enough for the notice. The name and the note are free text about people who are not on the report, so they are not looked up in the name index, and no message or event of the audit log has either: only the old and new values do, shown to who may open the arrest ([1.4](1.4-complete-audit.md#old-and-new-values)) |
| D6 | **Two clocks from the custody itself.** *In the processing office*: from the arrival recorded, else from the arrest, to leaving it. The limit is the law's six hours, or fewer by the agency's setting. *Parent or guardian told*: from the arrest to being told, or to going home with one of the first three of D5. The law says "promptly" and gives no hours, so **the agency's setting says from when it is pointed out: two hours**, 1 to 24, and no page calls that a legal limit. Where somebody left the office with no time recorded there is no clock but a warning, because hours that nobody recorded must not look like a measured time |
| D7 | **What became of the case is a fixed answer with its time**: referred to juvenile court, sent to a justice or municipal court (a fine-only offense), handled without referral (informal disposition), first offender program. A third clock runs to the end of the tenth day after the arrest's day, in the arrest's own zone, and stops at that time. **It only reminds: nothing is destroyed or marked for destruction**, because a wrong date would lose a record that cannot come back, and what is destroyed, by whom and with what proof is records work of its own. **The juvenile court's own times are not tracked**: they are the court's and the facility's to meet |
| D8 | **What disagrees is said, not refused**: a summons with a juvenile at the processing office or a facility, the NIBRS disposition of a person under 18 (H, handled within the department; R, referred) against D7, and D4 and the unrecorded leaving of D6 |
| D9 | **An arrest nobody has answered for** shows its clocks for seven days, and its referral for seven days after the limit, unless its type says that the agency holds nobody (arrest to court, D15). A juvenile cited and released has none, unless they were at the processing office. An archived arrest shows only what was met |
| D10 | **State-neutral.** The six hours, the ten days and the citations of law come from the state's profile (`StateProfile`), for Texas only. Elsewhere no limit is set and no law is cited: the hours in the office are shown without a limit, and the referral clock is not there until the agency sets its days |
| D11 | **Nothing widens who sees a juvenile's record.** The parts are behind `arrest.read` and the arrest's own restriction, saved with `arrest.write` and its scope; the list's filter names only what the reader may see; the export leaves a juvenile's rows out for everybody, with this filter too, and a print marks the person as a juvenile, both by the restriction itself beside the dates they read (a file or a print looked at the primary incident only, and the restriction counts every linked one); the audit log withholds rows about a restricted record, and holds none of the names or the note even then |
| D12 | **A parent who is a protected victim is shown by their pseudonym.** A child's parent can be a victim, with a pseudonym, of the very report the arrest is linked to. A reader without `records.pseudonym` is shown the parent's name, the note and whom the child was released to with that victim's details replaced, as a narrative of the arrest shows them; a reader who holds it sees the true name and the view is on the audit row. A default the owner may change ([rulings](../rulings/juvenile-custody.md)) |

## Not in this item

- **Destroying what 58.001(c) orders destroyed**, and the yearly certificate to the juvenile board (58.002(b)). The records release and
  retention items own destruction.
- **Telling the school** (CCP 15.27, within 24 hours). Recommended as the next piece of juvenile work: it has its own list of offenses, its
  own recipients and a written notice.
- **A log of who stayed with the child** in the processing office, and of a secure hold. The federal limits are not verified.
- **Basis for photographs and fingerprints** of a child (58.002). Mugshots are not held back for a juvenile beyond the restriction.
- **A child who is a ward** (Family Code 52.011: the court is told).
- **The incident's own date for the restriction.** An incident with no occurred time still counts from its creation, not its report time
  ([when it happened](when-it-happened.md), "Not in either PR"). A change to who sees what is its own PR.

## As built

### PR 1: the record, its rules and clocks

**The rules.** `ArrestCustodyAnswers.For(juvenile)` says which answers are offered and `FieldsOf` what each takes; `ArrestCustody.Set(…, juvenile)`
and `ArrestCustody.Juvenile.cs` hold the record to them. `JuvenileRule.IsInCustodyAsOne` decides D2, and `JuvenileCustody` (Application) asks it
with every date there is, reading them only to decide. A part that the answer does not ask for is refused when it is new and stands when it was there
(D4). Taking the answer back clears everything, as on an adult's.

- Under every answer: the processing office with its arrival and leaving, the parent's name, relation, when told and a note, when the juvenile
  court's office was told, the magistrate's warnings before a statement and who gave them, what became of the case and when.
- Released to an adult: who, their relation, whether they promised to bring the child to court. Juvenile facility: which one, with "Handed over at".
- A time is never in the future nor before the arrest, leaving is not before arriving, and a time needs what it is the time of (a case handled at
  a time names how).

**The clocks.** `JuvenileCustodyClocks` works them out for one arrest. They are in the answer's `juvenile.clocks`; its top-level `clocks` are an adult's
and empty here. At the limit is in time, a second after is past, as for an adult's. The list asks the same code for the arrests that can still have one
open, and not the database: a date of birth, the offense dates and the arrest's zone decide it. **Known cost:** each use of
that filter reads every juvenile's arrest that has an answer but no time for the parent told or none for what became of the case, whichever clocks the agency
uses. The custody limits' filter reads only those nobody has answered for and those in the processing office, and none where the agency sets no hours.

**The API.** `GET` and `PUT /arrests/{id}/custody` gained `juvenile`. A save without it leaves the parts of a juvenile's record as they are, but for those
the new answer does not take. A refusal is named for its field (`Juvenile.ParentToldAt`; `arrest.custody.parent-told-at`). `GET /arrests` and its export
gained `juvenileDue`: a clock due or past. `pastCustodyLimit` also finds a juvenile past the processing office's limit.

**The settings** (area "Arrests"): `JuvenileProcessingHours` (6 in Texas, fewer allowed, not more), `JuvenileProcessingWarningHours` (2),
`JuvenileParentNoticeHours` (2; 1 to 24), `JuvenileReferralDays` (10 in Texas, fewer allowed), `JuvenileReferralWarningDays` (3). **The picklists**
`JuvenileProcessingOffice` and `JuvenileFacility` are the agency's own places and start empty.

**Prints and packages.** The arrest report prints a juvenile's parts, "Not recorded" where no parent is said to have been told nor took the juvenile home, and never a clock. Under a
pseudonym the relatives' names and the note are withheld, because a parent's name says who the child is. A release copy has none of it, and is refused for a
juvenile's record, one that another linked report makes a juvenile's included. The court order return package holds all of it, or is refused to somebody
the relatives' names are withheld from (D11), and the free-text review reads the four typed texts.

**A jail's message** (`arrest-for-booking`, 1G.0 PR 12a) goes only for the answer "Taken to jail", so none goes for a juvenile answered from now on.

**The migration** (`AddJuvenileCustody`) adds 16 columns to `ArrestCustodies`, all of which may be empty, and changes no row. The image before it reads and
writes the table as it did; a save by that image leaves the new columns alone.

### PR 2: the screens

**The custody section** (`web/src/features/arrests/ArrestCustody.tsx`, with a juvenile's own parts in `JuvenileCustody.tsx`, what is typed in
`custodyForm.ts` and the clocks' sentences in `custodyClocks.ts`). Nothing there says who is a juvenile or which law applies: the answers, the
fields, the choices, the clocks and the law come with the read.

- A juvenile's parts are under four headings on the record and on the form: processing office, parent or guardian, juvenile court, statement. On the
  record, whether a parent and the court's office were told and what became of the case are always said; a group nobody filled in is left out. A juvenile
  released to a parent, guardian or the adult they live with shows that this told them.
- The parent's clock says "Not told yet", never "past the limit": the hours are the agency's own. The processing office's says when it counts from
  the arrest because the arrival is not recorded. The referral says its day, and once past that nothing is deleted by itself.
- A field that stands from before a correction (a magistrate's time on a juvenile at a hospital) is shown and goes back with the save, so a save of
  something else does not clear it.
- **An arrest that is no juvenile's any more** (`applies: false`) has an adult's answers and form. What was recorded stays, is shown apart as "Recorded as a
  juvenile's", and goes when "Clear what is recorded as a juvenile's" is ticked. Where the relatives' names are withheld (D11) a line says so.
- A text that names a protected victim (D12) is read-only, with the same hint as a narrative's.

**A new arrest** offers a juvenile's answers, without the jail, when the dates entered (the date of birth on the arrestee's name record, the arrest, the
charges' offense dates) make them one (`isJuvenileArrest`, the rule of `JuvenileRule.IsInCustodyAsOne`), and asks the processing office, the juvenile
facility or the school under the answer. The incident's own dates are not on the form, so the server can still know better: its refusal then opens the
custody section, as before, without the answer it refused.

**The arrest list** has "Juvenile needs someone" for everybody who reads arrests: an officer without `restricted.juvenile` finds the
juveniles' arrests they took part in, and nothing else.

**The API.** `juvenile.victimWithheldIn` names the texts shown with a victim's details replaced; a save sends them back as shown and they stay as recorded,
any other text is a 400 on its field, a right guess and an emptied one alike, and the record cannot be taken back over them, nor "Released to" by another
answer, by a reader from whom all the names are withheld (D4) either. Nor can a reader without the permission take the arrest off the incident whose pseudonym replaces a name in the record (`arrest.custody.pseudonym`), as with a field contact (one from whom all the names are withheld cannot whoever they name, so that the refusal does not say that a relative is the victim), nor one whose pseudonym hides a narrative's words or a file of the arrest's (`arrest.pseudonym`, 1.19's 1.27 follow-up). `GET /agency/settings` gained
`juvenileCustodyUnderAge`. A pseudonym withdrawn on a linked incident, or the arrest taken off one, gives the custody record a new version, so a form opened before
it cannot save the replacement as the name. The arrest report's print is unchanged: it puts the pseudonym in itself, whoever prints it.

**The demo** (`DemoJuvenileCustody`) has one juvenile, at the processing office with nobody told yet, on a directive of the juvenile court, so with no
incident. It is seeded after the weeks' arrests, which keep numbers 10000 to 10003.
