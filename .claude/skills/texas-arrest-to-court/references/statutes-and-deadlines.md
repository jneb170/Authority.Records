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
- [Protective orders](#protective-orders)
- [Warrants and capiases](#warrants-and-capiases)
- [Mental health screening](#mental-health-screening)
- [Filing, discovery and readiness](#filing-discovery-and-readiness)
- [Seized property and evidence](#seized-property-and-evidence)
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

### Class C traffic and common offenses (the charge seed)

Read on 2026-12-20 for post-MVP item 8 (`Documents/specs/class-c-charges.md`), which seeded a
row for each. "V" here means the official text on tcss.legis.texas.gov, read through a fetch
tool that quotes short passages; that tool reads only the first part of a long chapter, so the
rows tagged SC were read on texas.public.law, a copy of the official text it marks verified
2025-05-26 (amendments of the 2025 sessions not checked for those). Re-read the SC rows on the
statute site before relying on them.

| Rule | Source | Tag |
|---|---|---|
| A conviction not obtained under the Penal Code is classified as Class C when punishable by fine only, Class B when jail is a possible punishment (and not a penitentiary), third degree felony when a penitentiary is | PC 12.41 | V (2026-12-20) |
| A misdemeanor under the Transportation Code's rules of the road (subtitle C) with no other penalty: a fine of $1 to $200 | TRC 542.401 | V (2026-12-20) |
| Fines double, minimum and maximum, for a subtitle offense in a construction or maintenance work zone when workers are present | TRC 542.404(a) | V (2026-12-20) |
| No section of chapter 542 sets a fine for a school zone or school crossing zone | TRC ch. 542 | V (2026-12-20) |
| Speed not greater than is reasonable and prudent; (b)(2) control speed as necessary to avoid a collision. Over a prima facie limit (545.352, or one set under 545.353 to 545.357) is prima facie evidence the speed is unlawful. No penalty of its own | TRC 545.351, 545.352(a) | V (2026-12-20) |
| Steady red signal: stop at the marked stop line; stop sign: stop at the marked stop line. No penalty of their own | TRC 544.007(d), 544.010(a), (c) | V (2026-12-20) |
| Single lane: drive as nearly as practical entirely within one lane, (a)(1), and leave it only when that can be done safely, (a)(2); following distance: an assured clear distance, 545.062(a); turn and lane change signals, 545.104; a left turn yields to oncoming traffic, 545.152. No penalty of their own | TRC 545.060, 545.062, 545.104, 545.152 | V (2026-12-20) |
| A licence is required to drive on a highway; carrying and showing it on demand: a fine of up to $200, more after earlier convictions | TRC 521.021, 521.025(c) | V (2026-12-20) |
| The chapter's general penalty for a provision with no penalty of its own: a fine of up to $200 | TRC 521.461 | SC (2026-12-20) |
| Driving while licence invalid: Class C, except as (f), (f-1) (Class B) and (f-2) (Class A) provide; (f)(2) is Class B when the driver also has no insurance (601.191), and CCP 14.06(c) and (d)(7) still allow a citation for a county resident | TRC 521.457(e), (f)(2); CCP 14.06(d)(7) | SC (2026-12-20) |
| Driving without financial responsibility: a fine of $175 to $350, (c) $350 to $1,000 after a conviction | TRC 601.191(b), (c) | V (2026-12-20) |
| Operating with an expired licence plate after the fifth working day; the chapter's general penalty, a fine of up to $200 | TRC 502.407(a), 502.471(c) | SC (2026-12-20) |
| Seat belt: a person 15 or older, $25 to $50; a driver with an unbelted child younger than 17, $100 to $200 | TRC 545.413 | SC (2026-12-20) |
| Child passenger safety seat: $25 to $250 | TRC 545.412 | SC (2026-12-20) |
| Electronic messaging while driving: $25 to $99, $100 to $200 after a conviction, Class A when it causes death or serious bodily injury; added by H.B. 62 effective 2017-09-01 | TRC 545.4251 | SC (2026-12-20) |
| Assault by threat, (a)(2), and by offensive or provocative contact, (a)(3): Class C, raised by (c)(1) to (c)(3) for an elderly or disabled victim, a sports participant or a pregnant individual | PC 22.01(c) | V (2026-12-20) |
| Criminal mischief: Class C when the loss is under $100 or it causes substantial inconvenience; Class B from $100 to under $750 | PC 28.03(b)(1), (b)(2) | V (2026-12-20) |
| Theft: Class C under $100 | PC 31.03(e)(1) | V (2026-12-20) |
| Disorderly conduct: Class C, except (a)(7) and (a)(8) (firearms), Class B | PC 42.01(d) | V (2026-12-20) |
| Public intoxication, Class C (with (e) for a person under 21); open container in a motor vehicle, Class C | PC 49.02(c), 49.031(d) | V (2026-12-20) |
| Possession of alcohol, and consumption, by a minor: punished under 106.071, Class C under (b); a minor who is not a child with two earlier convictions, a fine of $250 to $2,000, jail up to 180 days, or both, under (c) | ABC 106.05(c), 106.04(c), 106.071 | V (2026-12-20) |
| Using or possessing drug paraphernalia, (a): Class C. The Texas UCR table's 12.2025 updates name H.B. 2126 (89th Legislature, effective 2025-09-01) against this section; as filed it only struck "test" and "analyze" from (a) and (b). Its passage and the current text were not confirmed | HSC 481.125(d) | SC (2026-12-20) |

## Arrest and the magistrate

| Rule | Source | Tag |
|---|---|---|
| A person arrested must be taken before a magistrate without unnecessary delay and not later than 48 hours after arrest. Presentation by videoconference is allowed | CCP art. 15.17(a); art. 14.06(a) | V (again 2026-12-23) |
| The constitutional backstop for a warrantless arrest is a probable cause determination within 48 hours | *County of Riverside v. McLaughlin*, as described in a Texas House bill analysis | SC |
| Many counties set a 24-hour local policy for magistration | Judicial training material | SC; this is local practice, not statute |
| At magistration the person is told the accusation and of any affidavit filed, and their rights: to retain counsel, to remain silent, to have an attorney present during any interview, to end the interview, to an examining trial, and to request appointed counsel. The magistrate admits the person to bail if allowed by law | CCP art. 15.17(a) | V |
| A magistrate who cannot appoint counsel forwards a request for counsel without unnecessary delay and not later than 24 hours after the request | CCP art. 15.17(a) | V |
| A record is made of the communication between the person and the magistrate, of the magistrate telling the person of the right to request counsel, asking whether they want it, and whether they requested it. The record may be forms or recordings | CCP art. 15.17(a), (e), (f) | V |
| When a magistrate finds no probable cause, written findings go in the record within 24 hours | CCP art. 15.17(h) | V |
| An arrested foreign national is told without delay that their consulate can be told, and it is told if they ask; for some countries, listed by the State Department on a page without a date, it is told in any case | State Department, "Consular Notification and Access" (travel.state.gov) | V (2026-12-23) |
| Warrantless arrest authority is defined by offense type and circumstance | CCP ch. 14 | R |

The officer's sworn probable cause affidavit is usually what the magistrate reads for a
warrantless arrest (sworn testimony can take its place). It is the single most time-critical document an arrest produces.

### The probable cause affidavit

Read on 2026-12-28 in the current text at tcss.legis.texas.gov. The application writes, prints and keeps one
(`Documents/specs/narrative-kinds.md`, "The affidavit").

| Rule | Source | Tag |
|---|---|---|
| An affidavit made before a magistrate or a district or county attorney is a "complaint" if it charges an offense | CCP art. 15.04 | V (2026-12-28) |
| A complaint is sufficient, whatever its form, if it states the accused's name or, if not known, a reasonably definite description; shows that the accused committed an offense, directly or that the affiant "has good reason to believe, and does believe" it; states the time and place **of the offense** as definitely as the affiant can; and is signed by the affiant | CCP art. 15.05 | V (2026-12-28) |
| After an arrest without a warrant the affidavit is a complaint too, so art. 15.05 says what it must hold, when it charges an offense and is made before a magistrate or a prosecutor | CCP arts. 15.04, 15.05; Salas v. State, No. 08-22-00154-CR (Tex. App., El Paso 2023) and State v. Caves, No. 04-15-00367-CR (Tex. App., San Antonio 2016), both unpublished | Statutes V (2026-12-28); the opinions R (excerpts). Open: one sworn only before a fellow officer or a notary |
| No statute requires an affidavit after an arrest without a warrant: art. 15.17(a) speaks of "any affidavit filed", and art. 17.033 sets when the person must be released unless a magistrate has found probable cause | CCP arts. 15.17(a), 17.033 | V (2026-12-28) |
| For an offense of art. 17.292(a) (family violence, or Penal Code 20A.02, 20A.03, 22.011, 22.012, 22.021 or 42.072) whoever makes the complaint includes what the magistrate needs for an emergency protective order; leaving it out does not make the complaint insufficient | CCP art. 15.052 (S.B. 1896, from 2025-09-01) | V (2026-12-28) |
| On presenting a person arrested for one of those offenses, whoever arrested or holds them gives the magistrate the same information about the arrested person, whatever the affidavit says | CCP arts. 14.06(a-1), 15.17(a-2) | V (2026-12-28) |
| That information: anything about the defendant that helps, about the victim as far as it is available, and at least what Gov't Code 411.042(b)(6) names of what is available to whoever arrested or holds the person; a form of the Office of Court Administration may be used | CCP art. 17.292(d-3) | V (2026-12-28) |
| Who may give an oath in Texas: among others a judge, a justice of the peace, a magistrate, a clerk of a court of record, a justice court or a municipal court, a notary public, and a peace officer (CCP art. 2A.001) while performing the officer's duties, when the oath relates to them | Gov't Code 602.002(1) to (5), (18) | V (2026-12-28) |
| A written unsworn declaration "as true under penalty of perjury" may take the place of an affidavit required by statute "or required by a rule, order, or requirement adopted as provided by law", but not of a lien or an instrument on property to be filed with a county clerk, an oath of office, or an oath required to be taken before a specified official other than a notary | CPRC 132.001(a) to (c) | V (2026-12-28) |
| The closing words for an employee of a state agency or a political subdivision, "in substantially" the statute's form: name, agency, "as part of my assigned duties and responsibilities", the declaration, the county and state where it is signed, the date | CPRC 132.001(f) | V (2026-12-28). The statute's form has a stray "my" after the name |
| Whether that declaration may take the place of the affidavit a magistrate reads after an arrest | CPRC 132.001; no opinion found | Open question of law: the text leans yes after an arrest and no for a complaint for a warrant, which is sworn before the magistrate. The Texas Justice Court Training Center says it must be sworn (R). An oath is the application's default |
| What makes it sworn is the act: the affiant swears before whoever gives the oath. A signature alone is not enough; a missing signature can be made good where the swearing is proved | Smith v. State, 207 S.W.3d 787 (Tex. Crim. App. 2006) | R (excerpts, 2026-12-28) |
| An oath given at a distance: for an arrest warrant a magistrate may take the complaint by video call; by telephone it is decided case by case, and was accepted for a search warrant; a notary gives one at a distance only as an online notary | CCP art. 15.03(c), (d), (f); Clay v. State, 391 S.W.3d 94 (Tex. Crim. App. 2013); Gov't Code 406.0091, 406.1107 | Statutes V (2026-12-28); Clay R (excerpts). The application records the signing on paper only |
| A document sent electronically to or by a court or its clerk in a criminal matter counts as signed when a digital signature goes with it; no statute makes anybody take one | CCP art. 2.26(b); Bus. & Com. Code 322.005(b), 322.007(d), 322.011, 322.017(c) | V (2026-12-28). Paper is the application's default |

## Release when probable cause is not determined

CCP art. 17.033, warrantless arrests, person still in jail and no magistrate has found
probable cause:

| Rule | Tag |
|---|---|
| Misdemeanor: release on bond of not more than $5,000 by the 24th hour after arrest; a personal bond if the person cannot obtain a surety or deposit the money | V (art. 17.033(a), again 2026-12-23) |
| Felony: release on bond of not more than $10,000 by the 48th hour after arrest; a personal bond on the same condition | V (art. 17.033(b), again 2026-12-23) |
| On the state's application, which must say why probable cause has not been determined, a magistrate may postpone release for not more than 72 hours after arrest | V (art. 17.033(c)) |
| If the person was taken to a hospital or other medical facility before magistration, the 24 and 48 hour periods run from the documented time of medical release | V (art. 17.033(d), again 2026-12-23) |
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
| An officer who investigates a family violence incident or a disturbance call that may involve it makes a written report including: names of suspect and complainant; date, time and location; visible or reported injuries; a description of the incident and its disposition; and whether the suspect is a member of the military. A foster home address match adds a report to DFPS within 24 hours | CCP art. 5.05(a), (a-1); from 2027-04-01 art. 5A.009(a), (c) | V, the move too (read 2026-12-23: H.B. 1610, 89th Leg., ch. 202) |
| The officer advises any possible adult victim, and gives them the written notice that the Health and Human Services Commission adopts under Human Resources Code 51A.003. It is owed on any call that may involve family violence | CCP art. 5.04(b); from 2027-04-01 art. 5A.006(a) | V (read 2026-12-23). The notice's own text was not read |
| A suspect identified as military adds a written notice to the staff judge advocate at Joint Force Headquarters or the provost marshal of the installation | CCP art. 5.05(a-2); from 2027-04-01 art. 5A.009(b) | V (read 2026-12-23) |
| Each agency sets a departmental code to find family violence reports by, and gives the victim, free, the basic facts of the report on request | CCP art. 5.05(b), (f); from 2027-04-01 art. 5A.010 | V (read 2026-12-23) |
| A lethality assessment is agency practice: no statute that asks for one was found in CCP 5, 5A, 14, 17 and 58, Penal Code 22 and 25 or Family Code 71 | Read 2026-12-23 | V for those chapters only |
| A citation for a Class C misdemeanor carries a statutory admonishment about federal firearm consequences of a family violence conviction | CCP art. 14.06(b)(5) | V; wording in `citations-and-juveniles.md` |
| A fine-only misdemeanor involving family violence is reportable to the state criminal history file even though other fine-only offenses are not. A court can order fingerprints taken when there was no custodial arrest | CCP art. 66.252(b)(3), (b-1) | V |

The family violence flag is therefore needed on the charge instance, not only on the
incident: it changes holds, orders, printed text and state reporting. The incident's own
section (the notice, injuries, breathing, the emergency order) is built on the server
since 2026-12-23: `Documents/specs/family-violence.md`.

## Protective orders

All rows read on 2026-11-26 in the current text at tcss.legis.texas.gov. Roadmap 1.18
(`Documents/specs/1.18-protection-orders.md`) builds on them. Only the subsections cited
were read.

| Rule | Source | Tag |
|---|---|---|
| A magistrate **may** issue an order for emergency protection at the defendant's appearance after arrest for an offense involving family violence or under Penal Code 20A.02, 20A.03, 22.011, 22.012, 22.021 or 42.072, on the magistrate's own motion or at the request of the victim, the victim's guardian, a peace officer or the state's attorney. The victim need not be present | CCP art. 17.292(a), (d) | V |
| The magistrate **shall** issue one when the family violence arrest also involves serious bodily injury to the victim, or the use or exhibition of a deadly weapon during an assault | CCP art. 17.292(b) | V |
| Conditions the order may impose: no family violence or assault on the protected person (or acts in furtherance of 20A.02 or 42.072); no threatening or harassing communication, directly or through another person, and with good cause no communication in any manner except through the party's attorney or a court-appointed person; not going to or near the residence, workplace or business of a protected person or family or household member, or the residence, child care facility or school of a protected child; no firearm (except a full-time peace officer); no tracking or monitoring of the protected person's property or vehicle. Article 17.49(b) conditions, including GPS monitoring, may be added | CCP art. 17.292(c), (c-1) | V |
| The order describes the prohibited locations and minimum distances specifically, unless the magistrate omits them for the safety of the protected person | CCP art. 17.292(e) | V |
| The order is effective on issuance. The defendant is served a copy by the magistrate or the magistrate's designee, in person or electronically, and the magistrate keeps a separate record of service | CCP art. 17.292(j) | V |
| Duration: an order under (a) or (b)(1) remains in effect up to the 91st day but not less than 61 days after issuance; an order under (b)(2) (deadly weapon) up to the 121st day but not less than 91 days. The issuing court may modify it after notice and a hearing; the court that assumed jurisdiction over the offense may modify it on request | CCP art. 17.292(j), (n) | V |
| The magistrate sends a copy, no later than the next business day, to the chief of police of the municipality where the protected person lives, or the sheriff if they live outside a municipality, and to a protected child's child care facility or school | CCP art. 17.292(h), (i) | V |
| The law enforcement agency with jurisdiction where the victim lives enters the information required by Gov't Code 411.042(b)(6) into the state system (TCIC) no later than the **third business day** after it receives the copy; it may delay only if it lacks information needed for service and enforcement. A business day excludes Saturdays, Sundays and state or national holidays | CCP art. 17.292(k), (k-1), (m)(3) | V |
| The magistrate suspends the defendant's licence to carry a handgun in the order | CCP art. 17.292(l) | V |
| A condition of the emergency order prevails over an existing child possession or access order; a conflicting condition of a later order under Family Code chapter 85, Title 1 or Title 5 prevails over it; a conflicting condition of a later chapter 83 order prevails only if the court knew of the emergency order and found it superseded. Only conflicting conditions give way: the rest of the emergency order stands | CCP art. 17.292(f), (f-1), (f-2) | V. The RMS records which order affects which; it does not decide conflicts |
| A temporary ex parte order lasts for the period stated in it, not more than 20 days, and may be extended for further 20-day periods | Family Code 83.002 | V |
| A protective order under Title 4, Subtitle B lasts for the period stated in it, not more than two years, or until the second anniversary of its issue if it states none. Exceptions: more than two years on listed findings (felony family violence, serious bodily injury, two or more previous orders); until two years after a divorce decree, a final order in a parent-child suit, or the final disposition of a criminal case for family violence (Penal Code Title 5) or under Penal Code 25.11 with which the respondent is charged; and extended when the respondent is confined or imprisoned on the expiry date, or the order would expire within a year after their release, to the first anniversary of release (sentence over five years) or the second (five years or less) | Family Code 85.025(a) to (a-4), (c) | V. The expiry therefore depends on later events: record it as stated and as changed, never compute it |
| After release from confinement DPS updates the state system with the new expiry date | Family Code 85.025(d) | V |
| On request the court excludes from the order the protected person's address, county of residence and telephone number, and the address and telephone number of their workplace and a protected child's school or child care facility; the clerk keeps a confidential record of them for the court and for a law enforcement agency entering the state system | Family Code 85.007 | V |
| On request the court protects an applicant's mailing address and county of residence from the public record and from the respondent | Family Code 82.011 | V |
| An order may require the person found to have committed family violence to complete a battering intervention program, and may prohibit: family violence; threatening or harassing communication, directly or through another, and with good cause any communication except through an attorney or a court-appointed person; going to or near the protected person's or a family or household member's residence, workplace or business, or a protected child's residence, child care facility or school; harassing conduct directed at them, including following; possessing a firearm (except a full-time peace officer); harming or interfering with a pet or assistance animal; tracking or monitoring their property or vehicle. Prohibited locations and minimum distances are described specifically unless 85.007 applies. The court suspends a handgun licence | Family Code 85.022(a) to (d) | V |
| An order may also prohibit any party from removing a child from a named person's possession or from the court's jurisdiction, disposing of jointly owned property, or removing a pet; grant exclusive possession of a residence; provide for child possession and access; order support; award use of property | Family Code 85.021 | V |
| A protective order is valid and enforceable until properly superseded by another court with jurisdiction | Family Code 85.009 | V |
| Each law enforcement agency gives its officers adequate information on, or access to, the names of each person protected by an order and each person an order is directed against. It enters the order in its computer records of outstanding warrants as notice that the order is issued and in effect, and removes it from that record when the clerk notifies it that the court vacated or dismissed the order | Family Code 86.001 | V. "Records of outstanding warrants" ties this to the local warrant file (roadmap 1.16) |
| On receipt of an original or modified order from the clerk, or of the date of confinement or release of the person subject to it, the agency enters the information immediately and no later than the **next business day** into the state system | Family Code 86.0011 | V |
| The agency's procedures must also give officers the names of the persons protected by, and the persons subject to, orders rendered in other jurisdictions (the duty in 86.001(a) only; entry and removal under 86.001(b) are not extended) | Family Code 86.005 | V |
| A "foreign protective order" is one issued by a tribunal of another state, which includes DC, Puerto Rico, the U.S. Virgin Islands, U.S. territories, a U.S. military tribunal, an Indian tribe or band and an Alaskan native village; Texas tribunals enforce them | Family Code 88.002, 88.003 | V |
| A Texas officer enforces a foreign order on probable cause that a valid order exists and was violated; registration is not required. An officer who finds an otherwise valid foreign order unenforceable because the respondent was not notified or served informs the respondent, makes a reasonable effort to serve it, and allows a reasonable opportunity to comply before enforcing it | Family Code 88.004(a), (d), (e) | V |
| A court that restrains both parties under 85.022 renders two separate orders in two documents; one order may not apply to both parties | Family Code 85.003 | V |
| A protective order for a victim of listed sexual, stalking and trafficking offenses may last for the lives of the offender and victim or any shorter stated period, and until the second anniversary of issue if it states none; it must be for life where the offender is convicted (or on deferred adjudication) and must register for life as a sex offender. The victim (18 or older), a parent or guardian (not the offender) or the applicant may apply to rescind it | CCP art. 7B.001(a), 7B.007 | V |
| Orders and bond conditions whose violation is the offense of violating a protective order: bond conditions in a family violence, sexual assault or abuse, indecent assault, stalking or trafficking case related to the safety of a victim or the community; CCP ch. 7B subch. A; CCP art. 17.292; Family Code 6.504 (an order in a divorce suit), ch. 83 (a temporary ex parte order, **once served**), ch. 85, and ch. 261 subch. F (abuse or neglect); and an order of another jurisdiction under Family Code ch. 88 | Penal Code 25.07(a) | V. Service is therefore a fact officers need on a temporary ex parte order |
| A magistrate may impose any reasonable bond condition related to the safety of the victim or the community; in a family violence case, conditions such as staying away from places the victim frequents and GPS monitoring | CCP art. 17.40(a), 17.49(b) | V |
| The clerk sends a copy of an order imposing, modifying or removing a bond condition to the state's attorney and the sheriff of the defendant's county by the next business day (and to a child care facility or school it names); the magistrate gives the defendant written notice of the conditions | CCP art. 17.51(a), (c), (e) | V |
| The chief of police or sheriff who receives it enters, modifies or removes the condition in the state system no later than the **10th day** after receipt | CCP art. 17.52 | V |
| What the state system must hold for an active order: the restrained person's name, sex, race, date of birth, descriptors, address, county and identifying numbers (SSN, driver licence); the protected person's name and county of residence, residence address and workplace or business; a protected child's school or child care facility; the relationship between them; any victim-protection bond conditions; any minimum distance; and the expiry date | Gov't Code 411.042(b)(6) | V |
| The TCIC entry formats: EPO for protection orders (document dated 31 Mar 2021) and ETT for Texas-only temporary protection orders (dated 05-Mar-07), with the fields and codes listed in `ncic-cjis/references/ncic-files-and-transactions.md` | DPS legacy message formats | V for what the documents say. That ETT is the file for magistrate's orders is inferred from its note "Always 'N' for magistrate orders" (SC); the current DPS interface specification governs |

The RMS records an order's facts as the court wrote them: type, court, dates, conditions,
parties, service and later changes. It does not decide how long an order lasts when the
statute makes that depend on later events, which order prevails, or whether a violation
occurred.

## Warrants and capiases

All rows read on 2026-11-27 in the current text at tcss.legis.texas.gov (CR.15, CR.18, CR.23,
CR.42A, CR.43, CR.45A, FA.52, GV.508). Roadmap 1.16 (`Documents/specs/1.16-warrants.md`)
uses them.

| Rule | Source | Tag |
|---|---|---|
| A warrant of arrest is "a written order from a magistrate, directed to a peace officer or some other person specially named, commanding him to take the body of the person accused of an offense" | CCP art. 15.01 | V |
| It names the person whose arrest is ordered or, if unknown, gives some reasonably definite description; states that the person is accused of some offense, naming it; and is signed by the magistrate, whose office is named | CCP art. 15.02 | V |
| The officer need not have the warrant in hand at the arrest, and shows it on request as soon as possible. A warrant may be forwarded by secure facsimile or other secure electronic means | CCP arts. 15.26, 15.08 | V |
| A capias is a writ issued by a judge of the court having jurisdiction after commitment or bail and before trial (or by the clerk at the judge's direction), commanding a peace officer to arrest a person accused and bring them before that court, immediately or on a stated day | CCP art. 23.01 | V |
| A capias pro fine is a writ issued after judgment and sentence for unpaid fines and costs, commanding an officer to arrest the person convicted and bring them before the court. A justice or municipal court orders one under art. 45A.259 after an undue-hardship hearing (art. 45A.261 is commitment, not a capias) | CCP art. 43.015(2); arts. 45A.259(a), (d), 45A.261 | V |
| A justice or municipal judge may issue a warrant for the defendant's arrest (former art. 45.014). No warrant for failure to appear at the initial setting unless notice by telephone or regular mail was first given (a date within 30 days and other listed contents). The judge "shall recall an arrest warrant for the defendant's failure to appear if the defendant voluntarily appears and makes a good faith effort to resolve the arrest warrant before the warrant is executed" | CCP art. 45A.104(a), (e), (g) | V |
| A juvenile court may issue a directive to apprehend a child on probable cause, at the request of a law enforcement or probation officer; any law enforcement or probation officer shall take the child into custody. The section says nothing about entry in a computer system | Family Code 52.015 | V |
| In a parole or mandatory supervision case the director of the parole division or a designated agent issues the warrant for a releasee's return ("blue warrant"); the board issues one in another case on the governor's order; a summons may be used instead in some cases | Government Code 508.251(a), (c) | V |
| The judge may issue a warrant for a violation of any condition of community supervision | CCP art. 42A.751(b) | V |
| A search warrant is executed without delay: within three whole days for a general warrant, exclusive of the days of issue and execution, or a shorter period the magistrate sets; 15 days for a DNA specimen warrant; 10 for some chapter 18B warrants | CCP arts. 18.06, 18.07(a) | V |
| Bond forfeiture and surety surrender: an arrest warrant by a magistrate under art. 17.19, a capias on forfeiture under ch. 22 | CCP arts. 17.19, 22.01 | SC (TMCEC forms book 2026) |
| No statute was found requiring an agency to keep a local warrant file, or setting a deadline to enter or clear a warrant in TCIC | | Not proved; the NCIC cycle (`ncic-cjis`) is what the validation default rests on |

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

## Seized property and evidence

Read on 2026-12-06 for roadmap 1.11 (`Documents/specs/1.11-evidence-custody.md`, which shows how each rule is applied).

| Rule | Source | Tag |
|---|---|---|
| Biological evidence (a sexual assault kit's contents, or an item with identifiable biological material collected in a felony investigation that might identify or exclude the actor) is retained by every entity that collects or stores it, a law enforcement agency included: not less than 40 years, or until the limitation period runs, if an actor is unapprehended; after conviction, deferred adjudication or adjudication with no other unapprehended actor, until the conditions in (c)(2)(A) to (E) (execution or death, sentence completed, parole or mandatory supervision, community supervision or juvenile probation completed) | CCP art. 38.43(a) to (c) | V 2026-12-06 |
| A sexual assault examination kit's contents are retained not less than 40 years or until the limitation period runs, whichever is longer, whether or not anyone was apprehended or charged | CCP art. 38.43(c-1) | V 2026-12-06 |
| The attorney for the state, clerk or other officer in possession may destroy biological evidence only after mailing notice to the defendant, the defendant's last attorney of record and the convicting court, and receiving no written objection before the 91st day after the later of proof of the defendant's notice and the mailing to the attorney | CCP art. 38.43(d) | V 2026-12-06 |
| A blood or urine specimen collected in the investigation of an intoxication offense (Penal Code ch. 49) is retained: with no indictment or information, or one dismissed without prejudice, the greater of two years and the limitation period; after a conviction or community supervision, its term; otherwise until an acquittal or a dismissal with prejudice. The person is notified of the periods; under the last two it is destroyed only after that notice and, where the prosecutor's office requires it, its written approval. Since 1 September 2025 a request for that approval the prosecutor does not deny before the 90th day counts as approved ((h), SB 1660, 89th Leg.). It controls over art. 38.43 | CCP art. 38.50(c) to (h) | V 2026-12-22 (HB 1264, 84th Leg., SB 335, 87th Leg., and SB 1660, 89th Leg., as enrolled, and two published copies, through a fetch tool quoting short passages) |
| Unclaimed or abandoned personal property seized by a peace officer, not held as evidence in a pending case and not ordered destroyed or returned, unclaimed for 30 days, goes to the municipality's designee or the county purchasing agent (or the sheriff); the owner is notified by certified mail or a one-time notice on the agency's website and social media, and property unclaimed 90 days after the notice is disposed of; a sale of property worth $500 or more follows a notice published at least 14 days before; for property other than money seized from a Class C arrestee the notice may be given when they are taken into or released from custody, and what is not claimed before the 31st day after release is delivered for disposition and may be sold or donated without further notice ((d-1), (d-2)). For property seized before 1 September 2025 the notice is mailed or published in a newspaper, not posted, and the 90 days are whole (HB 1261, 89th Leg.) | CCP art. 18.17(a) to (d-2) | V 2026-12-06; HB 1261 read 2026-12-22 as the Senate committee reported it, not as enrolled, and in a copy current as of 1 January 2026 |
| Weapons seized in connection with an offense involving a weapon or under Penal Code ch. 46 are held by the seizing agency (prohibited weapons: art. 18.18; stolen: ch. 47). With no prosecution or conviction the magistrate notifies the possessor, returns the weapon on request, or orders it destroyed, sold at public sale or forfeited; after a conviction or deferred adjudication the court orders the same if the weapon is not requested within 60 days. Only a federally licensed firearms dealer may buy at that sale | CCP art. 18.19(a), (c), (d) | V 2026-12-06, read again 2026-12-22 in a published copy current as of 1 January 2026. HB 4933 (89th Leg.), a bill to change (c), was found only as introduced and as the House committee reported it, and that copy has the old text: taken as not law |
| After a final conviction for an offense involving a prohibited weapon, criminal instrument, gambling device or paraphernalia, child pornography, obscene device or material, or a scanning device or re-encoder, the court orders the item destroyed or forfeited to the state | CCP art. 18.18(a) | V 2026-12-06 |
| A firearm seized from a person taken into emergency detention (Health and Safety Code 573.001), not in connection with a weapon or Penal Code ch. 46 offense: the person gets a receipt and notice of the return procedure, the agency notifies the closest family member by the 15th day, and returns it on a written request, after a check that the person may lawfully possess it ((d)), to them, to whoever a notarized release and an affidavit name ((f)), or to another lawful owner on an affidavit ((g)); unclaimed before the 121st day after that notice, the agency may have it sold by a licensed firearms dealer, the proceeds to the owner. It may not be destroyed or forfeited | CCP art. 18.191(a), (b), (d), (f) to (h) | V 2026-12-06, read again 2026-12-22 in a published copy current as of 1 January 2026 |
| An officer holding property alleged to be stolen holds it subject to the order of the proper court only if ownership is contested or disputed, and always when the property is governed by Finance Code ch. 371 (pawnshops) | CCP art. 47.01(a), (b) | V 2026-12-06, read again 2026-12-22 in a published copy current as of 1 January 2026 |
| With no criminal action pending, a magistrate may hold a hearing on the right to possess allegedly stolen property and order it delivered outright, delivered on condition that it be available to the prosecution (on the state's motion), or kept by the officer pending the investigation | CCP art. 47.01a(a) | V 2026-12-06, read again 2026-12-22 in a published copy current as of 1 January 2026 |
| An officer who seizes property alleged to be stolen files a schedule of it, with its value and the known claimants, with the court having jurisdiction | CCP art. 47.03 | V 2026-12-06 |
| Forfeited controlled substance property is retained, delivered or destroyed as the district court orders | Health and Safety Code 481.159(a) | V 2026-12-06 |
| Forfeited controlled substance property may be destroyed without a court order before the case ends if at least five random samples are taken and enough kept for discovery, photographs depict the whole amount, and the gross weight or measure is recorded | Health and Safety Code 481.160(a) | V 2026-12-06 |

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
