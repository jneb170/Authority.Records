using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.ReadModels;

public sealed class AuditLogReadModel
{
    public Guid Id { get; private set; }
    public Guid EventId { get; private set; }
    public string EventType { get; private set; } = string.Empty;
    public string Severity { get; private set; } = string.Empty;
    public DateTime OccurredOnUtc { get; private set; }
    public Guid? JurisdictionId { get; private set; }

    /// <summary>
    /// The agency whose audit trail this row belongs to: the owning agency of an incident,
    /// arrest or citation, otherwise the acting user's agency. Null for jurisdiction-wide rows
    /// — activity on the shared master index (names, locations) and system work — which every
    /// agency admin in the jurisdiction can see (issue #118).
    /// </summary>
    public Guid? AgencyId { get; private set; }
    public Guid AggregateId { get; private set; }
    public long AggregateVersion { get; private set; }
    public string RecordType { get; private set; } = string.Empty;
    public string ActionType { get; private set; } = string.Empty;
    public Guid? UserId { get; private set; }

    /// <summary>
    /// The actor's display name at the time the row was written, so the log still names the
    /// user after the account is renamed or deleted (issue #119). Null for system actions and
    /// for rows written before this column existed.
    /// </summary>
    public string? UserDisplayName { get; private set; }

    public string Message { get; private set; } = string.Empty;
    public string Payload { get; private set; } = string.Empty;

    // Roadmap 1.4 (Documents/specs/1.4-complete-audit.md): access rows beside the change rows.

    /// <summary>
    /// <c>Change</c> for a row written from a domain event; an access kind (<c>View</c>, <c>Search</c>, ...),
    /// <c>Authentication</c> or <c>Account</c> otherwise. Rows written before 1.4 are <c>Change</c>.
    /// </summary>
    public string Category { get; private set; } = AuditCategories.Change;

    /// <summary>How the attempt ended: <c>Succeeded</c>, <c>Denied</c>, <c>Rejected</c>, <c>NotFound</c>, ... (CJIS AU-3).</summary>
    public string Outcome { get; private set; } = AuditOutcomes.Succeeded;

    /// <summary><c>Web</c>, <c>Api</c> or <c>System</c>.</summary>
    public string Source { get; private set; } = AuditSources.System;

    /// <summary>The client's IP address (CJIS AU-3(1)). Null for system work and rows written before 1.4.</summary>
    public string? ClientAddress { get; private set; }

    /// <summary>The session's <c>sid</c> claim, joining a sign-in to what followed it.</summary>
    public string? SessionId { get; private set; }

    /// <summary>One per outermost request: links an access row to the change rows its save wrote.</summary>
    public Guid? CorrelationId { get; private set; }

    /// <summary>The MediatR request's type name, for an access row.</summary>
    public string? RequestName { get; private set; }

    public int? DurationMs { get; private set; }

    /// <summary>The size of the file a print or export returned.</summary>
    public long? ResponseBytes { get; private set; }

    /// <summary>The subject's record number when the request named it by number; <see cref="AggregateId"/> holds an id.</summary>
    public long? RecordNumber { get; private set; }

    /// <summary>How many records a search or list returned, or an export contained.</summary>
    public int? SubjectCount { get; private set; }

    /// <summary>
    /// The restrictable record (an incident, arrest, citation or field contact) the row is about, stamped when the row is written (roadmap
    /// 1.3, PR 4c): the row's subject, the owner its payload names, or the record a part it is about (a case, a filing, a
    /// narrative, a person or item on a report, a photo) was on then. One record: a search or export that names several
    /// is stamped with its first, as the row itself names it. Null for a row about no such record. The audit viewers
    /// withhold the row's text from a reader who may not see that record, whatever its restrictions are when it is read, so
    /// the row is withheld even after the part that led to it is unlinked or moved. Never changed once written,
    /// but emptied when the record itself is gone (roadmap 1.20 PR 9).
    /// </summary>
    public Guid? RestrictedRecordId { get; private set; }

    /// <summary>Stamps the record the row is about, once; a row already stamped keeps its record.</summary>
    public void StampRestrictedRecord(Guid recordId)
    {
        if (RestrictedRecordId is null && recordId != Guid.Empty)
            RestrictedRecordId = recordId;
    }

