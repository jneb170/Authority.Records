# Read models that follow the record, not the event

A defect fix assigned by the conductor on 2026-11-27 (01:47 UTC), after #322. Opus 5.5 `xhigh`: it touches existing
data and every record read model.

## Progress

The conductor's split (2026-11-27 01:50 UTC): PR A changes no model; PR B carries the migration.

- [x] **PR A** (no migration):
  - [x] (a) Rows written from the record, for names, incidents, arrests, citations, locations and narratives. Every
        projection handler of a record type calls its one `XReadModelSync.SyncAsync`, which writes the whole row
        through `XReadModel.From`/`Refresh`, the mapping `RebuildReadModelsHandler` uses too. The incident's counts
        come from its link rows, and a name's and an arrest's photo from its mugshot links. Cases, property items,
        involvements and the vehicle index (#313) already worked this way.
  - [x] (c) An event the immediate dispatch delivered has its outbox row marked processed, so the processor delivers
        only the rest (2026-11-29, "After PR B" below says how). Before that:
        Marking a delivered event processed was built and then taken out of PR A (independent review of #340):
        the projections that then still copied their event (incident–arrest, incident–citation and narrative link
        rows, mugshots and mugshot links; state-based since 2026-11-29, see "After PR B") and the state-based ones
        without the re-check (cases, property items, involvements, name match keys) rely on the processor's ordered
        second delivery to heal. With (c), a link event that failed and is delivered after its unlink would have added
        a stale link row for good. (c) returns once they are all state-based through
        `RecordReadModelSync.RunAsync`. Until then the processor's lag is bounded by its
        throughput (about 40 messages a second on SQLite; about 150 s after a fresh demo seed) and, with (a), costs
        writes but no longer regresses a record row.
  - [x] `ProjectionReplayTests` for each type: a content replay, a delete after the restore, a lock taken after the
        release, the link count, and the rebuild. Also the race, both of the sync's retry paths, a name's and an
        arrest's photo, and a record event delivered during a rebuild.
  - [x] **The rebuild no longer empties the tables** (27 December 2026): it cleared every table first and refilled them
        one by one, outside a transaction, so every record of the jurisdiction answered "not found" until its row was
        back: for a second or two at the first signed-in request after each start, and longer the more records there
        are. `RebuildReadModelsHandler.RebuildRowsAsync` now reads a type's rows, then its records, writes only the
        rows that are missing, wrong or left without a record, and looks again at the ones it wrote. It saves 500
        rows at a time, and what a projection's own write made fail again in smaller saves, in the end one row each: a
        single save of a type would be stopped by any edit of any of its records. This replaces
        `AddRebuiltRowsAsync` and the removals after each type described in the next point; their tests still hold,
        for a database whose rows were lost.
  - [x] The rebuild settles a row a projection added after the rebuild cleared it (`AddRebuiltRowsAsync`). Every event,
        not only a create, now adds a missing row, so a record event delivered during a rebuild used to stop it with a
        key conflict and leave the later types empty (independent review of #340, round 2). A name's match keys, whose
        unique index did the same for any name event (round 3; on master too), are settled per name. A present row,
        written after the clear, is kept; the incident–arrest and incident–citation link rows are overwritten with the
        rebuild's, since a link copied while the incident rows were cleared names no incident number and nothing
        rewrites it. The present rows are read before each attempt, so a name renamed meanwhile keeps only its new
        keys unless its projection writes between that read and the save (then both until the rename's second
        delivery), and the mugshots and their links are read again just before they are written (round 4). A link row
        removed between the read and the save is left out, not added back (round 5). A record deleted after the
        rebuild read it leaves no row to keep, and its delete found none to remove, so after adding the names, their
        match keys (also for a name merged away), the arrests and the citations, the rebuild removes the rows of those
        deleted since (round 6).
  - [x] `ProjectionReplayTests` runs on PostgreSQL as well as SQLite (the application's database since the 1.6D
        cutover).
  - [x] **The sync asks the database whose failure it was** (2026-11-29, after #340 turned master red once). It used
        to retry when the failed save named its own row (`DbUpdateException.Entries`). PostgreSQL sends a save as one
        batch and names every row of a batch of more than one command, so a failure of a row the caller staged was
        retried to the last attempt whenever the sync's own row had a change in the same save, and thrown at once
        when it had none. The test of it, run on PostgreSQL from d7864e07, refreshed the row from an in-memory record
        whose timestamps PostgreSQL had stored to the microsecond: nine times in ten that left a change to save (two
        commands), one time in ten none, so it failed about one run in ten. Now an update or delete that matched no
        row is told by the entries EF itself names (exact on every provider), and a key conflict by asking whether
        the row the sync was adding is in the database (`IApplicationDbContext.AddedRowIsInDatabaseAsync`). A staged
        row's failure is thrown at once on every database, and the test's change to the row is a real one.
- [x] **PR B** (migration: one new column per record read model; existing columns untouched):
  - [x] `ContentVersion` on each row, copied with its content by the sync and by the rebuild (which writes names,
        incidents, arrests and citations, not locations or narratives), and carried by the row's
        `ToDto()`. Columns saved separately (`IsSavedSeparately`) do not move it. Agreed with the API track
        (2026-11-27 02:16 UTC), which drops "Record versions from the read models" from the 1.25 list.
  - [x] **A version in an answer is one at which the record and the content shown agreed** (`RecordVersionBehavior`,
        which still reads the records' own versions, one query per type in the answer). Where the row's version is
        the record's, it stands. Where the row is behind, the item gets a version that matches nothing. An item
        with none (a row from before the migration; property items and vehicles) gets the record's. The first cut
        handed out the row's own older version instead; the self-review found that the Blazor arrest, citation and
        name pages compare a fresh read's version with the one their edit began with to learn that nobody else
        saved, and a row behind at that moment would have passed that comparison. A version that matches nothing
        refuses the save and fails every such comparison, on any client.
  - [x] **A row follows every version move** (found while building PR B, 2026-11-29). A record's version also moves
        on saves its projection never heard about: a save that changes only what the record keeps in other tables
        (an incident's charges, an arrest's links and snapshot: the handler's `MarkContentChanged`), and events the
        projection does not subscribe to. With the version read from the row, such a save would leave the row an
        older version than its record, and the next save made from a fresh read would be refused. So with every save
        that gives one of the six record types a new version, `AppDbContext` writes a
        `RecordContentChangedDomainEvent<T>` to the outbox and dispatches it after the save's own events; the record's
        projection syncs on it. It is not raised by the aggregate: an aggregate event would write an audit row for
        every save and be seen by the rules that look at a save's events (`IncidentReviewFreeze`,
        `AuditInterceptor`'s lock-only and concurrency-only checks).
  - [x] The bulk descriptor conversion, which sets names' versions with `ExecuteUpdate` (no projection runs for it),
        changes the rows itself: a row that is current (it carries its name's version) takes the change and the new
        version; a row from before rows stored a version takes the change alone; a row that is behind its name is
        left as it is. The first cut gave every matching row the new version, and review round 2 reproduced a row
        that was behind going out as current.
  - [x] Citations: `CitationDtoMapper` builds from the row's `ToDto`, so a citation answer carries the row's version
        like the others.
  - [x] The sync's re-check compares the content version as well as the event counter (`RecordRevision`). A save that
        moves only the content version raises no event, so the counter alone let an older sync of the same record
        write last and leave the row with a version its record no longer had (and the user's next save refused)
        until the outbox delivered the notice again.
  - [x] The row's `ContentVersion` is a concurrency token (review round 3). A sync saves only the columns that
        differ from the row as it read it. Two syncs of one record, where a value had been changed and changed
        back, could leave the newer sync's version beside the older sync's value: a row at the record's current
        version with older content, the one thing the version must never vouch for. The newer sync's save now
        matches no row, and it runs again on the row as the other left it.
  - Accepted cost: a record's save now syncs its row once more at commit and once more from the outbox (the notice
    after the save's own events, whose handlers have usually just written the same row), and writes one more outbox
    row. The second sync finds nothing to change and writes nothing.
  - [x] Tell the Incidents (web) track: the narrative editor takes its base version from the list, so a lagging list
        row will get 409 `concurrency`, which its screen should word as "someone saved meanwhile". Done on the React
        screens (Incidents web track, 2026-11-29). The narrative editor takes its version from the narrative's own
        read (`GET /narratives/{id}`) and tells a newer save by its text, not its version. A refused save reads the
        narrative again and offers it, or, when the text read back is the one the typing began from or one the
        editor's own save replaced, keeps the typed text and asks for the save again. The name screen tells a newer
        read by the query's count of reads, and the shared title for `concurrency` is "Someone saved this record
        meanwhile" (frontend-conventions, "Versions from lists and lagging copies").
  - One PostgreSQL migration (`AddReadModelContentVersion`): six `uuid NOT NULL DEFAULT` zero columns. Existing rows
    keep the zero until their record's next event (or, for the four types it writes, a rebuild), and meanwhile are
    given the record's version as before.
- [x] **After PR B** (the conductor, 2026-11-27 03:33 UTC; this session, Opus 5.5 `xhigh`):
  - [x] The projections that copied their event write from current state (2026-11-29): the incident–arrest,
        incident–citation and narrative link rows, photos and photo links. Each has a sync beside its handler
        (`IncidentArrestLinkReadModelSync`, `IncidentCitationLinkReadModelSync`, `NarrativeLinkReadModelSync`,
        `MugshotLinkReadModelSync`, `MugshotReadModelSync`) that reads the link or photo as it stands and adds,
        refreshes or removes its row, in the loop the record rows use (`RecordReadModelSync.RunAsync`, now generic
        over what tells one state from the next: a link's event counter, and for a narrative link also whether its
        narrative is deleted). What that fixes, each with a test that failed before:
        - a link's event delivered after its unlink brought the removed link's row back (arrest, citation, photo);
        - an older change of primary photo undid a newer one;
        - the unlink a merge raises for a photo's old owner removed the row the photo has under its new one;
        - a photo's delete delivered after its restore removed its row;
        - a narrative link's event delivered while the narrative was deleted listed it on its owner again;
        - a change of primary photo whose link row was missing returned without writing the row or the owner's
          photo (`MugshotLinkProjectionHandler`'s early return);
        - a slower sync that read a link before its unlink (or a narrative before its delete) left the row behind.
        A link that is gone has no row. A link this context cannot see but that exists is another jurisdiction's, and
        its row is left alone (`LinkPresence`). The rebuild writes link and photo rows with the same `From` mapping;
        it still overwrites the incident link rows with its own, which are the same rows now. After adding them it
        removes the rows of links removed and photos deleted since it read them, as it does for deleted names, arrests
        and citations: a link unlinked between the rebuild's read and its write had its row added back, and no later
        event of that link removed it (found in the code review of this change). The same review found that of two
        links committed at once the slower incident sync left the lower count, a link moving neither of the incident's
        versions: the incident's second look now counts its links again (`IncidentRowRevision`). A name's and an
        arrest's photo had the same gap (two changes of one owner's photo links at once left the older photo on the
        owner's row): their second look reads the photo again (`PhotoOwnerRevision`), and links that tie for an
        owner's photo are told apart by id, so that two reads of the same links pick the same one
        (`MugshotPreviews.PrimaryLink`). These were the two cases "The fix" below says the re-check did not cover.
        The link rows' copy of the incident's number is filled from the incident itself; no list reads it (they take
        the number from the incident's own row).
        Accepted cost: the second look of a name's or an arrest's sync reads its photo again (two queries, one of
        them the owner's photo links) and an incident's counts its links again (two counts), on every event of those
        records, lock steps included. A record whose links keep moving can use up the sync's three attempts; its event
        is then left to the outbox, as for a record that keeps being saved.
        Independent review (one round, nothing to change in the code): a test now pins that a link or photo this
        context cannot see keeps its row, in the sync and in the rebuild (it fails when an unseen link counts as gone,
        and when the rebuild's removal of rows is not limited to its jurisdiction).
  - [x] The state-based projections without the second look have it (2026-11-29): cases, property items, vehicles
        (#313, which the list above left out), involvements and name match keys, each through a sync beside its
        handler (`CaseReadModelSync`, `PropertyItemReadModelSync`, `VehicleReadModelSync`, `InvolvementReadModelSync`,
        `NameMatchKeyReadModelSync`). Each with a test, on both databases, in which the slower of two syncs wrote the
        older state last and stopped.
        - A case's row is made from the case, its incident, its activity, tasks and filings, the arrests linked to its
          incident and the supplements on it, and most of what moves it does not move the case's own event counter.
          Its second look compares everything the row was made from (`CaseRowRevision`: the case's counter, and the
          `CaseIncident` and `CaseProgress` read, which are records compared by value).
        - **A case is read whatever the agency of the user whose save raised the event.** The lookup of an incident's
          case and the case's own read kept the agency filter, so an event raised in another agency's scope (an
          arrest of theirs linked to the incident, a merge) skipped the case in process and left it to the outbox's
          delivery, which has no user. With (c) that delivery goes away. Test.
        - An involvement's row is written whole from the involvement (`InvolvementReadModel.From`/`Refresh`, which the
          rebuild uses too). A move to another name (a merge) used to change one column of the row it found and do
          nothing when the row was missing; it now writes the row. An involvement this context cannot see keeps its
          row (it used to lose it).
        - A name's match keys are a set replaced whole, so their sync runs the loop for a set: a save of the set that
          fails because another sync replaced it first runs again on the set as it is, and the name is read again
          after a save. A name this context cannot see keeps its keys (it used to lose them).
        - The rebuild, after adding the involvements, the property items and the vehicles, removes the rows of those
          unlinked or deleted since it read them, as it does for the other types. It keeps every row a projection
          wrote after the clear: the incident link rows are no longer overwritten (`replacePresent` is gone, and with
          it the test of a link removed during that overwrite; a link removed while the rebuild adds its row is
          covered by the test added with the link rows).
        - A name's keys written by a rename's projection while the rebuild adds its own do not collide with them
          (no surname form in common), so both sets were left, and only the outbox's second delivery of the rename
          put that right. The rebuild now writes again, from the name as it stands, the keys of every name saved
          since it read them (code review, 2026-11-29). Test. It does so as its last step, and runs the sync again
          for a name that was saved during every attempt: a sync that gives up has written keys older than the name,
          which a projection leaves to the outbox's delivery of its event, and the rebuild has no event (independent
          review: the first cut ran it after the keys and could have stopped the rebuild there, with the later types'
          rows cleared; catching and going on would have left those keys). Test. A name that cannot be settled fails
          the rebuild only after every other name has had its turn (in the order of their ids), and when the step
          wrote any name's keys again the rebuild asks for the full duplicate scan once more, stored at once: a scan
          that finished since the first request read the keys just replaced, and wrote over that request (second
          independent review, two nits). Two tests. Only the sync's own "the name keeps moving"
          (`NameMatchKeysUnsettledException`) lets the rebuild go on to the next name: any other failure, such as the
          database out of reach, ends it at once, as before; and a name whose keys were right already (one only
          locked meanwhile) asks for no second scan (self-review of that fix). Two tests.
        - Known and older, not closed here (same self-review): a full-scan request made in the instant a duplicate
          scan is finishing can be written over by that scan's last save, which compares the count of requests
          before it saves (`ScanNameDuplicatesHandler`). The next scan is then not a full one. For the Names track.
        - A case's row was not written again when a merge, an unmerge or a relink moved an arrest's person or a
          filing's defendant (`NameLinkMovedDomainEvent` is the only event of that), though a filing covers the
          arrests of its defendant: the case stayed in or out of "To file" until its next event. The case projection
          handles the move now (code review, 2026-11-29). Test.
        - Independent review (one round, nothing important): two tests added (an involvement of another agency is
          projected from this agency's scope; an involvement or a name this context cannot see keeps its row and its
          keys), each failing when its safeguard is taken out; the latest solvability assessment is picked with a
          tie-break on id, so that the case sync's two reads cannot disagree for two assessments at one instant.
          Accepted cost: a merge that moves N arrests or filings of one incident syncs that case N times in process
          (each sync reads its sources twice); a save cut off by the dispatch's timeout is left to the outbox as
          before.
        - Known and older, not closed here, and not made worse (same review): two inputs to a row change with no
          event at all, so neither delivery ever covered them. Changing which identifier types are state ids
          re-keys no name until a rebuild. Changing an agency's time zone does not write again the cases whose
          arrests have no stored instant yet (rows the time backfill has not reached).
  - [x] Before (c): every handler of a domain event was checked for reads that keep the agency filter (2026-11-29).
        In process an event is handled in the scope of whoever saved; such a read skips another agency's record, and
        relied on the outbox's delivery, which has no user and is jurisdiction-wide.
        - The projections: each goes through a sync that reads its record past the agency filter (incidents, arrests,
          citations, cases and everything a case's row is made from, involvements, property items, vehicles) or a
          type that has none (names, locations, narratives, photos, links). The lock take-over and owning-unit
          handlers call the same syncs. Nothing to change.
        - No save with events runs inside an explicit transaction (the two maintenance paths that open one write with
          set-based updates only), so no handler runs against data that is not committed yet.
        - **The NIBRS report tracker is the one handler whose work depends on the scope.** It works one agency at a
          time through that agency's own filters: the report rows are agency-owned, and the loaders it uses are the
          ones the NIBRS screens use. In a request it cannot do another agency's share, whatever its first reads
          are allowed to see. It is not given a wider read; see the next item.
        - The conductor asked (12:58 UTC) for every handler to be listed as "independent of the scope" (with the
          reason) or "asks for delivery" (with the test), and for any doubt to ask for delivery. The list is
          `DomainEventHandlerScopeTests` (and the PR's body): 18 handler classes independent of the scope, 1 that
          asks (the tracker). The test fails for a handler of a domain event that is not on it, in the application,
          the infrastructure or the host. A separate security review read every handler and sync and came to the
          same list.
        - The jurisdiction, which the audit turned up as well: a handler reads through its scope's jurisdiction
          filter, and one that cannot see its record leaves the row alone without failing. That is right for an
          event of the scope's own jurisdiction, but a notice's outbox row names the record's jurisdiction, which is
          not the saving scope's when work reaches across tenants with the filters off. The processor delivers
          each row in the row's own jurisdiction, so such a notice must stay for it; see the next item.
  - [x] (c) is back (2026-11-29): `AppDbContext.SaveChangesAsync` marks the outbox rows of the events its dispatch
        delivered (`MarkDeliveredAsync`).
        - One statement, on rows nobody has claimed (not processed, no claim, not failed for good), with a new
          `RowVersion`. A row the processor took in the meantime is left to the processor; a claim the processor
          makes with a row as it read it before the mark is refused. The mark never fails the save.
        - Left unprocessed, for the processor: the event the dispatch failed on and every event after it in the save
          (they were not dispatched), every event of a save whose process stopped before the mark, and an event
          delivered in another jurisdiction's scope than its outbox row names (only events delivered in their row's
          jurisdiction are marked; where the scope's tenant cannot be told, none is). Nothing is marked for a save
          inside a transaction its caller opened (code review, 2026-11-29): no save with events is made in one today,
          but such a save has not committed when its handlers run, on connections of their own, and the mark would
          commit with it.
        - **A handler can leave its event to the outbox** (`DomainEventDelivery.LeaveToOutbox()`, a flag the dispatch
          hands down for each event). It is not a failure: the event's other handlers and the events after it run
          and are marked as usual. The NIBRS tracker calls it when an event names a record it cannot place in the
          request's agency (a merge that moves the person of another agency's arrest; a link event that names
          another agency's arrest beside this agency's incident), and the processor's delivery does that agency's
          share, as it always has. No filter is set aside, and no row of one agency is read or written for another.
          (The conductor had allowed the tracker's first reads to look past the agency filter; that alone could not
          have marked the other agency's report, because the reads after them are agency-filtered too.) The
          tracker's first reads now come before its "nothing accepted" check, which in a request sees one agency's
          report rows only: one or two reads by id more for an agency with no accepted report. And since it asks
          before that check, an event that names a record the request cannot place is delivered once more by the
          processor even where no agency has an accepted report (a merge or a link across agencies; an event that
          names a record no longer there at all), to no effect. Both accepted (the NIBRS session's review and the
          independent review named them as nits).
        - Known and older, not closed here (code review, 2026-11-29): a domain event's outbox row is stamped with
          the saving scope's tenant, not its aggregate's own jurisdiction (a notice's row takes the record's own).
          A save that raised events for a record of another jurisdiction than its scope's would be delivered in the
          scope's jurisdiction by the save and by the processor alike, and projected by neither; the mark changes
          nothing there. No production path saves events across tenants. Which jurisdiction an event's outbox row
          and audit row carry is an audit-trail question, for its own change.
        - Seen by the independent review, older and not made worse (the two deliveries always behaved alike, so
          nothing relied on the second): a deleted case keeps its row as it was, because the case's sync reads
          the case through the soft-delete filter; and the tracker handles no event of a name's details, though a
          person's age, sex and race feed the arrestee segments of every agency's reports (only the record's NIBRS
          view, which recomputes, shows that change). For the case-management and NIBRS tracks.
        - Tests. A delivered event is marked and not delivered again; the events before a failed one are marked and
          only the rest is delivered by the processor; an event a handler left is delivered again and the events
          after it are not (`PostCommitCancellationTests`). On both databases (`ProjectionReplayTests`): a delivered
          event is not delivered again (a row left behind on purpose stays behind after the processor's pass); a
          row the processor claimed during the save's delivery is left to it; a claim made with the row as it was
          before the mark is refused; a notice delivered in another jurisdiction's scope stays for the processor,
          which brings the row up to date. A save inside its caller's transaction marks nothing, and the processor
          delivers its events after the commit (`PostCommitCancellationTests`). The tracker (`NibrsReportStatusFlowTests`): both cross-agency cases, each
          proving the other agency's accepted report is marked changed once the processor delivers and that every
          report row is its own agency's; and an event of the request's own agency is tracked in the request and
          not delivered again.
  - [x] The read models' leftover factories and payload mutators are retired (2026-11-29): `Create` on the six
        record rows, the link and photo rows and involvements, and `ApplyDetailsChanged`, `ApplyStatusChange`,
        `IncrementArrestCount` and the rest. No application code called them once every row was written from its
        record, so `From` and `Refresh` are now the only mapping from a record to its row. The query and clean-up
        tests that set a row up without its record use `ReadModelRows` (the application tests' project, linked into
        the integration tests'), which sets the same columns the retired members did; each of those tests keeps its
        inputs and its assertions. `ReadModelAuditTimestampTests` tested a mutator (`ApplyModifiedAudit` falling back
        to the creation time); it now tests the same rule where it lives, in `From` and `Refresh`, for all six record
        types (narratives added).
  - Protection orders (#303, #321) have no read model: they are read from their own tables.

## The defect

A stale read followed by a save overwrote a newer save (the Names track's trace of names.spec "a supervisor takes
over…", 1 run in 30). Three things combine.

1. **Every event is projected twice.** `AppDbContext.SaveChangesAsync` projects each event at commit, and the outbox
   processor delivers every outbox row again later, in `OccurredOnUtc` order: the immediate dispatch never marks a row
   processed. Under load the processor runs minutes behind.
2. **Projections write the event's payload.** `IncidentDetailsUpdated`, `NameDetailsUpdated`, `ArrestDetailsUpdated`,
   `CitationDetailsUpdated` and `LocationDetailsUpdated`, the lifecycle, lock and delete handlers and the link handlers
   copy what the event carried. A late delivery of an older event puts older content back into the row until the
   processor reaches the newer events. `ProjectionReplayTests` shows it for an incident (fails on master).
3. **The version a client is given is the aggregate's, not the row's.** `RecordVersionBehavior` stamps every DTO's
   `version` from the aggregate's `ContentVersion`. Stale content goes out with the current version, the save's check
   against the aggregate passes, and the stale content is written.

Cases, property items and involvements already re-read the aggregate on every event (`CaseProjectionHandler.ProjectAsync`,
`PropertyItemProjectionHandler.RefreshAsync`, `InvolvementProjectionHandler`), so they are order-safe today.

## The fix

**A row is a copy of its record, taken at a known version.**

- (PR B) Each record read model (names, incidents, arrests, citations, locations, narratives) gains `ContentVersion`
  (the aggregate's `ContentVersion` its content was copied with). An additive column; existing rows start empty, and
  the next event or rebuild fills them.
- Every projection handler for the record type calls one `SyncAsync(recordId)`: it reads the aggregate as it stands
  (soft-deleted ones included), and writes the whole row from it through the mapping the rebuild uses, so the two can
  never drift. A deleted record's row is removed or flagged as that type does today.
- **Never left behind by a race** (PR A, no column): `RecordReadModelSync.RunAsync` runs each sync, then reads the
  record's persisted `Version` again; if another save of the record committed after the sync read it, the sync runs
  again and writes the newer state, up to three times. A row another sync added first (two first deliveries of one
  record at once) is detached and refreshed instead of failing the dispatch.
- An event's payload is used only to find the record. Replays, late deliveries, out-of-order deliveries and rebuilds
  all converge on the record's current state.
- **The version travels with its content.** A DTO built from a row carries the row's `ContentVersion`;
  `RecordVersionBehavior` stamps the aggregate's version only where the DTO has none (a row from before this change).
  A row left behind therefore hands out an old version, and a save made from it is refused 409 `concurrency` instead of
  overwriting the newer save.

**The outbox is unchanged** in PR A: every event is delivered again, which the state-based record projections make
harmless. A row a slower, racing sync wrote from older state is corrected at once by the sync's re-check of the
record's `Version`, and again by the redelivery. What it did not cover in PR A: a row that also depends on other
records (an incident's arrest and citation counts, a name's or an arrest's photo) changing in a race without the
record's own `Version` moving; the next event of that record or a rebuild corrected it. Since 2026-11-29 the sync's
second look reads those too (`IncidentRowRevision`, `PhotoOwnerRevision`).

## Tests

- `ProjectionReplayTests`, one case per record type: save, save again, deliver the first save's event again through the
  outbox processor; the row equals the aggregate, and its `ContentVersion` is the aggregate's.
- Out of order: deliver a delete before a restore, and a lock acquired after its release; the row matches the record.
- The race: two syncs of one record where the one with older state writes last; the row keeps the newer state.
- API: a name read from a row left behind, then saved with that version, is refused 409 (`concurrency`).

## Data already written

The demo resets nightly. A hit is a permanent lost update on one record: its newer save overwritten by a save made from
a stale read. A projection regression on its own heals at the outbox's next delivery of the record's latest event.
