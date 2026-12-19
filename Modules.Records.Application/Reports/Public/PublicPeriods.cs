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
/// 1.21, "Owner's rulings (4 December 2026)"): a table is never prepared or issued while a record of its period already in the
/// system can still reach a media blotter (a draft, or one on today's blotter), so no table counts a record a later blotter
/// will carry. It does not make a table and the blotters describe the same records: the spec lists what it leaves.
/// <para>
/// A record reaches the blotter of the day it first leaves Draft (an incident, D3 and D38) or the day it was made (an arrest
/// past Draft, D38). So a period is still being blottered while:
/// <list type="bullet">
/// <item>an incident whose facts would count it in the period (D3: occurred then, or entered then when the occurrence is not
/// known) has not left Draft (a draft, or awaiting its first review), for a table that reads incidents;</item>
/// <item>an incident of the period left Draft today, so it is on today's blotter, which closes when the agency's day ends;</item>
/// <item>for the clearance table, which also counts a report of an earlier period cleared in this one: such a report that
/// left Draft today, or that has not left it;</item>
/// <item>an arrest made in the period is still a draft, for a table that reads arrests. Citations are never on a blotter.</item>
/// </list>
/// Each is read to decide, whatever the preparer can open and whatever its restrictions (a sealed or Internal record never
/// reaches a blotter, but once counted a later correction would show it), deleted and voided ones excluded. Nothing is shown:
/// for records the one asking can open, the refusal says which kind of record holds the period open, never how many or which;
/// for a record they cannot open, it says only that a record of the period is not finished yet, not what kind of record, nor
/// that one left Draft today (the owner's ruling of 6 December, ruling 5).
/// </para>
/// </summary>
internal static class PublicPeriods
{
    /// <summary>
    /// The margin read around the period before each record's own date is worked out: a date in any zone falls within a day
    /// of the same UTC date.
    /// </summary>
    private const int MarginDays = 2;

    private const string FinishReports =
        "A report's draft is finished and approved, or deleted, by someone who can open it; the table can be prepared the day after the last is approved.";

    private const string Tomorrow = "A report approved today is on today's blotter until the day ends; the table can be prepared tomorrow.";

    private const string FinishArrests = "An arrest's draft is taken out of Draft, or deleted, by someone who can open it.";

    /// <summary>
    /// What the refusal says of a record the one asking cannot open (the owner's ruling of 6 December, ruling 5): the same
    /// words whatever the kind of record, and whether it is a draft or left Draft today.
    /// </summary>
    internal const string NotFinished = "a record of it is not finished yet";

    private const string FinishRecord =
        "Someone who can open that record finishes it or deletes it; a record finished today keeps the period open until the day ends.";

    /// <summary>Refuses (<see cref="PublicOutputCodes.PeriodOpen"/>, 422) while the period of <paramref name="table"/> is still being blottered.</summary>
    public static async Task RequireBlottersClosedAsync(
        IApplicationDbContext db, ReportSettings settings, PublicTableDefinition table, string period, DateOnly from, DateOnly to,
        CancellationToken cancellationToken)
    {
        var open = await StillBlotteredAsync(db, settings, table, from, to, cancellationToken);
        if (open.Count > 0)
            throw new DomainException(PublicOutputCodes.PeriodOpen,
                $"{PublicOutputs.PeriodLabel(period, from)} is still being blottered: {string.Join("; ", open.Select(o => o.Reason))}. Public " +
                $"statistics are issued only for a period whose media blotters have all closed. {string.Join(" ", open.Select(o => o.Advice).Distinct())}");
    }

