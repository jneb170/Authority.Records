# Narrative kinds, the affidavit and signatures

Post-MVP queue item 12. A report's narratives are its words, and until now nothing said what each one is or, on screen, who wrote
it: the screen showed a title, "Written" and a time, and the only difference between two narratives was whether one was a supplement,
which is about the report and not the text. A reader could not tell a witness's statement from the officer's own account without
opening it, and the prosecutor's packet headed every one "narrative". Not a roadmap core item, so the core figures do not change.

Owner rulings: [Documents/rulings/narrative-kinds.md](../rulings/narrative-kinds.md) (24 December 2026, "all as recommended").

## Progress

- [x] **PR 1: what kind of narrative it is, and who wrote it.** The kind on a narrative, its forms, prints, filing packets and
      templates; the writer's name and badge on screen. One additive migration. Fable `high`, up to 3 rounds.
- [ ] **PR 2: the probable cause affidavit, signed on paper.** Packet `Documents/build-packets/post-mvp-12-pr2.md`; its part is
      "The affidavit" below. Built so far: the rows, their rules, the review freeze, the lock once sworn, the setting and the
      migration. Still to build: the requests, the print, the screen (the list is under "The affidavit", "Still to build").
- [ ] **PR 3: signing on a screen, and an officer's stored signature.** Packet `Documents/build-packets/post-mvp-12-pr3.md`; it
      adds a part "Signatures".

## Decisions (PR 1)

1. **A kind is an item of a picklist,** `NarrativeKind` ("Narrative Kind" on the Picklists page), which each agency changes as it
   does any other list. It starts with five: Report, Arrest narrative, Statement, Follow-up, Other. **The probable cause affidavit
   is not one of them:** it is a document with rules of its own (PR 2). A narrative stores the item's id.
2. **Never required, never guessed.** A narrative written before this has no kind and shows none; nothing reads a title to work
   one out, and there is no backfill. A new narrative's form starts as "Report" on an incident, "Arrest narrative" on an arrest and
   "Follow-up" for a supplement, while the agency has that item switched on, and as nothing on a citation or where the item is off.
   The writer can change it or clear it ("No kind"). What the form sends is what is stored: the server proposes nothing.
3. **A supplement stays a supplement** and may have a kind as well: "Supplement", then the kind.
4. **The kind is content.** Changing it needs what changing the title needs: the narrative's lock, a report that is not waiting for
   review or approved, and the same right to the record. Whoever changes it is a contributor as for any change of the text, and the
   record's history has a row for it ("Narrative kind: Report to Statement.").
5. **An item is switched off, never removed.** A narrative keeps the kind it was given and keeps showing it; nothing new is given
   it. Its own select still lists it, marked "(no longer offered)", so saving the text never asks for another.
6. **A template may name a kind, by the item's value** (`Statement`), never by an id: a region's template serves many agencies,
   and each has items of its own. Inserting it gives the form this agency's active item of that value, unless the writer has
   chosen a kind; where the agency has no such item it changes nothing.
7. **Who wrote it, on screen:** "Written by R. Morales (4127), Dec 24, 2026, 14:05 CST" and, where somebody else changed it last,
   "changed by …" with the time. The name is the one the person's account holds and the number is their badge in the agency of the
   record. A person who has left still shows by name; one with no name on file is "Unknown".
8. **Prints and filing packets** head a narrative with its kind in place of the word "Narrative" ("Statement: …"); a supplement
   reads "Supplement, Follow-up: …". **Release copies stay as they were** ("Narrative 1", "Supplement 1"): a kind chosen from an
   agency's own list could say something about a person.

### What must hold

- A writer's name is a staff name, shown to whoever may read the narrative. It is not text of the record and does not pass through
  the pseudonym screen. Nothing else of the person is sent: no e-mail address (an account with no name shows as "Unknown", where a
  print would fall back to the address), and no id beyond `createdBy` and `modifiedBy`, which the answer already held.
