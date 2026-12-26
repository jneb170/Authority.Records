# HTTP API: notes on particular areas

Moved out of `SKILL.md` so a session reads them only when its endpoint is in one of these areas.
The general rules in `SKILL.md` apply to all of them.

## A name's profile (1.25 PR 12a)

- **Routes per kind of detail**, under the name: `aliases`, `dates-of-birth` (other dates of
  birth), `identifiers`, `scars-marks-tattoos`, `addresses`, `emails`, `employers`. `POST
  /names/{id}/{kind}` adds, `PUT /names/{id}/{kind}/{itemId}` corrects (replacing every field),
  `DELETE /names/{id}/{kind}/{itemId}` removes. An add or correction answers `{ itemId, profile }`
  (`profile` null for a role that may change names but not read them). An alias, date, identifier,
  e-mail or open-ended address the name already has is not added again: its id comes back.
- **`GET /names/{id}/profile`** reads every kind and the dated description; `PUT
  /names/{id}/descriptors` records the description as of a date (`entryId` null when nothing
  changed).
- **Errors:** an item id not on the name, or removed, is a 404 (the domain's
  `name.profile.notfound`); a location in the body that is not there is a 422 (the name the route
  names is there); another user's lock is the lock conflict. The name has no lifecycle to check:
  a name is always a draft, so its details need no lock unless someone else holds one, as for the
  name's own save.
- **No identifier in a URL:** identifiers are changed by item id, with the value in the body. A
  Social Security Number is refused as an identifier (400 for an SSN-shaped value, 422 for an SSN
  type): it goes in the name's own SSN field. A state identification number is checked for
  duplicates as a create is (409 `name.possible-duplicate`, then `reviewedMatchNameIds`).
- **Linked records need their read permission:** a newly chosen address location needs
  `location.read`, and an employer's business `name.read` (refused as not found); one already on
  the detail stays.
