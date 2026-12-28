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
/// while the record is closed to them, as every row about it is. Somebody who opens the record only by what others gave them is among them, a
/// place on its list, its case or a task on the case: whoever marks a record can give each of these, so none takes a row from a reader of
/// the log. What the rows say is withheld from them as well (<see cref="OpenedByOthersAsync"/>).
/// </remarks>
internal static class AuditLogRestrictionRows
{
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
    /// each opening of the dialog the marks are applied in, have a row of their own, which names the request. Not the dialog's list of whom to choose
    /// from (<see cref="GetAccessListChoicesQuery"/>), whose row names no record, nor the read of the marks that every visit to a record makes.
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

    /// <summary>The text shown instead of such a row's own to somebody who opens the record, but only by what others gave them.</summary>
    public const string WithheldMessage = "Who may open this record is shown only to those whose role opens such records.";

    /// <summary>
    /// <paramref name="query"/> without the rows that tell <paramref name="reader"/>, of a record they took part in, what its own screen keeps
    /// back: a mark of a kind their role does not open, unless they applied it themselves, or lifted it (who applied one is not told who lifted it); and of a
    /// record that carries or ever carried one, its access list, the lock a mark released, and what others opened of it or were refused. Of each of their
    /// records, marked or not, the requests of others about its marks and its list: an attempt that was refused is told nowhere else.
    /// </summary>
    public static async Task<IQueryable<AuditLogReadModel>> WithoutThoseOfTheirRecordsAsync(
        IApplicationDbContext db, IQueryable<AuditLogReadModel> query, RecordAccess reader, CancellationToken cancellationToken)
    {
        var (kinds, me) = (KindsClosedTo(reader), reader.UserId);
        if (kinds == 0 || me == Guid.Empty)
            return query;

        var theirs = TakenPartIn(db, me);

        var marks = await db.RecordRestrictionLedger.AsNoTracking()
            .Where(m => (m.Category & kinds) != 0 && theirs.Contains(m.RecordId))
            .Select(m => new { m.Id, m.RecordId, m.RecordType, m.Category, m.AppliedBy, m.LiftedBy })
            .ToListAsync(cancellationToken);
        var asked = await db.AuditLogReadModels.AsNoTracking()
            .Where(x => Requests.Contains(x.EventType) && theirs.Contains(x.AggregateId))
            .Select(x => new { x.AggregateId, x.RecordType })
            .Distinct()
            .ToListAsync(cancellationToken);
        if (marks.Count == 0 && asked.Count == 0)
            return query;

        // A kind held for some units opens the records of those units.
        var lacking = await RestrictedScopeExtensions.UnqualifiedOnAsync(
            db, reader,
            marks.Select(m => (m.RecordId, m.RecordType, kinds)).Concat(asked.Select(a => (a.AggregateId, a.RecordType, kinds))).DistinctBy(r => r.Item1),
            cancellationToken);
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

        var applied = closedMarks.Where(m => m.AppliedBy != me && m.LiftedBy != me).Select(m => m.Id).ToHashSet();
        var lifted = closedMarks.Where(m => m.LiftedBy != me).Select(m => m.Id).ToHashSet();
        var changes = await query
            .Where(x => x.Category == AuditCategories.Change && marked.Contains(x.AggregateId) && Changes.Contains(x.EventType))
            .Select(x => new { x.Id, x.EventType, x.Payload, x.CorrelationId })
            .ToListAsync(cancellationToken);
        var leftOut = changes.Where(x => SaysWhoMayOpen(x.EventType, x.Payload, x.EventType == Lifted ? lifted : applied)).Select(x => x.Id).ToList();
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
    /// Those of <paramref name="rows"/> about who may open a record that <paramref name="reader"/> opens only by what others gave them (a place on its
    /// list, their own or a unit's, its case, a task on the case), while it carries a mark their role does not open: they read who did it and when, as
    /// everybody who took no part in it does, and not what it says. Not what they marked, lifted, asked or opened themselves. Who took part in the
    /// record is not given these rows at all.
    /// </summary>
    public static async Task<HashSet<Guid>> OpenedByOthersAsync(
        IApplicationDbContext db, IReadOnlyList<AuditLogReadModel> rows, RecordAccess reader, CancellationToken cancellationToken)
    {
        var (kinds, me) = (KindsClosedTo(reader), reader.UserId);
        if (kinds == 0 || me == Guid.Empty)
            return [];
        var about = rows
            .Where(x => x.EventType is ListChanged or GrantGiven or GrantEnded or LockReleased
                        || ((x.EventType is Applied or Lifted || Requests.Contains(x.EventType) || OfMarkedAlone.Contains(x.EventType)) && x.UserId != me))
            .Where(x => !Changes.Contains(x.EventType) || SaysWhoMayOpen(x.EventType, x.Payload))
            .ToDictionary(x => x.Id, x => new HashSet<Guid> { x.AggregateId, x.RestrictedRecordId ?? x.AggregateId });
        if (about.Count == 0)
            return [];
        // A row of what somebody opened or was refused may name several, which the page does not load with it.
        var several = rows.Where(x => about.ContainsKey(x.Id) && OfMarkedAlone.Contains(x.EventType)).Select(x => x.Id).ToList();
        if (several.Count > 0)
            foreach (var named in await db.AuditLogReadModels.AsNoTracking().Where(x => several.Contains(x.Id))
                         .SelectMany(x => x.Subjects, (x, s) => new { x.Id, s.RecordId }).Where(s => s.RecordId != null).ToListAsync(cancellationToken))
                about[named.Id].Add(named.RecordId!.Value);

        var ids = about.Values.SelectMany(records => records).Distinct().ToList();
        var units = reader.CoveringUnitIds.ToList();
        var theirs = TakenPartIn(db, me);
        var opened = db.RecordAccessGrants.Where(g => g.UserId == me).Select(g => g.RecordId)
            .Union(db.RecordAccessListEntries.Where(l => l.UnitId != null && units.Contains(l.UnitId.Value)).Select(l => l.RecordId));
        var marked = await db.RestrictedRecords.AsNoTracking()
            .Where(r => ids.Contains(r.RecordId) && (r.Restrictions & kinds) != 0 && opened.Contains(r.RecordId) && !theirs.Contains(r.RecordId))
            .Select(r => new { r.RecordId, r.RecordType, Marks = r.Restrictions & kinds })
            .ToListAsync(cancellationToken);
        if (marked.Count == 0)
            return [];
        var lacking = await RestrictedScopeExtensions.UnqualifiedOnAsync(
            db, reader, marked.Select(r => (r.RecordId, r.RecordType, r.Marks)), cancellationToken);
        return about.Where(x => x.Value.Any(id => lacking.GetValueOrDefault(id) != 0)).Select(x => x.Key).ToHashSet();
    }

    /// <summary>
    /// The records <paramref name="userId"/> took part in: wrote, worked on, or answers for as their officer, whom a mark can be about. Not those that
    /// others opened to them, by the list, the case or a task on it: whoever marks a record could give them any of these, and they could end a task
    /// themselves.
    /// </summary>
    private static IQueryable<Guid> TakenPartIn(IApplicationDbContext db, Guid userId) =>
        db.RecordAccessGrants
            .Where(g => g.UserId == userId
                        && (g.Reason == RecordAccessReason.Author || g.Reason == RecordAccessReason.Contributor || g.Reason == RecordAccessReason.OfficerOfRecord))
            .Select(g => g.RecordId);

    /// <summary>The kinds of mark that <paramref name="reader"/> does not open agency-wide.</summary>
    private static int KindsClosedTo(RecordAccess reader) =>
        reader.SeesEveryRestriction ? 0 : reader.UnqualifiedRestrictions & (int)ByHand;

    /// <summary>
    /// Whether a change row (<see cref="Changes"/>) of a record with a mark closed to the reader tells of it or of the access list. Not one of a Juvenile
    /// mark, which nobody applies, of a mark that is open to them, or of a grant for a part in the record. One whose content cannot be read does.
    /// </summary>
    /// <param name="closedEntries">The marks whose rows of this kind tell of one; every mark somebody applied when null.</param>
    private static bool SaysWhoMayOpen(string eventType, string payload, HashSet<Guid>? closedEntries = null)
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
            return !content.RootElement.TryGetProperty("ledgerEntryId", out var entry) || !entry.TryGetGuid(out var id) || closedEntries?.Contains(id) != false;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return true;
        }
    }
}
