---
name: texas-arrest-to-court
description: What Texas law and Texas DPS expect between an arrest or citation and the courtroom, as it affects RMS data - Penal Code offense levels and which court hears them, the DPS offense code list behind a charge catalog, criminal history reporting to DPS (the TRN and TRS tracking numbers, fingerprints, who reports what and when), taking an arrested person before a magistrate, probable cause and release deadlines, bail and emergency protective orders, citation in place of arrest and what a citation must contain, Class C cases in municipal court, juveniles (custody, processing offices, fingerprints, record separation), and filing with the prosecutor including the agency's disclosure duty. Every statement carries a verification status. Use this whenever work touches a charge's statute, level, degree or offense code, the charge catalog or its seed data, arrest or booking fields, a deadline measured from an arrest, magistration, bond, a citation's printed content or court date, juvenile arrests or contacts, a tracking number for state criminal history, or a prosecutor filing. Read it before writing any validation, timer or printed text that claims to reflect Texas law.
---

# Texas: from arrest to court

An arrest starts several clocks and several reporting duties at once. The officer has to
get the person in front of a magistrate; the state criminal history file has to receive
the arrest with fingerprints and a tracking number; the prosecutor has to receive the
case; and if the person is a child almost every rule changes. The RMS does not run the
jail or the court, but it is where the arrest, the charges and the dates are first
recorded, and those values are relied on by everyone downstream.

## Read this first: how far to trust this skill

Each fact in the reference files carries one of three tags:

- **V, verified**: read in the current text on the official statute site
  (statutes.capitol.texas.gov) or on the Texas DPS site on 2026-11-22, unless the row gives
  a later date. Chapters read: Code of Criminal Procedure 2A, 5, 14, 15, 16, 17, 27, 39, 45A
  and 66; Penal Code 8, 12 and (on 2026-11-26, sections 38.01 and 38.02) 38; Transportation
  Code 543; Family Code 51, 52 and 58; and, on 2026-11-26 for protective orders, Code of
  Criminal Procedure 7B, 17.40, 17.49, 17.51, 17.52 and 17.292, Family Code 6.504, 82.011, 83, 85, 86, 88
  and 261 subchapter F, Penal Code 25.07 and Government Code 411.042(b)(6); and, on 2026-12-06 for evidence, Code of
  Criminal Procedure 18.17, 18.18, 18.19, 18.191, 38.43, 47.01, 47.01a and 47.03 and Health and Safety Code 481.159 and 481.160; and,
  on 2026-12-20 for the Class C charge seed (through a fetch tool quoting short passages), Penal Code 12.23, 12.41, 22.01,
  28.03, 31.03, 42.01, 49.02 and 49.031, Alcoholic Beverage Code 106.04, 106.05 and 106.071, and Transportation Code
  521.021, 521.025, 542.401, 542.404, 544.007, 544.010, 545.060, 545.062, 545.104, 545.152, 545.351, 545.352 and 601.191; and, on
  2026-12-22 for the tracking numbers, the DPS CCH Data Dictionary 1.8 and the DPS adult and juvenile reporting manuals; and, on
  2026-12-23 for the incident's family violence section, Code of Criminal Procedure 5, 5A, 17.292 and Penal Code 22.01, 22.02, 25.07, 25.072 and 25.11; and, on
  2026-12-28 for the probable cause affidavit, Code of Criminal Procedure 14.06(a) and (a-1), 15.04, 15.05, 15.052, 15.17(a) and (a-2), 17.033 and 17.292(a) and (d-3),
  Government Code 602.002 and Civil Practice and Remedies Code 132.001. Only the
  sections cited in a V row were read, not every section of those chapters.
- **SC, search-confirmed**: the statement appeared in web search results quoting or
  summarising a named source in late 2026. The exact wording was not read.
- **R, recalled**: from general knowledge, not confirmed. Treat as a lead.

Still unverified: which trial court hears which level, the 2025 constitutional bail
amendment, the DPS forms themselves, the DWI, DNA, sexual assault kit and
victim notification duties, and the conditions under which juvenile records are sealed (what an
agency does on receiving a sealing order was read on 2026-11-29: Family Code 58.259).

Consequences:

