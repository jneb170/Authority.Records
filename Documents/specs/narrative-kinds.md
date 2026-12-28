# Narrative kinds, the affidavit and signatures

Post-MVP queue item 12. A report's narratives are its words, and until now nothing said what each one is or, on screen, who wrote
it: the screen showed a title, "Written" and a time, and the only difference between two narratives was whether one was a supplement,
which is about the report and not the text. A reader could not tell a witness's statement from the officer's own account without
opening it, and the prosecutor's packet headed every one "narrative". Not a roadmap core item, so the core figures do not change.

Owner rulings: [Documents/rulings/narrative-kinds.md](../rulings/narrative-kinds.md) (24 December 2026, "all as recommended").

## Progress

- [x] **PR 1: what kind of narrative it is, and who wrote it.** The kind on a narrative, its forms, prints, filing packets and
      templates; the writer's name and badge on screen. One additive migration. Fable `high`, up to 3 rounds.
- [x] **PR 2: the probable cause affidavit, signed on paper.** "The affidavit" below: written, printed, marked as sworn and kept on
      an arrest, whatever the report's review says; its screen, its two settings, and one in the demo. One additive migration.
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

The probable cause affidavit of an arrest: written, printed, signed on paper, marked as sworn and kept. The law it follows, with what
was read and when, is in the `texas-arrest-to-court` skill (`references/statutes-and-deadlines.md`, "The probable cause affidavit").

### Decisions (PR 2)

1. **A document of the arrest, on a narrative.** The statement is a narrative linked to the arrest, so its editor, lock, templates,
   protected names, court order handling and history are those of any other. One row beside it, fixed when it is made, makes it an
   affidavit; no other narrative is turned into one.
2. **Several per arrest,** numbered; one can replace another.
3. **It never waits for the report.** The magistrate's clock does not stop for a review, so the review's freeze and the amendment rule
   leave it out, as they leave out the custody record. The arrest must still be one the writer may change.
4. **Filled in, not typed:** the person as at the arrest, the ticked charges, the offense's date and place from the arrest's incident,
   the arrest's own facts and the affiant. They are read again at each print until one is sworn, then kept as they were.
5. **What is missing is listed before printing, and stops nothing:** an officer may print for a magistrate at night. The offense's date
   and place are never replaced by the arrest's. For an offense that can bring an emergency protective order it reminds the officer to
   include what that order needs and to give it to the magistrate, and fills nothing in: a victim's details do not go into an affidavit
   by themselves.
6. **What is kept is what was signed.** Every print but a draft keeps its file, since a second drawing would be another PDF. Marking one
   as sworn is refused once the affidavit no longer says what that print says; the files of the others are then deleted.
7. **Paper and an oath are every agency's default.** The declaration under penalty of perjury is an agency's choice, in a state that has one.
8. **Once sworn the text is locked** and "sworn" is not taken back. A mistake in it is corrected by a new affidavit that names the one
   it replaces; a mistake in the marking, with a reason.
9. **The custody record is not written to:** its line reads the sworn affidavit. The time probable cause was found stays the magistrate's.
10. **None on a juvenile's arrest,** where a juvenile court decides on detention. **Outside Texas** it has a neutral title and names no law.

### As built

**The state's rules.** `AffidavitRules` (`Modules.Records.Domain/Common/AffidavitRules.cs`), one member of `StateProfile`
(`StateProfile.Affidavit`): the title, the line before the statement, the oath line, the titles offered for whoever gave the oath,
the declaration's words, and the Penal Code sections of Code of Criminal Procedure art. 17.292(a) (20A.02, 20A.03, 22.011, 22.012,
22.021, 42.072, beside any offense involving family violence) for which the list of missing things says "The information for an emergency
protective order: include it with this affidavit (art. 15.052), and give it to the magistrate (art. 14.06(a-1))". The line before the
statement says who swears, not that they are a peace officer: a clerk may be the affiant. `OathNote` is what the marking form says of a peace
officer's oath (only on duty, for a matter of that duty). Texas has its own; every other state, and an agency whose state cannot be
read, gets "Affidavit in support of arrest", an oath line, no citation, no declaration and no titles. `AffidavitForms` (`Oath`,
`Declaration`) and `AffidavitSignings` (`Paper`; PR 3 adds to it) are beside it. `Wording` lists the fixed words, each with where it
stands and the law on file for it.

