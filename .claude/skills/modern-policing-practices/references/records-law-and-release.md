# Records law: access, release, confidentiality, removal and retention

General principles first, then federal rules that apply everywhere, then how to build
for them. Texas specifics are in `texas-duties.md`. Nothing here replaces the agency's
legal adviser: use it to know which questions exist and what the software must be able
to do once they are answered.

## Contents

- [Three audiences for every record](#three-audiences-for-every-record)
- [Public records requests](#public-records-requests)
- [What is usually public and what is usually protected](#what-is-usually-public-and-what-is-usually-protected)
- [Victims and witnesses](#victims-and-witnesses)
- [Juveniles](#juveniles)
- [Medical and mental health information](#medical-and-mental-health-information)
- [Criminal history and intelligence information](#criminal-history-and-intelligence-information)
- [Motor vehicle and driver records](#motor-vehicle-and-driver-records)
- [Expunction, sealing and nondisclosure](#expunction-sealing-and-nondisclosure)
- [Retention and destruction](#retention-and-destruction)
- [Discovery and disclosure to the prosecution](#discovery-and-disclosure-to-the-prosecution)
- [Campus agencies: the Clery Act](#campus-agencies-the-clery-act)
- [Building release and redaction](#building-release-and-redaction)
- [Building removal](#building-removal)

## Three audiences for every record

| Audience | Governed by | Typical rule |
|---|---|---|
| Inside the agency | Agency policy, CJIS Security Policy for CJI, need-to-know | Most sworn and records staff see most reports. Narrower access for internal affairs, active sensitive investigations, juvenile files, informant identities, sealed records |
| Other criminal justice agencies | Statute, information-sharing agreements, CJIS rules | Broad sharing for criminal justice purposes, logged. Some records (expunged, some juvenile) are closed even to other agencies |
| The public, press, parties and insurers | State public records law and specific confidentiality statutes | Presumption of openness, cut back by exceptions for investigations, privacy and protected classes of people |

A feature that shows or exports a record has to know which audience it serves. "Print
report" for an officer and "print report" for a counter request are different
operations.

## Public records requests

Every state has a public records statute (in Texas, the Public Information Act,
Government Code chapter 552). The common shape:

- Anyone may ask; the requester usually need not say why.
- The agency has a short statutory clock to produce the record, or to claim an
  exception, or (in some states, Texas among them) to ask the attorney general for a
  ruling.
- Exceptions are either mandatory (the information is confidential by law and must be
  withheld) or discretionary (the agency may withhold, and can lose the right by missing
  a deadline).
- Even when an investigation exception applies, a core of "basic information" about a
  crime or an arrest is usually public.
- Certain requesters have a special right of access: the person the record is about, a
  crime victim, a party to a crash, a parent of a juvenile.

What the software needs: a request log (requester, date received, what was asked,
deadline, what was released or withheld and under which exception, who approved, fee),
a release copy generated from the record with redactions applied and recorded, and a
way to reproduce exactly what was released on a given date.

## What is usually public and what is usually protected

This is the general pattern. The state statute and attorney general rulings decide.

| Usually releasable | Usually withheld or redacted |
|---|---|
| That an offense was reported: type, date, time, general location | Details that would compromise an open investigation: suspect leads, undisclosed evidence, investigative steps |
| Name, age and charge of an adult arrestee; arrest date and place; arresting agency; bond | Identity of victims of sexual offenses, trafficking and often family violence and stalking |
| A description of the offense and the premises involved | Juvenile suspect, offender and often victim identities |
| Names of investigating officers | Informant and undercover officer identities; some witness contact details |
| Daily logs and blotters, call-for-service summaries | Social security numbers, driver licence and plate numbers, dates of birth where protected, financial account numbers |
| Crash reports to the parties, their insurers and others the statute lists | Medical and mental health details; criminal history record information obtained from state or federal files |
| Closed-case files, subject to the privacy redactions on the right | Personal information of officers and their families; security details; images of victims; body camera video in private spaces |

"Basic information" in Texas practice means the kind of information on the first page
of an offense or arrest report (see `texas-duties.md`). It must be released even when
the rest of the report is withheld, and even if it sits in the narrative rather than on
the front page. A design that puts all the public facts in structured fields and all the
sensitive detail in restricted sections makes this much easier.

## Victims and witnesses

- **Sexual offense victims** are protected almost everywhere. Many states, including
  Texas, let the victim choose a pseudonym that replaces their name in public files and
  records, with the true identity kept on a confidential form.
- **Family violence, stalking and trafficking victims** often have similar pseudonym or
  address-confidentiality programs. A participant's substitute address is the one that
  goes on reports.
- **Child victims** are protected by both victim and juvenile rules.
- **Victim rights laws** give victims a right to information about the case: the report
  number, the investigator, arrest and release notifications, and often a free copy of
  the report. Record that the required notices were given, and when.
- **Witness safety**: contact details of witnesses are frequently withheld while a case
  is open, and addresses often permanently.

Design consequences: a pseudonym is a first-class attribute of the person's involvement
in that incident, not an alias on the master name. The true name stays linked for
investigators with the right to see it. Every output (screen list, printed report,
search result, export, notification) chooses which name to show based on the audience,
and defaults to the pseudonym.

## Juveniles

Common rules, with state variation in ages and detail:

- Law enforcement records about a child are confidential and may be shared only with
  listed recipients (juvenile justice agencies, the child and parents, some schools).
- Juvenile records must be kept separate from adult records. For electronic records
  that means access controls that are separate and distinct, not just a flag on a
  shared list.
- Fingerprinting and photographing a juvenile is limited to listed circumstances.
- Juvenile records are sealed or destroyed on a schedule or on application, sometimes
  automatically at a set age.
- A juvenile certified to stand trial as an adult is treated as an adult for that case.

Design consequences: decide juvenile status from the date of birth and the event date
under the state's rule (do not rely on a checkbox); apply the restriction to the
involvement, since the same person has juvenile involvements in old records and adult
ones in new records; and make sure master-index search does not reveal a juvenile
involvement to a user who could not open the record.

## Medical and mental health information

- A police department is generally not a HIPAA "covered entity", so HIPAA does not
  govern its own reports. Hospitals and ambulance services are covered, and HIPAA limits
  what they may hand to police.
- State law commonly makes mental health commitment records, medical examiner details,
  sexual assault examination records and communicable-disease information confidential.
- Jail medical screening is health information and belongs behind its own permission.

Record what the officer observed and did. Do not build fields that invite diagnosis
("is the subject mentally ill?"). Prefer "behaviour observed" and "officer believed the
person was in crisis" with the legal authority used.

## Criminal history and intelligence information

- **Criminal history record information** obtained from state or FBI systems is governed
  by 28 CFR Part 20 and the CJIS Security Policy: use for authorized purposes only,
  limits on secondary dissemination, and a log of who received it. See the `ncic-cjis`
  skill. An agency's own arrest records are its own records; the rap sheet it pulls from
  the state is not.
- **Criminal intelligence systems** that receive federal funding and share between
  agencies are governed by 28 CFR Part 23. Its operating principles are the accepted
  standard well beyond the systems it formally covers:
  - A person or organization is entered only on reasonable suspicion of involvement in
    criminal conduct, and the information is relevant to that conduct.
  - No collecting information about political, religious or social views, associations
    or activities unless it relates directly to the criminal conduct.
  - Dissemination only on need to know and right to know, with a record of who
    received what.
  - Information is reviewed and validated periodically and purged when no longer
    supported; the retention period may not exceed five years without revalidation.
  - Security, audit and sanctions for misuse.
- **Gang files and similar designations** are a form of intelligence record. Several
  states add their own criteria, notice and removal rules.

Design consequences: keep intelligence and field-interview records separate from
incident reports, with an entry basis, a source reliability and content validity
rating, a review-by date, and automatic surfacing of records due for review.

## Motor vehicle and driver records

The federal Driver's Privacy Protection Act (18 U.S.C. 2721 and following) restricts
disclosure of personal information obtained from state motor vehicle records. Law
enforcement use is permitted; passing the information on to the public is not. Driver
licence numbers, plate numbers and registration details that came from the state's
files should be redacted from public releases, and state law often says so separately.

## Expunction, sealing and nondisclosure

| Order | Effect | Notes |
|---|---|---|
| Expunction (expungement) | Records and files of the arrest are destroyed or returned to the court; index references are deleted; the agency and the person may deny the arrest occurred | Arrives as a court order naming the person, the arrest and the agencies. Has a compliance deadline. Covers copies sent to other agencies and vendors |
| Nondisclosure or sealing (adult) | The agency may not disclose the record to the public, but criminal justice agencies and some licensing bodies keep access | The record stays, flagged |
| Juvenile sealing | Record closed to everyone except on court order; sometimes physically removed | Often automatic at a certain age when conditions are met |
| Pardon, identity-theft and wrong-person expunctions | Variants with the same mechanics | Identity-theft cases need the misused identity cleared while the true offender's record remains |

What an order touches in a typical RMS: the arrest, its charges, booking photos and
prints, the person's involvement in the related incident (the incident itself usually
survives, since a crime was still reported, but the person's identity as arrestee is
removed), citations, name-index entries created only by that arrest, attachments,
narratives that name the person, data already sent to the state and other systems,
audit entries that reveal the arrest, and backups.

## Retention and destruction

- Retention periods come from a state or local records schedule (in Texas, the State
  Library and Archives Commission's Local Schedule PS for public safety records,
  adopted by the agency) plus agency policy. Periods differ by record type and often by
  offense: homicide and sexual assault files are commonly kept far longer than
  misdemeanor reports.
- The clock starts at an event: report date, case closure, final disposition, the
  subject's age of majority, the end of a sentence.
- A legal hold (litigation, appeal, records request, internal investigation) suspends
  destruction.
- Destruction is documented: what, when, under which schedule entry, who approved.
- Some records carry maximum periods as well as minimums: intelligence records without
  revalidation, licence plate reads, video with no evidentiary value, field interviews
  under some policies.
- Keeping everything forever is not a neutral default. It increases breach exposure and
  records-request workload, and in some categories it is unlawful.

## Discovery and disclosure to the prosecution

- Under *Brady v. Maryland* and *Giglio v. United States* the prosecution must disclose
  evidence favourable to the defence, including material that undermines a witness's
  credibility, and that duty reaches material held by police.
- State discovery statutes (in Texas, the Michael Morton Act in Code of Criminal
  Procedure article 39.14) require broad, continuing disclosure of offense reports,
  statements and evidence, and require agencies to hand everything to the prosecutor.
- What the software needs: a complete case package (every report, supplement,
  attachment, photo, recording reference and property record linked to the incident,
  including prior versions where a report was amended), a record of what was sent to
  the prosecutor and when, and the ability to send later additions without resending
  everything.
- Supplements exist so that the original report is never overwritten. Version history
  on narratives is part of discovery, not just good hygiene.

## Campus agencies: the Clery Act

Colleges that take federal student aid must, under the Clery Act (20 U.S.C. 1092(f)):

- Keep a **daily crime log** open to the public, with the nature, date, time and
  general location of each crime and the disposition of the complaint if known. Entries
  are added within two business days of the report. The most recent 60 days are open
  for inspection during business hours.
- Publish an **annual security report** with three years of statistics for listed
  crimes, counted by Clery geography (on campus, student housing, non-campus property,
  adjacent public property).
- Issue timely warnings and emergency notifications.

Clery crime definitions follow the FBI's, but the counting rules and geography are its
own. A campus RMS needs a Clery geography attribute on locations and a Clery
classification beside the NIBRS one.

## Building release and redaction

1. **Classify fields once.** Each field or section carries a sensitivity class
   (public-basic, investigative, personal identifier, protected person, medical,
   CJI-derived). Release rules are written against classes, not screens.
2. **Decide by audience and case state.** Inputs: who is asking (public, victim,
   involved party, other agency, prosecutor), whether the case is open or closed,
   whether any involved person is protected, whether any order applies.
3. **Generate a release copy; never edit the record.** The copy has redactions applied,
   each tied to the exception relied on. Store what was released.
4. **Treat free text as unsafe by default.** Narratives are withheld or manually
   reviewed unless the audience is entitled to them. Automated redaction of names in
   narrative is an aid to a human reviewer, not a release decision.
5. **Check every exit.** Screens, printed reports, PDF exports, search results,
   notifications, interface messages, analytics extracts and public maps are all
   releases.
6. **Fail closed.** If a record has a protected flag the rule engine does not
   understand, withhold and ask.

## Building removal

1. **Model the order.** A removal request is a record with its own lifecycle: received,
   scope identified, approved, executed, verified. Keep the order number, the court,
   the due date and who did what.
2. **Find everything.** Walk from the person-and-event outward: aggregates, links,
   snapshots, narratives, attachments and images on disk, read models, search indexes,
   outbox and event history, exports and interface queues, caches.
3. **Choose destroy or de-identify per item** as the order requires, and make
   de-identification irreversible.
4. **Handle derived data.** Rebuildable projections must not resurrect removed data
   from an event log or a snapshot. Statistical counts may usually remain.
5. **Handle what was sent elsewhere.** Record which outside systems received the data
   and produce the notices or delete messages they need.
6. **Deal with backups by policy.** Typically: backups age out on a fixed cycle, and a
   restore replays the removal log before the system returns to use.
7. **Prove it without keeping it.** The compliance record says an order was executed on
   a date. It does not restate the expunged facts unless the statute allows that.
