# Statutes and deadlines

Tags: **V** = verified: read in the current text on the official statute site or the DPS
site on 2026-11-22. **SC** = search-confirmed in late 2026 from the named source, exact
wording not read. **R** = recalled, unconfirmed. See `SKILL.md` for what these mean. "CCP" is
the Code of Criminal Procedure. Re-verify a V row if the date is more than a legislative
session old.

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

Penal Code Chapter 12 (sections 12.21 to 12.35 read).

| Level | Punishment | Tag | Trial court | Tag |
|---|---|---|---|---|
| Class C misdemeanor | Fine up to $500, no confinement | V | Municipal court or justice court | R |
| Class B misdemeanor | Up to 180 days in jail, fine up to $2,000, or both | V | County court or county court at law | R |
| Class A misdemeanor | Up to one year in jail, fine up to $4,000, or both | V | County court or county court at law | R |
| State jail felony | 180 days to 2 years in a state jail; fine up to $10,000 | V | District court | R |
| Third degree felony | 2 to 10 years; fine up to $10,000 | V | District court | R |
| Second degree felony | 2 to 20 years; fine up to $10,000 | V | District court | R |
| First degree felony | 5 to 99 years or life; fine up to $10,000 | V | District court | R |
| Capital felony | Life without parole or death when the state seeks death; sec. 12.31 sets the sentence otherwise | V | District court | R |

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

### Failure to identify (Penal Code 38.02)

