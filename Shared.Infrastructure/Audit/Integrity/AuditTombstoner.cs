using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Npgsql;
using NpgsqlTypes;
using Shared.Infrastructure.Persistence;
using Shared.Infrastructure.Persistence.Migrations;

namespace Shared.Infrastructure.Audit.Integrity;

/// <inheritdoc cref="IAuditTombstones"/>
/// <remarks>
/// <para>
/// Every entry of the jurisdiction is read once, since an id can stand anywhere in a payload and no index says where. It is read here and
/// not searched for in the database, whose own pattern matching took ten times as long on the same rows. What is found is then read again
/// whole, held, and judged entry by entry (<see cref="Judge"/>).
/// </para>
/// <para>
/// For each entry a <see cref="IntegrityActions.Redaction"/> row is saved first, and only then is the content replaced. On PostgreSQL that is
/// done by one function (<see cref="AuditTombstoneFunction"/>), which writes the tombstone and nothing else, and only over an entry with such a
/// row: where the application's roles may not update these tables (1.6 PR 13), calling it is all they may do.
/// </para>
/// <para>
/// Integrity rows are not emptied (<see cref="ThatNameRecords"/>): they name no record but the order they are about, and the backing of other entries is
/// among them. The one kind that does name a record is: a file that failed its check, with the record it is on.
/// </para>
/// </remarks>
public sealed partial class AuditTombstoner(TimeProvider clock) : IAuditTombstones
{
    /// <summary>The <c>EventType</c> of the rows that back a replacement.</summary>
    public const string Writer = "AuditTombstoner";

    // Few at a time: an entry of an export can list tens of thousands of records.
    private const int PageSize = 200;

    /// <summary>What an entry loses.</summary>
    /// <param name="Key">Whose doing it is, by the caller's keys: the first of the ids that the entry names.</param>
    /// <param name="Subjects">The places in its list that are emptied, each with its own key.</param>
    /// <param name="AgencyId">Whose entry it is.</param>
    private sealed record Loss(Guid Key, AuditContentParts Parts, IReadOnlyList<(AuditEntrySubjectReadModel Subject, Guid Key)> Subjects, Guid? AgencyId);

    public async Task<IReadOnlyList<AuditTombstoneCount>> ReplaceAsync(
        IApplicationDbContext db, AuditTombstoneRequest request, CancellationToken cancellationToken)
    {
        var context = db as AppDbContext ?? throw new InvalidOperationException("The audit trail is in the records database's own context.");
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Content is replaced in the transaction that removes what it names.");
        if (context.ChangeTracker.HasChanges())
            throw new InvalidOperationException("Save what was changed first: replacing content saves the context.");
        if (request.Removed.Count == 0 && request.Changed.Count == 0 && request.Numbers.Count == 0 && request.Read.Count == 0 && request.Asked.Count == 0
            && request.PastValues.Count == 0)
            return [];

        var judge = new Judge(request, await NumbersAsync(context, request, cancellationToken));
        var counts = new Dictionary<Guid, (int Entries, int Subjects)>();
        foreach (var page in (await FindAsync(context, request, judge, cancellationToken)).Order().Chunk(PageSize))
            foreach (var loss in await ReplaceAsync(context, page.ToList(), judge, cancellationToken))
            {
                if (request.CountedFor is { } agency && loss.AgencyId is { } of && of != agency)
                    continue;
                if (loss.Parts != AuditContentParts.None)
                    counts[loss.Key] = counts.GetValueOrDefault(loss.Key) is var c ? (c.Entries + 1, c.Subjects) : default;
                foreach (var (_, key) in loss.Subjects)
                    counts[key] = counts.GetValueOrDefault(key) is var c ? (c.Entries, c.Subjects + 1) : default;
            }
        return counts.Select(c => new AuditTombstoneCount(c.Key, c.Value.Entries, c.Value.Subjects)).ToList();
    }

    /// <summary>The entries that can name a record, which <see cref="AuditTombstoneFunction"/> holds to as well.</summary>
    internal static IQueryable<AuditLogReadModel> ThatNameRecords(IQueryable<AuditLogReadModel> entries) =>
        entries.Where(r => r.Category != AuditCategories.Integrity || r.ActionType == IntegrityActions.RecordFileMismatch);

