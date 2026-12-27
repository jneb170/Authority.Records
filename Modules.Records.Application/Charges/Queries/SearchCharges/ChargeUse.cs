using System.Collections.Concurrent;
using System.Numerics;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Charges.Queries.SearchCharges;

/// <summary>
/// How much an agency used each charge, for the order of its pickers (post-MVP item 11, <c>Documents/specs/charge-search.md</c>,
/// "The agency's order"). A charge counts once it is named on <see cref="Least"/> of the agency's incidents, arrests and
/// citations of the last 12 months, and then by doubling steps (10, 20, 40, 80 and so on), so a few early arrests do not
/// reshuffle the list. A record that carries a restriction (juvenile, sensitive, sealed, internal, held for a court order, kept
/// from the public) is not counted, so the order never tells anybody that one exists. A record is dated by its own
/// date (occurred, arrested, issued), never by when the charge was linked: an import of old records must not look like this
/// year's work. A charge is told by <see cref="ChargeKey"/>, never by a row's id, so use survives a new state list.
/// <para>
/// The counts are the same for every user of the agency: they are read past the reader's own permissions and scope, since an
/// order that changed with who asks would tell what each may see, and restricted records are left out for everybody. Only the
/// steps are kept; no count, date or record leaves this class.
/// </para>
/// </summary>
internal static class ChargeUse
{
    /// <summary>The fewest records of the last 12 months for a charge's use to count.</summary>
    public const int Least = 10;

    /// <summary>0 under <see cref="Least"/>; then 1 for 10 to 19, 2 for 20 to 39, 3 for 40 to 79 and so on.</summary>
    public static int Step(int records) => records < Least ? 0 : 1 + BitOperations.Log2((uint)(records / Least));

    /// <summary>The 12 months of whole days that end the day before <paramref name="today"/>.</summary>
    public static (DateOnly First, DateOnly Last) Window(DateOnly today)
    {
        var last = today.AddDays(-1);
        return (last.AddYears(-1).AddDays(1), last);
    }

