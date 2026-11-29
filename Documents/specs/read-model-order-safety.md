# Read models that follow the record, not the event

A defect fix assigned by the conductor on 2026-11-27 (01:47 UTC), after #322. Opus 5.5 `xhigh`: it touches existing
data and every record read model.

## Progress

The conductor's split (2026-11-27 01:50 UTC): PR A changes no model; PR B carries the migration.

- [ ] **PR A** (no migration):
  - [x] (a) Rows written from the record, for names, incidents, arrests, citations, locations and narratives. Every
        projection handler of a record type calls its one `XReadModelSync.SyncAsync`, which writes the whole row
        through `XReadModel.From`/`Refresh`, the mapping `RebuildReadModelsHandler` uses too. The incident's counts
        come from its link rows, and a name's and an arrest's photo from its mugshot links. Cases, property items,
        involvements and the vehicle index (#313) already worked this way.
  - [ ] (c) Marking a delivered event processed was built and then taken out of PR A (independent review of #340):
        the projections that still copy their event (incident–arrest, incident–citation and narrative link rows,
        mugshots and mugshot links) and the state-based ones without the re-check (cases, property items,
        involvements, name match keys) rely on the processor's ordered second delivery to heal. With (c), a link event
        that failed and is delivered after its unlink would add a stale link row for good. (c) returns once they are
        all state-based through `RecordReadModelSync.RunAsync`. Until then the processor's lag is bounded by its
        throughput (about 40 messages a second on SQLite; about 150 s after a fresh demo seed) and, with (a), costs
        writes but no longer regresses a record row.
  - [x] `ProjectionReplayTests` for each type: a content replay, a delete after the restore, a lock taken after the
        release, the link count, and the rebuild. Also the race, both of the sync's retry paths, a name's and an
        arrest's photo, and a record event delivered during a rebuild.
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
- [ ] **PR B** (migration: one new column per record read model; existing columns untouched):
  - [x] `ContentVersion` on each row, copied with its content by the sync and by the rebuild, and carried by the row's
        `ToDto()`. `RecordVersionBehavior` gives the aggregate's version only to an answer that carries none (a row
        from before the migration; property items and vehicles, whose read models have no column). Columns saved
        separately (`IsSavedSeparately`) do not move it. Agreed with the API track (2026-11-27 02:16 UTC), which drops
        "Record versions from the read models" from the 1.25 list.
  - [x] **A row follows every version move** (found while building PR B, 2026-11-29). A record's version also moves
        on saves its projection never heard about: a save that changes only what the record keeps in other tables
        (an incident's charges, an arrest's links and snapshot: the handler's `MarkContentChanged`), and events the
        projection does not subscribe to. With the version read from the row, such a save would leave the row an
        older version than its record, and the next save made from a fresh read would be refused. So with every save
        that gives one of the six record types a new version, `AppDbContext` writes a
        `RecordContentChangedDomainEvent<T>` to the outbox and dispatches it after the save's own events; the record's
        projection syncs on it. It is not raised by the aggregate: an aggregate event would write an audit row for
        every save and be seen by the rules that look at a save's events (`IncidentReviewFreeze`,
        `AuditInterceptor`'s lock-only and concurrency-only checks). The bulk descriptor conversion, which sets
        names' versions with `ExecuteUpdate`, sets their rows' too.
  - [x] Citations: `CitationDtoMapper` builds from the row's `ToDto`, so a citation answer carries the row's version
        like the others.
  - Known and narrow: the sync's re-check reads the record's `Version` (one more for every event), and a save that
    moves only the content version raises no event. If such a save's sync and an older sync of the same record
    race, the older one can write last and leave the row with the older content and the older version, until the
    outbox delivers the notice again (seconds). A save made from that row is refused, never written over the newer
    one. Closing it means re-checking `ContentVersion` too; it is with the re-check work after PR B.
  - [ ] Tell the Incidents (web) track: the narrative editor takes its base version from the list, so a lagging list
        row will get 409 `concurrency`, which its screen should word as "someone saved meanwhile".
  - One PostgreSQL migration (`AddReadModelContentVersion`): six `uuid NOT NULL DEFAULT` zero columns. Existing rows
    keep the zero until their record's next event or a rebuild, and meanwhile are given the record's version as
    before.
- [ ] **After PR B** (the conductor, 2026-11-27 03:33 UTC; this session, Opus 5.5 `xhigh`):
  - Convert the projections that still copy their event to write from current state: the incident–arrest,
    incident–citation and narrative link rows, mugshots and mugshot links. A link event delivered after its unlink can
    bring a stale link row back until then, though the incident's counts stay right.
  - Give the state-based ones without it the `Version` re-check: cases, property items, involvements and name match
    keys.
  - Bring (c) back, with a test that a delivered event is not delivered again and a failed one is.
  - Retire the read models' payload mutators (`ApplyDetailsChanged`, `ApplyStatusChange`, `IncrementArrestCount`
    and the rest). They now only set up rows in query tests.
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
record's `Version`, and again by the redelivery. What it does not cover: a row that also depends on other
records (an incident's arrest and citation counts, a name's or an arrest's photo) changing in a race without the
record's own `Version` moving; the next event of that record or a rebuild corrects it.

## Tests

- `ProjectionReplayTests`, one case per record type: save, save again, deliver the first save's event again through the
  outbox processor; the row equals the aggregate, and its `ContentVersion` is the aggregate's.
- Out of order: deliver a delete before a restore, and a lock acquired after its release; the row matches the record.
- The race: two syncs of one record where the one with older state writes last; the row keeps the newer state.
- API: a name read from a row left behind, then saved with that version, is refused 409 (`concurrency`).

## Data already written

The demo resets nightly. A hit is a permanent lost update on one record: its newer save overwritten by a save made from
a stale read. A projection regression on its own heals at the outbox's next delivery of the record's latest event.