    /// <summary>
    /// Marks the row of a list or an export with each record of <paramref name="sealedRecords"/> that a court had sealed when it was read
    /// (roadmap 1.20; 3.3 D25), as a line after the records it lists (<see cref="AuditSubjects.SealedRecord"/>). The audit viewer shows it as a
    /// sealed record's row for as long as one of them is sealed. A row from before the seal has no such line and stays as it was: what it says
    /// was on everybody's list then. Only before the save: the lines are part of the content the row's MAC covers.
    /// </summary>
    /// <returns>The lines that are saved with the row. None where the writer inserts the list itself (<see cref="ListedSubjects"/>).</returns>
    public IReadOnlyList<AuditEntrySubjectReadModel> MarkSealed(IEnumerable<Guid> sealedRecords)
    {
        var listed = ListedSubjects;
        // From 1 on a row of one record, which has no list and is the first of one.
        var next = listed.Count == 0 ? 1 : listed[^1].Ordinal + 1;
        var marks = sealedRecords.Distinct()
            .Select((id, i) => AuditEntrySubjectReadModel.Create(Id, next + i, AuditSubject.ById(AuditSubjects.SealedRecord, id))).ToList();
        if (_insertedSeparately.Count > 0)
        {
            _insertedSeparately = [.. _insertedSeparately, .. marks];
            return [];
        }
        _subjects.AddRange(marks);
        return marks;
    }

    // Roadmap 1.4 PR 5 (Documents/specs/1.4-complete-audit.md, "Integrity"): tamper evidence. Every column below is
    // written by the persistence layer only: the row MAC when the row is saved, the chain when the sealer reaches it.

    /// <summary>
    /// SHA-256, as lower-case hex, over the row's content (its record, message, payload and listed subjects) in the
    /// canonical form, so the content can later be replaced by a tombstone (1.20) while the chain stays valid.
    /// </summary>
    public string? ContentDigest { get; private set; }

    /// <summary>
    /// HMAC-SHA256 with the installation's integrity key, as lower-case hex, over every other column and
    /// <see cref="ContentDigest"/>: computed when the row is saved, so a row changed before it is sealed is found.
    /// Null on a row written before integrity began, and on one written by anything but this application.
    /// </summary>
    public string? RowMac { get; private set; }

    /// <summary>The integrity key that computed <see cref="RowMac"/>, so a rotated key's rows still verify.</summary>
    public Guid? RowMacKeyId { get; private set; }

    /// <summary>
    /// The hash chain the sealer put the row in (D8): <c>records:{jurisdiction}</c> for change, account and integrity
    /// rows, <c>access:{jurisdiction}:{agency}</c> for an agency's access and sign-in rows, <c>access:system</c> otherwise.
    /// </summary>
    public string? ChainId { get; private set; }

    /// <summary>The row's place in its chain, from 1, contiguous. Null until the row is sealed.</summary>
    public long? ChainSequence { get; private set; }

    /// <summary>The <see cref="Hash"/> of the row before it in the chain; null for the first.</summary>
    public string? PreviousHash { get; private set; }

    /// <summary>
    /// HMAC over the chain, the sequence, <see cref="PreviousHash"/>, <see cref="RowMac"/>, <see cref="RowMacKeyId"/>,
    /// <see cref="SealFlag"/> and <see cref="HashKeyId"/>.
    /// </summary>
    public string? Hash { get; private set; }

    /// <summary>The integrity key that computed <see cref="Hash"/>.</summary>
    public Guid? HashKeyId { get; private set; }

    /// <summary>
    /// Null for a row whose MAC checked out when it was sealed. Otherwise why not (<c>AuditSealFlags</c>): written before
    /// integrity began, found without a valid MAC (an unauthenticated insert), or MAC'd with a key that cannot be read.
    /// </summary>
    public string? SealFlag { get; private set; }

    private IReadOnlyList<AuditEntrySubjectReadModel> _insertedSeparately = [];

    /// <summary>
    /// The listed subjects in order, whether they are saved with the row (<see cref="Subjects"/>) or inserted by the
    /// writer itself: what the content digest covers. Not mapped.
    /// </summary>
    public IReadOnlyList<AuditEntrySubjectReadModel> ListedSubjects =>
        _subjects.Count > 0 ? _subjects.OrderBy(s => s.Ordinal).ToList() : _insertedSeparately;