- A reader shown the text with a victim's details replaced (`textWithheld`) cannot change it, and cannot change its kind either: a
  save sends the text, so a change of kind alone is refused with the same code (`pseudonym-text-withheld`), on `KindId`.
- The read copy carries the kind, writing it again from the narrative gives the same row, and a row written before this has none.
- A stored filing packet is not rewritten, and a narrative with no kind has the fingerprint it had before kinds existed, so
  nothing already sent to a prosecutor is offered again.

## As built: PR 1

**Domain.** `Narrative.KindId` (nullable) and `Narrative.SetKind`, which checks what `UpdateContent` checks (`EnsureCanModify`)
and raises `NarrativeKindChangedDomainEvent` with what the list called both kinds at that moment, so the history row needs no
lookup and still reads right after an item is renamed. `PicklistTypes.NarrativeKind` with its five defaults in
`PicklistDefaults`; `NarrativeKinds` holds their values and `StartingValue(ownerType, isSupplement)`. `NarrativeTemplate` and
`LayerNarrativeTemplate` gain `KindValue` (at most 100 characters, the length of a picklist value) through
`NarrativeTemplateContent.Of(name, codes, text, kind)`.

**Whose list.** A narrative has no agency of its own; it is on one incident, arrest or citation, each of one agency.
`NarrativeKindChoice` (`Modules.Records.Application/Narratives/`) reads that agency and refuses, as a validation error on
`KindId`, a kind that is not an active `NarrativeKind` item of it: another agency's, an item of another list, one switched off, or
an unknown id. The kind a narrative already has is always accepted back.

**Requests.** `CreateNarrativeCommand` takes `KindId`. `UpdateNarrativeContentCommand` takes `KindId` and `ChangeKind`: the kind
changes only when `ChangeKind` is true, so a screen from before this, or a save of the text by somebody who left the kind alone,
never clears a kind or undoes one given meanwhile. The API's `CreateNarrativeRequest`, `CreateRecordNarrativeRequest` and
`UpdateNarrativeRequest` carry the same (`kindId`, `changeKind`).

