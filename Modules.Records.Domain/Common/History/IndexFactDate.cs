namespace Modules.Records.Domain.Common.History;

/// <summary>What the day of a fact says (roadmap 1.29, D6).</summary>
public static class IndexFactDateBases
{
    /// <summary>It was true that day. When it began to be is not known.</summary>
    public const string Seen = "Seen";

    /// <summary>It began to be true that day.</summary>
    public const string Began = "Began";

    /// <summary>Nothing better is known than the day it was typed.</summary>
    public const string Recorded = "Recorded";

    public static readonly IReadOnlyList<string> All = [Seen, Began, Recorded];
}

/// <summary>
/// When a value was true, and how sure that is (roadmap 1.29, D6): the first and the last day it can have begun to be true. The same day where it is
/// known, no first day for "on or before", neither where nothing is known. Days are the agency's own (<see cref="AgencyTimeZone"/>), never UTC's.
/// </summary>
public sealed record IndexFactDate
{
    public DateOnly? EarliestOn { get; }
    public DateOnly? LatestOn { get; }

    /// <summary>One of <see cref="IndexFactDateBases"/>.</summary>
    public string Basis { get; }

    /// <summary>As an old system wrote it, where the value came with an import.</summary>
    public string? AsWritten { get; }

    private IndexFactDate(DateOnly? earliestOn, DateOnly? latestOn, string basis, string? asWritten = null) =>
        (EarliestOn, LatestOn, Basis, AsWritten) = (earliestOn, latestOn, basis, asWritten);

    /// <summary>The day it counts from among others: the first it can have begun on, and where that is not known the last. Null: nothing is known.</summary>
    public DateOnly? CountsFrom => EarliestOn ?? LatestOn;

    /// <summary>Typed on <paramref name="day"/>, and nothing better is known.</summary>
    public static IndexFactDate RecordedOn(DateOnly day) => new(day, day, IndexFactDateBases.Recorded);

    /// <summary>Typed on <paramref name="day"/> or some day before it.</summary>
    public static IndexFactDate RecordedOnOrBefore(DateOnly day) => new(null, day, IndexFactDateBases.Recorded);

    /// <summary>True on <paramref name="day"/>, as a report of that day says.</summary>
    public static IndexFactDate SeenOn(DateOnly day) => new(day, day, IndexFactDateBases.Seen);

    /// <summary>Nothing is known of when it was.</summary>
    public static readonly IndexFactDate NotKnown = new(null, null, IndexFactDateBases.Recorded);

    /// <summary>The date <paramref name="fact"/> has: what a merge takes keeps it (D13).</summary>
    public static IndexFactDate Of(IndexFact fact)
    {
        ArgumentNullException.ThrowIfNull(fact);
        return new(fact.EarliestOn, fact.LatestOn, fact.DateBasis, fact.DateAsWritten);
    }

    /// <summary>Of two parts of one value, the one that came last: from then they were true together.</summary>
    public static IndexFactDate Later(IndexFactDate one, IndexFactDate other)
    {
        ArgumentNullException.ThrowIfNull(one);
        ArgumentNullException.ThrowIfNull(other);
        return other.CountsFrom is { } day && !(one.CountsFrom >= day) ? other : one;
    }
}
