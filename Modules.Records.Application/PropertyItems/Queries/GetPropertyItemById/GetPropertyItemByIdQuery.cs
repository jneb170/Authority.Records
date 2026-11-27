using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.PropertyItems.Queries.GetPropertyItemById;

/// <summary>One property item, or null when it is not visible to the caller.</summary>
[RequiresPermission(Permissions.PropertyRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.PropertyItem, SubjectKey = nameof(PropertyItemId))]
public sealed record GetPropertyItemByIdQuery(Guid PropertyItemId) : IRequest<PropertyItemDto?>;

public sealed class GetPropertyItemByIdHandler : IRequestHandler<GetPropertyItemByIdQuery, PropertyItemDto?>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICaseAssigneeDirectory _directory;
    private readonly ICurrentUserContext _currentUser;

    public GetPropertyItemByIdHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICaseAssigneeDirectory directory, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _directory = directory;
        _currentUser = currentUser;
    }

    public async Task<PropertyItemDto?> Handle(GetPropertyItemByIdQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var item = await _dbContext.PropertyItems
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == request.PropertyItemId && p.JurisdictionId == jurisdictionId, cancellationToken);
        if (item is null)
            return null;

        var agencyId = _tenantProvider.GetAgencyId();
        // A shared item's lock is judged by the holder's agency's timeout, as the lock commands judge
        // it, so the page shows a lock exactly when Modify would be refused.
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(
            _dbContext, item.LockedByAgencyId ?? agencyId, cancellationToken);
        var labels = await PropertyItemRules.NcicLabelsAsync(_dbContext, _tenantProvider,
            [(PicklistTypes.ArticleType, item.ArticleTypeCode), (PicklistTypes.GunType, item.GunTypeCode),
             (PicklistTypes.GunMake, item.GunMakeCode)],
            cancellationToken);

        var notices = await PropertyStolenNotices.ForItemsAsync(_dbContext, _directory, [item.Id], agencyId, cancellationToken);
        // D24: the vehicle only for a reader who may read it and can see it; otherwise no vehicle at all.
        var vehicles = await PropertyVehicleSummaries.ForAsync(_dbContext, _tenantProvider, _currentUser, [item.VehicleId], cancellationToken);
        var vehicle = item.VehicleId is { } vehicleId ? vehicles.GetValueOrDefault(vehicleId) : null;
        return ToDto(item, agencyId, item.GetActiveLockHolder(lockTimeout), labels) with
        {
            ReportedStolenBy = notices.GetValueOrDefault(item.Id) ?? [],
            VehicleId = vehicle?.Id,
            Vehicle = vehicle,
            VehicleWithheld = PropertyItemRules.IsWithheld(item.VehicleId, vehicles)
        };
    }

    internal static PropertyItemDto ToDto(
        PropertyItem item, Guid viewerAgencyId, Guid? lockHolder, Func<string, string?, string?> labels)
    {
        // D16: who entered and changed the item, and when, is the entering agency's to see.
        var own = item.AgencyId == viewerAgencyId;
        return new PropertyItemDto(
            item.Id,
            item.RecordNumber,
            item.PropertyDescriptionCode,
            PropertyItemRules.DescriptionLabel(item.PropertyDescriptionCode),
            item.IsIdentifiable,
            item.ArticleTypeCode,
            labels(PicklistTypes.ArticleType, item.ArticleTypeCode),
            item.Make,
            item.Model,
            item.SerialNumberState,
            item.SerialNumberAsMarked,
            item.SerialNumber,
            item.OwnerAppliedNumberAsMarked,
            item.Color,
            item.Size,
            item.Description,
            item.GunTypeCode,
            labels(PicklistTypes.GunType, item.GunTypeCode),
            item.GunMakeCode,
            labels(PicklistTypes.GunMake, item.GunMakeCode),
            item.Caliber,
            item.BarrelLength,
            item.Finish,
            item.Importer,
            lockHolder.HasValue,
            lockHolder,
            own,
            own ? item.CreatedBy : null,
            own ? item.CreatedAt : null);
    }
}
