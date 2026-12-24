using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

/// <summary>
/// The audit log's rows about who may open a record (roadmap 1.3, PR 4c): that it was marked Sensitive or Internal, or a mark lifted, its
/// access list, and what followed from either. Somebody who took part in the record opens it whatever its marks. Its own screen tells them
/// that it is marked, and keeps back why, by whom and who else may open it unless their role opens such records, so this log does not tell
/// them either.
/// </summary>
/// <remarks>
/// To them these rows are left out (<see cref="WithoutThoseOfTheirRecordsAsync"/>), not shown with something blanked: who and when are what is
/// kept back, and a row found by its user, its time or its action would tell both. Everybody else keeps reading who marked which record and when
/// (the rule of the log's readers, D17), so that somebody can look into who closes records; what such a row says is withheld from them
/// while the record is closed to them, as every row about it is, and after the last mark is lifted too (<see cref="WithheldAsync"/>): the
/// people on the list and the kind of mark are no more theirs to know then.
/// </remarks>
internal static class AuditLogRestrictionRows
{
    /// <summary>The text shown instead of such a row's own, once its record is no longer closed to the reader.</summary>
    public const string WithheldMessage =
        "This entry is about who could open a record that was marked. What it says is shown only to those whose role opens such records.";

    /// <summary>The marks a person applies and lifts, each opened by a permission of its own.</summary>
    private const RecordRestrictions ByHand = RecordRestrictions.Sensitive | RecordRestrictions.Internal;

    private const string Applied = "RecordRestrictionApplied";
    private const string Lifted = "RecordRestrictionLifted";
    private const string ListChanged = "RecordAccessListChanged";
    private const string GrantGiven = "RecordAccessGranted";
    private const string GrantEnded = "RecordAccessGrantEnded";

    /// <summary>The release of the lock of somebody a mark or a list closed the record to, written with it.</summary>
    private const string LockReleased = "RecordLockReleased";

    /// <summary>The change rows, as the marking, the list and the grants name them (<c>AuditLogOfMarkedRecordsTests</c> holds them to those there are).</summary>
    private static readonly string[] Changes = [Applied, Lifted, ListChanged, GrantGiven, GrantEnded, LockReleased];

    /// <summary>
    /// The requests about who may open a record. One that changed something is told by its change rows; one refused, or that changed nothing, and
    /// each opening of the dialog the marks are applied in, have a row of their own, which names the request.
    /// </summary>
    private static readonly string[] Requests =
    [
        nameof(RestrictRecordCommand), nameof(LiftRecordRestrictionCommand), nameof(SetRecordAccessListCommand), nameof(GetRecordRestrictionsQuery),
    ];

    /// <summary>
    /// The rows a marked record gets beside a request's own: that somebody opened it, with what let them (their place on its list), and that
    /// somebody was refused it. The request's own row, which every record's opening has, says who looked.
    /// </summary>
    private static readonly string[] OfMarkedAlone = [IRestrictedRecordAccessLog.Opened, IRestrictedRecordAccessLog.Refused];

