using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// The part of a removal that only one repeated after a restore has (roadmap 1.20 PR 4c, D29): it starts from every row and file
/// the journal names, takes what has come to belong to them besides, and stops at a whole record the journal does not name.
/// </summary>
internal sealed partial class CourtOrderRemoval
{
    private readonly List<CourtOrderPendingFile> _filesBack = [];

    /// <summary>How many rows were deleted: of those the journal names, only the ones that had come back.</summary>
    public int RowsDeleted { get; private set; }

    /// <summary>
    /// Rows that stay and may speak of a removed one, for a person to read: a text of another record, or a proposed update that waits
    /// on somebody else's name.
    /// </summary>
    public int TextsToRead { get; private set; }

    /// <summary>
    /// The rows the journal names, whether they are back or not: a row that is not can still be named by one that is. Each is
    /// followed as any removed row is, since the backup can hold rows of it that were gone before the order was carried out. A request to dispose of
    /// evidence, with its terms and its prints, is not taken on the journal's word: it goes once nothing on it stays (<see cref="TakeEvidenceRequestsAsync"/>).
    /// </summary>
    private async Task TakeJournaledAsync(CancellationToken cancellationToken)
    {
        var withRequests = await CourtOrderGather.WithRequestsAsync(
            _tables, _lines.SelectMany(l => l.Journaled?.Rows ?? []).Where(r => r.Column is null).Select(r => (r.Table, r.Id)).ToList(), cancellationToken);
        foreach (var line in _lines)
        {
            var rows = line.Journaled?.Rows.Where(r => !withRequests.Contains((r.Table, r.Id))).ToList() ?? [];
            await _walk.FollowAsync(_taken, rows.Where(r => r.Column is null).Select(r => (r.Table, r.Id, line.Id)), null, Follows, cancellationToken);
            foreach (var by in rows.Where(r => r.Column is not null).GroupBy(r => (r.Table, r.Column)))
            {
                var table = _tables[by.Key.Table];
                var column = table.Column(by.Key.Column!);
                foreach (var row in await _tables.SelectAsync(table, column, by.Select(r => r.Id).ToList(), [column], cancellationToken))
                    _taken.Add(table.Name, CourtOrderTables.KeyOf(table, row), new CourtOrderRow(line.Id, null, column, CourtOrderTables.ToGuid(row[^1])));
            }
        }
    }

    /// <summary>
    /// A whole record that goes with a removed one and is not in the journal went to nobody's order: a name merged into the
    /// removed one in the backup and not any more when the order was carried out. Somebody has to say what becomes of it.
    /// </summary>
    private void CheckOnlyJournaledRecords()
    {
        if (!order.Again)
            return;
        var journaled = _lines.SelectMany(l => l.Journaled!.Rows).Select(r => (r.Table, r.Id))
            .Concat(_lines.Select(l => (TableOf(l.RecordType), l.RecordId))).ToHashSet();
        foreach (var table in SubjectTables)
            foreach (var row in _taken.In(table).Values.Where(r => !journaled.Contains((table, r.Id!.Value))))
                Refuse(row.Line, "Another record would go with it that did not when the order was carried out.");
    }

    /// <summary>Those of <paramref name="lines"/> whose whole record is not there.</summary>
    public async Task<HashSet<Guid>> GoneAsync(IReadOnlyCollection<CourtOrderSubjectLine> lines, CancellationToken cancellationToken)
    {
        var gone = new HashSet<Guid>();
        foreach (var group in lines.GroupBy(l => TableOf(l.RecordType)))
        {
            var there = (await _tables.SelectAsync(_tables[group.Key], "Id", group.Select(l => l.RecordId).ToList(), [], cancellationToken))
                .Select(row => CourtOrderTables.ToGuid(row[0])).ToHashSet();
            gone.UnionWith(group.Where(l => !there.Contains(l.RecordId)).Select(l => l.Id));
        }
        return gone;
    }

    /// <summary>Finds which of the files are in their stores: those of the rows, and those the journal names.</summary>
    public async Task<int> FindFilesAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var named = _lines.SelectMany(l => l.Journaled!.Contents).SelectMany(c => c.Files).Select(f => (f.Store, f.Key));
        foreach (var (store, key) in _files.Select(f => (f.Store, f.Key)).Concat(named).Distinct())
            if (await CourtOrderAfterCommit.ExistsAsync(scope.ServiceProvider, store, key, cancellationToken))
                _filesBack.Add(new CourtOrderPendingFile(order.OrderId, store, key, DateTime.UtcNow));
        return _filesBack.Count;
    }

    /// <summary>
    /// Commits a removal repeated. The journal already says what went, so nothing is written to it, and the files go first: the
    /// order they would wait on may not be in this backup. If one cannot be deleted nothing is, and the next check tries again.
    /// </summary>
    public async Task CommitAgainAsync(CancellationToken cancellationToken)
    {
        if (!_deleted || !order.Again)
            throw new InvalidOperationException("Nothing was removed again.");
        await StampRestrictionsAsync(cancellationToken);
        await CheckNothingLeftAsync(cancellationToken);
        await using (var scope = scopes.CreateAsyncScope())
            foreach (var file in _filesBack)
                await CourtOrderAfterCommit.DeleteAsync(scope.ServiceProvider, file, cancellationToken);
        await transaction.CommitAsync(CancellationToken.None);
        afterCommit.Knows(order.OrderId, _numbers);
    }
}