    /// <summary>
    /// The write-time MAC (roadmap 1.4 PR 5), set once, by the persistence layer, when the row is first saved. The time is
    /// cut to the millisecond first (AU-8), so every provider stores exactly what the MAC covers.
    /// </summary>
    public void Protect(Func<AuditLogReadModel, (string ContentDigest, string RowMac, Guid KeyId)> mac)
    {
        if (RowMac is not null)
            return;
        OccurredOnUtc = new DateTime(OccurredOnUtc.Ticks - OccurredOnUtc.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
        (ContentDigest, RowMac, RowMacKeyId) = mac(this);
    }

    /// <summary>
    /// Puts the tombstone in place of <paramref name="parts"/> of the content (roadmap 1.20 PR 9). <see cref="ContentDigest"/> and
    /// <see cref="RowMac"/> stay those of what was written, which is what an integrity row that backs the replacement leads back to. Only
    /// what the digest is to be made of: the row in the database is changed by <see cref="IAuditTombstones"/> and nothing else.
    /// </summary>
    public void Empty(AuditContentParts parts)
    {
        if (parts.HasFlag(AuditContentParts.Message))
            Message = AuditTombstone.Message;
        if (parts.HasFlag(AuditContentParts.Payload))
            Payload = AuditTombstone.Payload;
        if (parts.HasFlag(AuditContentParts.Record))
            (AggregateId, RecordNumber) = (Guid.Empty, null);
        if (parts.HasFlag(AuditContentParts.RestrictedRecord))
            RestrictedRecordId = null;
    }

    /// <summary>An access row's first subject when it is an incident, arrest, citation or field contact named by id; null otherwise.</summary>
    private static Guid? RestrictableSubject(string recordType, Guid aggregateId) =>
        aggregateId != Guid.Empty && RestrictableRecordTypes.All.Contains(recordType) ? aggregateId : null;

    private readonly List<AuditEntrySubjectReadModel> _subjects = [];

    /// <summary>
    /// The records a search returned or an export contained, or every record of a request about several. The first is
    /// also on the row (<see cref="RecordType"/>, <see cref="AggregateId"/>, <see cref="RecordNumber"/>), so "rows about
    /// record X" (2.3) is the row's subject or one of these.
    /// </summary>
    public IReadOnlyCollection<AuditEntrySubjectReadModel> Subjects => _subjects;

    private AuditLogReadModel() { }

    /// <summary>An access row (roadmap 1.4): what <see cref="IAuditWriter"/> writes for an audited attempt.</summary>
    public static AuditLogReadModel CreateAccess(AuditAccessEntry entry, string? userDisplayName) =>
        CreateAccess(entry, userDisplayName, includeSubjects: true);

    /// <param name="includeSubjects">
    /// False when the writer inserts the listed subjects itself, set-based (<c>AppDbContextAuditWriter</c>): a search or
    /// export can name tens of thousands of records, which one tracked entity each would take seconds to save.
    /// </param>
    public static AuditLogReadModel CreateAccess(AuditAccessEntry entry, string? userDisplayName, bool includeSubjects)
    {
        var first = entry.Subjects.Count > 0 ? entry.Subjects[0] : (AuditSubject?)null;
        var row = new AuditLogReadModel
        {
            Id = entry.Id,
            EventId = entry.Id,
            EventType = Truncate(entry.EventType, 256),
            Severity = entry.Severity,
            OccurredOnUtc = entry.OccurredOnUtc,
            JurisdictionId = entry.JurisdictionId,
            AgencyId = entry.AgencyId,
            AggregateId = first?.RecordId ?? Guid.Empty,
            AggregateVersion = 0,
            RecordType = Truncate(first?.RecordType ?? string.Empty, 64),
            RecordNumber = first?.RecordNumber,
            ActionType = Truncate(entry.ActionType, 64),
            UserId = entry.UserId,
            UserDisplayName = userDisplayName is null ? null : Truncate(userDisplayName, 256),
            Message = Truncate(entry.Message, 512),
            Payload = entry.Payload,
            Category = Truncate(entry.Category, 32),
            Outcome = entry.Outcome,
            Source = entry.Source,
            ClientAddress = entry.ClientAddress is null ? null : Truncate(entry.ClientAddress, 64),
            SessionId = entry.SessionId is null ? null : Truncate(entry.SessionId, 64),
            CorrelationId = entry.CorrelationId,
            RequestName = entry.RequestName is null ? null : Truncate(entry.RequestName, 128),
            DurationMs = entry.DurationMs,
            ResponseBytes = entry.ResponseBytes,
            SubjectCount = entry.ResultCount ?? (entry.Subjects.Count > 1 ? entry.Subjects.Count : null),
        };
        row.RestrictedRecordId = RestrictableSubject(row.RecordType, row.AggregateId);

        // One subject lives on the row; several are listed in full.
        if (entry.Subjects.Count > 1)
        {
            var listed = entry.Subjects.Select((subject, i) => AuditEntrySubjectReadModel.Create(row.Id, i, subject)).ToList();
            if (includeSubjects)
                row._subjects.AddRange(listed);
            else
                row._insertedSeparately = listed;
        }

        return row;
    }

    /// <summary>
    /// Replaces the payload of a row not yet saved with its scrubbed form (roadmap 1.4 PR 5b: the typed text of a change
    /// row a handler added itself, masked as an event's is). Only before the save: the row is MAC'd as it is saved, so a
    /// payload changed afterwards is a break.
    /// </summary>
    public void ScrubPayload(Func<string, string> scrub) => Payload = scrub(Payload);

    /// <summary>
    /// Stamps a change row with the request it was written in (roadmap 1.4): the correlation id that links it to the
    /// request's access row, and where the request came from. Background saves have no request and stay <c>System</c>.
    /// </summary>
    public void StampOrigin(Guid correlationId, string source, string? clientAddress, string? sessionId)
    {
        CorrelationId ??= correlationId;
        Source = source;
        ClientAddress ??= clientAddress is null ? null : Truncate(clientAddress, 64);
        SessionId ??= sessionId is null ? null : Truncate(sessionId, 64);
    }

    /// <summary>
    /// Cuts a value to its column's length. PostgreSQL enforces the length (SQLite never did), and a change row is
    /// saved with the change it describes, so a value left too long would refuse the user's save (22001).
    /// </summary>
    private static string Truncate(string value, int max)
    {
        if (value.Length <= max)
            return value;

        // Never between the two halves of a character outside the basic plane: Npgsql refuses half of one.
        var cut = max - 1;
        if (char.IsHighSurrogate(value[cut - 1]))
            cut--;
        return value[..cut] + "…";
    }

    /// <summary>The name a change row's payload lists the old and new values of what was saved under (the 1.4 specification, "Old and new values").</summary>
    public const string ValuesProperty = "Changes";

    /// <summary>
    /// The most characters of old and new values one row holds: some twenty long texts rewritten in one save, or a few thousand short fields. The log reads a
    /// page of rows whole, so one save of a very long list must not weigh it down.
    /// </summary>
    public const int MaxValuesLength = 500_000;

    /// <summary>
    /// Adds the old and new values of what the save changed to the payload, beside what the event says. Only before the row is saved: from then on
    /// its payload is what its MAC and its place in the chain were made over. Past <see cref="MaxValuesLength"/> characters the rest is counted.
    /// </summary>
    public void KeepValues(IReadOnlyCollection<System.Text.Json.Nodes.JsonObject> changes)
    {
        if (changes.Count == 0 || System.Text.Json.Nodes.JsonNode.Parse(Payload) is not System.Text.Json.Nodes.JsonObject properties)
            return;
        var (kept, length) = (new System.Text.Json.Nodes.JsonArray(), 0);
        foreach (var change in changes.TakeWhile(c => (length += c.ToJsonString().Length) <= MaxValuesLength))
            kept.Add((System.Text.Json.Nodes.JsonNode)change);
        properties[ValuesProperty] = kept;
        if (kept.Count < changes.Count)
            properties[ValuesProperty + "LeftOut"] = changes.Count - kept.Count;
        Payload = properties.ToJsonString();
    }

    public static AuditLogReadModel Create(
        Guid id,
        Guid eventId,
        string eventType,
        string severity,
        DateTime occurredOnUtc,
        Guid? jurisdictionId,
        Guid aggregateId,
        long aggregateVersion,
        string recordType,
        string actionType,
        Guid? userId,
        string message,
        string payload,
        string? userDisplayName = null,
        Guid? agencyId = null)
    {
        var row = new AuditLogReadModel
        {
            Id = id,
            EventId = eventId,
            EventType = eventType,
            Severity = Truncate(severity, 32),
            OccurredOnUtc = occurredOnUtc,
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            AggregateId = aggregateId,
            AggregateVersion = aggregateVersion,
            // Every column with a length is cut here, whoever built the row: a message can quote a setting's value
            // or a typed reason, and an account's name has no limit.
            RecordType = Truncate(recordType, 64),
            ActionType = Truncate(actionType, 64),
            UserId = userId,
            UserDisplayName = userDisplayName is null ? null : Truncate(userDisplayName, 256),
            Message = Truncate(message, 512),
            Payload = payload
        };
        // Not stamped here: a domain event's row typed as a record may carry another aggregate's id (a link's, an output's),
        // so the save works out the record from its payload too (AuditRecordStamp).
        return row;
    }
}
