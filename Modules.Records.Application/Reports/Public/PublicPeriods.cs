using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Reports.Public;

/// <summary>
/// Public statistics are issued only for a period whose blotters have all closed (the owner's ruling of 4 December, spec
/// 1.21, "Owner's rulings (4 December 2026)"): a table is never prepared or issued while a record it counts for its period can
/// still reach a media blotter, so no table runs ahead of the blotters, and a table and the blotters it can be set against
/// describe the same records.
/// <para>
/// A record reaches the blotter of the day it first leaves Draft (an incident, D3 and D38) or the day it was made (an arrest
/// past Draft, D38). So a period is still being blottered while:
/// <list type="bullet">
/// <item>an incident whose facts would count it in the period (D3: occurred then, or entered then when the occurrence is not
/// known) has not left Draft (a draft, or awaiting its first review), for a table that reads incidents;</item>
/// <item>an incident of the period left Draft today, so it is on today's blotter, which closes when the agency's day ends;</item>
/// <item>an arrest made in the period is still a draft, for a table that reads arrests. Citations are never on a blotter.</item>
/// </list>
/// Each is read to decide, whatever the preparer can open and whatever its restrictions (a sealed or Internal record never
/// reaches a blotter, but once counted a later correction would show it), deleted and voided ones excluded. Nothing is shown:
/// the refusal says which kind of record holds the period open, never how many or which.
/// </para>
/// </summary>
internal static class PublicPeriods
{
    /// <summary>
    /// The margin read around the period before each record's own date is worked out: a date in any zone falls within a day
    /// of the same UTC date.
    /// </summary>
    private const int MarginDays = 2;

    /// <summary>Refuses (<see cref="PublicOutputCodes.PeriodOpen"/>, 422) while the period of <paramref name="table"/> is still being blottered.</summary>
    public static async Task RequireBlottersClosedAsync(
        IApplicationDbContext db, ReportSettings settings, PublicTableDefinition table, string period, DateOnly from, DateOnly to,
        CancellationToken cancellationToken)
    {
        var open = await StillBlotteredAsync(db, settings, table, from, to, cancellationToken);
        if (open.Count > 0)
            throw new DomainException(PublicOutputCodes.PeriodOpen,
                $"{PublicOutputs.PeriodLabel(period, from)} is still being blottered: {string.Join("; ", open)}. Public statistics are " +
                "issued only for a period whose media blotters have all closed. Finish, approve or void its drafts, and prepare the " +
                "table the day after its last report is approved.");
    }

    /// <summary>What holds the period open, one phrase per kind of record; empty when its blotters have all closed.</summary>
    internal static async Task<IReadOnlyList<string>> StillBlotteredAsync(
        IApplicationDbContext db, ReportSettings settings, PublicTableDefinition table, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var agencyId = access.AgencyId;
        var zone = settings.TimeZone;
        bool InPeriod(DateOnly date) => date >= from && date <= to;
        var open = new List<string>();

        if (table.Reads.Contains(Permissions.IncidentRead))
        {
            // Incidents not yet out of Draft whose facts would count them in the period. OccurredOn and CreatedAt are UTC
            // instants; each one's own date is worked out below as its facts will work it out.
            var low = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddDays(-MarginDays);
            var high = to.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddDays(1 + MarginDays);
            var drafts = await db.Incidents.AsNoTracking().ReadToDecide(access)
                .Where(i => !i.IsDeleted && i.Status == RecordStatus.Draft
                            && ((i.OccurredOn != null && i.OccurredOn >= low && i.OccurredOn < high)
                                || (i.OccurredOn == null && i.CreatedAt >= low && i.CreatedAt < high)))
                .Select(i => new { i.OccurredOn, i.OccurredOnOffsetMinutes, i.TimeZoneId, i.CreatedAt })
                .ToListAsync(cancellationToken);
            if (drafts.Any(d => InPeriod(ReportFactBuilder.OccurredDateOf(d.OccurredOn, d.OccurredOnOffsetMinutes, d.TimeZoneId, d.CreatedAt, zone))))
                open.Add("a report of it has not left draft or is waiting for its first review");

            // An incident of the period on today's blotter: the day it first left Draft has not ended.
            var (start, end) = (from.DayNumber, to.DayNumber);
            var today = PublicOutputRules.Today(settings).DayNumber;
            if (await db.IncidentFacts.AsNoTracking()
                    .AnyAsync(f => f.AgencyId == agencyId && f.OccurredDay >= start && f.OccurredDay <= end && f.ApprovedDay >= today, cancellationToken))
                open.Add("a report of it was approved today, so it is on today's blotter, which has not closed");
        }

        if (table.Reads.Contains(Permissions.ArrestRead))
        {
            // ArrestedAt is the wall clock in the arrest's own zone; its date is worked out below as its facts will work it out.
            var low = from.ToDateTime(TimeOnly.MinValue).AddDays(-MarginDays);
            var high = to.ToDateTime(TimeOnly.MinValue).AddDays(1 + MarginDays);
            var drafts = await db.Arrests.AsNoTracking().ReadToDecide(access)
                .Where(a => !a.IsDeleted && a.Status == RecordStatus.Draft && a.ArrestedAt >= low && a.ArrestedAt < high)
                .Select(a => new { a.ArrestedAt, a.ArrestedAtUtc, a.ArrestedAtOffsetMinutes, a.TimeZoneId })
                .ToListAsync(cancellationToken);
            if (drafts.Any(d => InPeriod(ReportFactBuilder.ArrestDateOf(d.ArrestedAt, d.ArrestedAtUtc, d.ArrestedAtOffsetMinutes, d.TimeZoneId, zone))))
                open.Add("an arrest made in it is still a draft");
        }

        return open;
    }
}
