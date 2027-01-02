using System.Collections.Frozen;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.History;

/// <summary>Where a value of a name's own field came from, as far as an order has to follow it (roadmap 1.29, D13 and D15).</summary>
/// <param name="MergeId">The merge in force that gave it, or a part of it, to the name.</param>
/// <param name="ProposalId">The proposed update that says the same of a part of it.</param>
/// <param name="FirstOnNameId">The name record a part of it was first recorded on, where the merge alone does not lead there.</param>
public sealed record NameValueOrigin(Guid? MergeId, Guid? ProposalId, Guid? FirstOnNameId);

/// <summary>
/// Which of the values a name's own fields hold were given by a merge, or were proposed (roadmap 1.29, D13). Told from what the merges and the proposals
/// say themselves, property by property, and not from the facts: so it is known of a merge older than the store, and an edit that repeats one part of a
/// value is not taken for a repetition of the other. A value is the merge's as long as the field holds it, whoever typed it again meanwhile: that is how
/// undoing the merge finds it too (<see cref="Name.Unmerge"/>).
/// </summary>
public sealed class NameValueOrigins
{
    /// <param name="Making">This save makes it: what the record said before is not from it.</param>
    /// <param name="Undoing">This save undoes it: what the record says now is not from it any more.</param>
    /// <param name="UndoneAtUtc">Null unless those undone since were asked for.</param>
    private sealed record Given(
        Guid MergeId, Guid SurvivorId, Guid RetiredId, DateTime AtUtc, IReadOnlyDictionary<string, string> Values, bool Making = false, bool Undoing = false,
        DateTime? UndoneAtUtc = null)
    {
        /// <summary>What was recorded at that moment can be from it. A merge writes what it took down with a time read just before its own.</summary>
        public bool StoodAt(DateTime utc) => AtUtc <= utc + BeforeItsOwnTime && !(UndoneAtUtc <= utc);
    }

    /// <summary>How much older than the merge itself what it wrote can say it is.</summary>
    internal static readonly TimeSpan BeforeItsOwnTime = TimeSpan.FromMinutes(1);

    private readonly List<Given> _given = [];
    private readonly List<(Guid Id, Guid NameId, DateTime AtUtc, NameProposedValues Values)> _proposed = [];

    private NameValueOrigins() { }

    /// <summary>The fields of a name, by the property a merge names them with.</summary>
    private static readonly FrozenDictionary<string, (IndexFactField Field, IndexFactPart Part)> ByProperty = IndexFactCatalog.Of(typeof(Name))
        .SelectMany(f => f.Parts.Select(p => (Field: f, Part: p))).ToFrozenDictionary(x => x.Part.Property, StringComparer.Ordinal);

    /// <summary>The field of the catalog that a merge's entry is about.</summary>
    internal static IndexFactField? FieldOf(string? property) =>
        property is not null && ByProperty.TryGetValue(property, out var x) ? x.Field : null;

    /// <summary>A value as a merge writes it down (<see cref="Name.MergeValue"/>), the way a fact writes it; null where it is blank.</summary>
    internal static string? AsFact(string property, string? merged) =>
        string.IsNullOrWhiteSpace(merged) || ByProperty[property].Part.Kind == IndexFactPartKind.Mark && merged != "true" ? null : merged.Trim();

    /// <summary>What a merge gave the survivor, by the property, as a fact writes it.</summary>
    public static IReadOnlyDictionary<string, string> GivenBy(NameMerge merge)
    {
        ArgumentNullException.ThrowIfNull(merge);
        return Written(merge.EntriesOf(NameMergeEntryKinds.Field).Select(e => (e.FieldKey, e.MergedValue)));
    }