**Reading.** `NarrativeReadModel.KindId` is copied by `Refresh`, which every write of the row goes through
(`NarrativeReadModelSync`). `NarrativeDto` gains `KindId`, `Kind` (the item's label now, switched-off items too), `WrittenBy` and
`ChangedBy` (`NarrativeWriterDto`: name, badge number, and `Automatic` for a narrative no person made). `NarrativeDescriptions`
fills them for both queries: names through `IUserLookupService.GetNamesInJurisdictionAsync` (name only), badges from the personnel
rows of the record's agency. `ChangedBy` is set only where the last change was by somebody other than the writer. The narratives a
print reads (`AsRecorded`) carry the kind and no writers, since a print names them itself.

**Review and history.** Nothing new was needed for the freezes: `IncidentReviewFreeze` and `ArrestReviewFreeze` already treat any
change to a `Narrative` other than its lock as content, so a change of kind is refused with `incident.review.pending`,
`incident.narrative.approved` or `arrest.review.pending`, and makes its writer a contributor. `AuditLogEntryFactory` writes the
history row from the event.

**Prints and packets.** `NarrativeKindChoice.Heading` words the heading for the incident, arrest and citation prints.
`FilingPacketNarrative.Kind` is stored with a packet (absent in older ones) and `FilingPacketPdfDocument` heads the narrative with
it. `CaseDisclosableItems.NarrativeFingerprint` adds the kind's item id only when there is one: giving a sent narrative a kind, or
another kind, is told to the prosecutor with the next disclosure; renaming an item is not. One exception, for a narrative of an arrest
or a citation that names somebody protected on another report since it was sent: the kind alone does not send it again, because two
texts that differ by one name would say whose it is (`FilingRecords`, `SaysNothingNew`; the rule of 1.8 for the text). Where the packet
that sent it is gone or does not say which narrative is which, a text sent whole is known by its fingerprint, tried with each kind.
`IncidentReleaseBuilder` is untouched.

**Templates.** The three save commands (agency and role, region, a person's own) take `Kind`; the lists and the writer's list
(`NarrativeTemplateChoiceDto`) return it. It is a value, not checked against any list, since a region's template is written where
no one agency's list applies. A save that leaves it out clears it. The change's row in the trail says "kind changed", as it says "text
changed", and never which.

**Screens.** `web/src/components/NarrativeKind.tsx` holds the select, the options and the "Written by" line.
`NarrativesSection.tsx` shows the kind as a tag after "Supplement" and the line under the title, and has the select on the add and
edit forms; the owners pass the form's starting kind (`NarrativeOwner.startKind`) and send `kindId`. The select is offered to
whoever may read picklists (`picklist.read`, which the supplied roles that write records hold); without it, or where the list could
not be read, the add form asks for no kind and the edit form shows the one the narrative has, to read. The kind is part of what the
editor compares when somebody else saved meanwhile: where the writer chose no kind, theirs is taken over and the typed text stays;
where the writer chose one, theirs is pointed out first, as other text is, and "Show the newest version" shows their kind with their
text. A read that shows the kind this editor's own save replaced is a copy that has not caught up, unless the same version is read
twice. The record's hotkeys stop at the select as they do at the title and the text: Save there saves the narrative.
`NarrativeTemplateDialog.tsx` has a "Kind" select for all three template screens, listing the kinds of the agency the user works in
by value and keeping a value that is not among them, and each template list shows "Kind: …", as that agency's list calls it.

**Migration.** `AddNarrativeKinds` (records database): nullable `KindId` on `Narratives` and `NarrativeReadModels`, nullable
`KindValue` on `NarrativeTemplates` and `LayerNarrativeTemplates`. No default, no data step; the previous image ignores them.

**Demo.** The seeded narratives are given the kind their form would start with (`DemoNarrativeKinds`), so the demo shows kinds
after its next data reset.

**No new permission and no setting:** `records.write` with the owner's own permission, as for the text; the list is the choice.

### Defaults the owner can change

None of these was put to the owner; each is the builder's choice where the packet was silent or could be read two ways.

1. A template's kind replaces the kind the form started with, as long as the writer has not chosen one. (Read strictly, "fills an
   empty kind" would never apply on an incident, where the form starts as "Report" and templates are offered.)
2. A supplement's form starts as "Follow-up".
3. A save changes the kind only when it says so (`changeKind`).
4. A writer's name is the first and last name the account holds, with the badge as "(4127)". No name on file reads "Unknown",
   never the e-mail address. The prints are unchanged and still fall back to the address.
5. The headings: "Supplement, Follow-up: title" on a print, "Statement: title (narrative #30012)" in a filing packet.
6. Giving a narrative a kind after it went to a prosecutor is disclosed with the next disclosure, but not where somebody it names was
   protected on another report since.
7. A template's kind is not checked against a list, and a template save that leaves the kind out clears it.
8. The citation print heads its narratives with the kind too.
9. A narrative no person made reads "Written automatically". None exists today: every narrative is made by a signed-in person.

### Not in PR 1

The affidavit (PR 2) and signatures (PR 3). A kind required by type of report (post-MVP item 9). A kind in search, in reports or
as a filter. The prints' writer line, which still shows an account with no name by its e-mail address.


## The affidavit (PR 2)

The probable cause affidavit of an arrest: written, printed, signed on paper, marked as sworn and kept. The packet
(`Documents/build-packets/post-mvp-12-pr2.md`) holds the twelve decisions and the law as read; this part says how they are built. The
packet and its index row go when the PR is complete.

### As built so far

**The state's rules.** `AffidavitRules` (`Modules.Records.Domain/Common/AffidavitRules.cs`), one member of `StateProfile`
(`StateProfile.Affidavit`): the title, the line before the statement, the oath line, the titles offered for whoever gave the oath,
the declaration's words, and the Penal Code sections of Code of Criminal Procedure art. 17.292(a) (20A.02, 20A.03, 22.011, 22.012,
22.021, 42.072, beside any offense involving family violence) for which the list of missing things says "Give the magistrate the
information for an emergency protective order (art. 15.052)". Texas has its own; every other state, and an agency whose state cannot be
read, gets "Affidavit in support of arrest", an oath line, no citation, no declaration and no titles. `AffidavitForms` (`Oath`,
`Declaration`) and `AffidavitSignings` (`Paper`; PR 3 adds to it) are beside it.

**The rows.** `ArrestAffidavit` is one row beside the narrative that holds the statement (`NarrativeId`, unique), fixed when it is made:
its number among the arrest's affidavits, the sworn affidavit it replaces, the writer's choices (which of the arrest's charge lines it
alleges, the affiant where that is not the arresting officer, the form for this one document), and once sworn how, when and before
whom, the print that was signed, and the last correction of the marking with its reason. It copies nothing of the person, the charges'
wording or the places: each print reads them again, and the signed print's file holds them as sworn to. `ArrestAffidavitFile` is the PDF
of one print with its SHA-256, its output number, the form it was printed with, the affiant it names and a fingerprint of what it says
(`FingerprintOf`). Its rules are the entity's own: only a sworn affidavit of the same arrest is replaced; an oath needs the name of who
gave it, who is not the affiant (the same person where both were chosen from the agency's people, else the same name, whatever the
case, spacing and punctuation); a declaration needs the county and takes nobody else; the time sworn is not in the future; once sworn
nothing changes but a correction of the marking, with a reason, and "sworn" is never taken back.

**It never waits for the report.** `ArrestReviewFreeze` leaves out the link and the narrative of an affidavit, tracked in the save or
stored, so its statement is written and changed while the arrest waits for review and after approval, makes nobody a contributor and
asks for no amendment. Every other narrative of the arrest stays frozen. `ReviewFreezeCoverageTests` names both tables as no part of
the report.

**Once sworn the text locks.** `IncidentNarrativeGuard.EnsureCanChangeAsync` refuses the lock, an edit, a delete and a restore of the
statement of a sworn affidavit (`arrest.affidavit.sworn`), for everybody. `EnsureMayWriteArrestAsync` is the check the affidavit's own
requests make: `arrest.write` at a scope that covers the arrest, which is not closed, archived, void or deleted.

**The setting.** `AffidavitForm` (`SettingsCatalog`, Arrests): `Oath` (default) or `Declaration`, offered only where the state has a
declaration (`AppliesIn`); its description tells the agency to ask its magistrates and its prosecutor first. `AffidavitFormChoice`
reads it: the writer's own choice for one document counts only where the setting is `Declaration`.

**Court orders, deleted records, outputs.** Both tables are in `CourtOrderStoreCatalog` as part of the arrest (they go with the arrest,
the affidavit with its narrative, a file with its affidavit); the reason of a corrected marking is listed as free text.
`DeletedRecordCatalog` has the affidavit as part of the arrest. `RecordOutputs.ProbableCauseAffidavit` is the print's output type.

**Migration.** `AddArrestAffidavits` (records database): the two tables. Nothing existing changes.

### Still to build, and how

1. **Requests** in `Modules.Records.Application/Arrests/Affidavits/`, each `records.write` with `arrest.write` over the arrest
   (`EnsureMayWriteArrestAsync`) and audited on the arrest: start one (the narrative, its link and the row in one save; refused on a
   juvenile's arrest, `JuvenileCustody.IsAsync`; a replacement names a sworn one), save the choices (each charge line is the arrest's;
   the affiant is the writer or nobody), print, mark sworn, correct the marking, read the arrest's affidavits, and open a kept PDF
   (audited as `Export`). A draft is deleted by deleting its narrative, as any narrative is.
2. **The filled parts** are read as the arrest's print reads them (`ArrestReportBuilder`): the person as at the arrest (name, date of
   birth, sex, race, height, weight; no SSN or licence number), the ticked charges with statute and level, the offense's date and
   place from the arrest's primary incident, the arrest's date, time and place, the affiant with badge. Where the incident gives no
   date or place, the list of missing things says so; the arrest's are never put in their place silently.
