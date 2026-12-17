---
name: modern-policing-practices
description: Current law enforcement practice and records law as it bears on RMS design - public records release and redaction, victim and juvenile confidentiality, expunction, sealing and retention, discovery obligations, traffic stop and racial profiling data, use-of-force, pursuit, complaint and custodial death reporting, body-worn camera and digital evidence handling, mental health and crisis response data, community and problem-oriented policing, accreditation standards, and governance of technology such as licence plate readers, facial recognition and AI report drafting, with the Texas statutory duties and deadlines an agency's software must support. Use this whenever a feature decides who may see, release, correct, seal or delete a police record, when adding stop, force, pursuit, complaint, crisis or camera data, when asked what an agency is legally required to capture or report beyond NIBRS, when designing public-facing output (blotters, crime maps, open data, printed citations), or when a design choice could affect civil liberties, bias or public trust. Read it before building any delete, purge, export, share, redact or public-release function, even if the request sounds purely technical.
---

# Modern policing practice for RMS design

A records system encodes policy. What it requires officers to capture, what it lets them
skip, who can see a record, how long the record lives and what can be published all
turn into agency practice the day the software goes live. This skill is the background
needed to make those choices deliberately.

It is not legal advice. Laws vary by state and change every session. The Texas material
is specific because this project is Texas-oriented, and it carries its own warning
about checking the current statute.

## Which reference to read

| You are working on | Read |
|---|---|
| Who may see a record; public information requests; redaction; victim, juvenile and medical confidentiality; expunction, sealing and nondisclosure; retention and purge; discovery; criminal history and intelligence rules; campus crime logs | `references/records-law-and-release.md` |
| Traffic and pedestrian stop data; use of force; pursuits; complaints and internal affairs; early intervention; custodial deaths; body-worn and in-car video; crisis and mental health contacts | `references/accountability-data.md` |
| Policing models an RMS is expected to support (community policing, problem solving, intelligence-led, evidence-based, CompStat), accreditation, victim-centred practice, and governance of ALPR, facial recognition, AI drafting, drones and other technology | `references/policing-models-and-technology.md` |
| The Texas duties, recipients and deadlines, with statute citations | `references/texas-duties.md` |

Related skills: `nibrs-ucr-reporting` for crime reporting (including the Texas family
violence, drug seizure and sexual assault segments); `ncic-cjis` for criminal justice
information security; `rms-data-entry` for capture; `police-analytics` for how the data
is measured and published; `rms-interfaces` for delivery to outside systems.

## Principles

1. **Capture accountability data as structured records, at the time of the event.** A
   stop, a use of force, a pursuit and a complaint each get their own record linked to
   the incident, people and officers involved. Narrative text cannot be counted, and
   data reconstructed in February for a March deadline is unreliable.
2. **Every person-identifying field has an audience.** Decide per field who may see it
   inside the agency, what goes to other agencies, and what may be public. Victims of
   sexual offenses, juveniles, witnesses, informants and people in crisis have specific
   protections. Build release as a rule-driven view, never as ad hoc redaction of a
   print-out.
3. **Deletion is a legal act with several forms.** Soft delete, sealing, restricted
   access, expunction, retention purge and correction are different operations with
   different authority, scope and audit needs. See the table below.
4. **Record officer decisions with their basis.** The reason for a stop, the basis for
   a search, the resistance met before force. These fields exist so that conduct can be
   reviewed, so make them mandatory, coded and hard to fill with a default.
5. **Perception and self-report are different facts.** Stop-data laws ask what the
   officer perceived or what the person stated. Identity records ask what is true of
   the person. Do not copy one into the other.
6. **Do not let the software create labels about people without review.** Gang
   membership, "known offender", mental health and caution flags follow a person for
   years. Each needs entry criteria, a source, a reviewer, a review date and a way to
   remove it.
7. **Measure what the agency wants more of.** If the system only counts arrests and
   citations, that is what supervisors will manage. Problem-solving work, referrals,
   crisis diversions and community contacts need to be recordable too.
8. **Publish with care.** Public output is generalized in location, stripped of
   protected people, and labelled with its definitions. See `police-analytics`.
9. **Name the rule.** When a design decision rests on a statute, standard or policy,
   cite it in the code comment, the validator message or the design note, so that the
   next change in the law can be traced to the code that depends on it.

