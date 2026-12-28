# Post-MVP 12 PR 2: the probable cause affidavit, signed on paper

**Spec:** `Documents/specs/narrative-kinds.md` (by post-MVP 12 PR 1), a new part "The affidavit", written by this PR from this packet. Queue item P12
**Base:** `b3d467c2` (24 December 2026)
**Risk, model, effort:** a sworn legal document, a statutory clock beside it, a new print of a named person → Fable 5.2 `high` (the owner's plan of 24 December); if built after that, Opus 5.6 `xhigh`
**Review:** up to three rounds: round 1 Opus 5.6 `xhigh`, one round not on Opus; one reads only the law and the locked text
**Size:** M
**Depends on:** post-MVP 12 PR 1
**Collides with:** `web/src/features/arrests/ArrestScreen.tsx`: 4.13 PR 2 and PR 13, 1.12 PR 6, 1.17 PR 8b; `Modules.Records.Domain/Common/RecordOutputs.cs` with post-MVP 17; the rest: the [index](README.md#post-mvp-items-11-12-14-and-17)

## Scope
Writing, printing and keeping the probable cause affidavit of an arrest, signed on paper. Not: signing on a screen (PR 3).

## Owner rulings
The owner answered every question about this item on 24 December: [rulings](../rulings/narrative-kinds.md). No question is open.

## What master has
The custody record holds a yes or no, "Probable cause affidavit written" (`ArrestCustody.AffidavitWritten`), the time probable cause was found, and the 24- and 48-hour clocks. The filing checklist has an item of the same name. Nothing writes, prints or keeps the affidavit. The arrest's print has the parts it needs: the person as at the arrest, charges, time, place, arresting officer with badge.

## The law (read on tcss.legis.texas.gov, 24 December 2026)
- **What it must hold.** Code Crim. Proc. art. 15.05, for a complaint: the accused's name, or a reasonably definite description; that the accused committed an offense, directly or that the affiant has good reason to believe and does believe it; the **time and place of the offense**, as definitely as the affiant can; signed by the affiant. Art. 15.04 makes an affidavit before a magistrate or prosecutor a complaint if it charges an offense. Whether art. 15.05 governs an affidavit written after an arrest without a warrant: **not verified**; the packet asks for the same facts because they are what a magistrate needs.
- **When.** Arts. 14.06(a) and 15.17(a): before a magistrate within 48 hours. Art. 17.033: with no finding of probable cause, release on bond within 24 hours (misdemeanor) or 48 (felony). Those clocks are built and do not change.
- **Who may give the oath.** Gov't Code 602.002: among others a magistrate or judge, a justice of the peace, a notary, and under (18) a peace officer engaged in the officer's duties when the oath relates to them. Not the affiant.
- **Without an oath.** Civ. Prac. & Rem. Code 132.001(a), (c), (f): a written unsworn declaration, "under penalty of perjury", may be used in place of an affidavit; (f) gives the closing words for an employee of a political subdivision. (b) excepts an oath "required to be taken before a specified official other than a notary public"; art. 15.04 speaks of an affidavit made before a magistrate or a prosecutor. Whether a given magistrate takes one for this: **not verified**, local practice, hence an agency's choice, and the setting's description says to ask the magistrates and the prosecutor first.
- **Family violence, sexual assault, stalking, trafficking** (the offenses of art. 17.292(a)). Art. 15.052: whoever makes the complaint "shall include" what the magistrate needs for an emergency protective order (17.292(d-3): about the defendant and, as available, the victim; a form of the Office of Court Administration may be used). Leaving it out does not make the complaint insufficient.

## Decided for the builder
1. **A document of the arrest, on a narrative.** The statement is a narrative linked to the arrest, so its editor, lock, templates, pseudonym rules, court order handling and history are those of any other. Beside it one row, `ArrestAffidavit`, makes it an affidavit: fixed when it is created, never turned into or out of another narrative.
2. **Several per arrest**, numbered; one replaces another.
3. **It never waits for the report.** Arrest review freezes an arrest's narratives while it waits and after approval, and the magistrate's clock does not stop for that. So the freeze and the amendment rule skip an affidavit's narrative and link, as they skip the custody record; the arrest must still be one that `EnsureMayWriteOwnerRecordAsync` lets the writer change (not closed, archived, void or deleted). An affidavit makes nobody a contributor to the report, and is not part of what a reviewer approves.
4. **Filled in, not typed:** the person as at the arrest, the charges with statute and level (the officer ticks which), the offense's date and place from the arrest's incident, the arrest's date, time and place, and the arresting officer as affiant, with badge; another officer of the agency who writes it may be the affiant instead. The filled parts are read again at each print until it is sworn, and then kept as they were.
5. **Before printing**, a list of what is missing: no name and no description, no charge, no offense date or place, no statement, no affiant; and, where a ticked charge is one of art. 17.292(a), "Give the magistrate the information for an emergency protective order (art. 15.052)", which is always shown for those and never filled in by the app: a victim's details do not go into the affidavit by themselves. A warning, not a refusal: the officer may print for a magistrate at night. The date and place of the *offense* are never replaced by those of the arrest without saying so.
6. **The print**, signed on paper (paper is every agency's default, and PR 3 adds signing on a screen), is one PDF with the agency's heading: title, the filled parts, the statement, then for signing: a line for the affiant, "Sworn to and subscribed before me on", a line for the person giving the oath, and their name and title. All blank. Every page carries the arrest's number and "page n of m". With no statement or no affiant it prints "DRAFT" on every page and can never be marked sworn. **Every other print keeps its file** when it is made (`ArrestAffidavitFiles`, with SHA-256, output number and a fingerprint of the text and filled parts), because a second rendering would be another PDF.
7. **The other form:** agency setting `AffidavitForm`: `Oath` (default) or `Declaration`, which prints the words of 132.001(f) with the officer's name and agency and blanks for county and date, and no oath line. Offered only in a state whose profile has such a form; the writer can choose for one document only where the setting is `Declaration`.
8. **Marking it sworn** records how it was signed (`Paper` here, a value PR 3 adds to), asks for the date and time, before whom (name, and title from the state's list or typed), and names the print that was signed. It is refused if the narrative or a filled part has changed since that print: what is kept is what was signed: that print's stored file, never a new rendering. The files of the prints that were not signed are then deleted; their output log rows stay. A declaration asks for the date and the county, no second person. The one giving the oath may not be the affiant (compared by user when chosen from the agency, else by name).
9. **Then the text locks.** No edit, no delete by a writer, no taking back "sworn". A mistake is a new affidavit that names the one it replaces; both stay, the older marked "Replaced", and both print. A mistake in the *marking* (wrong date typed) is corrected with a reason, kept in history, the PDF unchanged.
10. **The custody record is not written to.** Its "Affidavit written" line reads yes when the box is ticked **or** a sworn affidavit exists, and says which. The time probable cause was found is the magistrate's, never filled from here.
11. **Not on a juvenile's arrest:** a child's detention follows the Family Code, and this text cites the Code of Criminal Procedure. The page says so. An affidavit written before the birth date was corrected stays.
12. **Outside Texas:** the document works, with a neutral title ("Affidavit in support of arrest"), an oath line, no citation, no declaration form and no list of titles.

## Permissions, audit, settings, state
- Write, print and mark: `records.write` with `arrest.write` over the arrest; print also needs `records.print`, `name.read` and `charge.read`: with a part it may not read, the server refuses rather than print an affidavit with holes. Read: as the arrest's narratives.
- Marking sworn and correcting it are their own requests, `[Audited(AuditKind.Change)]` on the arrest; the print is an output, `RecordOutputs.ProbableCauseAffidavit` (new), logged and confirmed as every print; opening the kept PDF is audited as `Export`. Names typed for the oath are `[AuditRedact]`.
- `AffidavitForm` in `SettingsCatalog`, agency layer. Titles, the wording and the citations come from one `StateProfile` member, in `Modules.Records.Domain/Common/AffidavitRules.cs` (new). The wording is shown on the settings page for the agency's attorney; the agency may add a line, not take one out.

## Must hold
- **Pseudonyms:** the print substitutes as every print does (`PseudonymsAsync`), for the printed text, the title and the filled parts. An arrested person who is also a protected victim: refused with the reason, since an affidavit must name the accused.
- **Sealing and expunction:** the row and the PDF are in `CourtOrderStoreCatalog` as the arrest's own (`GoesWith` the arrest and the narrative) and go or stay with it. Nondisclosure: not a public output; no release copy includes it.
- **State reporting** reads nothing from it. The arrest's charges are never changed by ticking.
- A narrative list on an incident never shows it; a filing packet lists it only where the packet already lists the arrest's documents, by name.
- **On the arrest screen it stands in its own section only.** `GetNarrativesByOwner` leaves out an affidavit's narrative for an arrest too, so `NarrativesSection.tsx` does not change; it has no kind (PR 1's default is not given to it), and every other list of an arrest's narratives leaves it out or names it as an affidavit.
- The arrest's print shows it as a heading with its state (draft, sworn on, replaced), not the text twice.

## Read first
- `Modules.Records.Application/Narratives/IncidentNarrativeGuard.cs:42-100` (`EnsureCanAddAsync`, `EnsureCanChangeAsync`) and `:225-265` (`EnsureMayWriteOwnerRecordAsync`).
- `Shared.Infrastructure/Persistence/ArrestReviewFreeze.cs:33-45` (`CoveredChildTypes`) and `:135-180` (`NarrativeLink`, `changedNarratives`); `Infrastructure.IntegrationTests/Review/ReviewFreezeCoverageTests.cs`.
- `Modules.Records.Application/Printing/Reports/PrintArrestReportCommand.cs:58-200` (`PrintArrestReportHandler`, `ArrestReportBuilder`); `Modules.Records.Application/Printing/Reports/RecordReport.cs:87-122` (`ReportSection`, `ReportSignatures`); `Modules.Records.UI/Printing/RecordReportPdfDocument.cs:136-225` (`Block`, `Signature`).
- `Modules.Records.Application/Release/Copies/IssueReleaseCopy.cs:92-134` (`RecordOutputLog`, `ReleaseCopyFile`): keeping a PDF with its output.
- `Modules.Records.Domain/Entities/ArrestCustody.cs:54-121` (`AffidavitWritten`); `Modules.Records.Application/Printing/Reports/CustodyLines.cs:18-45` (`ArrestCustodyFields.Affidavit`); `web/src/features/arrests/ArrestCustody.tsx:240-262` (`affidavitWritten`).
- The `texas-arrest-to-court` skill, its part on magistrates and deadlines only.

## Files
**Create**
- `Modules.Records.Domain/Entities/ArrestAffidavit.cs` (new), `ArrestAffidavitFile.cs` (new); `Modules.Records.Application/Arrests/Affidavits/` (new): create, save the filled choices, print, mark sworn, correct the marking, replace, read, get the file; `Modules.Records.UI/Api/ArrestAffidavitApiEndpoints.cs` (new)
- `Shared.Infrastructure/Persistence/Configurations/ArrestAffidavitConfiguration.cs` (new); `web/src/features/arrests/AffidavitSection.tsx` (new), after Custody on the arrest

**Change**
- the freeze and the guard; `GetNarrativesByOwnerHandler`; `RecordOutputs`, `RecordReportPdfDocument` (blank oath lines, page numbers); the custody line in the query, print and screen; `IApplicationDbContext`, `AppDbContext`; `CourtOrderStoreCatalog`; `SettingsCatalog`, `ConfigurationKeys`; `ArrestScreen.tsx`; the snapshots

## Tests
- `Infrastructure.IntegrationTests/Arrests/ArrestAffidavitTests.cs` (new): written, printed and sworn while the arrest waits for review, after approval and when final; refused on a closed one and for a reader outside the scope; text or charge changed between print and swearing; the kept file is the print's, byte for byte, and the unsigned ones are gone; a DRAFT refused; an affidavit absent from the arrest's narratives; locked after; replaced; the affiant as the person giving the oath; a juvenile; each missing fact named; a pseudonym in the statement; the arrested person as protected victim; the custody line; an ordinary narrative still frozen.
- A non-Texas agency: no Texas word in the PDF's text. The court order suites that walk the catalog (`CourtOrderStoreCatalog`) cover the two tables with a real row in each.
- `web/e2e/arrests.spec.ts`: write, print, mark sworn. An entry in `scripts/demo-browser/a11y.js`. One sworn affidavit in the demo.

## Migration
One records migration: `ArrestAffidavits`, `ArrestAffidavitFiles`. Nothing existing changes.

## Split
If it grows past L: 2a the document and its print, 2b marking sworn and replacing (2a already keeps each print's file).

## Not in this PR
Signing on a screen or pad and stored signatures ([PR 3](post-mvp-12-pr3.md)). Search and arrest warrant affidavits (before an arrest, under seal rules of their own). Sending it to a jail or magistrate. A blood-search warrant form.

## Also update
`Documents/architecture/audit.md` only if a rule changes; `.claude/skills/texas-arrest-to-court` with the articles read above; this packet and its index row go.