    /// <summary>Each used charge's step, by <see cref="ChargeKey"/>; a charge under <see cref="Least"/> is left out.</summary>
    public static async Task<IReadOnlyDictionary<string, int>> StepsAsync(
        IApplicationDbContext db, Guid agencyId, DateOnly today, TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        var (first, last) = Window(today);
        // An arrest's and a citation's date are wall-clock times in the agency's zone; an incident's are instants.
        var fromLocal = first.ToDateTime(TimeOnly.MinValue);
        var toLocal = last.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var fromUtc = StartOfDayUtc(first, zone);
        var toUtc = StartOfDayUtc(last.AddDays(1), zone);

        var records = new Dictionary<string, int>(StringComparer.Ordinal);
        void Count(string? stateCode, string? statuteCode, string? statuteCitation, string offenseName, int count)
        {
            var key = ChargeKey.Of(stateCode, statuteCode, statuteCitation, offenseName);
            records[key] = records.GetValueOrDefault(key) + count;
        }

        // One lift of the Visibility filter covers the whole query (EF Core switches a named filter off for every set in
        // it): the records' deleted-row and tenant filters stay on, the agency is asked for by name, and a restricted record is
        // left out by its mark (RestrictedRecords), whoever asks.
        var incidents = await (
            from link in db.IncidentChargeLinks.IgnoreQueryFilters([QueryFilterNames.Visibility])
            join record in db.Incidents on link.IncidentId equals record.Id
            join charge in db.Charges on link.ChargeId equals charge.Id
            where record.AgencyId == agencyId
                  && !db.RestrictedRecords.Any(r => r.RecordId == record.Id && r.Restrictions != 0)
                  && ((record.OccurredOn != null && record.OccurredOn >= fromUtc && record.OccurredOn < toUtc)
                      || (record.OccurredOn == null && (record.ReportedOnUtc ?? record.CreatedAt) >= fromUtc
                          && (record.ReportedOnUtc ?? record.CreatedAt) < toUtc))
            group link by new { charge.DpsOffenseCode, charge.StatuteCode, charge.StatuteCitation, charge.OffenseName } into used
            select new { used.Key, Records = used.Select(l => l.IncidentId).Distinct().Count() })
            .ToListAsync(cancellationToken);
        foreach (var row in incidents)
            Count(row.Key.DpsOffenseCode, row.Key.StatuteCode, row.Key.StatuteCitation, row.Key.OffenseName, row.Records);

        var arrests = await (
            from link in db.ArrestChargeLinks.IgnoreQueryFilters([QueryFilterNames.Visibility])
            join record in db.Arrests on link.ArrestId equals record.Id
            join charge in db.Charges on link.ChargeId equals charge.Id
            where record.AgencyId == agencyId
                  && !db.RestrictedRecords.Any(r => r.RecordId == record.Id && r.Restrictions != 0)
                  && record.ArrestedAt >= fromLocal && record.ArrestedAt < toLocal
            group link by new { charge.DpsOffenseCode, charge.StatuteCode, charge.StatuteCitation, charge.OffenseName } into used
            select new { used.Key, Records = used.Select(l => l.ArrestId).Distinct().Count() })
            .ToListAsync(cancellationToken);
        foreach (var row in arrests)
            Count(row.Key.DpsOffenseCode, row.Key.StatuteCode, row.Key.StatuteCitation, row.Key.OffenseName, row.Records);

        var citations = await (
            from link in db.CitationChargeLinks.IgnoreQueryFilters([QueryFilterNames.Visibility])
            join record in db.Citations on link.CitationId equals record.Id
            join charge in db.Charges on link.ChargeId equals charge.Id
            where record.AgencyId == agencyId
                  && !db.RestrictedRecords.Any(r => r.RecordId == record.Id && r.Restrictions != 0)
                  && record.IssueDate >= fromLocal && record.IssueDate < toLocal
            group link by new { charge.DpsOffenseCode, charge.StatuteCode, charge.StatuteCitation, charge.OffenseName } into used
            select new { used.Key, Records = used.Select(l => l.CitationId).Distinct().Count() })
            .ToListAsync(cancellationToken);
        foreach (var row in citations)
            Count(row.Key.DpsOffenseCode, row.Key.StatuteCode, row.Key.StatuteCitation, row.Key.OffenseName, row.Records);

        return records
            .Select(r => (r.Key, Step: Step(r.Value)))
            .Where(r => r.Step > 0)
            .ToDictionary(r => r.Key, r => r.Step, StringComparer.Ordinal);
    }

    /// <summary>Midnight of <paramref name="day"/> in the zone, as an instant; where the clocks skip midnight, the first time after it.</summary>
    private static DateTime StartOfDayUtc(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue);
        while (zone.IsInvalidTime(local))
            local = local.AddMinutes(30);
        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }
}

/// <summary>
/// Each agency's use of its charges, worked out once a day by the first search that needs it and kept in memory until the
/// agency's next day, so officers see the same order all day and a record saved at noon moves nothing until tomorrow. Nothing
/// is stored: a restart, or a second instance, works it out afresh, and may differ by what was entered since about earlier
/// days (accepted: <c>Documents/specs/charge-search.md</c>). One instance for the application.
/// </summary>
public sealed class ChargeUseCache
{
    private readonly ConcurrentDictionary<Guid, (DateOnly Day, IReadOnlyDictionary<string, int> Steps)> _byAgency = new();

    internal async Task<IReadOnlyDictionary<string, int>> GetAsync(
        Guid agencyId, DateOnly today, Func<Task<IReadOnlyDictionary<string, int>>> workOut)
    {
        if (_byAgency.TryGetValue(agencyId, out var kept) && kept.Day == today)
            return kept.Steps;

        // Two searches at the turn of the day may both work it out: the same records give the same answer.
        var steps = await workOut();
        _byAgency[agencyId] = (today, steps);
        return steps;
    }
}
