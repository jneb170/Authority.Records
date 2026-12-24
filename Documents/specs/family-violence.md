# Family violence section on the incident

Post-MVP queue item 7. It answers finding P5 of the Patrol review (19 December 2026): family violence is only a NIBRS Y or N, while a family
violence call has facts that a sergeant and the prosecutor check every time. Not a roadmap core item, so the core figures do not change.

## Progress

- [x] **PR 1: the record, on the server.** The answer and the section, each victim's notice and injuries, what is still owed, the check before
      a report is submitted (off by default), the lethality setting, the incident report print, court orders, the public lists. One additive
      migration. Opus `xhigh`, 3 rounds.
- [x] **PR 2: the screens.** The section on the incident, the check before submit on by default for Texas, a label for each point, a demo
      incident that has it, and a linked arrest's own mark as a sign of it (D9). No migration. Opus `high`, 2 rounds, one of them by an Opus `xhigh`
      reviewer.

## The law

Read on 23 December 2026 in the state's own copy (tcss.legis.texas.gov, the source of statutes.capitol.texas.gov).

| Fact | Source until 31 March 2027 | From 1 April 2027 |
|---|---|---|
| An officer who investigates a family violence allegation, or answers a disturbance call that may involve it, advises **any possible adult victim**, and gives them the written notice that the Health and Human Services Commission adopts (Human Resources Code 51A.003) | Code of Criminal Procedure (CCP) 5.04(b) | CCP 5A.006(a) |
| The officer finds out whether the address of a person involved is a licensed or verified foster home listed in TCIC | CCP 5.04(a-1) | CCP 5A.005 |
| The officer makes a written report: suspect and complainant; date, time and location; **visible or reported injuries**; what happened and its disposition; **whether the suspect is in the state military forces or on active duty** | CCP 5.05(a) | CCP 5A.009(a) |
| A foster home at the location, or at the known address of a person involved, adds a report to the Department of Family and Protective Services within 24 hours of the start of the investigation or the call | CCP 5.05(a-1) | CCP 5A.009(c) |
| A suspect in the military adds a written notice to the staff judge advocate or the provost marshal | CCP 5.05(a-2) | CCP 5A.009(b) |
| Each agency sets a departmental code to find family violence reports by | CCP 5.05(b) | CCP 5A.010(a) |

The move is H.B. 1610 (89th Leg., ch. 202), which repeals chapter 5 and adds chapter 5A with no change of substance.

| Fact | Source |
|---|---|
| After an arrest for family violence the magistrate **must** issue an order for emergency protection if the offense also involves serious bodily injury to the victim, or a deadly weapon used or shown during an assault. Otherwise the magistrate may, on their own motion or when the victim, the victim's guardian, a peace officer or the prosecutor asks | CCP 17.292(a), (b) |
| Assault of a family or household member or a dating partner is a third degree felony with a listed earlier conviction, or by impeding breath or circulation; a second degree felony with both | Penal Code 22.01(b)(2), (b-3) |
| Aggravated assault of such a person, with a deadly weapon and serious bodily injury, is a first degree felony | Penal Code 22.02(b)(1)(A) |
| Violating a protective order, doing so repeatedly, and continuous family violence are offenses of their own | Penal Code 25.07, 25.072, 25.11 |
| Who is family, household or a dating partner | Family Code 71.0021, 71.003 to 71.006 |

**Not verified**, so nothing depends on it: that any Texas statute asks for a lethality assessment (none was found in the chapters read: it is
agency practice); the HHSC notice's own text and form; what DPS wants reported under 5.05(e); and what a 2027 session changes.

## Decisions

The five marked "ruled" are the owner's, of 23 December 2026 ([rulings](../rulings/family-violence.md)). The rest are builder decisions the
owner may change.

