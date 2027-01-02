using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;

namespace Modules.Records.Application.History;

/// <summary>
/// Which of the facts of a field is the newest, for what the record itself shows (roadmap 1.29, D12). Who may see a fact is another question, which a
/// reader asks first (D15): what a record shows is the same for everybody.
/// </summary>
public static class IndexFactOrder
{
    private static readonly HashSet<string> ChosenOnTheRecord =
        new([IndexFactKinds.Changed, IndexFactKinds.Filled, IndexFactKinds.Emptied, IndexFactKinds.Merged, IndexFactKinds.Unmerged], StringComparer.Ordinal);

    /// <summary>The facts of one field, the oldest first and last the one the record shows.</summary>
    /// <param name="facts">All of one field of one record, or of one of its detail rows.</param>
    /// <param name="days">Of the agencies that recorded them.</param>
    public static IReadOnlyList<IndexFact> ByWhatTheRecordShows(IEnumerable<IndexFact> facts, IndexFactDays days) =>
        Counted(facts, days).Select(x => x.Fact).ToList();

    /// <summary>The same, each with the day it counts from among the others; null where nothing is known of when it was.</summary>
    public static IReadOnlyList<(IndexFact Fact, DateOnly? Day)> Counted(IEnumerable<IndexFact> facts, IndexFactDays days)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(days);

        var counted = new List<(IndexFact Fact, DateOnly? Day)>();
        DateOnly? newest = null;
        foreach (var fact in facts.OrderBy(f => f.RecordedAtUtc).ThenByDescending(f => f.Kind == IndexFactKinds.First))
        {
            // What a merge took keeps its date, and was chosen for the record the day it was merged.
            var byMerge = fact.Kind is IndexFactKinds.Merged or IndexFactKinds.Unmerged;
            var day = byMerge ? days.Of(fact.JurisdictionId, fact.RecordedByAgencyId, fact.RecordedAtUtc) : IndexFactDate.Of(fact).CountsFrom;
            // Somebody chose it on the record itself, so it is newer than all the record had by then, also where theirs is the agency in the earlier zone.
            if (ChosenOnTheRecord.Contains(fact.Kind) && (byMerge || fact.DateBasis == IndexFactDateBases.Recorded) && newest > day)
                day = newest;
            counted.Add((fact, day));
            if (!(newest >= day))
                newest = day ?? newest;
        }
        // By when it was recorded where the days are the same: the order they are in, which the sort keeps.
        return counted.OrderBy(x => x.Day ?? DateOnly.MinValue).ToList();
    }

    /// <summary>A record can show it: not in error, undone, closed, ended, kept beside a record of somebody else, or from a sealed report.</summary>
    /// <param name="sealedReports">See <see cref="SealedReportsAsync"/>.</param>
    /// <param name="butForLine">A line of an order that seals: what it closed counts as open, as once its seal is lifted. Null for none.</param>
    public static bool IsOpen(IndexFact fact, IReadOnlySet<Guid> sealedReports, Guid? butForLine = null)
    {
        ArgumentNullException.ThrowIfNull(fact);
        return fact.InErrorAtUtc is null && IsOpenIfRight(fact, sealedReports, butForLine);
    }

    /// <summary>The same but for whether it is in error: a mark holds only while the correction that set it is there and may be read (D8).</summary>
    public static bool IsOpenIfRight(IndexFact fact, IReadOnlySet<Guid> sealedReports, Guid? butForLine = null)
    {
        ArgumentNullException.ThrowIfNull(fact);
        ArgumentNullException.ThrowIfNull(sealedReports);
        return fact is { UndoneAtUtc: null, EndEarliestOn: null, EndLatestOn: null, BesideOnly: false }
            && (fact.ClosedByOrderLineId is null || fact.ClosedByOrderLineId == butForLine)
            && !IsFrom(fact.SourceOwnerId) && !IsFrom(fact.AlsoSourceOwnerId);

        bool IsFrom(Guid? report) => report is { } id && sealedReports.Contains(id);
    }

    /// <summary>Of the reports that gave these facts, the sealed ones, whoever asks: a record shows nobody what a sealed report gave it.</summary>
    public static Task<IReadOnlySet<Guid>> SealedReportsAsync(IApplicationDbContext db, IEnumerable<IndexFact> facts, CancellationToken cancellationToken) =>
        SealedReportsAsync(db, facts.SelectMany(f => new[] { f.SourceOwnerId, f.AlsoSourceOwnerId }), cancellationToken);

    /// <summary>Which of <paramref name="reportIds"/> are sealed.</summary>
    public static async Task<IReadOnlySet<Guid>> SealedReportsAsync(
        IApplicationDbContext db, IEnumerable<Guid?> reportIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var reports = reportIds.OfType<Guid>().Distinct().ToList();
        return reports.Count == 0
            ? new HashSet<Guid>()
            : await db.RestrictedRecords.IgnoreQueryFilters([QueryFilterNames.Jurisdiction, QueryFilterNames.Agency]).AsNoTracking()
                .Where(r => reports.Contains(r.RecordId) && (r.Restrictions & (int)RecordRestrictions.Sealed) != 0)
                .Select(r => r.RecordId).ToHashSetAsync(cancellationToken);
    }
}