- **Proposed updates:** `GET /names/{id}/proposed-updates` (the SSN masked, as every name answer
  masks the name's own), `POST /name-proposed-updates/{proposalId}/resolve` with `{ applied }`.
  Applying one is the client's: it saves the details through `PUT /names/{id}` under the lock, then
  marks it applied (refused without the lock). A proposed SSN is applied by sending its masked value
  as `socialSecurityNumber` with `socialSecurityNumberProposalId`; the server copies the number.
- **What the page fixes:** no detail is recorded from a source report (the profile panel records
  none).

## Photos and the licence scan (1.25 PR 12b)

- **Photos** have the same routes on a name and an arrest: `GET /{names|arrests}/{id}/mugshots`,
  `POST` the same path (an upload), `POST .../{mugshotId}/primary`, `DELETE .../{mugshotId}`.
  Each photo's `publicUrl` serves the image (`MugshotEndpoints`, the same cookie).
- **An upload is `multipart/form-data`**: one `file`, `makePrimary`, `capturedAt` (an instant with
  its offset). The endpoint refuses a body over `MugshotImages.MaxBytes` (5 MB, the validator's
  limit) before reading it: 413 `too-large`, and Kestrel's `RequestSizeLimit` stops a larger body
  sooner. The antiforgery token goes in the header, as for JSON, and a missing one is the same
  400 `antiforgery`: the route turns off the framework's own check for a form-bound endpoint
  (`DisableAntiforgery`), which answered first with a plain bad request, and leaves the check to
  the group's `ApiAntiforgeryFilter`. A file that is not a JPEG, PNG or WebP image by its bytes is
  a 400 on `Content` (the validator, so the page is held to it too); one declared as another of
  the three (a PNG saved as .jpg) is taken and stored as the type its bytes are.
- **Photos change under the record's own rules** (`MugshotOwnerRules`): first its write
  permission, `name.write` or `arrest.write` (403 for any id; the commands' own is only
  `records.write`, and the page's gallery changes photos only in edit mode, which needs the
  record's). Then its edit rules: a name's while nobody else edits it and not once retired
  (`name.merged`), an arrest's freely as a draft, under the editor's lock once open, never once
  closed (it cannot be locked, so 409 `record.lock.required`). A primary or removal's audit row
  names the photo and its record.
- **The licence scan** is `POST /names/licence-scan` with `{ payload }` (`name.write`): the
  scanner's text never travels in a URL or reaches the audit trail. A scan that cannot be read
  answers `success: false` with an `error`. Names and the address come back in ordinary case, as
  the page fills them in (the card prints capitals), with the card's codes as the agency's
  picklist items. `POST /names/{id}/licence-address` adds the card's address (a location found or
  created, `locationCreated`), so it also needs `location.read` and `location.write`, asked before
  anything is looked up. The handler cases a line in capitals (a line in mixed case is someone's
  typing, kept) and holds the state and country to the agency's picklists.

## The name index's tools (1.25 PR 12c)

- **Merging** (`name.merge`): `POST /names/merge-preview` with two record numbers (both
  required, 400; 404 when either is not a name in the jurisdiction), `POST /names/merge` with the
  survivor, the retired name, `fieldsFromRetired`, a `reason` and the `duplicateCandidateId` it
  resolves, and `POST /name-merges/{mergeId}/unmerge` with a `reason`. A merge moves every
  agency's records in the jurisdiction; a lock another user holds on one of them is the 409. A
  merge or possible duplicate in the route that is not there is a 404; a name or candidate in the
  body, or a name of the merge since deleted, a 422. While a pseudonym hides any victim's name in
  the agency from the caller, all three answer 422 `name.merge.pseudonym`, whichever names or merge
  they send, unknown ones included (`NameMergePseudonyms`).
- **A name's merges** (`GET /names/{id}/merges`, `name.read`) and **its links**
  (`GET /names/{id}/links`, `name.merge` and `name.read`: your agency's records that point at
  it) read the name first, so an unknown one is a 404, not an empty list. The merges carry no
  count of what a merge moved: it spans every agency's records.
- **When a name was last on a report** (`GET /names/{id}/last-report`, `name.read` and `records.read`; roadmap 4.13): the newest
  incident, arrest or citation the caller may open, or null, with the `withheldReportTypes` of the role. One that shows the person by
  a pseudonym to the caller is passed over, and nothing in the answer tells that a report was left out. Vehicles and property
  give the same `lastReport` with their `/reports`.
- **`POST /names/relink`** moves one of your agency's records (`recordType` as the links give it)
  from one name to another, with a `reason`. It needs `name.read` (403 for any record; the page
  offers it on the name's page) and is refused from a retired name (`name.merged`). Another
  agency's record, or one not there, is a 422 `name.link.not-found`. A caller without `records.pseudonym` moves
  nothing on an incident that hides a victim from them, whichever names they send: 422 `name.link.pseudonym`, or
  `name.link.withheld` for an arrest or a citation whose incident they cannot open, and for an order's party or a
  warrant's subject (a field contact's person is moved as before). Its audit row is filed under
  the name moved from, and names the other name and the record.
- **The duplicate queue**: `GET /names/duplicates?status=&page=&pageSize=` (Open by default; also
  Dismissed, Closed, Merged; 25 a page, at most 100; a page or size out of range is a 400)
  answers the queue page's `NameDuplicatePageDto`, with when the scan last ran (its counts 0 for a reviewer
  from whom a juvenile-only name is hidden, D15; `lastScanCountsWithheld` true when they are all 0 after a scan and
  the reviewer does not see every name, from the counts and the reviewer's access only), and its audit
  row names both names of each pair. `POST /names/duplicates/{candidateId}/dismiss` and
  `/reopen` (audited under the pair), and `POST /names/duplicates/scan`, whose `FullScan` is the
  page's `false` (decision 3).

## Persons on an incident (1.25 slice F)

- **The routes** are the incident's persons section (the classic `ReportPersonsSection`, removed in classic B4; the React People section):
  `GET /incidents/{id}/persons` (`ReportPersonsDto`: the people by role with the report's copy of
  each, and the people of the incident's linked arrests and citations), `POST` the same path with
  `{ nameId, roleId }` (201 with the entry's id, or 200 with `linkedToExisting` for the same name
  in the same role; no date of involvement, which the page never sends, so the age follows the
  report's own date), `PUT .../{involvementId}` (the whole row: role, statement taken,
  estimated age, description at the time; a role change answers the new entry's id),
  `POST .../{involvementId}/refresh` and `DELETE .../{involvementId}`.
- **No lock** in the commands: the report's links are records of their own. The page offers them
  only while the user edits the incident, so over HTTP a person may change while another user
  edits it, as the incident's property may; the review freeze still holds an approved or pending
  report. The report's status rules are the commands': a voided or archived incident takes no
  change, and a closed one keeps its copies (no refresh).
- **The routes name the incident**, read first: one not there, or deleted (it has no persons
  section), is a 404, and so is an entry that is not a person on it. A name or role the body
  names that is not there is a 422 (`ForReferencedRecord`).
- **`name.read`** for what comes from or copies the name record: a link without it is refused as
  the name not being there (as an arrest's new name is), and a refresh with a 403. The list gives
  such a reader the report's own copy of each person but no record number of the index (`null`),
  no comparison with the record, and only the linked arrests and citations that have a copy of
  their person, as an arrest's own answer does.

## Arrests: what a screen sends and reads (1.25 PR 8)

- **Without `name.read`** an arrest (read, list, save answer) names the person in its own words:
  `suspectName` is its record of them (`atTimeOfName`), and no record number of the name index is
  given (`nameRecordNumber`, the snapshot's `sourceNameRecordNumber`), as `primaryIncidentRecordNumber`
  is withheld without `incident.read`. The list's suspect filter and sort use that name too.
  `nameId` stays: the saves need it, and it opens nothing without `name.read`.
- **A create is one save:** `POST /arrests` takes `arrestTypeId` and `chargeIds` with the
  rest. The type is one of the agency's active arrest types; each charge is one the charge
  picker would offer for the arrest's date (the agency's own catalog, active, its state's,
  and in effect that day). Both are checked before the arrest number is taken, so a refused
  type or charge creates nothing and leaves no gap in the numbers.
- **Date only:** a save's `arrestedAtTimeUnknown: true` keeps a date-only arrest date-only
  when its date is corrected, as the create's does; `false` records the time as known. Left
  out, the save behaves as before the field existed: a time changed in the save (or sent with
  an ambiguous-time choice) is known, and an unchanged time keeps the arrest's flag. A client
  correcting the date of a date-only arrest sends `true`.
- **"Copy current Name"** is `refreshAtTimeOfName: true` on the save, which copies the
  arrestee afresh from the linked name; with `atTimeOfName` as well it is a 400.
- **Incident links:** an arrest is not linked to or unlinked from a voided incident (422
  `incident.link.voided`) or an archived one (422 `incident.link.archived`): on its create and
  save, and in the link and unlink commands (`IncidentLinkRules`). The codes are the link's own,
  not the record's `record.voided`, and the 422 names the incident (`incidentId`,
  `incidentRecordNumber`), so a screen puts the message on that link. A link it already has
  stays and the rest of the save goes through. Citations follow the same rule on their create,
  save, link and unlink (1.25 slice D's PR). Nor is an arrest taken off an incident whose
  pseudonym hides something of the arrest's from the caller: 422 `arrest.pseudonym` (a narrative, a
  file, a review comment, an amendment's or lock takeover's reason, or a field contact or a warrant that goes with it;
  any protection order that arose from it holds it too) or
  `arrest.custody.pseudonym` (`ArrestPseudonyms`). A citation is refused so for a field contact or a warrant that goes with it alone:
  422 `citation.pseudonym` (`CitationPseudonyms`).
- **Delete:** only a draft arrest is deleted (422 `arrest.delete.not-draft`, in `Arrest.Delete`),
  as only a draft incident is (`incident.delete.not-draft`): the owner's rule, fixed, not a
  setting. A restore is not restricted. The citations session adds the same rule for a
  citation (`citation.delete.not-draft`, a draft that is not issued) with the citations slice.
- **Times:** an arrest answers `arrestedAt` (the time on the clock), `arrestedAtZone` (its
  label), `arrestedAtTimeZoneId` (the IANA zone it was entered in) and `arrestedAtUtc` (the
  instant, with a Z).
- **The lock's expiry:** `lockExpiresAtUtc` says when a live lock lapses unless renewed, by
  the reader's agency timeout; null when no live lock is held.

## NIBRS (roadmap 1.2 PRs 6a, 6b and 6c)

- **Routes under the incident** (`NibrsApiEndpoints`): `GET /incidents/{id}/nibrs`, `PUT .../cargo-theft`,
  `PUT .../clearance` and `POST .../clearance/removal`, `PUT .../texas/family-violence`, `POST`, `PUT`, `DELETE
  .../texas/sexual-assault[/{lineId}]` (the body is the line as the view answers it, so a client puts back what it read),
  `POST .../acceptance` and `POST .../deletion`; and `GET /nibrs/queue`. #181's segments: `POST .../offenses`,
  `.../victims`, `.../offenders` (201 with the id), `PUT` and `DELETE` on `.../{childId}`, `POST .../offenses/from-charges`
  and `POST .../offenders/unknown`.
- **Routes under an arrest or a citation:** `GET`, `PUT /arrests/{id}/nibrs` (the arrestee details as the view answers
  them), `PUT .../links/{incidentId}` (`{ reportAsArrestee }`), `POST .../acceptance` and `POST .../deletion` for the
  Group B report kept under the record; the same under `/citations/{id}/nibrs`.
- **A child the route names** that is not there is a 404 `not-found`: an offense, victim, offender or Segment 9 line not
  on the incident (the domain's `*NotFoundCode`), the empty id (the saves read it as "add"), and an incident not linked
  to the arrest or citation or out of the caller's reach (`NibrsArresteeErrors.LinkNotFoundCode`). The link flag of a
  voided or archived incident is the 422 its links get (`incident.link.voided`, `incident.link.archived`).
- **Names:** linking a victim or an offender to a name, or moving the link, needs name.read; without it the save is the
  422 a name that does not exist gets, and keeping the link copies nothing from the name. An arrest's or citation's
  suggestions hold nothing from the name index for a writer without name.read (the record's own snapshot, no
  ethnicity), on its NIBRS save and on its own save. The rules are the handlers'.
- **Group B acceptance** under `/arrests` or `/citations` needs every record of the apprehension (a 403 before any
  "not reported here"), since the answer would say which record is the primary.
- **List entries:** a null entry in a NIBRS list (offense codes, weapons, relationships, injuries) is a 400.
- **Locks:** the segment answers follow the NIBRS segments' rules (`Incident.EnsureCanEditNibrs`: free on a draft
  nobody holds, the caller's lock after); the clearance takes no lock but is refused while another user holds it
  (`record.locked`); acceptance and deletion write the report's state, not the incident, and take none. Every lock
  refusal is the incident's lock conflict (`IncidentApiEndpoints.Locked`). An arrest's or a citation's NIBRS data follows
  that record's edit rules (`EnsureCanChangeNibrs`), with its own lock conflict (`ArrestApiEndpoints.Locked`,
  `CitationApiEndpoints.Locked`); the incident's lock is not needed for the link flag.
- **What the view gives:** the query's gates, unchanged: an arrestee's details only for a reader who may open its
  arrests and citations, `currentFingerprint` only for a holder of `nibrs.report` who may open every arrestee.
- **The confirmation number** (`reference`) travels in the acceptance's body only: the acceptance answers 204 and echoes
  nothing, the request and command records do not print it, and the audit trail scrubs it as typed text (#369). The
  incident's view returns it as the record keeps it.
- **Code lists** (PR 6c): `GET /nibrs/code-lists` (`incident.read`, a reference read) gives the segment editors every
  value, limit and field rule they follow, read from the domain's tables (`NibrsCodes`, `NibrsCodeRules`,
  `NibrsOffenseFields`, `TexasNibrsCodes`), never copied into the endpoint or the screen; its `texas` part is null outside
  Texas. A new rule a screen needs goes into those tables and this read, not into the client. Each finding's
  `sourceLabel` (`NibrsRules.Describe`) names its source.
  `GET /citations/nibrs/code-lists` (classic B6a, `citation.read`, a reference read) gives a citation's arrestee
  editor its tables (`NibrsArresteeCodeLists`), the ones `NibrsArresteeDetailsValidator` applies, for a role that may
  not read incidents; `GET /arrests/nibrs/code-lists` (classic B11a, `arrest.read`) the same tables to an arrest's.
- **Property** (roadmap 1.10N PR 3): the view's `property` needs `property.read` and is `withheld: true` with no segments
  without it, never an empty list; the offenses' answers stay. `PUT .../offenses/{offenseId}/property-loss` and `PUT
  .../drug-priority` follow the segment rules above (lock, review freeze, a child not on the incident a 404); their list
  entries are codes, a blank one a 400. `POST /nibrs/reports/recheck` re-evaluates the reports the caller's work queue
  reaches (`nibrs.report`) and answers `checked`, `changed` and `failed` (a report it could not rebuild, logged and left). A report drawing on property items gives its
  `currentFingerprint`, and takes an acceptance, only from a reader of property.
- **Enumerations** are strings over HTTP (`NibrsApiEndpoints.AddJsonConverters`), but `NibrsMappingKind`, which reached
  the API earlier as a number.

## Attachments (roadmap 1.8 PR 5)

- **Routes.** Each owner (`incidents`, `arrests`, `citations`, `cases`, and since PR 4c `names`, `locations`, `property`, `vehicles`) has
  `GET /{owners}/{id}/attachments?includeRemoved=` and the multipart `POST` there; a file has `GET`, `PATCH` (the four
  details at `expectedVersion`, required) and `DELETE` (`{ reason }`) at `/attachments/{id}`, with `GET .../content`
  (images inline), `POST .../download` (a numbered output) and `POST .../restore`, and `POST .../clear-protected-names`
  (`{ pseudonymsRecordedUpToUtc, expectedVersion }`, both required) and `POST .../unclear-protected-names` (`{ reason }`), both 204 (PR 4c, D13). Every route only sends the request of PR 4a, 4b
  or 4c. The specification's "As built: PR 5" and "As built: PR 4c" have the rest.
- **The list answers `{ items, newFilesWithheld }`**, not a bare array: `newFilesWithheld` says a file the caller adds there
  now would be withheld from them at once (D12), for the upload dialog's warning before the file is sent.
- **Serving.** Content and download set D17's headers (`no-store`, `nosniff`, `FileContentSecurityPolicy`,
  `Cross-Origin-Resource-Policy: same-origin`) and send exactly the recorded length through
  `Sha256Stream.CopyVerifiedAsync`, which checks the hash before the last chunk is written. A mismatch raises
  `AttachmentIntegrityAlarm` from the endpoint: before the response started, the answer is 500 `attachment-integrity`;
  after, the connection is aborted, so the client never holds a complete wrong file.
- **A withheld or unavailable file** is 404 `not-found` worded as for a missing one; the real code is on the audit row,
  and `ApiErrorMiddleware` logs it (`ApiProblems.LoggedOnlyCode`) at Information.
- **An upload holds a place while its body arrives** (two per user, `Attachments:MaxConcurrentUploads` for the host), so
  its body has `Attachments:UploadTimeoutSeconds` to arrive (408 `upload-timeout`), and a client sending slowly gives
  its place back.