| # | Decision |
|---|---|
| D1 | **The first question is Yes, Possible or No** (ruled), and the state's NIBRS family violence indicator (T2) follows it: Yes and No set it, Possible leaves it to the relationships as before. The officer's own answer in the NIBRS section still goes first. The answer does not make the indicator apply to an offense it does not apply to. The section can be answered on any report, one with no sign of family violence too |
| D2 | **State-neutral.** The section is every agency's. The law cited beside a question, the foster home and the military come from the state's profile (`StateProfile.FamilyViolenceLawOn`), for Texas only, by the number the law has on the day of the report. Where a state has none on file nothing is cited, those two are not asked, and nothing is said of a felony level or a mandatory order. A part answered before the agency's state was corrected stays until somebody clears it |
| D3 | **The written notice is a time, or a reason from a list** (ruled): the victim is a child, was not there, refused it, needed medical care, or another reason that the narrative tells. Never both. It is asked for every victim listed. A suspect's or an arrestee's entry is not a victim's: somebody who is both is on the report as each. "The victim is a child" is not checked against the date of birth, because the refusal would tell a protected person's age |
| D4 | **Injuries are what the officer saw or was told**: none, reported, visible, serious bodily injury; and whether they were photographed. Impeding breath or circulation is its own yes or no |
| D5 | **Earlier violence between them** is yes, no or not known. It is what the officer was told or found, and it is not a conviction |
| D6 | **Who asked for the emergency order** is one of those the law lets ask: an officer, the victim, the guardian, the prosecutor, or nobody. That the order is **mandatory is worked out and never stored**: a deadly weapon, or a victim with serious bodily injury |
| D7 | **What is still owed is pointed out, not refused**: a notice not answered, injuries not photographed, the 24-hour report (due, then past), the military notice, a lethality assessment. What follows from the answers is said beside them: the breathing felony, the mandatory order, a "no" that a relationship contradicts, and how many victims with a family relationship are not listed. Those are counted and not named, because which of the report's people it is could tie a pseudonym to a NIBRS segment |
| D8 | **The lethality assessment is a setting, off by default** (ruled): `FamilyViolenceLethality`. High danger, not high danger, declined, not done. The score and the questions are not kept |
| D9 | **When the section is put to the officer** ("signaled"): a victim's relationship to an offender is family, dating or household; a charge is family violence by its own statute; the officer said so in the NIBRS section; or a linked arrest has a charge its officer marked as family violence, or one that is so by its own statute and that nobody has answered for. The arrest is a sign only to somebody who may see it, and not once it is voided (PR 2; a builder default, the owner was asked and has not answered). **It prints on the agency's own incident report and is left out of public release copies** (ruled). The print has what is recorded and not what is owed, because a printed list is wrong once somebody has done it. With nothing answered and no sign of family violence it is left out whole, so a burglary report says nothing about it |
| D10 | **It names nobody, and has no free text.** A victim is the report's own entry for the person; the read gives its id, role and number ("Victim 1"), and so does the print, whose persons table keeps the pseudonym rule by itself. So the pseudonym rules hold on the screen, the print, the search (there is nothing to find) and the audit log, which says that the victims, their notice or the "answers" changed: a finer name, or one of its own for the first question, would say that the answer is not "no" |
| D11 | **It is part of what the report says**: saved with `incident.write` under the lock, inside an amendment on an approved report, and frozen while a report waits for review. It is saved whole, with its own version. It is a record of its own, not columns of the incident, because every list would load it |
| D12 | **A victim the reader may not see is left out of everything they get**, as from the report's people: the read, what is owed, the count of those not listed and the check before submit, which then asks for a victim although one is recorded. A save that names such a person is refused with the words for one who is not on the report. Their save leaves that victim as recorded and is never refused for one, not even for a "no" that does not go with what is recorded, because the refusal would say that there is somebody. Whoever may see the victim then sees both, and has to settle it with their own save |
| D13 | **"No" keeps only the notice**, because the law owes it on any call that *may* involve family violence, whatever the officer then finds |
| D14 | **Required before submit** (ruled): `IncidentRequiredFields` takes "FamilyViolence". Where it is asked, a report that shows signs of family violence needs the answer, and one answered Yes or Possible needs its victims and each one's notice. **On by default for Texas** since PR 2, and off elsewhere, where an agency can choose it. An agency that saved its own list of required fields keeps that list. Closing asks the same, so a Texas report opened before the default needs its section before it closes, and so does the approval of a draft, so one that waited for review when the default came is returned for its section |
| D15 | **The public lists keep more back.** The media blotter reduces a report answered Yes **or Possible**, in every state; and in Texas one answered No that a relationship contradicts, unless the officer's own NIBRS answer settles it. The agency's figures count by the answer: Yes and No, in every state, on a report with a crime against a person or a robbery, and the reports' own words for how family violence is counted say so |
| D16 | **Court orders.** The section goes with its report, and a victim's row with their entry on it. When an offender is taken out of a report that stays, the earlier violence, who asked for the emergency order (an arrest comes before one), the suspect's military service and its notice are emptied, because nothing there says whose they are; the rest is the victim's or the place's and stays, the foster home with it, which names nobody. The section gets a new version, so one read before the order cannot be saved over it. Where a mistaken identity order puts somebody else in a victim's place on the report, the section does not follow, and that victim is entered in it again |

## Not in this item

- **The departmental code of 5.05(b) as a list filter.** The answer is on the incident for it; the list, its export and the saved views are a small
  item of their own.
