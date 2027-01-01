using System.Collections.Frozen;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.History;

/// <summary>
/// Which of the values an edit gives a name are the ones of a proposal that waits on it (roadmap 1.29, D4). The form copies a proposal into an ordinary
/// edit and marks it applied afterwards, in a request of its own, so the edit is the only place where the two can be told together: a value is the
/// proposal's when it is the value proposed.
/// </summary>
public static class NameProposalOrigins
{
    /// <summary>The properties of a proposal and the name's own of the same name. <c>IndexFactCatalogTests</c> fails when one has no counterpart.</summary>
    private static readonly FrozenDictionary<PropertyInfo, PropertyInfo> Proposed = typeof(NameProposedValues).GetProperties()
        .Where(p => p.CanWrite)
        .ToFrozenDictionary(p => p, p => typeof(Name).GetProperty(p.Name)
            ?? throw new InvalidOperationException($"A name has no {p.Name}, which a proposal can hold."));

    /// <summary>What a proposal proposes for a property of a name; null where it proposes nothing for it, or the property can't be proposed.</summary>
    internal static object? ProposedFor(NameProposedValues values, string property) => ByName.GetValueOrDefault(property)?.GetValue(values);

    private static readonly FrozenDictionary<string, PropertyInfo> ByName = Proposed.Keys.ToFrozenDictionary(p => p.Name, StringComparer.Ordinal);

    public static async Task SayAsync(IApplicationDbContext db, Name name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(name);

        var names = await NamesShownOnAsync(db, name.Id, cancellationToken);
        var waiting = await db.NameProposedUpdates.AsNoTracking()
            .Where(p => names.Contains(p.NameId) && p.Status == NameProposedUpdateStatuses.Pending)
            .OrderByDescending(p => p.ProposedAtUtc).Select(p => new { p.Id, p.Values }).ToListAsync(cancellationToken);
        // The oldest is said last, so where two propose the same value it is the one whose value this was first.
        foreach (var proposal in waiting)
            name.HistoryOrigins.OfProperties(
                Proposed.Where(p => p.Key.GetValue(proposal.Values) is { } value && Same(value, p.Value.GetValue(name))).Select(p => p.Key.Name).ToList(),
                IndexFactOrigin.Proposal(proposal.Id));
    }

    private static bool Same(object proposed, object? held) =>
        proposed is string words ? string.Equals(words.Trim(), held as string, StringComparison.Ordinal) : proposed.Equals(held);

    /// <summary>
    /// The name and every record merged into it, directly or through a chain of merges: their proposals wait on its page. The chain is short in
    /// practice; the cap stops a damaged cycle from looping.
    /// </summary>
    internal static async Task<HashSet<Guid>> NamesShownOnAsync(IApplicationDbContext db, Guid nameId, CancellationToken cancellationToken)
    {
        var ids = new HashSet<Guid> { nameId };
        var frontier = new List<Guid> { nameId };
        for (var depth = 0; depth < 20 && frontier.Count > 0; depth++)
        {
            var parents = frontier;
            frontier = (await db.Names
                    .Where(n => n.MergedIntoNameId != null && parents.Contains(n.MergedIntoNameId.Value))
                    .Select(n => n.Id)
                    .ToListAsync(cancellationToken))
                .Where(ids.Add)
                .ToList();
        }

        return ids;
    }
}