**The rows.** `ArrestAffidavit` is one row beside the narrative that holds the statement (`NarrativeId`, unique), fixed when it is made:
its number among the arrest's affidavits, the sworn affidavit it replaces, the writer's choices (which of the arrest's charge lines it
alleges, the affiant where that is not the arresting officer, the form for this one document), and once sworn how, when and before
whom, the print that was signed, the last correction of the marking with its reason, and what the marking first said (kept at the first
correction and never changed after). It copies nothing of the person, the charges'
wording or the places: each print reads them again, and the signed print's file holds them as sworn to. `ArrestAffidavitFile` is the PDF
of one print with its SHA-256, its output number, the form it was printed with, the incident it was printed for, the affiant it names and
three fingerprints: of all it says, of its statement and of its places (`FingerprintOf`). Its rules are the entity's own: only a sworn affidavit of the same arrest is replaced; an oath needs the name of who
gave it, who is not the affiant (the same person where both were chosen from the agency's people, else the same name, whatever the
case, spacing and punctuation); a declaration needs the county and takes nobody else; the time sworn is not in the future and not before the signed print was made; once sworn
nothing changes but a correction of the marking, with a reason, and "sworn" is never taken back.

**It never waits for the report.** `ArrestReviewFreeze` leaves out the link and the narrative of an affidavit, tracked in the save or
stored, so its statement is written and changed while the arrest waits for review and after approval, makes nobody a contributor and
asks for no amendment. Every other narrative of the arrest stays frozen. `ReviewFreezeCoverageTests` names both tables as no part of
the report.

**Once sworn the text locks.** `IncidentNarrativeGuard.EnsureCanChangeAsync` refuses the lock, an edit, a delete and a restore of the
statement of a sworn affidavit (`arrest.affidavit.sworn`), for everybody, and the restore of a replacement where another was written since.
The marking writes the statement's row too, so an edit that saves at the same moment conflicts instead of changing what was sworn, and a print
writes the affidavit's, so none is kept beside the signed one. What is printed and compared is the stored statement, not its copy for reading. `EnsureMayWriteArrestAsync` is the check the affidavit's own
requests make: `arrest.write` at a scope that covers the arrest, which is not closed, archived, void or deleted.

**The setting.** `AffidavitForm` (`SettingsCatalog`, Arrests): `Oath` (default) or `Declaration`, offered only where the state has a
declaration (`AppliesIn`); its description says that no Texas ruling was found on it, that the training center for justice courts says an
affidavit must be sworn, whom the wording is for, and to ask the agency's magistrates and prosecutor first. `AffidavitFormChoice`
reads it: the writer's own choice for one document counts, is shown and is copied to a replacement only where the setting is `Declaration`.

**The agency's own line.** `AffidavitAddedLine` (Arrests, up to 500 characters, not set by default) is printed after the statement and
above the first signature, under an oath and a declaration alike, so the affiant swears to it with the rest. It adds and takes nothing
out. It is part of the fingerprint: a print made before it changed is made again before it can be marked as sworn. The settings page shows,
folded under it, the wording it is printed with (`SettingDefinition.FixedWordsFor`, `fixedWords` in the settings API), for the agency's
attorney to read; an agency outside Texas reads the neutral wording.

**Court orders, deleted records, outputs.** Both tables are in `CourtOrderStoreCatalog` as part of the arrest (they go with the arrest,
the affidavit with its narrative, a file with its affidavit or with the incident it was printed for); the reason of a corrected marking is
listed as free text. Where an order redacts a statement that stays, or takes a person off the arrest, that affidavit's prints are deleted
and its row stays (`CourtOrderRemoval.TakeAffidavitPrintsAsync`): the screen says that the signed print is no longer kept.
`DeletedRecordCatalog` has the affidavit as part of the arrest. `RecordOutputs.ProbableCauseAffidavit` is the print's output type.

It is a paper that is read outside the agency, so it follows the rule for those (3.3, amendment B9). On an arrest that a court sealed none is
started, printed or marked, and its custodian of records is told so (`sealed-record.outward-paper`); to anybody else there is no such arrest. Where the
arrest is not sealed but its primary incident is, nobody prints or marks one: the custodian is told why (`CannotPrint` too), everybody else reads what a closed part
always says, and the refusal has no code of its own, since its row in the audit log is the open arrest's. A print kept from before is opened by
whoever may open the arrest and the incident it was printed for. No print says that an order of nondisclosure is on the arrest or a report of it, as the
arrest's own internal print does (`NondisclosureMarking`).