1. **A V tag has a date.** Law changes every odd-numbered year, mostly on September 1.
   Before a deadline or required wording goes into code, a printed form or a pull request
   description, open the current statute and confirm it, even for a V row older than the
   last legislative session. For SC and R rows, always.
2. **Make every deadline and every printed legal text configuration, not a constant.**
   The legislature meets every two years and changed bail law in 2021 and 2025.
3. **Watch the renumbering.** A nonsubstantive revision moved parts of the Code of
   Criminal Procedure on January 1, 2025: Chapter 2 became 2A and 2B, Chapter 45 became
   45A, Chapter 55 became 55A, among others (2A and 45A verified in use; the rest
   search-confirmed, H.B. 4504, 88th Legislature). A further revision creating Chapters
   5A, 9A, 49A and 50A was reported with an effective date of April 1, 2027
   (search-confirmed, H.B. 1610, 89th Legislature; sources disagreed on the date).
   Chapter 5 was still in force on 2026-11-22. Old numbers still appear on forms,
   training material and in other skills in this repo.
4. **When you verify a fact, update its tag** to V and the date in this section, so the
   next reader does not repeat the work.
5. **Reading the statutes from a cloud session.** The statute site is a script-driven
   page; the text comes from `https://tcss.legis.texas.gov/resources/<CODE>/htm/<CODE>.<chapter>.htm`
   (for example `CR/htm/CR.17.htm`, `PE/htm/PE.12.htm`, `FA/htm/FA.58.htm`,
   `TN/htm/TN.543.htm`). Both hosts must be allowed in the environment's network settings.

This is engineering reference, not legal advice. The agency's legal advisor and the
district and county attorneys decide how the law applies.

## Which reference to read

| You are working on | Read |
|---|---|
| Offense levels and courts; arrest, magistrate, probable cause, bail and release clocks; family violence holds and orders; protective orders and magistrate's orders for emergency protection; filing and discovery | `references/statutes-and-deadlines.md` |
| The DPS offense code list, the charge catalog, criminal history reporting, TRN and TRS, fingerprints, who reports what | `references/offense-codes-and-criminal-history.md` |
| Citations in place of arrest, what a citation must contain, municipal court, and everything about juveniles | `references/citations-and-juveniles.md` |
| How any of this maps onto the code today and what to build | `references/authority-records-mapping.md` |

Related skills: `rms-data-entry` (arrest, booking and citation fields generally),
`nibrs-ucr-reporting` (crime statistics reporting, which is separate from criminal
history reporting), `modern-policing-practices` (`references/texas-duties.md` has the
wider list of Texas reporting and confidentiality duties, with its own verification
tags), `ncic-cjis` (handling of criminal history information), `rms-interfaces` (Livescan
and court interfaces), `investigations-case-management` (the filing packet).

## The sequence, in one view

```
Offense ──▶ Citation (most fine-only offenses; some A/B misdemeanors) ──▶ municipal or
   │                                                                      justice court
   ▼
 Arrest ──▶ Booking: fingerprints, tracking number ──▶ Arrest reported to DPS
   │
   ▼
 Magistrate: warnings, probable cause, bail, counsel request, protective order
   │
   ├── released on bond            ├── held
   ▼                               ▼
 Case filed with county or district attorney (with disclosure statement)
   │
   ▼
 Prosecutor accepts or declines ──▶ reports its action to DPS with the same tracking number
   │
   ▼
 Court disposition ──▶ clerk reports to DPS

 Child (10 to 16): custody, juvenile processing office, release to parent or referral to
 juvenile court. Separate records, separate reporting, separate rules throughout.
```

## Working method

1. Identify which step of the sequence the feature touches and who else relies on the
   value (jail, magistrate, DPS, prosecutor, court).
2. Look the rule up in the reference file, note its tag, and verify it at the source if
   the feature depends on it.
3. Store facts and dates; compute deadlines from settings. Show "hours since arrest" and
   let the agency configure the thresholds that turn it amber and red.
4. Ask whether the person is a child at the time of the offense. If so, stop and read the
   juvenile section before designing anything.
5. Keep the charge as the agency filed it distinct from what the prosecutor accepts and
   what the court disposes.
6. Degrade to manual entry: tracking numbers are typed if there is no Livescan interface,
   and court dates are typed if there is no court interface.
