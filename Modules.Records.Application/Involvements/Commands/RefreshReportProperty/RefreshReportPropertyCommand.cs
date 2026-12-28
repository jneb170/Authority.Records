using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Involvements.Commands.RefreshReportProperty;

/// <summary>
/// Replaces the report's copy of a property item with the item as it is now, for an item corrected
/// while the report was still being written (roadmap 1.10, D12). Refused once the incident is closed.
/// </summary>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Involvement, SubjectKey = nameof(InvolvementId))]
public sealed record RefreshReportPropertyCommand(Guid InvolvementId) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Involvement(InvolvementId)];
}

public sealed class RefreshReportPropertyHandler : IRequestHandler<RefreshReportPropertyCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public RefreshReportPropertyHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task Handle(RefreshReportPropertyCommand request, CancellationToken cancellationToken)
    {
        PropertyReportRules.EnsureCanReadProperty(_currentUser);
        var involvement = await InvolvementRules.OpenAsync(_dbContext, await _dbContext.PropertyInvolvements
                .FirstOrDefaultAsync(x => x.Id == request.InvolvementId, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("The property is not on this report.");

        var roleValue = await PropertyReportRules.RoleValueAsync(_dbContext, involvement.AgencyId, involvement.RoleId, cancellationToken);
        await PropertyReportRules.EnsureReportMayChangeAsync(
            _dbContext, involvement.OwnerType, involvement.OwnerId, roleValue, refreshingCopy: true, cancellationToken);

        var item = await _dbContext.PropertyItems.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == involvement.PropertyItemId, cancellationToken)
            ?? throw new InvalidOperationException("Property item not found.");

        // An item that names a vehicle takes the vehicle's identity, as the report's agency sees it (roadmap 1.9 D24).
        var vehicle = await PropertyItemRules.VehicleForCopyAsync(_dbContext, item, cancellationToken);
        involvement.RefreshSnapshot(item, _tenantProvider.GetUserId(), vehicle);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