    /// <summary>
    /// <paramref name="query"/> without the rows that tell <paramref name="reader"/>, of a record they took part in or that lists a unit of
    /// theirs, what its own screen keeps back: a mark of a kind their role does not open, unless they applied or lifted it themselves; and of a
    /// record that carries or ever carried one, its access list, the lock a mark released, and what others opened of it or were refused. Of each of their
    /// records, marked or not, the requests of others about its marks and its list: an attempt that was refused is told nowhere else.
    /// </summary>
    public static async Task<IQueryable<AuditLogReadModel>> WithoutThoseOfTheirRecordsAsync(
        IApplicationDbContext db, IQueryable<AuditLogReadModel> query, RecordAccess reader, CancellationToken cancellationToken)
    {
        var (kinds, me) = (KindsClosedTo(reader), reader.UserId);
        if (kinds == 0 || me == Guid.Empty)
            return query;

        var units = reader.CoveringUnitIds.ToList();
        var theirs = db.RecordAccessGrants.Where(g => g.UserId == me).Select(g => g.RecordId);
        if (units.Count > 0)
            theirs = theirs.Union(db.RecordAccessListEntries.Where(l => l.UnitId != null && units.Contains(l.UnitId.Value)).Select(l => l.RecordId));

        var marks = await MarksAsync(db.RecordRestrictionLedger.Where(m => theirs.Contains(m.RecordId)), kinds, cancellationToken);
        var asked = await db.AuditLogReadModels.AsNoTracking()
            .Where(x => Requests.Contains(x.EventType) && theirs.Contains(x.AggregateId))
            .Select(x => new { x.AggregateId, x.RecordType })
            .Distinct()
            .ToListAsync(cancellationToken);
        if (marks.Count == 0 && asked.Count == 0)
            return query;

        // A kind held for some units opens the records of those units.
        var lacking = await LackingAsync(db, reader, kinds, marks.Select(m => (m.RecordId, m.RecordType)).Concat(asked.Select(a => (a.AggregateId, a.RecordType))), cancellationToken);
        var closed = lacking.Where(r => r.Value != 0).Select(r => r.Key).ToList();
        if (closed.Count == 0)
            return query;
        var closedMarks = marks.Where(m => (m.Category & lacking[m.RecordId]) != 0).ToList();
        var marked = closedMarks.Select(m => m.RecordId).Distinct().ToList();
        query = query.Where(x => !(closed.Contains(x.AggregateId) && Requests.Contains(x.EventType)) || x.UserId == me);
        if (marked.Count == 0)
            return query;

        query = query.Where(x => !OfMarkedAlone.Contains(x.EventType) || x.UserId == me
            || !(marked.Contains(x.AggregateId) || (x.RestrictedRecordId != null && marked.Contains(x.RestrictedRecordId.Value))
                 || x.Subjects.Any(s => s.RecordId != null && marked.Contains(s.RecordId.Value))));

        var entries = ClosedEntries(closedMarks, me);
        var changes = await query
            .Where(x => x.Category == AuditCategories.Change && marked.Contains(x.AggregateId) && Changes.Contains(x.EventType))
            .Select(x => new { x.Id, x.EventType, x.Payload, x.CorrelationId })
            .ToListAsync(cancellationToken);
        var leftOut = changes.Where(x => SaysWhoMayOpen(x.EventType, x.Payload, entries)).Select(x => x.Id).ToList();
        // The lock's own event was saved with the row that says whose it was: by the same person, in the same request.
        var releases = changes.Where(x => x.EventType == LockReleased && x.CorrelationId != null).Select(x => x.CorrelationId!.Value).Distinct().ToList();
        if (releases.Count > 0)
            leftOut.AddRange(await query
                .Where(x => x.Category == AuditCategories.Change && x.CorrelationId != null && releases.Contains(x.CorrelationId.Value)
                            && marked.Contains(x.AggregateId) && !Changes.Contains(x.EventType))
                .Select(x => x.Id)
                .ToListAsync(cancellationToken));
        return leftOut.Count == 0 ? query : query.Where(x => !leftOut.Contains(x.Id));
    }