    private static IQueryable<AuditLogReadModel> Entries(AppDbContext db, AuditTombstoneRequest request)
    {
        var (jurisdiction, since) = (request.JurisdictionId, request.WrittenSinceUtc);
        var entries = ThatNameRecords(db.Set<AuditLogReadModel>().IgnoreQueryFilters().AsNoTracking())
            .Where(r => r.JurisdictionId == jurisdiction || r.JurisdictionId == null);
        return since is null ? entries : entries.Where(r => r.OccurredOnUtc >= since);
    }

    /// <summary>The numbers the caller knows, with those the trail itself says beside a removed id: some entries name a record by number alone.</summary>
    private static async Task<Dictionary<(string Type, long Number), Guid>> NumbersAsync(
        AppDbContext db, AuditTombstoneRequest request, CancellationToken cancellationToken)
    {
        var numbers = new Dictionary<(string, long), Guid>(request.Numbers);
        var ids = request.Removed.Keys.ToList();
        var said = await db.Set<AuditLogReadModel>().IgnoreQueryFilters().AsNoTracking()
            .Where(r => ids.Contains(r.AggregateId) && r.RecordNumber != null && r.Category != AuditCategories.Integrity)
            .Select(r => new { r.RecordType, Number = r.RecordNumber!.Value, Id = r.AggregateId }).Distinct().ToListAsync(cancellationToken);
        said.AddRange(await db.Set<AuditEntrySubjectReadModel>().AsNoTracking()
            .Where(s => s.RecordId != null && ids.Contains(s.RecordId.Value) && s.RecordNumber != null)
            .Select(s => new { s.RecordType, Number = s.RecordNumber!.Value, Id = s.RecordId!.Value }).Distinct().ToListAsync(cancellationToken));
        foreach (var record in said)
            numbers.TryAdd((record.RecordType, record.Number), request.Removed[record.Id]);
        return numbers;
    }

    /// <summary>The entries that name any of it: by the record they are about, one they list, or an id anywhere in what they say.</summary>
    private static async Task<HashSet<Guid>> FindAsync(
        AppDbContext db, AuditTombstoneRequest request, Judge judge, CancellationToken cancellationToken)
    {
        var entries = Entries(db, request);
        var found = new HashSet<Guid>();
        await foreach (var row in entries.Select(r => new { r.Id, r.AggregateId, r.RestrictedRecordId, r.Message, r.Payload })
                           .AsAsyncEnumerable().WithCancellation(cancellationToken))
            if (judge.Knows(row.AggregateId) || (row.RestrictedRecordId is { } stamped && judge.Knows(stamped))
                || IdsIn(row.Payload).Exists(judge.Knows) || IdsIn(row.Message).Exists(judge.Knows) || judge.TextOfAnAsked(row.Payload) is not null)
                found.Add(row.Id);

        var subjects = db.Set<AuditEntrySubjectReadModel>().AsNoTracking();
        var ids = judge.Ids;
        found.UnionWith(await subjects.Where(s => s.RecordId != null && ids.Contains(s.RecordId.Value))
            .Join(entries, s => s.AuditEntryId, r => r.Id, (_, r) => r.Id).Distinct().ToListAsync(cancellationToken));
        foreach (var of in judge.Numbers.GroupBy(n => n.Key.Type, n => (long?)n.Key.Number))
        {
            var (type, numbers) = (of.Key, of.ToList());
            found.UnionWith(await entries.Where(r => r.RecordType == type && r.AggregateId == Guid.Empty && numbers.Contains(r.RecordNumber))
                .Select(r => r.Id).ToListAsync(cancellationToken));
            found.UnionWith(await subjects.Where(s => s.RecordType == type && s.RecordId == null && numbers.Contains(s.RecordNumber))
                .Join(entries, s => s.AuditEntryId, r => r.Id, (_, r) => r.Id).Distinct().ToListAsync(cancellationToken));
        }
        return found;
    }

