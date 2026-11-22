using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Involvements.Commands.UpdateInvolvement;

public sealed class UpdateInvolvementHandler : IRequestHandler<UpdateInvolvementCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public UpdateInvolvementHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task Handle(UpdateInvolvementCommand request, CancellationToken cancellationToken)
    {
        var userId = _tenantProvider.GetUserId();
        var involvement = await InvolvementRules.FindAsync(_dbContext, request.IndexType, request.InvolvementId, cancellationToken);

        await InvolvementRules.ResolveWritableOwnerAgencyAsync(_dbContext, involvement.OwnerType, involvement.OwnerId, cancellationToken);

        if (involvement.RoleId != request.RoleId)
        {
            await InvolvementRules.EnsureRoleAsync(_dbContext, request.IndexType, involvement.AgencyId, request.RoleId, cancellationToken);

            if (await InvolvementRules.ExistsAsync(_dbContext, request.IndexType, involvement.OwnerType, involvement.OwnerId,
                    involvement.IndexEntryId, request.RoleId, cancellationToken))
                throw new InvalidOperationException("The entry already has that role on this report.");

            var sequenceNumber = await InvolvementRules.NextSequenceNumberAsync(
                _dbContext, request.IndexType, involvement.OwnerType, involvement.OwnerId, request.RoleId, cancellationToken);
            involvement.ChangeRole(request.RoleId, sequenceNumber, userId);
        }

        involvement.ChangeInvolvedOn(request.InvolvedOn, userId);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
