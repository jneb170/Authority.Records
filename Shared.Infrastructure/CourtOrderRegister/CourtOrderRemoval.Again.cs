using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// A case that went with its incident when a removal was repeated, and that the journal does not name: somebody opened it on the
/// incident a restored backup had brought back, before the check hid it (the owner, 28 December 2026). It has no number of its own, and
/// its report's number went with the report, so it is told of by when it was opened and by whom.
/// </summary>
internal sealed record CourtOrderCaseOpenedSince(Guid CaseId, DateTime OpenedAtUtc, Guid? OpenedByUserId);

/// <summary>What stays of another agency's own log of a name record that went: which rows, and the numbers of the prints they are of.</summary>
internal sealed record CourtOrderLeftToAgency(Guid AgencyId, IReadOnlyList<Guid> Rows, IReadOnlyList<string> PrintNumbers)
{
    /// <summary>The rows by agency, each a row of <see cref="CourtOrderGather.LogsOfTheirAgency"/>, with their prints' numbers.</summary>
    public static async Task<IReadOnlyList<CourtOrderLeftToAgency>> OfAsync(
        AppDbContext db, IReadOnlyCollection<(Guid Id, Guid AgencyId, Guid OutputId)> rows, CancellationToken cancellationToken)
    {
        var prints = rows.Select(r => r.OutputId).Distinct().ToList();
        if (prints.Count == 0)
            return [];
        var numbers = (await db.RecordOutputs.IgnoreQueryFilters().AsNoTracking().Where(o => prints.Contains(o.Id))
            .Select(o => new { o.Id, o.Year, o.Number }).ToListAsync(cancellationToken)).ToDictionary(o => o.Id, o => RecordOutputs.FormatNumber(o.Year, o.Number));
        return rows.GroupBy(r => r.AgencyId).OrderBy(a => a.Key).Select(a => new CourtOrderLeftToAgency(a.Key, a.Select(r => r.Id).Distinct().ToList(),
            a.Select(r => r.OutputId).Distinct().Where(numbers.ContainsKey).Select(id => numbers[id]).Order(StringComparer.Ordinal).ToList())).ToList();
    }

    /// <summary>What the agency's administrator is told, in words that say nothing of whose record it was.</summary>
    /// <param name="again">Whether the removal was repeated after a restore; if not, the print was made while the order was being carried out.</param>
    public string Told(bool again) =>
        (again
            ? "A court order of another agency removed a name record again after a backup had brought it back. Your agency printed that record meanwhile, and "
            : "A court order of another agency removed a name record. Your agency printed that record while the order was being carried out, and ")
        + "your print log's entry of it stays"
        + (PrintNumbers.Count == 0 ? string.Empty
            : $" ({string.Join(", ", PrintNumbers.Take(5))}{(PrintNumbers.Count > 5 ? " and others" : string.Empty)})")
        + ". Somebody has to say what becomes of the printed copy.";
}

/// <summary>
/// The part of a removal that only one repeated after a restore has (roadmap 1.20 PR 4c, D29): it starts from every row and file
/// the journal names, takes what has come to belong to them besides, and stops at a whole record the journal does not name.
/// </summary>
internal sealed partial class CourtOrderRemoval
{
    private readonly List<CourtOrderPendingFile> _filesBack = [];

    private const string AnotherRecord = "Another record would go with it that did not when the order was carried out.";

    // The cases of a journaled incident that the journal does not name, each with the line of the incident.
    private readonly Dictionary<Guid, Guid> _casesNotNamed = [];
    private readonly CourtOrderRows _left = new();
    private readonly HashSet<(Guid Id, Guid AgencyId, Guid OutputId)> _leftTo = [];

    /// <summary>The cases that go with a restored incident though the journal does not name them. Read by the plan, before anything is deleted.</summary>
    public IReadOnlyList<CourtOrderCaseOpenedSince> CasesOpenedSince { get; private set; } = [];

    /// <summary>What is left where it is because it is another agency's own log, by agency. Read by the plan.</summary>
    public IReadOnlyList<CourtOrderLeftToAgency> LeftToAgencies { get; private set; } = [];

    /// <summary>How many rows were deleted: of those the journal names, only the ones that had come back.</summary>
    public int RowsDeleted { get; private set; }

    /// <summary>How many vehicles and items that stay said that the person drove or owned them, and say it no more: for whom only those named, no row is deleted.</summary>
    public int OwnersEmptied => CourtOrderJournaledOwners.Count(_edits);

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
    /// A case opened since on an incident the journal names is the one exception (the owner, 28 December 2026): it was opened on the restored incident,
    /// and goes with it. The alert tells of it. <see cref="ReadCasesOpenedSinceAsync"/> asks when each was opened.
    /// </summary>
    private void CheckOnlyJournaledRecords()
    {
        if (!order.Again)
            return;
        var journaled = _lines.SelectMany(l => l.Journaled!.Rows).Select(r => (r.Table, r.Id))
            .Concat(_lines.Select(l => (TableOf(l.RecordType), l.RecordId))).ToHashSet();
        var incident = _tables["Cases"].Column("IncidentId");
        foreach (var table in SubjectTables)
            foreach (var row in _taken.In(table).Values.Where(r => !journaled.Contains((table, r.Id!.Value))))
                if (table == "Cases" && row.Column == incident && journaled.Contains(("Incidents", row.Of)))
                    _casesNotNamed[row.Id!.Value] = row.Line;
                else
                    Refuse(row.Line, AnotherRecord);
    }