    private static Dictionary<string, string> Written(IEnumerable<(string? Key, string? Value)> entries)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in entries)
            if (FieldOf(key) is not null && AsFact(key!, value) is { } written)
                values[key!] = written;
        return values;
    }

    /// <param name="underWay">The merges that the save under way makes or undoes, which the database does not say yet.</param>
    /// <param name="undoneToo">With the merges undone since, for what was recorded while they stood: then <see cref="Of"/> is asked for the moment.</param>
    public static async Task<NameValueOrigins> ReadAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> jurisdictions, IReadOnlyCollection<Guid> names, IReadOnlyCollection<NameMerge> underWay,
        CancellationToken cancellationToken, bool undoneToo = false)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(underWay);

        var origins = new NameValueOrigins();
        origins._given.AddRange(underWay.Select(m =>
            new Given(m.Id, m.SurvivorNameId, m.RetiredNameId, m.MergedAtUtc, GivenBy(m), Making: !m.IsUndone, Undoing: m.IsUndone)));
        var known = underWay.Select(m => m.Id).ToList();

        // Down through the merges, as what a record got from another may have come to that one the same way. The chain is short in practice; the cap stops
        // a damaged cycle from looping.
        var seen = names.ToHashSet();
        var frontier = seen.ToList();
        for (var depth = 0; depth < 20 && frontier.Count > 0; depth++)
        {
            var into = frontier;
            var found = await db.NameMerges.IgnoreQueryFilters([QueryFilterNames.Jurisdiction]).AsNoTracking()
                .Where(m => jurisdictions.Contains(m.JurisdictionId) && into.Contains(m.SurvivorNameId) && (undoneToo || m.UnmergedAtUtc == null) && !known.Contains(m.Id))
                .Select(m => new
                {
                    m.Id, m.SurvivorNameId, m.RetiredNameId, m.MergedAtUtc, m.UnmergedAtUtc,
                    Fields = m.Entries.Where(e => e.Kind == NameMergeEntryKinds.Field && e.MergedValue != null).Select(e => new { e.FieldKey, e.MergedValue }).ToList(),
                }).ToListAsync(cancellationToken);
            origins._given.AddRange(found.Select(m =>
                new Given(m.Id, m.SurvivorNameId, m.RetiredNameId, m.MergedAtUtc, Written(m.Fields.Select(f => (f.FieldKey, f.MergedValue))), UndoneAtUtc: m.UnmergedAtUtc)));
            frontier = origins._given.Where(g => into.Contains(g.SurvivorId)).Select(g => g.RetiredId).Where(seen.Add).ToList();
        }

        // Those of a record that was merged in wait on the survivor's page and are taken there. Whatever became of one: an order takes them all (1.20).
        var all = seen.ToList();
        origins._proposed.AddRange((await db.NameProposedUpdates.IgnoreQueryFilters([QueryFilterNames.Jurisdiction]).AsNoTracking()
                .Where(p => jurisdictions.Contains(p.JurisdictionId) && all.Contains(p.NameId)).OrderBy(p => p.ProposedAtUtc).ThenBy(p => p.Id)
                .Select(p => new { p.Id, p.NameId, p.ProposedAtUtc, p.Values }).ToListAsync(cancellationToken))
            .Select(p => (p.Id, p.NameId, p.ProposedAtUtc, p.Values)));
        return origins;
    }

    /// <summary>
    /// Where a value came from. A fact has room for one merge and one further record: the parts are asked in the order of the catalog, a number before its
    /// extension, so what would say whose it is comes first.
    /// </summary>
    /// <param name="parts">The parts of the value by their property, as a fact writes them.</param>
    /// <param name="before">It is what the record said before the save under way.</param>
    /// <param name="madeBy">The merge that makes the fact, or whose undoing does.</param>
    /// <param name="atUtc">When the value was recorded, where that is long past: only what there was by then can have given it.</param>
    public NameValueOrigin Of(Guid nameId, IReadOnlyDictionary<string, string> parts, bool before, Guid? madeBy = null, DateTime? atUtc = null)
    {
        ArgumentNullException.ThrowIfNull(parts);

        var counted = _given.Where(g => (before ? !g.Making : !g.Undoing) && (atUtc is not { } then || g.StoodAt(then))).OrderByDescending(g => g.AtUtc).ToList();
        var mergeId = madeBy;
        var leadsTo = _given.Find(g => g.MergeId == madeBy)?.RetiredId;
        Guid? proposalId = null, firstOn = null;
        foreach (var (property, value) in parts.OrderBy(p => PlaceOf(p.Key)))
        {
            bool Says(IReadOnlyDictionary<string, string> values) => values.GetValueOrDefault(property) == value;
            var at = nameId;
            var through = new HashSet<Guid> { nameId };
            while (counted.Find(g => g.SurvivorId == at && Says(g.Values)) is { } given && through.Add(given.RetiredId))
            {
                if (mergeId is null)
                    (mergeId, leadsTo) = (given.MergeId, given.RetiredId);
                at = given.RetiredId;
            }
            if (at != nameId && at != leadsTo)
                firstOn ??= at;
            proposalId ??= ProposalOf(nameId, property, value, counted, atUtc);
        }
        return new NameValueOrigin(mergeId, proposalId, firstOn);
    }

    private static int PlaceOf(string property) => ByProperty.TryGetValue(property, out var x) ? x.Field.Parts.ToList().IndexOf(x.Part) : int.MaxValue;

    /// <summary>The oldest proposal of the name, or of a record merged into it, that says this: whose value it was first.</summary>
    private Guid? ProposalOf(Guid nameId, string property, string value, List<Given> counted, DateTime? atUtc)
    {
        if (_proposed.Count == 0 || !ByProperty.TryGetValue(property, out var field))
            return null;
        var names = new HashSet<Guid> { nameId };
        for (var more = true; more;)
            more = counted.Count(g => names.Contains(g.SurvivorId) && names.Add(g.RetiredId)) > 0;
        foreach (var (id, of, proposedAtUtc, values) in _proposed)
            if (names.Contains(of) && !(proposedAtUtc > atUtc) && IndexFactCatalog.Write(field.Part.Kind, NameProposalOrigins.ProposedFor(values, property)) == value)
                return id;
        return null;
    }
}