Sections 38.01 and 38.02 read on statutes.capitol.texas.gov on 2026-11-26 (the site says it
is current through the 89th Legislature's 2nd called session, 2025; the section was last
amended by S.B. 1551, 88th Legislature, effective September 1, 2023). Subsections (b-1), (b-2),
(c), (d-1) and (f) were read again the same day, for the detained driver's row, with the
enrolled text of S.B. 1551 on capitol.texas.gov: it added (b-1), (b-2), (d-1) and (f) and amended
(c), so the detained driver's refusal is an offense only from September 1, 2023 (V). One statute,
several offenses and grades, so the charge catalog needs a row per offense at its base grade
(issue #210 and the owner's decision of 2026-11-26 on (b-1)).

| Rule | Source | Tag |
|---|---|---|
| Intentionally refusing to give name, residence address or date of birth to a peace officer who has lawfully arrested the person and asked for it: Class C | PC 38.02(a), (c)(1) | V (2026-11-26) |
| Intentionally giving a false or fictitious name, residence address or date of birth to a peace officer who has lawfully arrested or lawfully detained the person, or who has good cause to believe the person is a witness to a criminal offense: Class B | PC 38.02(b), (c)(2) | V (2026-11-26) |
| The operator of a motor vehicle (as defined by PC 32.34) lawfully detained by a peace officer for an alleged violation of a law, who fails to provide or display a driver's license on the officer's request and intentionally refuses to give name, driver's license number, residence address or date of birth on the officer's request: Class C. The detention is "for an alleged violation of a law", not only a traffic law | PC 38.02(b-1), (c)(1) | V (2026-11-26) |
| For (b-1)(3) only, giving a residence address that differs from the license's is not a refusal if it is the person's actual residence address | PC 38.02(b-2) | V (2026-11-26) |
| If it is shown at trial that the defendant was a fugitive from justice, (a) is Class B and (b) is Class A. (d) does not reach (b-1). A fugitive from justice is a person for whom a valid arrest warrant has been issued | PC 38.02(d); 38.01(5) | V (2026-11-26) |
| (b-1) is Class B if it is shown at trial that the actor gave a false or fictitious name to the officer during the offense. (c) gives the Class C grade "except as provided by" (d) and (d-1) | PC 38.02(c), (d-1) | V (2026-11-26) |
| Conduct that is also an offense under Alcoholic Beverage Code 106.07 may be prosecuted only under 106.07. Subject to that, conduct under (b-1) that is also an offense under any other law may be prosecuted under (b-1), the other law, or both | PC 38.02(e), (f) | V (2026-11-26) |

The enhancements depend on facts shown at trial, so a catalog row states the base grade. The
DPS codes for the higher grades, and the absence of one for (a) and (b-1), are in
`offense-codes-and-criminal-history.md`.

## Arrest and the magistrate

| Rule | Source | Tag |
|---|---|---|
| A person arrested must be taken before a magistrate without unnecessary delay and not later than 48 hours after arrest. Presentation by videoconference is allowed | CCP art. 15.17(a); art. 14.06(a) | V |
| The constitutional backstop for a warrantless arrest is a probable cause determination within 48 hours | *County of Riverside v. McLaughlin*, as described in a Texas House bill analysis | SC |
| Many counties set a 24-hour local policy for magistration | Judicial training material | SC; this is local practice, not statute |
| At magistration the person is told the accusation and of any affidavit filed, and their rights: to retain counsel, to remain silent, to have an attorney present during any interview, to end the interview, to an examining trial, and to request appointed counsel. The magistrate admits the person to bail if allowed by law | CCP art. 15.17(a) | V |
| A magistrate who cannot appoint counsel forwards a request for counsel without unnecessary delay and not later than 24 hours after the request | CCP art. 15.17(a) | V |
| A record is made of the communication between the person and the magistrate, of the magistrate telling the person of the right to request counsel, asking whether they want it, and whether they requested it. The record may be forms or recordings | CCP art. 15.17(a), (e), (f) | V |
| When a magistrate finds no probable cause, written findings go in the record within 24 hours | CCP art. 15.17(h) | V |
| A foreign national's consulate may have to be notified | Vienna Convention; CCP art. 15.17 | R |
| Warrantless arrest authority is defined by offense type and circumstance | CCP ch. 14 | R |

The officer's sworn probable cause affidavit is what the magistrate reads for a
warrantless arrest. It is the single most time-critical document an arrest produces.

## Release when probable cause is not determined

CCP art. 17.033, warrantless arrests, person still in jail and no magistrate has found
probable cause:

| Rule | Tag |
|---|---|
| Misdemeanor: release on bond of not more than $5,000 by the 24th hour after arrest; a personal bond if the person cannot obtain a surety or deposit the money | V (art. 17.033(a)) |
| Felony: release on bond of not more than $10,000 by the 48th hour after arrest; a personal bond on the same condition | V (art. 17.033(b)) |
| On the state's application, which must say why probable cause has not been determined, a magistrate may postpone release for not more than 72 hours after arrest | V (art. 17.033(c)) |
| If the person was taken to a hospital or other medical facility before magistration, the 24 and 48 hour periods run from the documented time of medical release | V (art. 17.033(d)) |
| The current article has no variation by county size | V |

## Bail

| Rule | Source | Tag |
|---|---|---|
| Bail is set by a magistrate. Forms include a personal bond (a promise, no money), a surety bond and a cash bond | CCP ch. 17 | R |
| For a Class B misdemeanor or higher, the magistrate orders a public safety report prepared from the statewide system; it must reach the magistrate as soon as practicable and not later than 48 hours after arrest | CCP art. 17.021, 17.022 | V |
| A defendant may not be released on personal bond when charged with an "offense involving violence" (a list in art. 17.03(b-3)), or when charged with certain offenses while on bail, parole or community supervision for one. Articles 17.033 and 17.151 are exceptions | CCP art. 17.03(b-2) | V |
| The same subsection also bars personal bond for fentanyl murder (Penal Code 19.02(b)(4)), terroristic threat at Class A or above, violation of certain court orders or bond conditions (25.07) and unlawful possession of a firearm (46.04(a)) | CCP art. 17.03(b-2)(1)(B) | V for the current text; SC that S.B. 9 (2025) added these and allowed prosecutors to appeal bail decisions |
| 2025: voters approved a constitutional amendment requiring bail to be denied for listed violent and sexual felonies when the state shows detention is necessary | S.J.R. 5, Proposition 3, approved November 4, 2025 | SC (several news sources; effective date reported inconsistently) |

The RMS normally records bail as information received from the jail or magistrate: type,
amount, conditions, who set it and when. It does not decide eligibility.

## Family violence

| Rule | Source | Tag |
|---|---|---|
| A person arrested or held without a warrant in the prevention of family violence is held for four hours after bond is posted when there is probable cause to believe the violence will continue. A magistrate may extend this in writing by up to 48 hours; beyond 24 hours requires probable cause for the offense and a history of listed prior arrests in the preceding 10 years | CCP art. 17.291(b) | V |
| A magistrate may issue an order for emergency protection at magistration for family violence and for listed trafficking, sexual assault and stalking offenses, and must issue one when a family violence arrest also involves serious bodily injury or a deadly weapon used or shown during an assault. The order lasts 61 to 91 days, or 91 to 121 days in the deadly weapon case. It can prohibit possessing a firearm and going near listed places | CCP art. 17.292 | V |
| An officer who investigates a family violence incident or a disturbance call that may involve it makes a written report including: names of suspect and complainant; date, time and location; visible or reported injuries; a description of the incident and its disposition; and whether the suspect is a member of the military. A foster home address match adds a report to DFPS within 24 hours | CCP art. 5.05(a), (a-1) | V. Chapter 5 was still the current location on 2026-11-22; the move to Chapter 5A is SC. The written notice to the victim (art. 5.04) is R |
| A citation for a Class C misdemeanor carries a statutory admonishment about federal firearm consequences of a family violence conviction | CCP art. 14.06(b)(5) | V; wording in `citations-and-juveniles.md` |
| A fine-only misdemeanor involving family violence is reportable to the state criminal history file even though other fine-only offenses are not. A court can order fingerprints taken when there was no custodial arrest | CCP art. 66.252(b)(3), (b-1) | V |

The family violence flag is therefore needed on the charge instance, not only on the
incident: it changes holds, orders, printed text and state reporting.

## Mental health screening

Not later than 12 hours after a sheriff or municipal jailer receives credible information
that may give reasonable cause to believe a person in custody has a mental illness or an
intellectual disability, the jailer gives the magistrate written or electronic notice,
including information about the person's behaviour immediately before, during and after
the arrest. The magistrate then orders an interview by a qualified provider, but need not
when the person was only arrested or charged with a Class C misdemeanor (CCP art.
16.22(a)). Tag: V.

An arrest record should let the arresting officer flag the observation so the jail's duty
is triggered, without recording a diagnosis.

## Filing, discovery and readiness

| Rule | Source | Tag |
|---|---|---|
| On a timely request the state produces offense reports, witness statements (including officers') and other material evidence in its possession, custody or control, as soon as practicable | CCP art. 39.14(a), (h), (k) | V. (a) read 2026-11-22. The duty to disclose any exculpatory, impeachment or mitigating material is art. 39.14(h), and the continuing duty to disclose such material discovered at any time before, during or after trial is art. 39.14(k), both read 2026-11-26 |
| A law enforcement agency filing a case with the district, criminal district or county attorney submits a written statement by an agency employee with knowledge of the case acknowledging that everything art. 39.14 requires to be disclosed has been given to that attorney. Anything discovered or acquired later is disclosed promptly. Cases in justice and municipal court are excluded | CCP art. 2A.209, formerly art. 2.1397 | V |
| A defendant detained pending trial must be released on personal bond or reduced bail if the state is not ready for trial within 90 days from the start of detention for a felony | CCP art. 17.151 sec. 1(1) | V |
| The periods for misdemeanors are 30 days when punishable by more than 180 days in jail, 15 days when punishable by 180 days or less, and 5 days when punishable by fine only. Section 2 lists exceptions, including a defendant held on another accusation or for violating a release condition related to safety | CCP art. 17.151 sec. 1(2)-(4), sec. 2 | V |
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
