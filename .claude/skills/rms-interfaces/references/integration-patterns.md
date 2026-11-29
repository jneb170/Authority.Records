# Integration patterns

How to build interfaces for an RMS so that they are reliable, auditable and safe. The
patterns are general; the notes on this codebase assume the layering described in
`CLAUDE.md` and `ARCHITECTURE.md` (check them before starting).

## Contents

- [Shape of an interface](#shape-of-an-interface)
- [Outbound: from a record change to a delivered message](#outbound-from-a-record-change-to-a-delivered-message)
- [Inbound: from a message to a record](#inbound-from-a-message-to-a-record)
- [Identity matching](#identity-matching)
- [Code mapping](#code-mapping)
- [Batch submissions and response loops](#batch-submissions-and-response-loops)
- [Query and response](#query-and-response)
- [Reconciliation](#reconciliation)
- [Failure handling and operations](#failure-handling-and-operations)
- [Security and privacy](#security-and-privacy)
- [Multi-agency configuration](#multi-agency-configuration)
- [Removal and correction across systems](#removal-and-correction-across-systems)
- [Testing and certification](#testing-and-certification)
- [Anti-patterns](#anti-patterns)

## Shape of an interface

Every interface has the same parts. Name them explicitly in the design.

| Part | Question it answers |
|---|---|
| Port | What does the application ask for, in its own terms? (`SubmitCrashReport`, `QueryPerson`, `ReceiveCadIncident`) |
| Adapter | How is that expressed for this particular outside system and version? |
| Mapping | How do our fields and codes translate, in each direction? |
| Trigger | What starts an exchange: a domain event, a schedule, a user action, an inbound call? |
| Message store | Where is each message kept, with its status and the response? |
| Identity rule | How are incoming people, vehicles, places and events matched to existing records? |
| Ownership rule | For each field, which system wins? |
| Error path | Where does a failed message go, who sees it, and how is it retried or resolved? |
| Reconciliation | How do we prove the two systems agree? |
| Configuration | Per agency: endpoint, credentials, mappings, schedule, on or off |

Put the port in the application layer and the adapter, mapping and transport in
infrastructure, the same split this project uses for `IGoogleMapsPlacesClient` and
`IMugshotStorageService`. Supply an in-memory fake for tests and for the demo
environment, which must never call a real outside system.

## Outbound: from a record change to a delivered message

1. An aggregate changes and raises a domain event. `AppDbContext.SaveChangesAsync`
   writes the event to the outbox in the same transaction as the change.
2. The save dispatches the event to its handlers in process, in the scope of whoever
   saved (a signed-in user's queries see that user's agency only), and marks it
   delivered. The outbox processor, which has no user and sees the whole jurisdiction,
   delivers only what the save did not finish: an event whose dispatch failed, or one a
   handler left to it with `DomainEventDelivery.LeaveToOutbox()`. An event can still
   arrive twice, so handlers must be idempotent, and a new handler is listed in
   `DomainEventHandlerScopeTests` as doing the same work in either scope or as leaving
   the event to the outbox (ARCHITECTURE.md, "Outbox + Synchronous Dual Dispatch").
3. An interface handler decides whether the event matters to its system (is this
   incident type shared? is this agency configured for the interface?) and, if so,
   records an **interface message**: destination, record identifier, record version,
   message kind (create, update, delete) and status "pending".
4. A sender for that interface picks up pending messages, builds the payload from the
   **current** state of the record or its read model, sends it, and stores the response
   and the new status.

Points that make this work:

- **Send state, not deltas,** wherever the other system accepts a full replacement.
  Building the payload at send time from current state makes retries and re-sends
  trivially correct, and collapses ten rapid edits into one message.
- **Debounce.** An officer saving a report page by page produces many events. Wait for
  a quiet period or for a lifecycle transition (submitted, approved) before sending.
  Most outside systems should only ever see approved reports.
- **Order per record.** Messages about one record must be delivered in order, or carry
  a version number the receiver can use to ignore stale ones. Messages about different
  records can go in parallel.
- **Idempotency.** Give each message a stable key (agency, record identifier, record
  version, message kind). If the receiver supports idempotency keys, send it. If not,
  design so that sending twice is harmless, or query before sending.
- **Never inside the user's transaction.** A save must not wait on, or fail because
  of, an outside system.
- **Read-model rebuilds and event replay must not re-send.** Sending is driven by
  interface message rows, not by the mere dispatch of an event. A replayed event finds
  its message row already there.

This project's outbox (`Shared.Infrastructure/Outbox`) already has retry counts,
next-retry scheduling, permanent failure marking and a dead-letter store. An interface
handler that only records the intent to send should almost never fail; the retry
policy that matters is the sender's.

## Inbound: from a message to a record

1. An authenticated entry point (an API endpoint, a file watcher or a poller) receives
   the message and stores it raw before doing anything else, with a received timestamp
   and source.
2. The agency is resolved from the credential or configuration, never from the message
   content alone.
3. The message is checked for duplicates (source system identifier plus version or
   hash) and for structure.
4. The adapter translates it into the same commands the UI sends, and they run through
   MediatR with the same validators and aggregate rules. Inbound data does not get a
   back door around validation, locking or audit.
5. Master-index references are resolved by the identity rules below.
6. The outcome is recorded against the stored message: applied, applied with warnings,
   held for review, rejected with reasons.

Points that make this work:

- **The acting user is the interface.** Create a service identity per interface so
  that audit entries say "CAD interface" rather than a person's name. Give it only the
  permissions that interface needs.
- **Locks.** If a user holds the lock on the target record, hold the inbound change in
  a queue and apply it when the lock clears, or apply it to interface-owned fields
  only. Never discard it and never overwrite the user's unsaved work.
- **Partial validity.** A CAD incident with an ungeocodable address should still
  create the draft, with the address flagged, instead of being rejected whole.
- **Draft, not final.** Inbound operational data creates or updates drafts for a
  person to complete, except where the source is authoritative for a finished legal
  record, such as an issued electronic citation.
- **Late and out of order.** Field devices sync hours later. Use the event time from
  the source for the record and the receive time for the audit trail.
- **Size and abuse limits.** Inbound endpoints are attack surface. Authenticate,
  authorize per agency, limit sizes and rates, and validate before parsing deeply.

## Identity matching

The same rules as manual entry, applied automatically. See
`rms-data-entry/references/master-indices.md` for the matching signals.

| Confidence | Example evidence | Action |
|---|---|---|
| Certain | A source identifier already linked to a master record; a state ID or FBI number confirmed by fingerprints | Link automatically |
| Strong | Licence number and state plus matching date of birth; VIN; plate, state and matching VIN fragment | Link automatically and log the basis |
| Possible | Name and date of birth; name, approximate age and address | Create a provisional link or a new record flagged as a potential duplicate, and put it in a review queue |
| None | No candidates | Create a new record marked with its source |

Rules:

- Keep a cross-reference table of (source system, source identifier, master record).
  Once a source's person 4411 has been matched to a master name, later messages about
  4411 link immediately.
- Never overwrite master data with interface data silently. Record the incoming values
  as a snapshot on the event (as arrests and citations already do in this project) and
  propose updates to the master record.
- An interface should never merge master records. It can propose.
- Source systems recycle and mistype identifiers. An identifier match with a
  contradictory date of birth is a conflict for review, not a certain match.

## Code mapping

- One mapping table per code list per interface per direction: our value, their value,
  effective dates.
- The mapping is data, owned by an administrator, not a `switch` statement.
- An unmapped value blocks that message with a clear error and appears on an
  "unmapped codes" report. It does not default.
- Where their list is coarser than ours, many of ours map to one of theirs. Where
  theirs is finer, the mapping needs more input or the field must be captured at their
  granularity.
- Store standard codes (NCIC, NIBRS, state statute codes) natively where one exists,
  so most mappings are the identity.
- Version mappings with the outside specification. When the state publishes a new
  code table, both versions exist for a while.

## Batch submissions and response loops

For NIBRS, crash, racial profiling and similar periodic reporting:

1. **Select** the records due: new, changed since last accepted, or previously
   rejected and since corrected.
2. **Validate locally** with the receiver's rules and hold back records that fail,
   listing why.
3. **Build** the file from a submission model, and record a batch with its contents
   (which record at which version), a hash and the file itself.
4. **Submit** and record the receipt.
5. **Load the response.** Match each error or warning to its record and show it on
   that record, with the receiver's error number.
6. **Update per-record state**: accepted at version N, or rejected with errors.
7. **Repeat** for corrections.

Keep batches immutable. A resubmission is a new batch. Being able to answer "what did
we report for March, and what did the state say" is a routine audit question.

## Query and response

For message-switch queries and similar lookups:

- A query is an auditable act: who, when, why (a purpose code or case number), what
  was asked.
- Responses may be several messages arriving over seconds or minutes, correlated by an
  identifier. Show them as they arrive and show which sources have not answered.
- Display is the default; storage is a deliberate, permissioned action.
- Time out visibly. "No response" is not "no record".
- Do not chain automatic queries from other automation without a responsible user and
  purpose. State rules generally require a person and a reason behind each inquiry.

## Reconciliation

Messages get lost and systems drift. For every interface define a periodic comparison:

- Counts by day and type on both sides.
- A full list comparison where the stakes are high: active warrants against the
  court's list and the state's file, stolen vehicles against NCIC entries, bookings
  against the jail roster.
- A report of records that should have been sent and were not, and records the other
  side has that we do not.
- A way to re-send a record or a date range on demand.

## Failure handling and operations

| Failure | Handling |
|---|---|
| Transient (timeout, 5xx, connection refused) | Retry with exponential backoff and jitter. Cap attempts. Do not retry in a tight loop |
| Permanent (validation error, unknown code, 4xx) | Do not retry. Park the message with the reason and route it to a person |
| Poison message | Isolate it so that it does not block the queue behind it, except where strict per-record order requires holding later messages for the same record |
| Receiver down for hours | Queue grows. Alert on the age of the oldest message, not only on errors |
| Our deployment or restart | Sender resumes from stored state. In-flight messages are re-sent and idempotency makes that safe |
| Duplicate inbound | Detect and acknowledge without reapplying |

Give agency administrators an interface status page: each interface with last success,
queue depth, failures awaiting action, and controls to retry, edit a mapping and
re-send, or dismiss with a reason. Log each exchange with a correlation identifier and
without payload content that is personal or criminal justice information.

## Security and privacy

- Classify the data each interface carries. If it includes criminal justice
  information, the transport, the endpoints, the stores (including queues, dead-letter
  stores, logs and backups) and the people with access all fall under the CJIS Security
  Policy. See `ncic-cjis`.
- Encrypt in transit always. Authenticate both ends. Prefer mutual TLS or signed
  requests for system-to-system links.
- Store credentials encrypted, per agency, and rotate them. Nothing in source control
  or in tracked configuration files.
- Send the minimum. An interface to a court does not need the victim's medical details
  because the report has them.
- Do not put personal identifiers in URLs, queue names, log lines or error messages.
- Domain events that travel through the outbox are persisted as JSON. Keep sensitive
  values such as social security numbers out of event payloads; carry identifiers and
  load the data when needed.
- An interface to a vendor's cloud is a disclosure to that vendor. It needs a contract
  and, for criminal justice information, the CJIS Security Addendum and personnel
  screening.
- Apply release rules. Juvenile, sealed, restricted and pseudonym-protected data must
  be filtered or transformed per destination, by the same rule engine that governs
  public release (see `modern-policing-practices`).

## Multi-agency configuration

- Interface definitions are code; interface instances are configuration per agency:
  enabled or not, endpoint, credentials, mappings, schedule, sharing rules.
- Background senders and receivers have no user session. Resolve the agency
  explicitly for each unit of work and set the tenant context before touching the
  database, so that global query filters apply correctly.
- Never batch records from two agencies into one outbound message unless the receiver
  is a hub designed for it and each record carries its ORI.
- A shared jurisdiction (several agencies in one county) may share a CAD and a jail.
  The interface must route each inbound record to the right agency by ORI or agency
  code, and reject what it cannot route.

## Removal and correction across systems

- When a record is corrected after it was sent, send the correction. Interfaces that
  only ever send "new" guarantee divergence.
- When a record is sealed, restricted or expunged, each destination that received it
  needs a delete or an update, or a documented manual notice where the destination has
  no such message. Keep a ledger of which destinations received each record so this
  list can be produced.
- Inbound deletes are handled as soft deletes or status changes with the source noted,
  unless the source is authoritative for a legal removal.

## Testing and certification

- Unit-test mappings and serializers with fixtures taken from the receiver's
  specification and from recorded real exchanges with personal data replaced.
- Validate outbound XML against the published schemas in tests.
- Contract-test the adapter against the receiver's test environment in a scheduled
  job, since outside systems change without notice.
- Build a simulator for each important outside system: one that answers queries with
  canned responses, accepts submissions and returns realistic errors. The demo
  environment and integration tests use the simulator.
- Test time: daylight-saving boundaries, month and year ends for periodic reports, and
  an agency time zone different from the server's.
- Test volume: a month of incidents in one batch, a burst of CAD events at shift
  change.
- Test failure: each row of the failure table above.
- Plan certification early. State switch, UCR, crash and fingerprint interfaces all
  require the state's sign-off, sometimes per agency, and the calendar is theirs.

## Anti-patterns

- Writing to another vendor's database, or letting them write to ours.
- Calling an outside service synchronously during a save.
- A nightly job that re-sends everything because nobody tracked what changed.
- Auto-creating a new master name for every inbound person.
- Mapping unknown codes to "other".
- One shared credential for all agencies.
- Storing query responses containing criminal history in a general notes field.
- Building against a standard's schema without the receiver's actual interface
  document.
- Treating a successful HTTP response as proof that the record was accepted.
- An interface with no screen to see what failed.
