using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.History;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>What an order does with the height, weight, hair, eyes and skin in the history of a name record (roadmap 1.29, PR 2b-1).</summary>
internal sealed partial class CourtOrderRemoval
{
    private const string Facts = "IndexFacts";

    /// <summary>Descriptions as they were kept until the facts, all five values in one row.</summary>
    private const string OldDescriptions = "NameDescriptorHistory";

    internal const string DescriptionsNotCopied =
        "The older descriptions (height, weight, hair, eyes, skin tone) of a person on this record are not in the person's history yet, and the order would destroy what "
        + "other reports said. They are copied when the system starts. Ask whoever runs it to restart it, and if this stays, to look in its log.";

    /// <summary>
    /// The whole old list of every name record that loses a description, or a row of that list, by the order. A row of another report holds as well what the report on
    /// the order gave, carried over from the row before it: with that one gone, the copy at the next start would take it for the other report's own. Nothing is lost
    /// with the list: what each row gave itself is a fact by now.
    /// <para>In a mistaken identity a clerk decides the facts, and nobody is shown the old rows, so those of the record go whatever was decided.</para>
    /// <para>
    /// Where the last start could not copy the list of such a name, what other reports said of the person is in no fact yet, and would be lost: the order waits
    /// for the next start, and nothing is removed. So it does for a name that one of these was merged into, as the row of a merge names no report: without the facts and
    /// the merge that the order takes, the next start would take the value for that name's own. And for whoever is given a value in a mistaken identity, as what their
    /// record shows would be written beside it as said by nobody (<see cref="WriteFirstAsync"/>).
    /// </para>
    /// </summary>
    private async Task TakeOldDescriptionsAsync(CancellationToken cancellationToken)
    {
        var (list, facts) = (_tables[OldDescriptions], _tables[Facts]);
        var descriptions = NameDescriptorFacts.Fields.Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        var names = new Dictionary<Guid, Guid>();
        foreach (var row in await _tables.SelectAsync(list, list.KeyColumns[0], _taken.Ids(list.Name), [list.Column("SubjectId")], cancellationToken))
            names.TryAdd(CourtOrderTables.ToGuid(row[^1]), _taken.LineOf(list.Name, CourtOrderTables.ToGuid(row[0])));
        foreach (var row in await _tables.SelectAsync(facts, facts.KeyColumns[0], _taken.Ids(facts.Name), [facts.Column("Field"), facts.Column("SubjectId")], cancellationToken))
            if (descriptions.Contains((string)row[^2]!))
                names.TryAdd(CourtOrderTables.ToGuid(row[^1]), _taken.LineOf(facts.Name, CourtOrderTables.ToGuid(row[0])));
        var mistaken = _lines.Where(l => l.Identity is not null).GroupBy(l => l.RecordId).ToDictionary(g => g.Key, g => g.First().Id);
        foreach (var row in await _tables.SelectAsync(
                     list, list.Column("SourceOwnerId"), mistaken.Keys, [list.Column("SourceOwnerId"), list.Column("SubjectId")], cancellationToken))
            names.TryAdd(CourtOrderTables.ToGuid(row[^1]), mistaken[CourtOrderTables.ToGuid(row[^2])]);

        var toBeCopied = names.ToDictionary();
        foreach (var name in _taken.Ids("Names"))
            toBeCopied.TryAdd(name, _taken.LineOf("Names", name));
        foreach (var (into, name) in await NameDescriptorReplay.MergedIntoAsync(db, toBeCopied.Keys, cancellationToken))
            toBeCopied.TryAdd(into, toBeCopied[name]);
        foreach (var move in _moves.Where(m => m.Key.Table == Facts).Select(m => m.Value))
            toBeCopied.TryAdd(move.To, move.Line);
        var staying = toBeCopied.Keys.Except(_taken.Ids("Names")).ToList();
        foreach (var name in (await NameDescriptorCopy.NotCopiedAsync(db, order.JurisdictionId, staying, cancellationToken)).Order())
            Refuse(toBeCopied[name], DescriptionsNotCopied);

        var rows = await _tables.SelectAsync(list, list.Column("SubjectId"), names.Keys, [list.Column("SubjectId")], cancellationToken);
        await _walk.FollowAsync(_taken, rows.Select(row => (list.Name, CourtOrderTables.ToGuid(row[0]), names[CourtOrderTables.ToGuid(row[^1])])), null, Follows, cancellationToken);
    }

    /// <summary>
    /// What a name record shows of a field that has no fact yet, as its first one (1.29, D5), before the order writes another beside it. A save writes it with the first
    /// change, and only where there is no fact: without this what the record has said since it was made would be in no history once it changes.
    /// </summary>
    private async Task WriteFirstAsync(Guid nameId, string key, CancellationToken cancellationToken)
    {
        if (await db.IndexFacts.IgnoreQueryFilters().AsNoTracking().AnyAsync(f => f.SubjectId == nameId && f.ItemId == null && f.Field == key, cancellationToken))
            return;
        var (name, _, _) = await PersonNowAsync(nameId, cancellationToken);
        if (await NameDescriptorFacts.FirstAsync(db, name, IndexFactCatalog.Find(MasterIndexTypes.Name, key)!, cancellationToken) is { } first)
            await _tables.InsertAsync(_tables[Facts], _tables.ColumnsOf(_tables[Facts], first), cancellationToken);
    }

    /// <summary>
    /// The same report gave the person the same on the same day, and no merge did: one that a merge brought is not theirs any more once that is undone. What another
    /// report says too is no reason to leave it out: each stands when the other goes.
    /// </summary>
    private async Task<bool> HasSameFactAsync(CourtOrderTable facts, Guid person, Dictionary<string, object?> row, CancellationToken cancellationToken)
    {
        string[] same = [.. new[]
        {
            nameof(IndexFact.Field), nameof(IndexFact.Value), nameof(IndexFact.EarliestOn), nameof(IndexFact.LatestOn), nameof(IndexFact.Origin), nameof(IndexFact.SourceOwnerId),
        }.Select(facts.Column)];
        return (await _tables.WholeAsync(facts, facts.Column("SubjectId"), [person], cancellationToken)).Values.Any(theirs => same.All(column => Equals(theirs[column], row[column])));
    }
}