    private async Task<IReadOnlyList<Loss>> ReplaceAsync(AppDbContext db, List<Guid> ids, Judge judge, CancellationToken cancellationToken)
    {
        // Held first and read after: the sealer or retention may be at work on the same entries.
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlAsync(
                $"""SELECT 1 FROM "AuditTrailEntries" WHERE "Id" = ANY({ids}) ORDER BY "Id" FOR UPDATE""", cancellationToken);
        var (rows, unreadable) = await AuditIntegrityReads.ReadRowsAsync(db, ids, cancellationToken);
        if (unreadable.Count > 0)
            throw new InvalidOperationException($"{unreadable.Count} audit entries name what is to be removed and cannot be read. Nothing was replaced.");
        var listed = await AuditIntegrityReads.SubjectsAsync(db, rows.Select(r => r.Id).ToList(), cancellationToken);

        var losses = new List<Loss>();
        var replaced = new List<(AuditLogReadModel Row, AuditLogReadModel Backing, Loss Loss)>();
        foreach (var row in rows.OrderBy(r => r.Id))
        {
            var subjects = listed.GetValueOrDefault(row.Id, []);
            if (judge.Of(row, subjects) is not { } loss)
                continue;
            var was = AuditCanonical.Sha256(AuditCanonical.Content(row, subjects));
            row.Empty(loss.Parts);
            foreach (var (subject, _) in loss.Subjects)
                subject.Empty();
            replaced.Add((row, Backing(row, new AuditRedaction(row.Id, was, AuditCanonical.Sha256(AuditCanonical.Content(row, subjects)))), loss));
            losses.Add(loss);
        }
        if (replaced.Count == 0)
            return losses;

        db.AddRange(replaced.Select(r => r.Backing));
        await db.SaveStampsAsync(cancellationToken);
        if (replaced.Exists(r => r.Backing.RowMac is null))
            throw new InvalidOperationException("An audit entry's replacement could not be authenticated, so its content was not replaced.");
        foreach (var (_, backing, _) in replaced)
            db.Entry(backing).State = EntityState.Detached;
        await WriteAsync(db, replaced, cancellationToken);
        return losses;
    }

    /// <summary>
    /// The row that backs a replacement: which entry, and the two digests. It says no more than that content was removed, and has no
    /// correlation id, so nothing leads from it to what was carried out (D21, D25). In the entry's own agency, so whoever reads the entry can
    /// see why it is empty.
    /// </summary>
    private AuditLogReadModel Backing(AuditLogReadModel entry, AuditRedaction redaction) => AuditLogReadModel.CreateAccess(new AuditAccessEntry
    {
        Category = AuditCategories.Integrity,
        ActionType = IntegrityActions.Redaction,
        EventType = Writer,
        Outcome = AuditOutcomes.Succeeded,
        Severity = "Information",
        OccurredOnUtc = clock.GetUtcNow().UtcDateTime,
        JurisdictionId = entry.JurisdictionId,
        AgencyId = entry.JurisdictionId is null ? null : entry.AgencyId,
        Source = AuditSources.System,
        Subjects = [AuditSubject.ById(AuditSubjects.AuditEntry, entry.Id)],
        Message = "The content of an audit entry was removed.",
        Payload = redaction.ToPayload(),
    }, null);

