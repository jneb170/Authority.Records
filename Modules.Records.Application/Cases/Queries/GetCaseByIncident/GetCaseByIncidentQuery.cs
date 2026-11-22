using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Cases.Queries.GetCaseByIncident;

/// <summary>The case on an incident (by the incident's record number), with its history, activity log and tasks; null when none is open.</summary>
[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetCaseByIncidentQuery(long IncidentRecordNumber) : IRequest<CaseDetailDto?>;

public sealed class GetCaseByIncidentHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IUserLookupService users) : IRequestHandler<GetCaseByIncidentQuery, CaseDetailDto?>
{
    public async Task<CaseDetailDto?> Handle(GetCaseByIncidentQuery request, CancellationToken cancellationToken)
    {
        var row = await db.CaseReadModels.AsNoTracking()
            .Where(c => c.JurisdictionId == tenantProvider.GetJurisdictionId())
            .WhereAgencyScoped(tenantProvider.GetAgencyId())
            .FirstOrDefaultAsync(c => c.IncidentRecordNumber == request.IncidentRecordNumber, cancellationToken);
        if (row is null)
            return null;

        // History lives on the aggregate (append-only child tables); the agency filter applies here too.
        var source = await db.Cases.AsNoTracking().FirstOrDefaultAsync(c => c.Id == row.Id, cancellationToken);
        if (source is null)
            return null;

        var activities = await db.CaseActivities.AsNoTracking()
            .Where(a => a.CaseId == source.Id)
            .OrderByDescending(a => a.PerformedOnUtc)
            .ThenByDescending(a => a.LoggedOnUtc)
            .ToListAsync(cancellationToken);

        // Open tasks first, soonest due; then finished ones, latest first.
        var tasks = (await db.CaseTasks.AsNoTracking()
                .Where(t => t.CaseId == source.Id)
                .ToListAsync(cancellationToken))
            .OrderBy(t => t.IsOpen ? 0 : 1)
            .ThenBy(t => t.IsOpen ? t.DueOn.DayNumber : -(t.CompletedOnUtc ?? t.CancelledOnUtc ?? t.AssignedOnUtc).Ticks)
            .ThenBy(t => t.AssignedOnUtc)
            .ToList();

        var userIds = source.Assignments
            .SelectMany(a => new[] { a.FromUserId, a.ToUserId, (Guid?)a.ByUserId })
            .Concat(source.StatusChanges.Select(s => (Guid?)s.ByUserId))
            .Concat(activities.SelectMany(a => new[] { (Guid?)a.PerformedByUserId, a.StruckByUserId }))
            .Concat(tasks.SelectMany(t => new[] { (Guid?)t.AssigneeUserId, t.AssignedByUserId, t.CompletedByUserId, t.CancelledByUserId }))
            .Append(source.PrimaryInvestigatorUserId)
            .Where(id => id.HasValue)
            .Select(id => id!.Value);
        var names = await users.GetDisplayNamesAsync(userIds, cancellationToken);
        var units = await CaseListMapper.UnitLabelsAsync(
            db, source.Assignments.Select(a => a.UnitId).Append(source.AssignedUnitId), cancellationToken);

        string Name(Guid? id) => id is { } v ? names.GetValueOrDefault(v) ?? "Unknown user" : "nobody";

        var history = new List<(DateTime On, int Order, CaseHistoryEntryDto Entry)>();
        foreach (var a in source.Assignments)
        {
            var title = (a.FromUserId, a.ToUserId) switch
            {
                (null, { } to)    => $"Assigned to {Name(to)}",
                ({ } from, { } to) when from == to => $"Unit changed for {Name(to)}",
                ({ } from, { } to) => $"Reassigned from {Name(from)} to {Name(to)}",
                ({ } from, null)  => $"Returned to the unassigned queue (was {Name(from)})",
                _                 => "Assignment changed",
            };
            var detail = a.UnitId is { } unit && units.TryGetValue(unit, out var label) ? $"Unit: {label}" : null;
            history.Add((a.OnUtc, 0, new CaseHistoryEntryDto(a.OnUtc, "Assignment", title, detail, a.Reason, a.ByUserId, names.GetValueOrDefault(a.ByUserId))));
        }

        foreach (var s in source.StatusChanges)
        {
            var title = s.FromStatus is null
                ? "Case opened"
                : $"{CaseStatuses.Label(s.FromStatus.Value)} → {CaseStatuses.Label(s.ToStatus)}";
            var detail = s.Disposition is null ? null : CaseDispositions.Label(s.Disposition);
            history.Add((s.OnUtc, 1, new CaseHistoryEntryDto(s.OnUtc, "Status", title, detail, s.Reason, s.ByUserId, names.GetValueOrDefault(s.ByUserId))));
        }

        var hasArrest = await db.IncidentArrestLinks.AsNoTracking()
            .AnyAsync(l => l.IncidentId == source.IncidentId, cancellationToken);

        var typeLabels = await CaseTaskQueries.TypeLabelsAsync(
            db, source.AgencyId, activities.Select(a => a.TypeCode).Concat(tasks.Select(t => t.TypeCode)), cancellationToken);

        var narrativeIds = activities.Where(a => a.NarrativeId.HasValue).Select(a => a.NarrativeId!.Value).Distinct().ToList();
        var narratives = narrativeIds.Count == 0
            ? new Dictionary<Guid, (long RecordNumber, string Title)>()
            : (await db.Narratives.AsNoTracking()
                .Where(n => narrativeIds.Contains(n.Id))
                .Select(n => new { n.Id, n.RecordNumber, n.Title })
                .ToListAsync(cancellationToken))
                .ToDictionary(n => n.Id, n => (n.RecordNumber, n.Title));

        var activityDtos = activities.Select(a =>
        {
            (long RecordNumber, string Title)? narrative =
                a.NarrativeId is { } nid && narratives.TryGetValue(nid, out var n) ? n : null;
            return new CaseActivityDto(
                a.Id,
                a.TypeCode,
                typeLabels.GetValueOrDefault(a.TypeCode) ?? a.TypeCode,
                a.PerformedOnUtc,
                a.PerformedByUserId,
                names.GetValueOrDefault(a.PerformedByUserId),
                a.LoggedOnUtc,
                a.Summary,
                narrative is null ? null : a.NarrativeId,
                narrative?.RecordNumber,
                narrative?.Title,
                a.IsStruck,
                a.StruckOnUtc,
                a.StruckByUserId is { } struckBy ? names.GetValueOrDefault(struckBy) ?? "Unknown user" : null,
                a.StrikeReason);
        }).ToList();

        var clock = await CaseCommandSupport.GetClockAsync(db, source.AgencyId, DateTime.UtcNow, cancellationToken);

        return new CaseDetailDto(
            CaseListMapper.Map(row, names, units, clock),
            source.DispositionReason,
            hasArrest,
            history.OrderByDescending(h => h.On).ThenByDescending(h => h.Order).Select(h => h.Entry).ToList(),
            activityDtos,
            clock.StalledAfterDays,
            tasks.Select(t => CaseTaskQueries.ToDto(t, typeLabels, names, clock)).ToList(),
            clock.SupplementIntervalDays,
            clock.Today);
    }
}
