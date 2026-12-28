# HTTP API: locks, record versions, lifecycle and deletes

Moved out of `SKILL.md` so a session reads them only when its endpoint takes a record lock, reads or writes a
record version, or deletes, restores or looks up a record by number. The general rules in `SKILL.md` apply
to all of them. The section names are unchanged, so "Record locks over HTTP" and "Record versions" still
name these sections.

## Record locks over HTTP

Editing follows the page: `POST /{id}/lock`, then `PUT /{id}` (renew with
`POST /{id}/lock/renew` while the edit takes longer than the agency's lock timeout), then
`DELETE /{id}/lock`. `ApiRecordWrites.SendAsync` sends a lock command (or a delete, or a
takeover) and answers 204; `ApiRecordWrites.ChangeAsync` sends a save or a transition and
reads the record back; both turn a lock refusal into the 409 that
`ApiRecordWrites.LockConflictAsync` builds. Each area passes a `LockedRecord` that says what
to call the record, its id and how to read its lock. A record in
Draft (names and locations always are) may be saved without the lock when nobody holds
it, as on the page (`DefaultAuthorizationPolicy.EnsureCanModify`); the API does not
tighten or loosen that.

- **The lock-refusal 409** names the holder (`lockedBy`) when someone else holds a live
  lock: their id, and their name as `GET /api/v1/users/display-names` gives it (a name
  only, never the e-mail address, and null for a holder outside the caller's jurisdiction
  or without a name; `takenOver` names the user who took a lock the same way). With it
  comes `canTakeOver`: whether this caller may take over this record's lock now, by every
  check the takeover makes (`CanTakeOverRecordLockQuery`: the take-over command's
  permission, the agency's `LockTakeoverRoles`, the holder's agency for a shared record, a
  narrative the caller may change, and the record's own rules, such as a closed record
  that nobody can lock). It runs the take-over handlers' own checks
  (`LockTakeover.EnsureAllowedAsync`, `EnsureCanTakeOverLock`), so the advice and the
  takeover never disagree (1.25 PR 6); the pages' takeover button asks the same query. A
  client shows the button from it and copies none of the rules.
- **`records.read` shows who holds a lock** (agreed with the Permissions track after #314's
  review). A takeover needs it beside the record's write permission, checked first in
  `LockTakeover.EnsureAllowedAsync`, so the advice and the command agree for every role an
  agency builds: a role without it is offered no takeover and is refused one (403). The
  holder and the taker are named only for a caller with it, through
  `GetUserDisplayNamesQuery`, the request behind `GET /users/display-names`; for anyone else
  `displayName` is null (and a narrative, read under `records.read`, names no holder at
  all). Every default role holds it, and D34 will make every record write permission
  require it. No data migration: it is a tighter use of an existing permission.
- **Takeover** (issue #127) is `POST /{id}/lock/take-over` with `{ "reason": "...",
  "expectedHolderUserId": "..." }` (`TakeOverRequest`), sending the type's
  `TakeOver*LockCommand`. A role the agency's setting leaves out is a 403; a missing reason
  a 400; a free lock or the caller's own a 422 (`record.lock.takeover.free`, `.own`);
  losing a race to another takeover or save a 409 (`record.lock.takeover.conflict`), and
  so is a takeover whose `expectedHolderUserId` (the holder the client showed; optional)
  no longer holds the lock (1.25 PR 7), so a takeover never takes a lock from a user the
  screen did not name. The Blazor button sends the holder its page shows.
- **Reading the lock** is `GET /{id}/lock` (`RecordLockResponse`, 1.25 PR 7): `isLocked`,
  `lockedBy`, `canTakeOver` and `takenOver`, from the same code as the lock refusal
  (`ApiRecordWrites.LockStatusAsync`), without taking, renewing or writing anything (the
  version does not move). A screen offers a takeover, or explains a lost lock, as it
  opens, instead of waiting for a refusal. A record the caller cannot see is a 404.
- **The former holder** meets a lock-loss refusal (`record.lock.ownership`,
  `record.lock.required`, `record.lock.release.denied`) on their next save, renew or
  release; the 409 then carries `takenOver` (who, `takenAt` in UTC, the reason they gave; on an
  incident, an arrest, a field contact, or a narrative of either report, with a protected
  victim's details replaced for a caller who may not see them, roadmap 1.27, and on a
  location the name of a protected person whose place it is, 1.12)
  from `GetLockTakeoverNoticeQuery`, which answers only the user the lock was taken from,
  until they lock the record again by acquiring it or taking it over in turn. Their
  attempt to lock it again (`record.locked`) and the lock read carry `takenOver` too,
  but only while the user who took it still holds it: once that user lets it go, an old
  takeover explains nothing.

## Record versions (optimistic concurrency)

The lock keeps two users apart while both hold it; a version catches what it cannot: a
save from a client whose lock lapsed and was taken again, after someone else saved in
between (1.25 PR 5).

- **Every record answer carries `version`** (incidents, arrests, names, locations,
  narratives; citations from slice C): a list item, a read, a create, a save, a
  transition. It is opaque (a GUID today). **A version in an answer is one at which the
  record and the content shown agreed**, so a save sent back with it writes over nothing
  the client has not seen, and a client that finds the version it began with knows the
  record has not moved. Each record read model row stores the
  `LockableAggregateRoot.ContentVersion` its content was copied with (the projection's
  sync copies both together, and the rebuild does for the types it rebuilds) and its
  `ToDto()` carries it;
  `RecordVersionBehavior` settles it against the record's own, read as the answer is made.
  Where they agree, it stands. Where a projection has left the row behind, the item gets a
  version that matches nothing: a save made from its older content is refused 409 instead
  of written over the newer save. An item with no version (a row from before rows stored
  it; property items and vehicles, whose read models do not) gets the record's own. Add a
  new record DTO's shapes (alone, a list, a page) to that behavior; a new record read
  model stores
  `ContentVersion` as a concurrency token (its configuration says why), copies it in
  `From`/`Refresh`, and gets its line in
  `AppDbContext.ContentChangedNotice` and a handler for
  `RecordContentChangedDomainEvent<T>` in its projection.
- **A row follows every version move.** With each save that gives a name, incident,
  arrest, citation, location or narrative a new version, `AppDbContext` writes a
  `RecordContentChangedDomainEvent<T>` to the outbox, and the record's projection writes
  the row again on it (at commit, or on the outbox's delivery when the commit's own did
  not finish). Without it, a save that
  changes only what the record keeps in other tables (an incident's charges) would leave
  the row with the older version, and the next save from a fresh read would be refused.
  It is a notice from the persistence layer, not an aggregate's event: no audit row, not
  in `DomainEvents`. A screen can still meet a 409 from a read taken in the moment before
  a projection ran; word it as "someone saved meanwhile" and read again. Do not treat two
  different versions from two reads as two saves: a row that is behind gets a new
  non-matching version on every read until its projection runs.
- **Every record save takes `expectedVersion`** in its body (not `If-Match`: a list item
  carries its version too, and no header could): the `version` the client read. The
  command checks it once the lock is checked (`EnsureVersion`), and a save over a newer
  one is the 409 `concurrency` (`RecordVersionConflictException`), the answer a conflict
  the database reports gets. Required on the eight record saves since 1.25 cleanup B: the
  save's validator refuses a save without one (400 `validation` naming `ExpectedVersion`,
  `RecordVersionRules.RequiredRecordVersion`), so a new record save adds that rule too. The
  domain's `EnsureVersion` still skips a null; the validator is where "required" lives.
- **What moves it.** `AppDbContext` gives a record a new version when it is added or a
  column of its own row changes, except the lock columns, the audit stamps and the
  concurrency tokens (`AuditInterceptor.LockColumns`, `.ConcurrencyColumns`), and the
  columns the record says are saved separately (`IContentVersioned.IsSavedSeparately`: an
  incident's NIBRS administrative segment, cargo theft and exceptional clearance, which the
  NIBRS section saves by its own commands and the incident save never writes; and an
  incident's or arrest's review columns, `ReviewStatus` and the approval stamp, which a review
  step writes and which a change in an amendment may send back to `Amended` in the same save
  as the change, 1.1 PR 7 and 8: they say nothing new about the record). A save
  handler that changes what the record keeps in other tables calls `MarkContentChanged`
  only when it changed something there (an incident's charges; an arrest's incident links,
  charges and snapshot). A bulk `ExecuteUpdate` of a record's content columns sets
  `ContentVersion` itself, on the record and on its read-model row where that row is
  current (it carried the record's version before the update); a row that is behind is
  left alone, or its older content would go out as current
  (`ConvertLegacyDescriptorCodesHandler`); one that writes only
  derived or lock columns does not. Lock steps (acquire, renew, release, take over),
  read-model rebuilds and event replays never move it; `RecordVersionApiTests` proves each.
- **What does not.** Rows a screen saves by their own commands, not with the record (a
  name's profile items, an incident's NIBRS offense, victim and offender segments, a
  person's, vehicle's or property item's entry on a report), do not move the record's
  version, so a screen that saves one mid-edit does not collide with itself; they have no
  version of their own yet. An incident's victim and offender segments and its person,
  vehicle and property entries carry the incident's instead (roadmap 1.27 follow-up,
  `IncidentEntryVersions`): each read answers it as `incidentVersion` on every entry, read
  before anything the pseudonym screens substitute, and each save takes it back as
  `expectedVersion`, a 409 `concurrency` once the incident has moved on (a withdrawn
  victim pseudonym moves it). A client sends the version of a newer read (made as it saves)
  whose entry is still the one its editor opened on, else the one it opened with: a
  withdrawal changes a screened entry (a name id, text), so it never carries an editor
  across one, and the record's own save meanwhile, by anyone, does not refuse it. An arrest's or a citation's entry has no
  incident version (no route saves one yet); a command that sends one for it is refused as
  invalid. A command that writes the record's own
  columns does move it: a description recorded in a name's profile panel changes the
  name's current descriptors, which the name's save also writes.
- **Blazor pages** keep the version the edit began with (`_editVersion`, set when Modify
  fills the form and after each of the page's own saves and transitions), not the one the
  last reload brought, so a second Save after a 409 is refused again instead of
  overwriting. A page that changes the record itself mid-edit (the name's profile
  descriptors) moves its edit version on only when nothing else had moved it first.

## Record lifecycle, deletes and lookups by number

- **Transitions are `POST /{id}/{transition}`** (`open`, `close`, `archive`, `void`,
  `reopen`, `finalize`, `issue`, `restore`), with a `ReasonRequest` body where the command takes a reason. They
  go through `ApiRecordWrites.ChangeAsync`: 200 with the record read back, 204 for a role
  that may make the change but not read the record. The aggregate decides whether the
  transition is allowed (422 with its code) and whether it needs the lock (409). Where the
  page offers a transition or a delete only while the user edits the record, the command
  refuses it under another user's live lock (`RecordLockRules.EnsureNotBeingEditedByAnother`,
  `record.locked`): incidents' open and close, every arrest transition and delete, a
  name's, location's, narrative's or citation's delete, an arrest's archive (which also needs a final arrest,
  `arrest.archive.not-final`). Do not ask for the caller's own lock
  where the record's state leaves none to take: a closed arrest cannot be locked, so an
  archive that needed the lock became impossible once the closer's lock lapsed (1.25 PR 6).
  A citation stays a draft once issued, so its lock can always be taken: its issue, and a save of an issued
  citation (the charging document the defendant holds), need the caller's own lock in the aggregate
  (`Citation.Issue`, `UpdateDetails`), as a save past Draft does. Another user's lock is
  `record.lock.ownership`, which brings the take-over notice (1.25 slice C). A save of an issued citation also
  carries `correctionReason` while the agency's `CitationCorrectionReason` setting requires it (a 400 on the field,
  from the validator, so before the lock check), and each one that changes the citation is listed by
  `GET /citations/{id}/corrections`.
- **Allowed actions are `GET /{id}/actions`** (1.25 PR 10: incidents and arrests; citations
  and cases come with their slices). Each lifecycle action is `{ allowed, code, reason }`,
  asked of the action's own command:
  - its `[RequiresPermission]` first (`forbidden`), then its handler's own checks, run on a
    handler and database context of their own that are never saved (`ITransitionCheck`,
    `TransitionChecks`). Nothing else of the pipeline runs: there is no change to audit;
  - a refusal carries the code and message the command would answer with (`record.locked`,
    `incident.review.required`, `record.invalid.transition` and the rest);
  - `action.no-change` where the command would go through and change nothing (closing a
    closed record), and `record.deleted` for a deleted record's actions other than restore,
    whose commands answer 404;
  - a void's or reopen's reason, or a return's comments, is not asked for: the answer says
    whether it would go through with one;
  - an incident's also carry the review's `submit`, `withdraw`, `approve` and `return`, asked
    of the review's own commands the same way, for the review waiting now (with none, the
    decisions are refused as the commands refuse an unknown review);
  - the permission comes first, then the command's checks, and `action.no-change` only for
    a command that would go through: a refusal is never hidden behind "nothing to change".

  It is a route of its own, not a field of the record: the record's DTO is also what lists,
  saves and transitions answer, and the actions run a dozen checks. A screen reads it with
  the record and again after each change. It is audited as a view of the record, as its
  readiness, review and lock reads are: it tells where the record stands, and a refusal can
  quote what it lacks. The checks inside write no rows: asking is not an attempt. A deleted
  arrest's actions answer only a caller with `arrest.delete`, who may restore it; to anyone
  else it is a 404, as on its other routes.

  **A new lifecycle command** implements `ITransitionCheck<TCommand>` explicitly: `Handle`
  and the check share one `RunAsync(request, save, ct)` that returns before the save (and
  before anything else that writes, such as an incident's case intake on open) when `save`
  is false. Then add it to its record's actions query.
- **Soft delete is `DELETE /{id}`** (204), restore `POST /{id}/restore`, under the type's
  delete permission. Only a draft incident or citation is deleted, a citation only before it
  is issued (`incident.delete.not-draft`, `citation.delete.not-draft`, in the aggregates). A delete that takes a
  reason (a protection order) takes `{ "reason": "..." }` in the DELETE's body (`ReasonRequest`, `[FromBody]`), never in
  the query string. A deleted incident still reads, with `isDeleted` set, because the
  incident page shows it read-only and its read model keeps it; a deleted arrest, citation, name,
  location, property item, vehicle or narrative is a 404 on every route but restore (and an arrest's
  `actions`, for a caller who may restore it) until restored. A deleted list is offered only through a paged
  query (`GET /incidents/deleted`, `GET /arrests/deleted`).
- **A record with no lock, and items under it** (cases, 1.25 slice D: `CaseApiEndpoints`).
  A case has no edit lock, so its changes are `POST /cases/{caseId}/{step}` answering the
  case read back (200, or 204 for a role that may change cases but not read them). A route
  that creates an item under it (an activity entry, a task, a filing) answers 201 with
  `{ id }` (`CreatedItemResponse`). A command keyed by the item has the item's own route
  (`/case-tasks/{taskId}`, `/case-activities/{activityId}/strike`, `/filings/{filingId}`),
  answering 204 or what the command returns, so neither the body nor a parent id chooses
  the record. Where the page picks between two commands for one action (suspend in one
  step, or ask a supervisor), each is its own route and the command refuses the one that
  does not apply.
- **Read by record number** is `GET /{type}/by-number/{recordNumber:long}`, because the
  pages' addresses use record numbers and a client router will too.
- **What the page fixes, the endpoint fixes.** A request parameter the page always sends
  with one value is fixed in the endpoint and not exposed: `CloseIncidentCommand.Force`
  is always false, so the close route takes no body at all. Check every parameter of a
  request before exposing it, and say in the PR which ones were fixed.
- **Route on the command's own key.** The route carries the id the command is keyed on, so
  neither the body nor an ignored parent id chooses the record. A command keyed by a child
  id gets the child's own route. Where the specification nests the child under its parent
  instead (an entry of the property on an incident,
  `/incidents/{id}/property/{involvementId}`), the endpoint reads the parent's list first and
  answers 404 for a child that is not on the parent the route names
  (`PropertyApiEndpoints.NotOnIncidentAsync`), so the parent id is never ignored. A command that
  takes both ids (a protection order's history entry, `/protection-orders/{id}/service/{entryId}/withdraw`)
  lets the aggregate refuse an entry that is not on it with a code of its own
  (`protection-order.entry.not-found`), which the endpoint answers as the 404. Once the
  route's records are known to be there, a handler's "Location record not found." is about an
  id in the body, not the route: `ApiProblems.ForReferencedRecord` answers it as a 422.