    private static async Task WriteAsync(
        AppDbContext db, List<(AuditLogReadModel Row, AuditLogReadModel Backing, Loss Loss)> replaced, CancellationToken cancellationToken)
    {
        if (db.Database.IsNpgsql())
        {
            await db.Database.ExecuteSqlRawAsync(AuditTombstoneFunction.Call,
            [
                new NpgsqlParameter("entries", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = replaced.Select(r => r.Row.Id).ToArray() },
                new NpgsqlParameter("backings", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = replaced.Select(r => r.Backing.Id).ToArray() },
                new NpgsqlParameter("parts", NpgsqlDbType.Array | NpgsqlDbType.Integer) { Value = replaced.Select(r => (int)r.Loss.Parts).ToArray() },
                new NpgsqlParameter("listed", NpgsqlDbType.Array | NpgsqlDbType.Text)
                {
                    Value = replaced.Select(r => "{" + string.Join(',', r.Loss.Subjects.Select(s => s.Subject.Ordinal.ToString(CultureInfo.InvariantCulture))) + "}").ToArray(),
                },
            ], cancellationToken);
            return;
        }

        // SQLite, the tests' database, has no functions.
        foreach (var (row, _, loss) in replaced)
        {
            await db.Set<AuditLogReadModel>().IgnoreQueryFilters().Where(r => r.Id == row.Id).ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Message, row.Message).SetProperty(r => r.Payload, row.Payload)
                .SetProperty(r => r.AggregateId, row.AggregateId).SetProperty(r => r.RecordNumber, row.RecordNumber)
                .SetProperty(r => r.RestrictedRecordId, row.RestrictedRecordId), cancellationToken);
            var places = loss.Subjects.Select(s => s.Subject.Id).ToList();
            if (places.Count > 0)
                await db.Set<AuditEntrySubjectReadModel>().Where(s => places.Contains(s.Id)).ExecuteUpdateAsync(set => set
                    .SetProperty(s => s.RecordId, (Guid?)null).SetProperty(s => s.RecordNumber, (long?)null), cancellationToken);
        }
    }

    /// <summary>An id as any writer of a payload or a message puts it, with its hyphens or without.</summary>
    [GeneratedRegex("[0-9a-fA-F]{8}(?:-?[0-9a-fA-F]{4}){3}-?[0-9a-fA-F]{12}", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    private static List<Guid> IdsIn(string text)
    {
        var ids = new List<Guid>();
        foreach (var match in IdPattern().EnumerateMatches(text))
            if (Guid.TryParse(text.AsSpan(match.Index, match.Length), out var id))
                ids.Add(id);
        return ids;
    }

    /// <summary>What a request asks of one entry.</summary>
    private sealed class Judge
    {
        private const string NothingAsked = "{}";

        /// <summary>The kinds of act that find records by what somebody typed (<c>ActionType</c>).</summary>
        private static readonly string[] Finds = [nameof(AuditKind.Search), nameof(AuditKind.List), nameof(AuditKind.Export)];

        private readonly AuditTombstoneRequest _request;
        private readonly ILookup<Guid, AuditPersonOnRecord> _peopleOf;
        private readonly HashSet<Guid> _ids;

        public Judge(AuditTombstoneRequest request, IReadOnlyDictionary<(string Type, long Number), Guid> numbers)
        {
            (_request, Numbers) = (request, numbers);
            _peopleOf = request.People.ToLookup(p => p.RecordId);
            _ids = request.Removed.Keys.Concat(request.Changed.Keys).Concat(request.Read.Keys).Concat(request.PastValues.Keys.Select(f => f.Row)).Concat(request.People.Select(p => p.RecordId)).ToHashSet();
            Ids = _ids.ToList();
        }

        public IReadOnlyDictionary<(string Type, long Number), Guid> Numbers { get; }

        /// <summary>The ids an entry is found by.</summary>
        public List<Guid> Ids { get; }

        public bool Knows(Guid id) => _ids.Contains(id);

        /// <summary>What the entry loses, or null for nothing: it does not name any of it, or lost it before.</summary>
        public Loss? Of(AuditLogReadModel row, IReadOnlyList<AuditEntrySubjectReadModel> subjects)
        {
            var inText = IdsIn(row.Payload).Concat(IdsIn(row.Message)).ToHashSet();
            var isBefore = row.OccurredOnUtc < _request.ChangedBeforeUtc;
            // Somebody taken out of a record that stays is gone from what names them with it, and from nothing else.
            var named = inText.Append(row.AggregateId).Append(row.RestrictedRecordId ?? Guid.Empty).Concat(subjects.Select(s => s.RecordId ?? Guid.Empty)).ToHashSet();
            var people = new Dictionary<Guid, Guid>();
            var peopleByNumber = new Dictionary<long, Guid>();
            if (isBefore && _peopleOf.Count > 0)
                foreach (var person in named.SelectMany(id => _peopleOf[id]))
                {
                    people.TryAdd(person.NameId, person.Key);
                    if (person.Number is { } itsNumber)
                        peopleByNumber.TryAdd(itsNumber, person.Key);
                }

            Guid? Gone(Guid id) => _request.Removed.TryGetValue(id, out var key) || people.TryGetValue(id, out key) ? key : null;
            Guid? GoneRecord(string type, Guid? id, long? number) =>
                id is { } of && of != Guid.Empty ? Gone(of)
                : number is { } by && (Numbers.TryGetValue((type, by), out var key) || (type == AuditSubjects.Name && peopleByNumber.TryGetValue(by, out key))) ? key : null;

            var lost = subjects.Select(s => (Subject: s, Key: GoneRecord(s.RecordType, s.RecordId, s.RecordNumber)))
                .Where(s => s.Key is not null).Select(s => (s.Subject, s.Key!.Value)).ToList();
            var own = GoneRecord(row.RecordType, row.AggregateId, row.RecordNumber);
            var stamped = row.RestrictedRecordId is { } record ? Gone(record) : null;
            var text = inText.Select(Gone).FirstOrDefault(key => key is not null);
            var ofChanged = isBefore ? named.Select(id => _request.Changed.TryGetValue(id, out var key) ? key : (Guid?)null).FirstOrDefault(key => key is not null) : null;
            var changed = row.Category == AuditCategories.Change ? ofChanged ?? (isBefore && !IsOfAChain(row.Payload) ? ValuesOfARead(row.Payload) ?? TextOfAnAsked(row.Payload) ?? PastValueIn(row) : null) : null;
            // Their name can have been typed into a search that found no more of them than the record they were on.
            var foundIt = Finds.Contains(row.ActionType) && _request.WithWhatWasAsked && row.Payload != NothingAsked ? ofChanged : null;

            // The mark of a sealed record goes with that record, and is nothing the entry listed (AuditSubjects.SealedRecord).
            var listed = subjects.Where(s => s.RecordType != AuditSubjects.SealedRecord).ToList();
            // An entry about it loses all it says, and so does one of which nothing it listed is left. One that lists others too has the first on the
            // row itself and loses that one; how many were found is not the record's, and what was asked for can be, when it was a name. The words of
            // a file that failed its check are the file's, though the record it is on is listed with it.
            var isLast = lost.Count > 0 && (own is not null || row.AggregateId == Guid.Empty)
                && listed.Except(lost.Select(l => l.Subject)).All(s => s.RecordId is null && s.RecordNumber is null);
            var isAbout = text is not null || (own is not null && (listed.Count == 0 || row.Category == AuditCategories.Integrity))
                || (stamped is not null && own is null) || isLast;
            var isAsked = foundIt is not null || (lost.Count > 0 && _request.WithWhatWasAsked && row.Payload != NothingAsked);
            var numbers = lost.Select(l => l.Subject.RecordNumber).Append(own is null ? null : row.RecordNumber).OfType<long>().ToHashSet();
            var parts = AuditContentParts.None;
            if (row.Message != AuditTombstone.Message
                && (isAbout || (changed is not null && !_request.PlainMessages.Contains(row.EventType)) || numbers.Any(n => Mentions(row.Message, n))))
                parts |= AuditContentParts.Message;
            if (row.Payload != AuditTombstone.Payload && (isAbout || isAsked || changed is not null || numbers.Any(n => Mentions(row.Payload, n))))
                parts |= AuditContentParts.Payload;
            if (own is not null)
                parts |= AuditContentParts.Record;
            if (stamped is not null)
                parts |= AuditContentParts.RestrictedRecord;

            return parts == AuditContentParts.None && lost.Count == 0
                ? null
                : new Loss(own ?? stamped ?? text ?? changed ?? lost.Select(l => (Guid?)l.Value).FirstOrDefault() ?? foundIt ?? Guid.Empty, parts, lost, row.AgencyId);
        }

        /// <summary>The line of a row of <see cref="AuditTombstoneRequest.Read"/> whose old and new values the payload holds, or null.</summary>
        private Guid? ValuesOfARead(string payload)
        {
            if (_request.Read.Count == 0 || !HoldsValues(payload))
                return null;
            foreach (var (row, key) in _request.Read)
                if (payload.Contains($"\"Id\":\"{row:D}\"", StringComparison.Ordinal))
                    return key;
            return null;
        }

        /// <summary>
        /// The line of a row of <see cref="AuditTombstoneRequest.Asked"/> of which the payload holds the old or new value of a text, or of which it holds that of
        /// a part: the text was cleared since, or the part was deleted with it. Null for none.
        /// </summary>
        public Guid? TextOfAnAsked(string payload)
        {
            if (_request.Asked.Count == 0 || !HoldsValues(payload))
                return null;
            try
            {
                using var read = JsonDocument.Parse(payload);
                if (!read.RootElement.TryGetProperty(AuditLogReadModel.ValuesProperty, out var values))
                    return null;
                foreach (var row in values.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Object))
                    if (LineOf(row) is { } line && TextOf(row, "Entity") is { } entity && row.TryGetProperty("Fields", out var fields) && fields.ValueKind == JsonValueKind.Array
                        && fields.EnumerateArray().Any(f => TextOf(f, "Field") is { } field && _request.Texts.Contains((entity, field))
                                                            && (!string.IsNullOrEmpty(TextOf(f, "Old")) || !string.IsNullOrEmpty(TextOf(f, "New")))))
                        return line;
                return null;
            }
            catch (JsonException)
            {
                return null; // no payload this application wrote: found by the ids in it, if by anything
            }

            Guid? LineOf(JsonElement row)
            {
                var of = row.TryGetProperty("Of", out var owners) && owners.ValueKind == JsonValueKind.Array
                    ? owners.EnumerateArray().Where(o => o.ValueKind == JsonValueKind.String).Select(o => o.GetString()!).Select(o => o[(o.IndexOf(':') + 1)..])
                    : [];
                foreach (var id in of.Prepend(TextOf(row, "Id")))
                    if (Guid.TryParse(id, out var asked) && _request.Asked.TryGetValue(asked, out var line))
                        return line;
                return null;
            }
        }

        /// <summary>
        /// The line of a field of <see cref="AuditTombstoneRequest.PastValues"/> of which the payload holds a value, or null: the old or the new one of a change, or what the
        /// record held when it was made, which an event says of all its fields by their names, also of those that it did not change.
        /// </summary>
        private Guid? PastValueIn(AuditLogReadModel entry)
        {
            if (_request.PastValues.Count == 0)
                return null;
            try
            {
                using var read = JsonDocument.Parse(entry.Payload);
                if (read.RootElement.ValueKind != JsonValueKind.Object)
                    return null;
                foreach (var held in read.RootElement.EnumerateObject())
                    if (held.Value.ValueKind != JsonValueKind.Null && _request.PastValues.TryGetValue((entry.AggregateId, held.Name), out var line))
                        return line;
                if (!read.RootElement.TryGetProperty(AuditLogReadModel.ValuesProperty, out var values) || values.ValueKind != JsonValueKind.Array)
                    return null;
                foreach (var row in values.EnumerateArray())
                    if (Guid.TryParse(TextOf(row, "Id"), out var id) && row.TryGetProperty("Fields", out var fields) && fields.ValueKind == JsonValueKind.Array)
                        foreach (var field in fields.EnumerateArray())
                            if (TextOf(field, "Field") is { } name && _request.PastValues.TryGetValue((id, name), out var line) && (Says(field, "Old") || Says(field, "New")))
                                return line;
                return null;
            }
            catch (JsonException)
            {
                return null;
            }

            static bool Says(JsonElement field, string side) => field.TryGetProperty(side, out var value) && value.ValueKind != JsonValueKind.Null;
        }

        private static string? TextOf(JsonElement from, string name) =>
            from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        /// <summary>
        /// Whether the entry is what an act of a chain of custody is checked by. It is emptied for a text that was redacted and not for one that was only read:
        /// the evidence can be another case's, and its chain would read "Could not be checked". What an act changed of its item is in the act itself, which is
        /// never rewritten and is read with it, and a redaction there empties what the trail says of the whole item.
        /// </summary>
        private static bool IsOfAChain(string payload) => payload.Contains($"\"{CustodyDigest.DigestProperty}\":\"", StringComparison.Ordinal);

        private static bool HoldsValues(string payload) => payload.Contains($"\"{AuditLogReadModel.ValuesProperty}\":[", StringComparison.Ordinal);

        /// <summary>Whether the text has the number standing by itself, as a message or a search does that names a record by it.</summary>
        private static bool Mentions(string text, long number)
        {
            var digits = number.ToString(CultureInfo.InvariantCulture);
            static bool Joins(char c) => char.IsLetterOrDigit(c) || c == '-';
            for (var at = text.IndexOf(digits, StringComparison.Ordinal); at >= 0; at = text.IndexOf(digits, at + 1, StringComparison.Ordinal))
                if ((at == 0 || !Joins(text[at - 1])) && (at + digits.Length == text.Length || !Joins(text[at + digits.Length])))
                    return true;
            return false;
        }
    }
}
