using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.PropertyItems.Commands.RestorePropertyItem;

/// <summary>
/// Restores a deleted property item and returns its cross-references: while it was deleted the same
/// item may have been entered again, and restoring it makes the pair live.
/// </summary>
[RequiresPermission(Permissions.PropertyDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.PropertyItem, SubjectKey = nameof(PropertyItemId))]
public sealed record RestorePropertyItemCommand(Guid PropertyItemId) : IRequest<IReadOnlyList<PropertyMatchCandidateDto>>;

public sealed class RestorePropertyItemHandler : IRequestHandler<RestorePropertyItemCommand, IReadOnlyList<PropertyMatchCandidateDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICaseAssigneeDirectory _directory;
    private readonly ICurrentUserContext _currentUser;

    public RestorePropertyItemHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICaseAssigneeDirectory directory, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _directory = directory;
        _currentUser = currentUser;
    }

    public async Task<IReadOnlyList<PropertyMatchCandidateDto>> Handle(RestorePropertyItemCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        // Only the soft-delete filter is lifted: another agency's item that cannot be told apart
        // stays out of reach (D6).
        var item = await _dbContext.PropertyItems
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .FirstOrDefaultAsync(p => p.Id == request.PropertyItemId && p.JurisdictionId == jurisdictionId, cancellationToken)
            ?? throw new InvalidOperationException("Property item not found.");

        // Roadmap 1.9 D24: while the item was deleted its vehicle may have lost its last identifier (the vehicle's guard
        // does not count deleted items), so a restore is checked as a save is.
        if (item.IsDeleted)
            await PropertyItemRules.EnsureVehicleKeepsItemConsistentAsync(
                _dbContext, _tenantProvider, _currentUser, item.VehicleId, item.IsIdentifiable, item.AgencyId,
                linkOrSharingChanges: true, cancellationToken);

        item.Restore(_tenantProvider.GetUserId());
        await _dbContext.SaveChangesAsync(cancellationToken);

        var scored = await new PropertyMatchFinder(_dbContext).FindForItemAsync(item, item.Id, cancellationToken);
        return await PropertyStolenNotices.WithNoticesAsync(_dbContext, _directory,
            scored.Take(PropertyMatchFinder.MaxCandidatesReturned).Select(PropertyMatchFinder.ToDto),
            _tenantProvider.GetAgencyId(), cancellationToken);
    }
}