3. **The print** is a `RecordReport` drawn by `RecordReportPdfDocument`, which already puts the record and "Page n of m" on every page
   and a watermark for "DRAFT"; it needs one new block for the blank signing lines. The handler draws it before the save through a
   renderer interface, as `IssueReleaseCopy` does with `IReleaseCopyRenderer`, keeps the file unless it is a draft, and logs the output
   (`RecordOutputLog`). It also needs `records.print`, `name.read` and `charge.read`, and refuses rather than print with a hole.
4. **Protected names.** The statement, its title and the filled parts go through `PseudonymsAsync` for the arrest's incidents, as every
   print. An arrested person who is a protected victim of one of them is refused with the reason. For places the kept PDF must read the
   same whoever opens it, so it should not use the printer's own screens (`ReportPrinter.PlaceCellAsync`): after the report's own
   pseudonyms, leave out the name a place has for anybody protected on any report, for every printer, as `ScreenPseudonyms.ForFilingAsync`
   does for a packet. A default for the owner.
5. **The fingerprint** is of the form, the statement as printed and each filled part as printed. Marking sworn builds the parts again
   and refuses when they no longer give the signed print's fingerprint; then the other prints' files are deleted and their output rows stay.
6. **Leaving it out elsewhere.** `GetNarrativesByOwner` leaves out an affidavit's narrative; the arrest's print shows a heading with its
   state in place of the text; the filing packet names it as an affidavit where it lists the arrest's documents (`FilingRecords`);
   release copies never include it. `ArrestReview.EnsureNoNarrativeBeingEditedAsync` should not count an affidavit's lock.
