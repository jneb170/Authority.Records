using Modules.Records.Domain.Entities;
using Modules.Records.Application.Involvements.ReportProperty;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;

public sealed class UnlinkInvolvementHandler : IRequestHandler<UnlinkInvolvementCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public UnlinkInvolvementHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task Handle(UnlinkInvolvementCommand request, CancellationToken cancellationToken)
    {
        var involvement = await InvolvementRules.FindAsync(_dbContext, request.IndexType, request.InvolvementId, cancellationToken);

        await InvolvementRules.ResolveWritableOwnerAgencyAsync(_dbContext, involvement.OwnerType, involvement.OwnerId, cancellationToken);
        if (involvement is PropertyInvolvement property)
        {
            var roleValue = await PropertyReportRules.RoleValueAsync(_dbContext, property.AgencyId, property.RoleId, cancellationToken);
            await PropertyReportRules.EnsureReportMayChangeAsync(
                _dbContext, property.OwnerType, property.OwnerId, roleValue, refreshingCopy: false, cancellationToken,
                removingEntry: true);
        }

        involvement.Unlink(_tenantProvider.GetUserId());
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