    /// <summary>
    /// What holds the period open, one phrase per kind of record the one asking can open, with what clears it, and one phrase
    /// alike for every record they cannot open (<see cref="NotFinished"/>); empty when its blotters have all closed.
    /// </summary>
    internal static async Task<IReadOnlyList<(string Reason, string Advice)>> StillBlotteredAsync(
        IApplicationDbContext db, ReportSettings settings, PublicTableDefinition table, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var agencyId = access.AgencyId;
        var zone = settings.TimeZone;
        bool InPeriod(DateOnly date) => date >= from && date <= to;
        var open = new List<(string Reason, string Advice)>();
        var unopenable = false;
        // What the one asking may open, by the lists' own rule: only a record they can open is described.
        var openableIncidents = db.Incidents.WhereVisibleTo(access).Select(i => i.Id);
        var openableArrests = db.Arrests.WhereVisibleTo(access).Select(a => a.Id);

        void Holds((bool Openable, bool Unopenable) found, string reason, string advice)
        {
            if (found.Openable)
                open.Add((reason, advice));
            unopenable |= found.Unopenable;
        }

        if (table.Reads.Contains(Permissions.IncidentRead))
        {
            // Incidents not yet out of Draft whose facts would count them in the period. OccurredOn, ReportedOnUtc and
            // CreatedAt are UTC instants; each one's own date is worked out below as its facts will work it out.
            var low = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddDays(-MarginDays);
            var high = to.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddDays(1 + MarginDays);
            var drafts = await db.Incidents.AsNoTracking().ReadToDecide(access)
                .Where(i => !i.IsDeleted && i.Status == RecordStatus.Draft
                            && ((i.OccurredOn != null && i.OccurredOn >= low && i.OccurredOn < high)
                                || (i.OccurredOn == null && (i.ReportedOnUtc ?? i.CreatedAt) >= low && (i.ReportedOnUtc ?? i.CreatedAt) < high)))
                .Select(i => new { i.Id, i.OccurredOn, i.OccurredOnOffsetMinutes, i.ReportedOnUtc, i.ReportedOnOffsetMinutes, i.TimeZoneId, i.CreatedAt })
                .ToListAsync(cancellationToken);
            var inPeriod = drafts
                .Where(d => InPeriod(ReportFactBuilder.OccurredDateOf(
                    d.OccurredOn, d.OccurredOnOffsetMinutes, d.ReportedOnUtc, d.ReportedOnOffsetMinutes, d.TimeZoneId, d.CreatedAt, zone)))
                .Select(d => d.Id).ToList();
            Holds(await SplitAsync(openableIncidents, inPeriod, cancellationToken),
                "a report of it has not left draft or is waiting for its first review", FinishReports);

            // An incident the table counts on today's blotter: the day it first left Draft has not ended. The clearance table
            // also counts a report of any earlier period cleared in this one (by an arrest or citation, or exceptionally).
            var (start, end) = (from.DayNumber, to.DayNumber);
            var today = PublicOutputRules.Today(settings).DayNumber;
            var approvedToday = db.IncidentFacts.AsNoTracking().Where(f => f.AgencyId == agencyId && f.ApprovedDay >= today);
            var counted = table.Key == PublicTables.ClearancesByCategory
                ? approvedToday.Where(f => (f.OccurredDay >= start && f.OccurredDay <= end)
                                           || (f.ExceptionalClearanceDay >= start && f.ExceptionalClearanceDay <= end)
                                           || db.ClearanceFacts.Any(c => c.IncidentId == f.IncidentId && c.ClearedDay >= start && c.ClearedDay <= end))
                : approvedToday.Where(f => f.OccurredDay >= start && f.OccurredDay <= end);
            Holds(await SplitAsync(openableIncidents, await counted.Select(f => f.IncidentId).ToListAsync(cancellationToken), cancellationToken),
                "a report of it was approved today, so it is on today's blotter, which has not closed", Tomorrow);

            // And a draft of any period that the clearance table will count as cleared in this one once it leaves Draft: one
            // cleared exceptionally in the period, or linked as an arrestee's report to an arrest or citation of the period
            // that the facts count, as the facts' clearances are built (ReportFactBuilder).
            if (table.Key == PublicTables.ClearancesByCategory)
            {
                var draftIds = db.Incidents.AsNoTracking().ReadToDecide(access)
                    .Where(i => !i.IsDeleted && i.Status == RecordStatus.Draft)
                    .Select(i => new { i.Id, i.ExceptionalClearanceDate });
                var ids = draftIds.Select(i => i.Id);
                var cleared = await draftIds.Where(i => i.ExceptionalClearanceDate >= from && i.ExceptionalClearanceDate <= to)
                    .Select(i => i.Id).ToListAsync(cancellationToken);
                cleared.AddRange(await db.IncidentArrestLinks.AsNoTracking().Where(l => l.ReportAsArrestee && ids.Contains(l.IncidentId)
                        && db.ArrestFacts.Any(f => f.ArrestId == l.ArrestId && f.AgencyId == agencyId && f.ArrestDay >= start && f.ArrestDay <= end))
                    .Select(l => l.IncidentId).ToListAsync(cancellationToken));
                cleared.AddRange(await db.IncidentCitationLinks.AsNoTracking().Where(l => l.ReportAsArrestee && ids.Contains(l.IncidentId)
                        && db.CitationFacts.Any(f => f.CitationId == l.CitationId && f.AgencyId == agencyId && f.IssueDay >= start && f.IssueDay <= end))
                    .Select(l => l.IncidentId).ToListAsync(cancellationToken));
                Holds(await SplitAsync(openableIncidents, cleared, cancellationToken),
                    "a report of an earlier period that the table counts as cleared in this one has not left draft", FinishReports);
            }
        }

        if (table.Reads.Contains(Permissions.ArrestRead))
        {
            // ArrestedAt is the wall clock in the arrest's own zone; its date is worked out below as its facts will work it out.
            var low = from.ToDateTime(TimeOnly.MinValue).AddDays(-MarginDays);
            var high = to.ToDateTime(TimeOnly.MinValue).AddDays(1 + MarginDays);
            var drafts = await db.Arrests.AsNoTracking().ReadToDecide(access)
                .Where(a => !a.IsDeleted && a.Status == RecordStatus.Draft && a.ArrestedAt >= low && a.ArrestedAt < high)
                .Select(a => new { a.Id, a.ArrestedAt, a.ArrestedAtUtc, a.ArrestedAtOffsetMinutes, a.TimeZoneId })
                .ToListAsync(cancellationToken);
            var inPeriod = drafts
                .Where(d => InPeriod(ReportFactBuilder.ArrestDateOf(d.ArrestedAt, d.ArrestedAtUtc, d.ArrestedAtOffsetMinutes, d.TimeZoneId, zone)))
                .Select(d => d.Id).ToList();
            Holds(await SplitAsync(openableArrests, inPeriod, cancellationToken), "an arrest made in it is still a draft", FinishArrests);
        }

        // Every record the one asking cannot open, of whatever kind, in one phrase that says no more (ruling 5).
        if (unopenable)
            open.Add((NotFinished, FinishRecord));
        return open;
    }

    /// <summary>Whether any of <paramref name="ids"/> is one the one asking can open, and whether any is not.</summary>
    private static async Task<(bool Openable, bool Unopenable)> SplitAsync(IQueryable<Guid> openable, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var distinct = ids.Distinct().ToList();
        if (distinct.Count == 0)
            return (false, false);
        var opened = await openable.Where(id => distinct.Contains(id)).Distinct().CountAsync(cancellationToken);
        return (opened > 0, opened < distinct.Count);
    }
}
