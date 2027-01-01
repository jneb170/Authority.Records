using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.History;

/// <param name="NameId">The employer or the contact that the fact is about.</param>
/// <param name="NamedThen">The records that its row named then instead: the ones that one had been merged into.</param>
internal sealed record IndexFactNameMeant(Guid NameId, IReadOnlySet<Guid> NamedThen);

/// <summary>Which employer or contact a detail row, and what it said before, is about (roadmap 1.29, D13).</summary>
internal static class IndexFactNames
{
    public static Guid? OtherNameOf(NameProfileItem row) => row switch
    {
        NameEmployer employer => employer.EmployerNameId,
        NameOrganizationContact contact => contact.ContactNameId,
        _ => null,
    };

    /// <summary>
    /// A merge points every employer and contact row at the record that stays, and its undoing points them back: the same one all along, so neither wrote a fact (D13). What was
    /// typed on such a row between the two names the record it was never about.
    /// </summary>
    /// <param name="facts">Every fact of these rows: when the first value of one was written down is told by the others.</param>
    /// <param name="now">By the row, whom it names now.</param>
    /// <returns>By the fact, whom it means, where that is not the one it names.</returns>
    public static async Task<IReadOnlyDictionary<Guid, IndexFactNameMeant>> MeantAsync(
        IApplicationDbContext db, IReadOnlyCollection<IndexFact> facts, IReadOnlyDictionary<Guid, Guid?> now, CancellationToken cancellationToken)
    {
        var said = new Dictionary<Guid, IndexFactNameMeant>();
        // One that still names the record which stayed was not pointed back.
        var others = facts.Where(f => f.ItemId is { } row && f.RefersToNameId is not null && f.RefersToNameId != now.GetValueOrDefault(row)).ToList();
        var (rows, survivors) = (others.Select(f => f.ItemId!.Value).Distinct().ToList(), others.Select(f => f.RefersToNameId!.Value).ToHashSet());
        string[] kinds = [NameMergeEntryKinds.EmployerReference, NameMergeEntryKinds.OrganizationContactReference];
        var back = new List<(Guid Row, IndexMergeSpan Span)>();
        var asked = survivors.ToList();
        for (var hop = 0; hop < NameHistoryReader.MaxMerges && asked.Count > 0; hop++)
        {
            var found = await db.NameMerges.AsNoTracking().Where(m => asked.Contains(m.SurvivorNameId) && m.UnmergedAtUtc != null)
                .SelectMany(m => m.Entries.Where(e => e.ItemId != null && rows.Contains(e.ItemId.Value) && kinds.Contains(e.Kind)),
                    (m, e) => new { Row = e.ItemId!.Value, m.MergedAtUtc, m.UnmergedAtUtc, m.RetiredNameId, m.SurvivorNameId }).ToListAsync(cancellationToken);
            back.AddRange(found.Select(x => (x.Row, new IndexMergeSpan(x.MergedAtUtc, x.UnmergedAtUtc, x.RetiredNameId, x.SurvivorNameId))));
            asked = [.. found.Select(x => x.RetiredNameId).Where(survivors.Add)];
        }
        foreach (var fact in others)
        {
            var (row, meant) = (fact.ItemId!.Value, fact.RefersToNameId!.Value);
            // What the row said first was written down with the first change of it, whatever moment it is of.
            var writtenAtUtc = fact.Kind != IndexFactKinds.First ? fact.RecordedAtUtc
                : facts.Where(f => f.ItemId == row && f.Kind != IndexFactKinds.First).Select(f => f.RecordedAtUtc).DefaultIfEmpty(fact.RecordedAtUtc).Min();
            var through = new HashSet<Guid> { meant };
            while (back.Find(b => b.Row == row && b.Span.To == meant && b.Span.Holds(writtenAtUtc)) is { Span: { } span } && through.Add(span.From))
                meant = span.From;
            if (meant == fact.RefersToNameId)
                continue;
            through.Remove(meant);
            said[fact.Id] = new IndexFactNameMeant(meant, through);
        }
        return said;
    }
}
