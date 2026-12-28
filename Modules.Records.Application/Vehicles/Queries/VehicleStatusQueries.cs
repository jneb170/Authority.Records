using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Vehicles.Queries;

/// <summary>
/// A vehicle's status history as the caller's agency sees it (roadmap 1.9, D6, D7): its own entries, newest effective
/// date first, removed ones included and shown as removed, and what other agencies let it be known. Null when the
/// vehicle is not visible to the caller. One learned from a report whose seal is closed to them is not in it (roadmap 1.20;
/// 3.3 D25), so the status shown as the present one is the newest of the others. One from a report closed to them for another
/// reason stays, without the report: that a car is stolen is told to every officer.
/// </summary>
[RequiresPermission(Permissions.VehicleRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record GetVehicleStatusHistoryQuery(Guid VehicleId) : IRequest<VehicleStatusHistoryDto?>;

public sealed class GetVehicleStatusHistoryHandler : IRequestHandler<GetVehicleStatusHistoryQuery, VehicleStatusHistoryDto?>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly ICaseAssigneeDirectory _directory;

    public GetVehicleStatusHistoryHandler(
        IApplicationDbContext db, ITenantProvider tenantProvider, ICurrentUserContext currentUser, ICaseAssigneeDirectory directory)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
        _directory = directory;
    }

    public async Task<VehicleStatusHistoryDto?> Handle(GetVehicleStatusHistoryQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        var vehicle = await _db.Vehicles.AsNoTracking()
            .Where(v => v.Id == request.VehicleId && v.JurisdictionId == jurisdictionId)
            .Select(v => new { v.Id, v.RecordNumber })
            .FirstOrDefaultAsync(cancellationToken);
        if (vehicle is null)
            return null;

        // The agency filter keeps the history to the caller's agency.
        var entries = await _db.VehicleStatusEntries.AsNoTracking()
            .Where(e => e.VehicleId == vehicle.Id)
            .WhereSourceNotSealedTo(_db)
            .OrderByDescending(e => e.EffectiveDate)
            .ThenByDescending(e => e.RecordedAtUtc)
            .ToListAsync(cancellationToken);

        var statusIds = entries.Select(e => e.StatusId).Distinct().ToList();
        var statuses = statusIds.Count == 0
            ? []
            : await _db.PicklistItems.AsNoTracking()
                .Where(p => statusIds.Contains(p.Id) && p.AgencyId == agencyId && p.PicklistType == PicklistTypes.VehicleStatus)
                .Select(p => new { p.Id, p.Value, p.Label })
                .ToListAsync(cancellationToken);

        var visibleSources = new HashSet<Guid>();
        foreach (var entry in entries.Where(e => e.Source is not null))
        {
            if (await AgencyRecordAccess.CanAccessOwnerAsync(_db, entry.SourceOwnerType!, entry.SourceOwnerId!.Value, cancellationToken))
                visibleSources.Add(entry.Id);
        }
        // Nor one that shows the vehicle to this caller only as one that leads back to a victim with a pseudonym (the owner's ruling
        // of 23 December 2026).
        var hiding = await ScreenPseudonyms.ReportsHidingVehicleAsync(_db, _currentUser, vehicle.Id,
            entries.Where(e => visibleSources.Contains(e.Id)).Select(e => (e.SourceOwnerType!, e.SourceOwnerId!.Value)), cancellationToken);
        visibleSources.ExceptWith(entries.Where(e => e.Source is not null && hiding.Contains((e.SourceOwnerType!, e.SourceOwnerId!.Value))).Select(e => e.Id));

        var notices = await VehicleStatusNotices.ForVehiclesAsync(_db, _directory, [vehicle.Id], agencyId, cancellationToken);

        return new VehicleStatusHistoryDto(
            vehicle.Id,
            vehicle.RecordNumber,
            entries.Select(e =>
            {
                var status = statuses.FirstOrDefault(s => s.Id == e.StatusId);
                var sourceVisible = visibleSources.Contains(e.Id);
                return new VehicleStatusEntryDto(
                    e.Id,
                    e.StatusId,
                    status?.Value,
                    status?.Label,
                    e.EffectiveDate,
                    sourceVisible ? e.SourceOwnerType : null,
                    sourceVisible ? e.SourceOwnerId : null,
                    e.Remarks,
                    e.RecordedByUserId,
                    e.RecordedAtUtc,
                    e.IsRemoved,
                    e.RemovedByUserId,
                    e.RemovedAtUtc,
                    e.RemovedReason);
            }).ToList(),
            notices.GetValueOrDefault(vehicle.Id) ?? []);
    }
}