    /// <summary>
    /// When each case of <see cref="_casesNotNamed"/> was opened, and by whom: asked now, since nothing is left to ask once it is gone. One opened
    /// before the incident went is no case of the restored incident: another order took it before this one was carried out, and that order's own
    /// removal takes it again. Until then it refuses as any other record does.
    /// </summary>
    private async Task ReadCasesOpenedSinceAsync(CancellationToken cancellationToken)
    {
        if (_casesNotNamed.Count == 0)
            return;
        var went = _lines.ToDictionary(l => l.Id, l => l.Journaled!.WrittenAtUtc);
        var ids = _casesNotNamed.Keys.ToList();
        var cases = await db.Cases.IgnoreQueryFilters().AsNoTracking().Where(c => ids.Contains(c.Id)).Select(c => new { c.Id, c.OpenedAtUtc }).ToListAsync(cancellationToken);
        foreach (var before in cases.Where(c => c.OpenedAtUtc <= went[_casesNotNamed[c.Id]]))
            Refuse(_casesNotNamed[before.Id], AnotherRecord);
        var changes = _tables["CaseStatusChanges"];
        var openers = (await _tables.SelectAsync(
                changes, changes.Column("CaseId"), ids, [changes.Column("FromStatus"), changes.Column("ByUserId"), changes.Column("CaseId")], cancellationToken))
            .Where(r => r[^3] is null).GroupBy(r => CourtOrderTables.ToGuid(r[^1])).ToDictionary(g => g.Key, g => CourtOrderTables.ToGuid(g.First()[^2]));
        CasesOpenedSince = cases.Where(c => c.OpenedAtUtc > went[_casesNotNamed[c.Id]]).OrderBy(c => c.OpenedAtUtc).ThenBy(c => c.Id)
            .Select(c => new CourtOrderCaseOpenedSince(c.Id, c.OpenedAtUtc, openers.TryGetValue(c.Id, out var by) ? by : null)).ToList();
    }

    /// <summary>
    /// Another agency's own log of the record stays (the owner, 28 December 2026): a row of its print log that the journal does not name was
    /// written on the restored record before the check hid it, and no order of this agency reaches it. It is taken out of what goes, with the
    /// rows that say what its print covered, and that agency's administrator is told. A row the journal names went once and goes again.
    /// </summary>
    private async Task LeaveLogsOfOtherAgenciesAsync(CancellationToken cancellationToken)
    {
        if (!order.Again)
            return;
        var journaled = _lines.SelectMany(l => l.Journaled!.Rows).Where(r => r.Column is null).Select(r => (r.Table, r.Id)).ToHashSet();
        foreach (var table in CourtOrderGather.LogsOfTheirAgency)
        {
            var asked = _taken.Ids(table).Where(id => !journaled.Contains((table, id))).ToList();
            foreach (var row in await CourtOrderGather.OfOtherAgenciesAsync(_tables, table, asked, order.AgencyId, cancellationToken))
                Leave(table, row.Id, row.AgencyId, row.OutputId, _taken.LineOf(table, row.Id));
        }
        await ReadLeftAsync(cancellationToken);
    }

    private void Leave(string table, Guid id, Guid agencyId, Guid outputId, Guid line)
    {
        _taken.Remove(table, id.ToString("D"));
        _left.Add(table, id, line);
        _leftTo.Add((id, agencyId, outputId));
    }

    /// <summary>
    /// A row of another agency's print of several records that names one going again is its own log too: it stays, and does not stop the
    /// removal as the same row of this agency's does.
    /// </summary>
    private async Task<HashSet<Guid>> LeftAmongAsync(string table, IReadOnlyCollection<Guid> ids, Guid line, CancellationToken cancellationToken)
    {
        if (!order.Again || !CourtOrderGather.LogsOfTheirAgency.Contains(table))
            return [];
        var theirs = await CourtOrderGather.OfOtherAgenciesAsync(_tables, table, ids, order.AgencyId, cancellationToken);
        foreach (var row in theirs)
            Leave(table, row.Id, row.AgencyId, row.OutputId, line);
        return theirs.Select(r => r.Id).ToHashSet();
    }

    private async Task ReadLeftAsync(CancellationToken cancellationToken)
    {
        LeftToAgencies = await CourtOrderLeftToAgency.OfAsync(db, _leftTo, cancellationToken);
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
        afterCommit.Knows(order.OrderId, _numbers, _peopleTakenOut, DateTime.UtcNow);
    }
}
