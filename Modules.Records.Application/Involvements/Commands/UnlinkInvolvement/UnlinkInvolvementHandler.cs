using Modules.Records.Domain.Entities;
using Modules.Records.Application.Involvements.ReportPersons;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Release.Pseudonyms;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;

public sealed class UnlinkInvolvementHandler : IRequestHandler<UnlinkInvolvementCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public UnlinkInvolvementHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task Handle(UnlinkInvolvementCommand request, CancellationToken cancellationToken)
    {
        var involvement = await InvolvementRules.FindAsync(_dbContext, request.IndexType, request.InvolvementId, cancellationToken);

        await InvolvementRules.ResolveWritableOwnerAgencyAsync(_dbContext, involvement.OwnerType, involvement.OwnerId, cancellationToken);
        if (involvement is PropertyInvolvement property)
        {
            PropertyReportRules.EnsureCanReadProperty(_currentUser);
            var roleValue = await PropertyReportRules.RoleValueAsync(_dbContext, property.AgencyId, property.RoleId, cancellationToken);
            await PropertyReportRules.EnsureReportMayChangeAsync(
                _dbContext, property.OwnerType, property.OwnerId, roleValue, refreshingCopy: false, cancellationToken,
                removingItemId: property.PropertyItemId);
        }
        else if (involvement is VehicleInvolvement vehicle)
        {
            // Roadmap 1.9, D14: an archived incident keeps the vehicles it records.
            VehicleReportRules.EnsureCanReadVehicles(_currentUser);
            await VehicleReportRules.EnsureReportMayChangeAsync(
                _dbContext, vehicle.OwnerType, vehicle.OwnerId, replacingCopy: false, cancellationToken);
            await ScreenPseudonyms.EnsureMayTakeRoleAwayAsync(_dbContext, _currentUser, vehicle, cancellationToken);
        }
        else if (involvement is NameInvolvement)
        {
            // A person stays on an archived incident, as their row and copy do (1.25 slice F review).
            await ReportPersonRules.EnsureReportMayChangeAsync(
                _dbContext, involvement.OwnerType, involvement.OwnerId, replacingCopy: false, cancellationToken);
        }

        involvement.Unlink(_tenantProvider.GetUserId());
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