## Kinds of removal

| Operation | What it means | Who authorizes | What the system must do |
|---|---|---|---|
| Soft delete | Entry made in error, hidden from normal use | Records supervisor | Hide, keep, allow restore, audit. This project's default delete |
| Restriction | Record exists but only named roles or people can open it (internal investigations, sensitive victims, active cases) | Agency policy | Enforce on every path: search results, links from other records, read models, exports, audit views |
| Sealing or nondisclosure | Record kept but closed to the public and often to most agency users; still available to criminal justice agencies for stated purposes | Court order or statute | Flag at person-and-event level, exclude from public release and general search, log every access |
| Expunction | Record and index references destroyed or returned to the court, and the agency may not acknowledge that it existed | Court order | Remove or irreversibly de-identify across aggregates, read models, attachments, mugshots, outbox history, exports and, on schedule, backups. Keep only what the order allows as proof of compliance |
| Retention purge | Record destroyed because its scheduled life has ended | Retention schedule plus agency approval | Compute eligibility by record type and event date, honour legal holds, produce a destruction log |
| Correction | Record was wrong and is fixed | Records supervisor; some statutes give the subject a right to request it | Keep the prior value in audit history, propagate to anything already sent to the state or other agencies |

## Applying this in Authority.Records

Check the current code before relying on this table.

| Topic | Where to look | What to consider |
|---|---|---|
| Delete behaviour | Soft delete with EF Core global query filters across aggregates | Soft delete alone cannot satisfy an expunction order or a retention purge. Those need a deliberate, audited hard-removal path that also covers read models (`Modules.Records.Application/ReadModels`), narratives, mugshot files, outbox payloads and scheduled read-model rebuilds |
| Audit | `Shared.Infrastructure/Audit`, the Logs pages | Views of restricted, juvenile and sealed records should be audited, not only edits. Audit entries themselves may hold expunged identifiers |
| Tenant isolation | `ITenantProvider`, agency-scoped query filters | Sharing between agencies must be an explicit, logged act. Shared locations are fine; shared names are a policy decision |
| Names and roles | `Name`, incident involvements, `ArrestNameSnapshot`, `CitationNameSnapshot` | Victim pseudonyms, juvenile status as of the event, and per-involvement confidentiality flags. Snapshots keep copies that removal operations must reach |
| Narratives | `Narrative`, `NarrativeLink` | Free text is where protected names and medical details leak. Release logic cannot rely on structured-field redaction alone |
| Citations | `Citation`, `CitationTexasDetails`, `CitationOffenseDetails`, print templates under `Documents/TexasCitation` | Texas stop-data elements are captured per stop, and printed citations and warnings carry compliment and complaint contact details. See `references/texas-duties.md` |
| Mugshots | `Mugshot`, `MugshotLink`, upload storage volume | Booking photos are subject to release limits, expunction and juvenile rules. Files on disk need the same lifecycle as rows |
| Attachments | `Attachment`, `Modules.Records.Application/Attachments` (`AttachmentWithholding`, `AttachmentServing`), the record file store (roadmap 1.8) | A scan or photo can name a protected victim and no code can read it, so a report's files are withheld from users without `records.pseudonym` while a pseudonym is in force, decided at read time. A download is an output on the log, nothing is served until the stored file matches its recorded hash, and a file of a restricted record opens that record. Files on disk need the same lifecycle as rows |
| Public demo | `Modules.Records.UI/Demo` | Synthetic data only. Do not use real names, addresses or incidents in seed data or screenshots |
| New record types | `Documents/records-module-blueprint.md`, `Documents/feature-template.md` | Use-of-force, stop, pursuit and complaint records follow the same aggregate, command and read-model pattern, with stricter access rules |

## Questions to ask before building a records feature

- Which statute, policy or standard requires this data, and who receives it?
- Who inside the agency may see it, and is that narrower than the incident itself?
- Does any part of it identify a victim, juvenile, witness, informant, patient or
  officer under investigation?
- What is its retention period, and what event starts the clock?
- If a court ordered this person's record expunged tomorrow, what would have to change?
- Could a count from this data be published? What would be misleading about it?
- Does an officer have to enter something they cannot know at the time?