- **The victim's free copy** of the report's basic facts (5.05(f)): the records release's.
- **The notice itself**, to print or hand over, and the HHSC text.
- **A lethality form** with its questions and score.
- **The prosecutor's packet.** A case filing carries no family violence section, and a change to one is not offered as more to disclose. The incident
  report print has it, for the agency to send with the filing.
- **The order itself**: a protective order the agency receives has its own record (`Documents/specs/1.18-protection-orders.md`).

## As built

### PR 1: the record, on the server

**The rules** are in the domain and ask no database. `FamilyViolenceEntry` is a whole section as a save gives it: `Problems` is everything a save is
refused for, `Changes` what the audit log says changed, `OrderMandatory` and `IsComplete` D6 and D14. `FamilyViolencePoints.Of` is D7,
`FamilyViolenceCall.IsSignaled` D9, `FamilyViolenceLaw` D2 with both sets of article numbers. `Incident.FamilyViolenceAnswer` holds the answer;
`IncidentFamilyViolence` the rest, with one `IncidentFamilyViolenceVictim` a victim. `IncidentFamilyViolence.Set` saves both or neither.

- A time is never in the future nor before the incident, to the minute. One saved before is not measured again, so a correction of the incident's own
  time does not block a save of something else.
- A person whose role on the report changes gets a new entry there; the section follows it (`FamilyViolenceSections.FollowAsync`). One taken off the
  report, or who turns out to be a suspect, is no longer read, printed or counted, and the next save of the section leaves them out for good. Until
  then, a suspect put back in another role has what was recorded of them again.
- Two first saves at once: the second is told that somebody else changed the section (`AppDbContext.IsFamilyViolenceRace`).

**The API.** `GET` and `PUT /incidents/{id}/family-violence`. The read holds the choices, the points and the law, so a client knows no rule. A refusal is
on its field (`Victims[0].NoticeGivenAt`; code `incident.family-violence.notice-given-at`). No answer clears the section. `GET /incidents/{id}/readiness`
can say `FamilyViolence`.

**Permissions.** `incident.read` and `incident.write`, with the incident's own scope and restrictions. No new permission. The view and the save are on the audit
log by the incident; what was sent is not kept (`AuditRedact`).

**The print** has a section "Family violence", after the offenses, that a print can leave out like any other; it is logged as printed only when it was.
The court order return package leaves it out where it is empty.

**The migration** (`IncidentFamilyViolence`) adds the column `Incidents.FamilyViolenceAnswer`, which may be empty, and the tables `IncidentFamilyViolences`
and `IncidentFamilyViolenceVictims`. It changes no row, and the image before it runs on it: a save by that image leaves the answer alone.

### PR 2: the screens

**The default** comes from the state's profile (`StateProfile.RequiresFamilyViolenceSection`): `IncidentReportRequirements.DefaultFor(state)` is what
the setting, the check, the readiness and the client's settings all read.

**The arrest's charge.** `FamilyViolenceSections.ArrestShowsAsync` asks the arrests linked to the incident that the reader may see: a charge marked as
family violence, or one such by its own statute that nobody has marked either way. So of two people one may be told
that the section is owed and the other not, as with a victim one of them may not see (D12). A reviewer who sees such
an arrest can so find a report incomplete that its author, who does not, could submit. A "no" beside such a charge is not pointed out as a
contradiction: the arrest's charge is its own officer's judgment.

**The section** is a card on the incident screen after People (`web/src/features/incidents/FamilyViolenceSection.tsx`, its logic in `familyViolence.ts`).

- Read: the points first, each with its label, whom it is about, how it stands and the law, then the answers. A report with no sign of family violence
  has one line that says so. The read is under the incident's readiness in the query cache, so whatever moves the readiness reads it anew.
- Entered under the report's lock, in a form of its own that saves at once, as the NIBRS entries do (D11). The first question stands alone until it is
  answered. Yes or Possible then lists the report's victims, whom the officer can take off, and offers its other people but suspects and arrestees.
  The read gives them (`people`, with `isVictim`), so the screen has no rule for who may be listed.
  A reader who may neither read the report's people nor save the section gets only the victims listed.
- "No" warns that a save clears everything but the notices (D13). A person listed under a "no" with no answer about the notice is not sent.
- "Clear the section" takes it all back, after a question.
- What is typed and not saved holds the report's own Save, Submit and Close and asks before the page is left. A lock that lapses keeps it on screen.
  A section somebody else changed meanwhile is not saved over: the newest one is shown when asked for.
- The names are the report's people's, from their own read, so a reader who may not see one gets the role and number (D10).

**The demo** has one report with it (`Modules.Records.UI/Demo/DemoFamilyViolence.cs`, `CFS-26-019377`): a draft answered Yes, its breathing question answered
yes, that owes the victim's notice and the photographs.