    /// <summary>
    /// Those of <paramref name="rows"/> that say who may or could open a record that carries or carried a mark of a kind <paramref name="reader"/>'s
    /// role does not open: their text is withheld, also once the mark is lifted and the record is open to them again. A mark they applied or
    /// lifted themselves, and their own opening of a record, they read.
    /// </summary>
    public static async Task<HashSet<Guid>> WithheldAsync(
        IApplicationDbContext db, IReadOnlyList<AuditLogReadModel> rows, RecordAccess reader, CancellationToken cancellationToken)
    {
        var (kinds, me) = (KindsClosedTo(reader), reader.UserId);
        if (kinds == 0)
            return [];
        var changes = rows.Where(r => r.Category == AuditCategories.Change && Changes.Contains(r.EventType)).ToList();
        var beside = rows.Where(r => OfMarkedAlone.Contains(r.EventType) && (r.UserId is not { } by || by != me || me == Guid.Empty)).ToList();
        if (changes.Count == 0 && beside.Count == 0)
            return [];

        var recordsOf = changes.Concat(beside).ToDictionary(r => r.Id, r => new HashSet<Guid> { r.AggregateId });
        if (beside.Count > 0)
        {
            var ids = beside.Select(r => r.Id).ToList();
            foreach (var subject in await db.AuditLogReadModels.AsNoTracking().Where(r => ids.Contains(r.Id)).SelectMany(r => r.Subjects)
                         .Where(s => s.RecordId != null).Select(s => new { s.AuditEntryId, RecordId = s.RecordId!.Value }).ToListAsync(cancellationToken))
                recordsOf[subject.AuditEntryId].Add(subject.RecordId);
            foreach (var row in beside.Where(r => r.RestrictedRecordId is not null))
                recordsOf[row.Id].Add(row.RestrictedRecordId!.Value);
        }
        var records = recordsOf.Values.SelectMany(r => r).Distinct().ToList();
        // A row may name another agency's record: it decides, it is never shown.
        var marks = await MarksAsync(
            db.RecordRestrictionLedger.IgnoreQueryFilters([QueryFilterNames.Jurisdiction, QueryFilterNames.Agency]).Where(m => records.Contains(m.RecordId)),
            kinds, cancellationToken);
        if (marks.Count == 0)
            return [];
        var lacking = await LackingAsync(db, reader, kinds, marks.Select(m => (m.RecordId, m.RecordType)), cancellationToken);
        var closedMarks = marks.Where(m => (m.Category & lacking[m.RecordId]) != 0).ToList();
        var marked = closedMarks.Select(m => m.RecordId).ToHashSet();
        var entries = ClosedEntries(closedMarks, me);
        return changes.Where(r => marked.Contains(r.AggregateId) && SaysWhoMayOpen(r.EventType, r.Payload, entries))
            .Concat(beside.Where(r => recordsOf[r.Id].Overlaps(marked)))
            .Select(r => r.Id)
            .ToHashSet();
    }

    /// <summary>The kinds of mark that <paramref name="reader"/> does not open agency-wide.</summary>
    private static int KindsClosedTo(RecordAccess reader) =>
        reader.SeesEveryRestriction ? 0 : reader.UnqualifiedRestrictions & (int)ByHand;

    private sealed record Mark(Guid Id, Guid RecordId, string RecordType, int Category, Guid AppliedBy, Guid? LiftedBy);

    private static Task<List<Mark>> MarksAsync(IQueryable<Domain.Entities.RecordRestriction> ledger, int kinds, CancellationToken cancellationToken) =>
        ledger.AsNoTracking().Where(m => (m.Category & kinds) != 0)
            .Select(m => new Mark(m.Id, m.RecordId, m.RecordType, m.Category, m.AppliedBy, m.LiftedBy))
            .ToListAsync(cancellationToken);

    /// <summary>Which of <paramref name="kinds"/> the reader's role does not open on each record, a unit's or a division's own included.</summary>
    private static Task<Dictionary<Guid, int>> LackingAsync(
        IApplicationDbContext db, RecordAccess reader, int kinds, IEnumerable<(Guid Id, string Type)> records, CancellationToken cancellationToken) =>
        RestrictedScopeExtensions.UnqualifiedOnAsync(db, reader, records.DistinctBy(r => r.Id).Select(r => (r.Id, r.Type, kinds)), cancellationToken);

    /// <summary>The ledger's entries that the reader neither applied nor lifted.</summary>
    private static HashSet<Guid> ClosedEntries(IEnumerable<Mark> marks, Guid reader) =>
        marks.Where(m => reader == Guid.Empty || (m.AppliedBy != reader && m.LiftedBy != reader)).Select(m => m.Id).ToHashSet();

    /// <summary>
    /// Whether a change row (<see cref="Changes"/>) of a record with a mark closed to the reader tells of it or of the access list. Not one of a Juvenile
    /// mark, which nobody applies, of a mark that is open to them, or of a grant for a part in the record. One whose content cannot be read does.
    /// </summary>
    private static bool SaysWhoMayOpen(string eventType, string payload, HashSet<Guid> closedEntries)
    {
        if (eventType is ListChanged or LockReleased)
            return true;
        try
        {
            using var content = JsonDocument.Parse(payload);
            if (eventType is GrantGiven or GrantEnded)
                return !content.RootElement.TryGetProperty("reason", out var reason) || reason.GetString() is not { } part || part == nameof(RecordAccessReason.AccessList);
            if (content.RootElement.TryGetProperty("computed", out var computed) && computed.ValueKind == JsonValueKind.True)
                return false;
            return !content.RootElement.TryGetProperty("ledgerEntryId", out var entry) || !entry.TryGetGuid(out var id) || closedEntries.Contains(id);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return true;
        }
    }
}