7. **The custody line** reads yes when the box is ticked or a sworn affidavit exists, and says which; nothing is written to the custody
   record.
8. **History.** The entity raises no domain event yet: the sworn marking and its correction need their rows in the record's history
   (`AuditLogEntryFactory`), beside the audit rows their requests write.
9. **Screen** `web/src/features/arrests/AffidavitSection.tsx` after Custody, the API in `Modules.Records.UI/Api/ArrestAffidavitApiEndpoints.cs`,
   the demo's one sworn affidavit, `a11y.js`, the browser test, and the tests the packet lists (`ArrestAffidavitTests` in the
   integration project, a non-Texas agency, the court order suites with a real row in each table).

### Not verified

- The declaration's words in `AffidavitRules.DeclarationText` and `DeclarationExecutedLine` were written from the form of Civil Practice
  and Remedies Code sec. 132.001(f) as remembered, not copied from the statute: the state's site would not serve the text to this
  build. The review round that reads only the law compares them word for word before anything prints them.
- Whether art. 15.05 governs an affidavit written after an arrest without a warrant, whether a given magistrate takes a declaration,
  an oath given remotely, and magistrates accepting electronic signatures (from the packet; paper is the default).

### Defaults the owner can change (PR 2, so far)

None of these was put to the owner.

1. A sworn time may be typed up to five minutes ahead of the server's clock, no further.
2. The affiant and the person who gave the oath are the same by person where both are of the agency, else by name without regard to
   case, spacing or punctuation.
3. The titles offered in Texas for who gave the oath: Magistrate, Judge, Justice of the Peace, Notary Public, Peace Officer. A title
   can also be typed.
4. A court order's text review lists the reason of a corrected marking, and not the names of the affiant and of who gave the oath.
5. A draft affidavit is deleted by deleting its narrative; the affidavit's own row stays and its number is not reused.
