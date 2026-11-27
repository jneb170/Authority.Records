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
  - [x] (c) An event the immediate dispatch delivered has its outbox row marked processed, so the processor delivers
        only what the immediate dispatch could not (`AppDbContext.MarkDeliveredAsync`).
  - [x] `ProjectionReplayTests` for each type: a content replay, a delete after the restore, a lock taken after the
        release, the link count, and the rebuild. `PostCommitCancellationTests` covers (c).
- [ ] **PR B** (migration: one new column per record read model; existing columns untouched):
  - `ContentVersion` on each row, copied with its content by the sync and by the rebuild. `RecordVersionBehavior`
    stamps the row's version, and the aggregate's only where the row has `Guid.Empty` (a row from before the
    migration). Columns saved separately (`IsSavedSeparately`) do not move it. Agreed with the API track
    (2026-11-27 02:16 UTC), which drops "Record versions from the read models" from the 1.25 list.
  - `SourceVersion` with a concurrency check, so of two syncs racing on one record the older state never wins.
  - Check citations: #296 and `CitationDtoMapper` are not stamped today.
  - Tell the Incidents (web) track: the narrative editor takes its base version from the list, so a lagging list row
    will get 409 `concurrency`, which its screen should word as "someone saved meanwhile".
  - The Persistence track has been told the migration is coming.
- [ ] **Later:** the link read models (incident–arrest, incident–citation, narrative links, mugshot links) still copy
      their event. A link event delivered after its unlink can bring a stale link row back; the incident's counts stay
      right. Protection orders (#303, #321) have no read model: they are read from their own tables.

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

- Each record read model (names, incidents, arrests, citations, locations, narratives) gains `SourceVersion` (the
  aggregate's persisted `Version` the row was copied at) and `ContentVersion` (the aggregate's `ContentVersion` at the
  same moment). Additive columns; existing rows start at 0 and empty, and the next event or rebuild fills them.
- Every projection handler for the record type calls one `SyncAsync(recordId)`: it reads the aggregate as it stands
  (soft-deleted ones included), and writes the whole row from it through the mapping the rebuild uses, so the two can
  never drift. A deleted record's row is removed or flagged as that type does today.
- **Never backwards:** the write happens only if the aggregate's `Version` is at least the row's `SourceVersion`, and
  `SourceVersion` is a concurrency token, so of two projections racing on one record the one holding older state loses
  its update and drops it.
- An event's payload is used only to find the record. Replays, late deliveries, out-of-order deliveries and rebuilds
  all converge on the record's current state.
- **The version travels with its content.** A DTO built from a row carries the row's `ContentVersion`;
  `RecordVersionBehavior` stamps the aggregate's version only where the DTO has none (a row from before this change).
  A row left behind therefore hands out an old version, and a save made from it is refused 409 `concurrency` instead of
  overwriting the newer save.

**The outbox is unchanged:** at-least-once, every event delivered again. With order-safe projections that redelivery is
harmless and keeps healing rows.

## Tests

- `ProjectionReplayTests`, one case per record type: save, save again, deliver the first save's event again through the
  outbox processor; the row equals the aggregate, and its `ContentVersion` is the aggregate's.
- Out of order: deliver a delete before a restore, and a lock acquired after its release; the row matches the record.
- The race: two syncs of one record where the one with older state writes last; the row keeps the newer state.
- API: a name read from a row left behind, then saved with that version, is refused 409 (`concurrency`).

## Data already written

The demo resets nightly. A hit is a permanent lost update on one record: its newer save overwritten by a save made from
a stale read. A projection regression on its own heals at the outbox's next delivery of the record's latest event.
