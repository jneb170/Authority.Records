using System.Globalization;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Shared.Infrastructure.Audit;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// The audit trail (roadmap 1.20 PR 9, D31): the entries stay, with who did what kind of thing and when, and lose what they say of what went.
/// </summary>
internal sealed partial class CourtOrderRemoval
{
    private Dictionary<(string RecordType, long Number), Guid> _numbers = [];

    /// <summary>Who was taken out of each record that stays, for the second look as well (<see cref="CourtOrderAfterCommit.Knows"/>).</summary>
    private IReadOnlyList<AuditPersonOnRecord> _peopleTakenOut = [];

    /// <summary>
    /// The records' numbers, read before they go: a request can name a record by its number alone. A case has none of its own:
    /// it goes by its incident's, and an entry names it by its id.
    /// </summary>
    private async Task<Dictionary<(string RecordType, long Number), Guid>> NumbersAsync(CancellationToken cancellationToken)
    {
        var numbers = new Dictionary<(string, long), Guid>();
        foreach (var (name, type) in SubjectTables.Except(["Cases"]).Select(t => (t, TypeOf(t))).Append(("Narratives", AuditSubjects.Narrative)))
        {
            var table = _tables[name];
            foreach (var row in await _tables.SelectAsync(table, table.KeyColumns[0], _taken.Ids(name), [table.Column("RecordNumber")], cancellationToken))
                numbers[(type, Convert.ToInt64(row[^1], CultureInfo.InvariantCulture))] = _taken.LineOf(name, CourtOrderTables.ToGuid(row[0]));
        }
        return numbers;
    }

    /// <summary>Empties the entries, now that what they name is gone.</summary>
    private async Task<IReadOnlyList<AuditTombstoneCount>> EmptyAuditAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await ReplaceInAuditAsync(cancellationToken);
        }
        catch (Exception exception) when (IsRace(exception))
        {
            // The sealer and retention write to the same entries, each in an order of its own: the database lets one of two that wait for each other go on.
            throw CaughtUp(exception);
        }
    }

    private async Task<IReadOnlyList<AuditTombstoneCount>> ReplaceInAuditAsync(CancellationToken cancellationToken)
    {
        // Removed again after a restore, a report the person was out of already lost what was said of it then. What was done to it since stays, unless the
        // report itself is as it was before the order.
        var lines = _lines.Where(l => l.AreRowsBack).Select(l => l.Id).ToHashSet();
        var changed = _rowsCleared.Select(r => KeyValuePair.Create(r.Key, r.Value.Line)).Concat(_changedByText.Select(c => KeyValuePair.Create(c.Key.Id, c.Value)))
            .Where(c => lines.Contains(c.Value)).DistinctBy(c => c.Key).ToDictionary();
        var read = CourtOrderTrail.Read(_textsJournaled.Where(t => lines.Contains(t.Line)).Select(t => (t.Line, t.Text)));
        if (order.Again)
        {
            // Nobody reads anything the second time: the journal says which texts were read.
            var journaled = _lines.Where(l => l.AreRowsBack).SelectMany(l => l.Journaled!.Contents.Select(c => new CourtOrderTrail.Line(l.Id, l.Disposition, c))).ToList();
            foreach (var (id, line) in await CourtOrderTrail.ChangedAsync(db, _walk, order.OrderId, journaled, cancellationToken))
                changed.TryAdd(id, line);
            read = CourtOrderTrail.Read(journaled);
        }
        _peopleTakenOut = await CourtOrderTrail.WithNumbersAsync(db, _reportsCleared.Values.SelectMany(r => r.People.Select(name => new AuditPersonOnRecord(name, r.Incident, r.Line)))
            .Concat(_casesCleared.SelectMany(c => c.Value.People.Select(name => new AuditPersonOnRecord(name, c.Key, c.Value.Line))))
            .Concat(_identities.Values.SelectMany(i => i.People.Select(name => new AuditPersonOnRecord(name, i.Record, i.Line.Id))))
            // One that names no arrest is on a case the order may leave as it is, and its packet's entry lists the defendant beside it.
            .Concat(_filingsMoved.SelectMany(f => PeopleOf(f.Value).Select(name => new AuditPersonOnRecord(name, f.Key, f.Value))))
            .Where(p => lines.Contains(p.Key)), cancellationToken);
        return await tombstones.ReplaceAsync(db, new AuditTombstoneRequest(order.JurisdictionId)
        {
            Removed = await CourtOrderTrail.GoneAsync(_tables, _taken, cancellationToken),
            Numbers = _numbers,
            Changed = changed,
            Read = read,
            Asked = _asked.Where(a => lines.Contains(a.Value)).ToDictionary(),
            PastValues = _pastValues.Where(v => lines.Contains(v.Value)).ToDictionary(),
            Texts = CourtOrderTrail.TextFields(db, _tables),
            ChangedBeforeUtc = DateTime.UtcNow,
            PlainMessages = CourtOrderStoreCatalog.PlainAuditMessages,
            WithWhatWasAsked = true,
            CountedFor = order.AgencyId,
            People = _peopleTakenOut,
        }, cancellationToken);
    }
}
