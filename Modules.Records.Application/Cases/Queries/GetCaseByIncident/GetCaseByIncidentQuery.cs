using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Cases.Queries.GetCaseByIncident;

/// <summary>The case on an incident (by the incident's record number), with its history; null when none is open.</summary>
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

        var userIds = source.Assignments
            .SelectMany(a => new[] { a.FromUserId, a.ToUserId, (Guid?)a.ByUserId })
            .Concat(source.StatusChanges.Select(s => (Guid?)s.ByUserId))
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

        return new CaseDetailDto(
            CaseListMapper.Map(row, names, units, DateTime.UtcNow),
            source.DispositionReason,
            hasArrest,
            history.OrderByDescending(h => h.On).ThenByDescending(h => h.Order).Select(h => h.Entry).ToList());
    }
}
