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

This skill was written without access to the statute text. The official statute site and
the common statute mirrors were blocked from the environment it was written in, so
nothing here was read in a primary source. Each fact carries one of two tags:

- **Search-confirmed**: the statement appeared in web search results quoting or
  summarising a named source (a statute mirror, Texas DPS, the Texas Municipal Courts
  Education Center, the Texas Indigent Defense Commission, court opinions) in late 2026.
  The exact subsection wording was usually not visible.
- **Recalled**: from general knowledge, not confirmed by a search. Treat as a lead.

Consequences:

1. **Never put an article number, deadline or required wording from this skill into
   code, printed forms or a pull request description as fact.** Open the current statute
   (statutes.capitol.texas.gov) or the DPS document, confirm it, and cite what you read.
2. **Make every deadline and every printed legal text configuration, not a constant.**
   The legislature meets every two years and changed bail law in 2021 and 2025.
3. **Watch the renumbering.** A nonsubstantive revision moved parts of the Code of
   Criminal Procedure on January 1, 2025: Chapter 2 became 2A and 2B, Chapter 45 became
   45A, Chapter 55 became 55A, among others (search-confirmed, H.B. 4504, 88th
   Legislature). A further revision creating Chapters 5A, 9A, 49A and 50A was reported
   with an effective date of April 1, 2027 (search-confirmed, H.B. 1610, 89th
   Legislature; sources disagreed on the date). Old numbers still appear on forms,
   training material and in other skills in this repo.
4. **When you verify a fact, update the tag here** to "Verified" with the date and the
   source, so the next reader does not repeat the work.

This is engineering reference, not legal advice. The agency's legal advisor and the
district and county attorneys decide how the law applies.

## Which reference to read

| You are working on | Read |
|---|---|
| Offense levels and courts; arrest, magistrate, probable cause, bail and release clocks; family violence holds and orders; filing and discovery | `references/statutes-and-deadlines.md` |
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
