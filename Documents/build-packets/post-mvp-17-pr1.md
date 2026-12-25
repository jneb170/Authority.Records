# Post-MVP 17 PR 1: open records letters

**Spec:** this PR adds `Documents/specs/3.4-letters-and-fees.md` (new) from this packet, with an "As built" section, and amends D25 of `Documents/specs/1.19-records-release.md` ("Not modelled: response letters … a wrong template is worse than none"). Queue item M4, a part of roadmap 3.4
**Base:** `b3d467c2` (24 December 2026)
**Risk, model, effort:** letters the law requires, with dates that decide what must be released → Fable 5.2 `high` (the owner's plan of 24 December); if built after that, Opus 5.6 `xhigh`
**Review:** up to three rounds: round 1 Opus 5.6 `xhigh`, one round not on Opus; one reads only the wording against the law below
**Size:** M to L
**Depends on:** nothing unmerged
**Collides with:** nothing in `web/src/features/release/` is in 4.13 or the other three; shared files: the [index](README.md#post-mvp-items-11-12-14-and-17)

## Scope
Six letters to a requester, printed and kept, with the statements the law requires. Not: fees (PR 2), sending anything.

## Owner rulings
The owner answered every question about this item on 24 December: [rulings](../rulings/3.4.md). No question is open.

## What master has
The request log, its dates under Government Code chapter 552, release copies, and entries a clerk types by hand after sending a letter written elsewhere: asked for clarification, told the requester of a ruling request, certified a later date, no records, previous determination. No letter is written, kept or printed. A requester has one free-text contact field and no address. The app sends no e-mail.

## The law (Gov't Code, read on tcss.legis.texas.gov, 24 December 2026)
| Letter | Rests on | What it must say or carry | By |
|---|---|---|---|
| Asking for a ruling | 552.301(d) | that the body wishes to withhold the information and has asked the Attorney General for a decision; **with a copy of its letter to the Attorney General**, redacted if that letter discloses the information | 10th business day after receipt |
| More time | 552.221(d) | certifies that it cannot produce the information within 10 business days, and sets a **date and hour** within a reasonable time | see D6 of 1.19 |
| In use or in storage | 552.221(c) | certifies that, and sets a date and hour | |
| Nothing found | 552.221(f) | that it has no responsive information | 10th business day |
| Previous determination | 552.221(g) | that the information is withheld, and **which** determination it relies on | 10th business day |
| Clarification | 552.222(b), (d) to (g) | the question; may discuss narrowing a large request; **may not ask why**; must state what happens if no written answer comes by the 61st day; by certified mail if the request gave a physical or mailing address, or by e-mail to the address the request came from | |

Also: 552.302, a late request to the Attorney General or a missing notice to the requester makes the information presumed public. 552.301(e-1), a copy of the written comments goes to the requester by the 15th business day. 552.3031, the request to the Attorney General itself goes through that office's electronic system, with exceptions (fewer than 16 full-time employees, a county under 150,000, impractical, or hand delivered). Attorney General forms and handbook: **not read** (the site was not reachable); nothing here claims to be their form.

## Decided for the builder
1. **Six letters**, one per row of the table. PR 2 adds the cost statements.
2. **Wording:** the supplied Texas text is in code behind `StateProfile`. A letter is: the agency's heading and address; date; the requester; the request's number, its date, and a short line about what was asked; an opening the agency may edit; the **required statements**, printed from code with their facts filled in, shown but not editable; a closing the agency may edit; the name and title of who signs, with a blank line above. Where a required fact is missing (no hour, no determination named, no enclosure confirmed) the letter cannot be printed as final.
3. **The agency's own opening and closing** per letter are kept in one table; empty means the supplied text. The screen says, until an administrator marks it, "Your attorney has not reviewed this wording", and names who marked it and when. Changing the text removes the mark. It does not stop a letter: the deadline is ten days.
4. **A letter belongs to a request:** draft, then final, then sent; a draft or an unsent final can be thrown away with a reason, kept as a row. Making it final draws the PDF and stores it with its SHA-256 and output number, as issuing a release copy does. A final letter never changes; a mistake is a new letter.
5. **Marking it sent** asks the date and how (first-class mail, certified mail with its number, e-mail, in person, fax), and only then writes the entry the request has today, by the same domain methods, with the letter's number in the note. So the dates, status and reminders move by the rules that exist. Sending is not claimed before: a final letter not marked sent shows on the request and in the queue as "not sent".
6. **The app sends nothing.** The clerk downloads the PDF.
7. **Clarification** uses `RecordClarificationSent`, so the certified mail and e-mail rules of 552.222(f) and (g) decide, as now, whether the request can count as withdrawn.
8. **Asking for a ruling:** the letter's fixed text needs the ruling already recorded (`RulingRequestedEntry`) and the clerk's tick that the copy of the letter to the Attorney General is enclosed. The app neither writes nor keeps that letter.
9. **The address** is typed on the letter, filled from the contact field; the clerk may save it back to the request. It is the requester's, so: in the letter and its PDF, on no copy, in no list, redacted from the audit entry.
10. The line about what was asked is typed by the clerk from the request's text and warned about names, since the letter leaves the agency.
11. Entries by hand stay: an agency may keep writing its letters elsewhere.
12. **Outside Texas:** the letters exist with neutral words, no statute, no deadline and no "required" text but what the agency writes; the 552.301 and previous determination letters are not offered.

## Permissions, audit, settings
- Draft, final, sent, thrown away: `release.write`. Read: `release.read`. Wording: `admin.config`, on the Settings page's release area. No new permission.
- `RecordOutputs.ReleaseLetter` (new), logged by `RecordOutputLog` against the request and confirmed as a release is; opening the PDF is an `Export`. Address, body and "what was asked" are `[AuditRedact(AuditMask.Omit)]`.
- The signer: the agency user chosen, name and title; `ReleaseOfficerTitle` (new setting, text, default "Officer for Public Information" in Texas and "Records custodian" elsewhere).
- Separation of duties (`IssueSeparation`) is about release copies and does not apply.

## Must hold
- **Nothing withheld leaks through a letter.** No field of an incident is ever filled in. The page warns if the text holds a name of a person on an incident linked to the request whom a copy would withhold, by the check the release copy uses for free text, and the final step asks for a tick; it says no more than the reader may see.
- **A sealed, expunged or nondisclosed record is never acknowledged.** The "nothing found" letter is the clerk's statement; the screen never suggests or refuses it because of a record the clerk may not see.
- **Court orders:** letters, their text and PDFs are in `CourtOrderStoreCatalog`: what was sent, going with the **request** only (as `ReleaseRequestEntries`): a letter names no report, so an incident's expunction does not take it along; its typed text is among those the text review reads.
- Every date on a letter comes from `ReleaseDeadlinePolicy` and `PublicRecordsCalendar`, never worked out twice. The hour is a wall-clock time in the agency's zone.
- Closing a request with a final letter not marked sent warns, and does not refuse.

## Read first
- `Modules.Records.Domain/Entities/ReleaseRequest.cs:86-170` (`RequesterContact`, `RulingWasRequested`) and `:240-345` (`RecordClarificationSent`, `RecordRulingRequested`, `RecordStep`, `RecordCopyIssued`).
- `Modules.Records.Domain/Common/ReleaseRequests.cs:80-163` (`ClarificationSent`, `RequesterNotified`, `CertifiedMailToRequester`); `Modules.Records.Domain/Common/ReleaseDeadlinePolicy.cs:13-71` (`StatutoryDueOn`, `ClarificationWithdrawalOn`).
- `Modules.Records.Application/Release/Requests/ReleaseRequestCommands.cs:71-84` (`RecordReleaseRequestStepCommand`) and `:288-320` (`RecordReleaseRequestStepHandler`).
- `Modules.Records.Application/Release/Copies/IssueReleaseCopy.cs:72-170` (`RecordOutputLog`, `ReleaseCopyFile`, `GetReleaseCopyFileHandler`); `Modules.Records.UI/Printing/ReleaseCopyPdfRenderer.cs:12-15` (`Render`).
- `Modules.Records.Domain/Common/AgencyStates.cs:470-560` (`HasPublicInformationAct`, `PublicRecordsLawName`, `ClarificationWithdrawalDays`).
- `Modules.Records.UI/Api/ReleaseApiEndpoints.cs:59-180` (`RecordStepAsync`, `GetFileAsync`); `web/src/features/release/ReleaseRequestScreen.tsx:85-370` (`RequestView`) and `:651-680` (`EntriesCard`); `web/src/features/release/RequestDialogs.tsx:180-312` (`RecordStepDialog`).
- `Documents/specs/1.19-records-release.md`, decisions D3, D5 to D8 and D25.

## Files
**Create**
- `Modules.Records.Domain/Entities/ReleaseLetter.cs` (new), `ReleaseLetterFile.cs` (new), `ReleaseLetterWording.cs` (new); `Modules.Records.Domain/Common/ReleaseLetters.cs` (new): kinds, the supplied text, required statements, by state
- `Modules.Records.Application/Release/Letters/` (new); `Modules.Records.UI/Printing/ReleaseLetterPdfDocument.cs` (new); `Shared.Infrastructure/Persistence/Configurations/ReleaseLetterConfigurations.cs` (new)
- `web/src/features/release/LettersCard.tsx` (new), `LetterScreen.tsx` (new), `LetterWordingScreen.tsx` (new)

**Change**
- `RecordOutputs`, `RecordOutputLog`; `IApplicationDbContext`, `AppDbContext`; `CourtOrderStoreCatalog`; `SettingsCatalog`, `ConfigurationKeys`; `ReleaseApiEndpoints.cs`, `ApiContracts.cs`, the snapshots; the configuration file (`Modules.Records.Application/Configurations/Transfer/`) carries the wording without the attorney's mark; `ReleaseRequestScreen.tsx`, `api.ts`, `labels.ts`, `routes.tsx`

## Tests
- `Infrastructure.IntegrationTests/Release/ReleaseLetterFlowTests.cs` (new): each letter: missing fact, final, sent, entry and dates equal to the same step by hand; the clarification by certified mail, by e-mail to another address, and without either; text changed after final refused; thrown away; a closed request; a non-Texas agency, whose PDF text holds no "552" and no "Texas"; a name of a withheld person in the text.
- `Modules.Records.Domain.Tests`: each required statement present for every kind whatever the agency's text, as a list of statute and phrase, so a wording change fails until the law is read again.
- `Modules.Records.UI.Tests/Api/ReleaseApiTests.cs`, `web/src/features/release/ReleaseRequestScreen.test.tsx`, `web/e2e/release.spec.ts`; entries in `scripts/demo-browser/a11y.js`; one sent letter in the demo.

## Migration
One records migration: `ReleaseLetters`, `ReleaseLetterFiles`, `ReleaseLetterWordings`.

## Not in this PR
Fees (PR 2). The request to the Attorney General and its comments. Sending e-mail. The rest of roadmap 3.4: suggested redactions, the exemption library, video.

## Also update
D25 and the Progress of 1.19; roadmap 3.4 (what is built); this packet and its index row go.