**Migration.** `AddArrestAffidavits` (records database): the two tables. Nothing existing changes.

**The requests** (`Modules.Records.Application/Arrests/Affidavits/`, API `Modules.Records.UI/Api/ArrestAffidavitApiEndpoints.cs`, under
`/api/v1/arrests/{id}/affidavits`). Each names the arrest and is audited on it; each change is `records.write` with `arrest.write` over
the arrest, which is not closed, archived, void or deleted (`AffidavitAccess.WritableArrestAsync`), whatever its review says.

- `GetArrestAffidavitsQuery` (`records.read`): the affidavits whose statement is not deleted, each with its statement as the reader may
  see it (a `NarrativeDto`: the editor locks and saves it through the narrative endpoints), the charge lines ticked, the affiant, the
  closing words, its kept prints, what is missing, and once sworn how, when and before whom. `State` is `Draft`, `Sworn` or `Replaced`
  (a sworn one whose replacement is sworn too).
- `StartArrestAffidavitCommand`: the narrative (titled with the state's title and the number), its link and the row in one save, every
  charge of the arrest ticked. Refused on a juvenile's arrest (`arrest.affidavit.juvenile`), as printing and marking are: a birth date can
  be entered after one was started. It and the print count toward the demo visitor's limit. With `ReplacesAffidavitId` it starts from
  the sworn one's statement and choices; one affidavit replaces a sworn one at a time (`arrest.affidavit.replaces.already`). Of two started at
  the same moment the second is a conflict to read again.
- `SaveArrestAffidavitChoicesCommand`: the charge lines (each the arrest's), whether the writer is the affiant in place of the
  arresting officer, and the form where the agency's setting lets the writer choose. An arresting officer who writes it is its affiant as
  the arresting officer, not as "the writer", so naming another arresting officer changes the affiant. A ticked charge that was taken off the
  arrest since is not read back, and the list of what is missing tells of it until the choices are saved again.
- `PrintArrestAffidavitCommand` (also `records.print`, `arrest.read`, `name.read`, `charge.read`, and `incident.read` and
  `location.read` where the arrest has an incident or a place: printed whole or refused). Where the primary incident is one the caller may
  not open it is refused without naming the incident, never printed as if the arrest had none. One that was deleted counts as none for everybody.
  A place whose location was deleted prints as "Not recorded", and the list of what is missing says so of the offense's.
- `MarkArrestAffidavitSwornCommand`, `CorrectArrestAffidavitMarkingCommand`: the marking and its correction.
- `GetArrestAffidavitFileQuery` (`records.print` and what printing needs, the incident it was printed for included, audited as `Export`): the
  kept PDF, byte for byte. `CanOpen` of each print in the read says whether the screen offers it. An incident deleted since closes no print to
  whoever could open it before (`GetArrestAffidavitsHandler.OpenIncidentsAsync`).

**The filled parts and the print** (`AffidavitDocumentBuilder`). Read through the queries the arrest's print uses, as recorded: the person
as at the arrest (name, date of birth, sex, race, height, weight), the ticked charges (offense, statute, level, counts, offense date
where a line has one), the date, place and county of the offense from the arrest's primary incident and its number, the arrest's number, time
and place, and the affiant with badge. The list of what is missing names the accused (one not identified needs a description in
the statement), an affiant shown by an account name instead of a full one, a charge, the offense's date and place (each
for what the incident lacks; the arrest's are never put in their place), the statement and the affiant, and for a charge of art.
17.292(a) or one marked family violence the state's reminder (`AffidavitRules.AsksProtectiveOrderInformation`), which fills nothing in.
The print is a `RecordReport` with a new block, `ReportSigning` (words and blank lines, never split across pages), drawn by
`RecordReportPdfDocument` through `IAffidavitRenderer` before the save (`AffidavitPdfRenderer` in the host). An oath prints a line for
the affiant, the oath line with a blank for the date, a line for who gives the oath and one for their name and title. A declaration
prints the words of sec. 132.001(f) with the affiant's and the agency's names, the "Executed in" line with its blanks, and a line
over "Declarant". Its handling line is "For the court." in place of the agency's internal-copy marking. With no statement or no
affiant it is marked DRAFT and keeps no file. Any other print keeps its file (`ArrestAffidavitFile`) with the output's row.

**Protected names.** The statement and the filled parts go through `PseudonymsAsync` for the arrest's incidents. An arrested person who
is a protected victim of one is refused (`arrest.affidavit.protected-accused`), on the print, the marking and the read
(`CannotPrint`), after every check of access, in words that name no victim to a caller who may not know of one; the audit log leaves these
refusals out, whatever kind of row they are, as it does the arrest's own (`AuditLogNameRows`). A pseudonym is shown only to who may open its
incident (D26), so a print could read by who makes it. Where a protection of an incident that is closed to the caller bears on the words, or the
writer typed a pseudonym that is recorded there, they print and mark nothing, as with a place they may not read; where none does, neither the words nor the note depend on
it (`AffidavitDocumentBuilder.Protections`). The note about pseudonyms stands only on a print that has one. A victim of a deleted incident is
"Name withheld" for everybody. A place leaves out, for every printer, the name it has for anybody protected on another report
(`ScreenPseudonyms.ForFilingAsync`), so the kept file reads the same whoever opens it. A kept file is compared with a print of today by its
statement and its places, never with the statement as it stands, which can have been put right since. Where either differs, it is opened only
by a reader who sees the true names on the arrest's incidents and on the one it was printed for, and where a place differs, only by one from
whom no protected name of the agency is hidden (`arrest.affidavit.pseudonym`). A victim's incident can't be taken off the arrest while a
print is kept that could name them (`ArrestPseudonyms`).

**The fingerprint** (`ArrestAffidavitFile.FingerprintOf`) is of the form, the title, the affiant and every word of the document's
sections. Marking a print as signed builds the document again and refuses when it is a draft or no longer gives that print's
fingerprint (`arrest.affidavit.changed`); then the files of the other prints are deleted and their output rows stay.

**Elsewhere.** `GetNarrativesByOwnerQuery` leaves out an affidavit's statement (its internal `Affidavits` switch gives those alone); the
arrest's print names each affidavit with its state under Narratives (`AffidavitLines`); `ArrestReviewSupport.EnsureNoNarrativeBeingEditedAsync`
does not count an affidavit's lock; the custody record's line and its read (`ArrestCustodyDto.SwornAffidavit`) say "Sworn" or "Declared" with
the time and the number where one is signed, else what the box says. A filing packet lists the statement among the arrest's narratives
under its title, with "Not sworn", "Sworn" or "Declared" where another narrative has its kind (`AffidavitLines.StatesAsync`). The state is part of
what was sent, so one sworn to after a disclosure waits for the next one, as a narrative given another kind does.
`RecordOutputs.ProbableCauseAffidavit` is a print type ("Arrest affidavit").

**History.** `ArrestAffidavitSwornDomainEvent` and `ArrestAffidavitMarkingCorrectedDomainEvent` give the arrest's history "AffidavitSworn"
and "AffidavitMarkingCorrected" rows: the number, the form, which parts were corrected; never a name, and not the typed reason, which
stays on the affidavit.

**The declaration's wording** was compared word for word on 28 December 2026 with Civil Practice and Remedies Code sec. 132.001(f) as
`tcss.legis.texas.gov/resources/CP/htm/CP.132.htm` gives it. The statute's form reads "My name is (first) (middle) (last), my and I am
an employee of the following governmental agency": the stray "my" (left from subsection (d)'s "my date of birth") is left out, the
form being required "in substantially" those words. The "Executed in ... County, State of ..., on the ... day of ..., ...." line and
"Declarant" under the signature are the statute's.

**The screen** (`web/src/features/arrests/AffidavitSection.tsx`, after Custody on the arrest; `AffidavitSigningForm.tsx`). An arrest
without one takes one line with "Write the affidavit", which opens the statement at once, and nothing at all for a reader who may not
write one. The statement is written in the narratives' own editor (`NarrativeEditor`, with only its text asked: `textLabel`), under its
own lock; the arrest is not locked. A draft shows the statement, the charges to tick and the affiant (each saved as it is chosen, one
save after another), "Check before printing", "Print to sign" (or "Print a draft"), and once a print still says what the affidavit
says, "Mark as sworn": the time, who gave the oath and their title, or the county for a declaration, and which print was signed where
more than one could be. A sworn one shows when, before whom, the affiant and the charges, opens its signed print, and can be replaced or have its
marking corrected with a reason; what its marking first said stays in sight. Where it ends with a declaration the screen says signed and
declared, never sworn. The note beside "Print to sign" says to swear to it aloud before signing: the act makes it sworn, not the signature.
One that was replaced is folded at the end. The custody section's line reads "Yes, sworn … (affidavit
n)" (`ArrestCustody.tsx`).

**The demo** has one: on the robbery's arrest, written by its arresting officer and sworn before the sergeant as a peace officer, made
through the same requests (`DemoDataset.SwearAffidavitAsync`). A running demo gets it at its next data reset.

### The four questions of law

Read on 28 December 2026 in the official statutes; court opinions only in excerpts. Sources are in the skill's table.

1. **Does art. 15.05 govern an affidavit written after an arrest without a warrant?** Yes where it charges an offense and is made before a
   magistrate or a prosecutor: art. 15.04 calls that a complaint, and two courts of appeals read it so (unpublished). No statute requires
   the affidavit itself. Open: one sworn only before a fellow officer or a notary. The application asks for the same facts either way.
2. **May a declaration take its place?** Open. The text of sec. 132.001 leans yes after an arrest, and no for a warrant's complaint; no
   opinion was found, and the justice courts' training center says it must be sworn. An oath stays the default, and the setting says so.
3. **An oath at a distance.** By video call before a magistrate for an arrest warrant, by statute; by telephone case by case; a notary only as
   an online notary. The application records a signing on paper; it asks nothing about where the two people were.
4. **An electronic signature.** Counts on a document sent electronically to a court in a criminal matter, and no statute makes anybody take one. Left to PR 3; paper is the default.

### Defaults the owner can change (PR 2)

None of these was put to the owner.

1. A sworn time may be typed up to five minutes ahead of the server's clock, and up to five minutes before the print that was signed was
   made, no further.
2. The affiant and the person who gave the oath are the same by person where both are of the agency, else by name without regard to
   case, spacing or punctuation.
3. The titles offered in Texas for who gave the oath: Magistrate, Judge, Justice of the Peace, Notary Public, Peace Officer. A title
   can also be typed.
4. A court order's text review lists the reason of a corrected marking, and not the names of the affiant and of who gave the oath.
5. A draft affidavit is deleted by deleting its narrative; the affidavit's own row stays and its number is not reused.
6. A new affidavit starts with every charge of the arrest ticked; a replacement starts from the sworn one's statement and choices.
7. The print's handling line is "For the court." in place of the agency's internal-copy marking.
8. A sworn affidavit is never printed again: the print that was signed is opened. Printing or marking needs every permission a part needs,
   `incident.read` and `location.read` among them where the arrest has an incident or a place. One that says something of a victim protected on
   another incident of the arrest is printed and marked only by who may open that incident.
9. Who gave the oath is typed on the screen (the server also takes one of the agency's people by id).
10. The history says that an affidavit was marked or its marking corrected, and which parts; the name and the reason stay on the affidavit.
11. A kept print whose statement or places read otherwise than today's is opened only by a user who may see the protected names it can hold.
12. One affidavit at a time replaces a sworn one; a sworn one reads "Replaced" only once its replacement is sworn.
13. A new affidavit opens on its statement; nothing else is asked first. Ticking a charge or choosing the affiant saves at once.
14. An arrest without an affidavit shows one line, and nothing to a reader who may not write one.
15. The statement's editor offers the agency's narrative templates that are for every report.
16. Which print was signed is asked only where more than one still says what the affidavit says.
17. "Write another affidavit", one that corrects nothing, is offered only when none is being written. A replaced one is folded away.
18. The agency's own line stands above the signatures, so it is sworn to; changing it means printing again.
19. The demo's affidavit is on the robbery's arrest, sworn before the sergeant in the minute the demo's data was made.
20. What the marking first said is kept beside the correction, on the affidavit alone.
21. Marking is not refused while somebody else edits the statement: the paper is signed already, so the editor's save is refused, with why.
22. The filing packet sends a draft's statement as it sends every narrative of the arrest, marked "Not sworn", and again once it is sworn to.
