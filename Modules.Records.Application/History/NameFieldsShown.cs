using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.History;

/// <summary>
/// What the own fields of a name show once an order has taken some of what its history says (roadmap 1.29, D12). Only what the record shows because of a fact that
/// goes is chosen again: a field that shows something else is left as it is, also where it shows less than its newest fact says, as an order changes no more of a
/// person's record than it must.
/// </summary>
public static class NameFieldsShown
{
    /// <summary>Without them there is no record: where nothing else is left to say, they stay.</summary>
    private static readonly string[] NeverBlank = [nameof(Name.NameType), nameof(Name.LastOrBusinessName)];

    private static readonly IReadOnlySet<Guid> NoReports = new HashSet<Guid>();

    /// <summary>What changes of the record, by property, as a fact writes it; null where the property is emptied.</summary>
    /// <param name="shows">What the record holds in a property.</param>
    /// <param name="facts">All of the record itself, those that go among them; those of its detail rows are not looked at.</param>
    /// <param name="taken">The facts that go.</param>
    /// <param name="onlyForItsMerge">
    /// Those of them that go with their merge and for no other reason. What a record went back to when a merge was undone names that merge, and is the record's own:
    /// it stays on the record though the fact goes.
    /// </param>
    /// <param name="sealedReports">See <see cref="IndexFactOrder.SealedReportsAsync(Abstractions.IApplicationDbContext, IEnumerable{IndexFact}, CancellationToken)"/>.</param>
    public static IReadOnlyDictionary<string, string?> AfterRemoval(
        Func<string, object?> shows, IEnumerable<IndexFact> facts, IReadOnlySet<Guid> taken, IReadOnlySet<Guid> onlyForItsMerge,
        IReadOnlySet<Guid> sealedReports, IndexFactDays days)
    {
        ArgumentNullException.ThrowIfNull(shows);
        ArgumentNullException.ThrowIfNull(taken);
        ArgumentNullException.ThrowIfNull(onlyForItsMerge);

        var again = new Dictionary<string, string?>(StringComparer.Ordinal);
        var byField = facts.Where(f => f.ItemId is null).ToLookup(f => f.Field, StringComparer.Ordinal);
        foreach (var field in IndexFactCatalog.Of(typeof(Name)))
        {
            var said = byField[field.Key].ToList();
            if (!said.Exists(Goes))
                continue;
            var now = field.ValueOf(shows);
            var left = said.Where(f => !Goes(f) && IndexFactOrder.IsOpen(f, sealedReports)).ToList();
            var shown = Newest(said.Where(f => IndexFactOrder.IsOpen(f, sealedReports)));
            // It can also show a value of an older day than its newest fact, which it never showed: that goes too, unless something that stays says it. What a sealed
            // report gave is asked as well: a name that was sealed by an earlier release can show it still.
            var isOfTaken = (shown is not null && Goes(shown) && Says(shown, now))
                || (!now.IsBlank && said.Exists(f => Goes(f) && IndexFactOrder.IsOpen(f, NoReports) && Says(f, now)) && !left.Exists(f => Says(f, now)));
            if (!isOfTaken)
                continue;

            var newest = Newest(left);
            var parts = field.PartsOf(newest?.Value, newest?.Text);
            if (field.Parts.Any(p => NeverBlank.Contains(p.Property) && !parts.ContainsKey(p.Property)))
                continue;
            var held = field.PartsOf(now);
            foreach (var property in field.Parts.Select(p => p.Property))
                if (parts.GetValueOrDefault(property) is var value && value != held.GetValueOrDefault(property))
                    again[property] = value;
        }
        return again;

        bool Goes(IndexFact fact) => taken.Contains(fact.Id) && !(fact.Kind == IndexFactKinds.Unmerged && onlyForItsMerge.Contains(fact.Id));
        IndexFact? Newest(IEnumerable<IndexFact> of) => IndexFactOrder.ByWhatTheRecordShows(of, days).LastOrDefault();
    }

    private static bool Says(IndexFact fact, IndexFactValue value) => fact.Value == value.Value && fact.Text == value.Text;
}
