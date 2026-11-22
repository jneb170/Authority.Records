# Statutes and deadlines

Tags: **SC** = search-confirmed in late 2026 from the named source, exact wording not
read. **R** = recalled, unconfirmed. See `SKILL.md` for what these mean. "CCP" is the
Code of Criminal Procedure. Verify before relying on any row.

## Contents

- [Offense levels and courts](#offense-levels-and-courts)
- [Arrest and the magistrate](#arrest-and-the-magistrate)
- [Release when probable cause is not determined](#release-when-probable-cause-is-not-determined)
- [Bail](#bail)
- [Family violence](#family-violence)
- [Mental health screening](#mental-health-screening)
- [Filing, discovery and readiness](#filing-discovery-and-readiness)
- [Other arrest-linked duties](#other-arrest-linked-duties)
- [What the RMS should record](#what-the-rms-should-record)

## Offense levels and courts

Penal Code Chapter 12.

| Level | Punishment | Tag | Trial court | Tag |
|---|---|---|---|---|
| Class C misdemeanor | Fine up to $500, no confinement | SC (Harris County summary of the statute) | Municipal court or justice court | R |
| Class B misdemeanor | Up to 180 days in jail, fine up to $2,000 | SC (same) | County court or county court at law | R |
| Class A misdemeanor | Up to one year in jail, fine up to $4,000 | SC (same; $4,000 also seen in a copy of sec. 12.21) | County court or county court at law | R |
| State jail felony | 180 days to 2 years in a state jail; fine up to $10,000 | SC for the term (secondary); R for the fine | District court | R |
| Third degree felony | 2 to 10 years; fine up to $10,000 | R | District court | R |
| Second degree felony | 2 to 20 years; fine up to $10,000 | R | District court | R |
| First degree felony | 5 to 99 years or life; fine up to $10,000 | R | District court | R |
| Capital felony | Life without parole or death | R | District court | R |

Points for the data model:

- Some fine-only offenses outside the Penal Code carry fines above $500 and are still
  heard in municipal or justice court (R). Model "fine-only" as its own attribute; do not
  infer it from "Class C".
- The level of an offense can depend on facts: value stolen, drug weight, prior
  convictions, the victim's status, a weapon. The same statute section therefore appears
  several times in the DPS offense code list at different levels. A charge is a specific
  row, not just a section number.
- Enhancements for prior convictions and for particular findings change the punishment
  range and are the prosecutor's to plead (R). The RMS records what the officer charged.
- "Unclassified" misdemeanors and felonies exist outside the Penal Code (R). Allow a
  level value for them.

## Arrest and the magistrate

| Rule | Source | Tag |
|---|---|---|
| A person arrested must be taken before a magistrate without unnecessary delay and not later than 48 hours after arrest | CCP art. 15.17; art. 14.06(a) for warrantless arrests | SC (statute mirror excerpt; TMCEC bench book) |
| The constitutional backstop for a warrantless arrest is a probable cause determination within 48 hours | *County of Riverside v. McLaughlin*, as described in a Texas House bill analysis | SC |
| Many counties set a 24-hour local policy for magistration | Judicial training material | SC; this is local practice, not statute |
| At magistration the person is told the accusation and their rights (to counsel, to remain silent, to have counsel present during questioning, to end an interview, to request appointed counsel, to an examining trial), bail is set, and a request for appointed counsel is taken and forwarded within a short statutory period | CCP art. 15.17 | R for the list and the forwarding period |
| The magistrate makes a record of the warnings and of whether counsel was requested | CCP art. 15.17 | R |
| A foreign national's consulate may have to be notified | Vienna Convention; CCP art. 15.17 | R |
| Warrantless arrest authority is defined by offense type and circumstance | CCP ch. 14 | R |

The officer's sworn probable cause affidavit is what the magistrate reads for a
warrantless arrest. It is the single most time-critical document an arrest produces.

## Release when probable cause is not determined

CCP art. 17.033, warrantless arrests, person still in jail and no magistrate has found
probable cause:

| Rule | Tag |
|---|---|
| Misdemeanor: release on bond of not more than $5,000 by the 24th hour after arrest; a personal bond if the person cannot make it | SC (Texas Indigent Defense Commission summary; bond cap also seen in mirror excerpts). The personal bond clause is R |
| Felony: release on bond of not more than $10,000 by the 48th hour after arrest | SC (statute mirror excerpt; TIDC) |
| On the state's application a magistrate may postpone release for not more than 72 hours after arrest | SC (statute mirror excerpt; TIDC; TMCEC) |
| A longer misdemeanor period for the largest counties was proposed in 2011 | SC that it was proposed; whether current law has a county-size variation is unconfirmed |

## Bail

| Rule | Source | Tag |
|---|---|---|
| Bail is set by a magistrate. Forms include a personal bond (a promise, no money), a surety bond and a cash bond | CCP ch. 17 | R |
| Since 2021 a magistrate must consider a public safety report generated from a statewide system before setting bail, and bail decisions are reported on a state form | S.B. 6 (2021), CCP art. 17.022 and following | R |
| The 2021 law limited who may be released on personal bond | S.B. 6 (2021) | SC (news coverage of the 2025 bill describes it as expanding the 2021 limits) |
| 2025: further offenses were removed from personal bond eligibility (reported examples: unlawful possession of a firearm, violation of a family violence protective order, terroristic threat, fentanyl murder), and prosecutors may appeal bail decisions | S.B. 9 (2025) | SC (news and advocacy summaries; enacted text not read) |
| 2025: voters approved a constitutional amendment requiring bail to be denied for listed violent and sexual felonies when the state shows detention is necessary | S.J.R. 5, Proposition 3, approved November 4, 2025 | SC (several news sources; effective date reported inconsistently) |

The RMS normally records bail as information received from the jail or magistrate: type,
amount, conditions, who set it and when. It does not decide eligibility.

## Family violence

| Rule | Source | Tag |
|---|---|---|
| A person arrested for family violence may be held for a period after bond is posted if a magistrate or designated official finds the violence will continue | CCP art. 17.291 | R (commonly 4 hours, extendable by a magistrate to 24 or 48) |
| A magistrate may issue an order for emergency protection at magistration, and must do so when the offense involved serious bodily injury or a deadly weapon; the order lasts a set number of days | CCP art. 17.292 | R |
| An officer who investigates a family violence allegation writes a report whether or not an arrest is made, with required contents, and gives the victim a written notice of rights | CCP art. 5.05 and 5.04; these articles are among those reported as moving to a new Chapter 5A in 2027 | R |
| A Class C family violence citation or conviction has federal firearm consequences, and the citation carries a statutory admonishment | CCP art. 14.06(b); 18 U.S.C. 922(g)(9); Penal Code 46.04(b) | SC (bill texts and analyses, H.B. 1644, 81st Legislature) |
| Class C family violence assault is reportable to the state criminal history file even though other Class C offenses are not | DPS Crime Records training material | SC (DPS has a dedicated Class C domestic violence reporting deck; statute text not read) |

The family violence flag is therefore needed on the charge instance, not only on the
incident: it changes holds, orders, printed text and state reporting.

## Mental health screening

When a sheriff or municipal jailer has cause to believe a person in custody has a mental
illness or an intellectual disability, the magistrate is to be notified within a short
period (recalled as 12 hours) so an assessment can be ordered; this applies to Class B
misdemeanors and above (CCP art. 16.22). Tag: R; a search for the text returned nothing.

An arrest record should let the arresting officer flag the observation so the jail's duty
is triggered, without recording a diagnosis.

## Filing, discovery and readiness

| Rule | Source | Tag |
|---|---|---|
| The state must disclose materials to the defence, with a continuing duty, and must disclose anything favourable to the accused (the Michael Morton Act) | CCP art. 39.14 | SC for the existence and general duty (bill analysis); details R |
| A law enforcement agency filing a case must give the prosecutor a written statement by an agency employee with knowledge of the case, covering disclosure of what art. 39.14 requires; anything discovered later must be disclosed promptly | CCP art. 2A.209, formerly art. 2.1397 | SC (bill text; statute mirror title "Duties of Law Enforcement Agency Filing Case"; mirror summary) |
| A defendant detained pending trial on a felony must be released on personal bond or reduced bail if the state is not ready for trial within 90 days of the start of detention | CCP art. 17.151 | SC (Court of Criminal Appeals and court of appeals opinions) |
| Shorter periods apply to misdemeanors (recalled as 30 days for Class A, 15 days for Class B, 5 days for fine-only) | CCP art. 17.151 | R; a search did not confirm the misdemeanor periods. 2021 bills proposed changing the periods; outcome unconfirmed |
| The readiness clock has no extension for delay outside the prosecutor's control, and an unindicted felony is generally treated as not ready | Case law and commentary | SC |

Design consequences are in the `investigations-case-management` skill
(`references/case-filing.md`): track what was disclosed, generate the statement, and
surface in-custody cases not yet filed.

## Other arrest-linked duties

Each is recalled, not confirmed. Verify before building.

- **DWI.** A statutory warning is read before a breath or blood specimen is requested
  (form DIC-24), and a refusal or failure leads to a notice of licence suspension (form
  DIC-25) and a report to DPS. The forms are DPS forms; the RMS stores copies and the
  specimen result.
- **DNA on arrest.** A DNA specimen is collected at booking for certain felony arrests
  (Government Code 411.1471).
- **Sexual assault evidence.** Kits are tracked in a statewide tracking system, and
  statutory deadlines apply to submitting them to a laboratory.
- **Victim rights.** Victims of listed offenses are entitled to information about the
  case and the defendant's release (CCP ch. 56A). Record the notifications given.
- **Racial profiling data.** Collected on traffic stops and reported annually; the
  articles moved to Chapter 2B in 2025. See `modern-policing-practices`.
- **Immigration detainers.** Jails have duties regarding detainer requests (formerly CCP
  art. 2.251, now in Chapter 2A). This is a jail function.

## What the RMS should record

On an arrest, at minimum, to support the rules above:

| Field | Why |
|---|---|
| Arrest date and time, to the minute, with the agency time zone | Every clock starts here |
| Warrantless or on warrant; warrant number and issuing court | Decides which rules apply |
| Each charge as a catalog row: statute, level and degree, state offense code | Court, reporting |
| Family violence flag per charge | Holds, orders, reporting, printed text |
| Probable cause affidavit: text or attachment, sworn date and time | Magistration |
| Magistrate, date and time of magistration, probable cause found or not | 48-hour rule; evidence the agency met it |
| Bail type, amount, conditions; emergency protective order issued, expiry | Later enforcement |
| Released or transferred: when, to whom, on what basis | Custody clocks |
| Tracking number and suffix per charge, state ID number | Criminal history reporting; see the next reference |
| Juvenile indicator from age at offense | Switches the whole workflow |
| Observations for the jail: suspected mental illness, medical needs, consular notification requested | Jail duties |
| Filing date, receiving prosecutor, disclosure statement | Readiness clock, disclosure duty |

Show elapsed time since arrest on every in-custody arrest and in a supervisor queue, with
thresholds from agency settings, never from constants in code.
