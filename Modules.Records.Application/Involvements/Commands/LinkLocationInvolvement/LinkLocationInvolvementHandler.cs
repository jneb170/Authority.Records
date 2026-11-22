using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Involvements.Commands.LinkLocationInvolvement;

public sealed class LinkLocationInvolvementHandler : IRequestHandler<LinkLocationInvolvementCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public LinkLocationInvolvementHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<Guid> Handle(LinkLocationInvolvementCommand request, CancellationToken cancellationToken)
    {
        var agencyId = await InvolvementRules.ResolveWritableOwnerAgencyAsync(
            _dbContext, request.OwnerType, request.OwnerId, cancellationToken);

        if (!await _dbContext.Locations.AnyAsync(n => n.Id == request.LocationId, cancellationToken))
            throw new InvalidOperationException("Location record not found.");

        await InvolvementRules.EnsureRoleAsync(_dbContext, MasterIndexTypes.Location, agencyId, request.RoleId, cancellationToken);

        var existing = await _dbContext.LocationInvolvements
            .Where(x => x.OwnerType == request.OwnerType
                        && x.OwnerId == request.OwnerId
                        && x.LocationId == request.LocationId
                        && x.RoleId == request.RoleId)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (existing is { } existingId)
            return existingId;

        var sequenceNumber = await InvolvementRules.NextSequenceNumberAsync(
            _dbContext, MasterIndexTypes.Location, request.OwnerType, request.OwnerId, request.RoleId, cancellationToken);

        var involvement = new LocationInvolvement(
            _tenantProvider.GetJurisdictionId(),
            agencyId,
            request.OwnerType,
            request.OwnerId,
            request.LocationId,
            request.RoleId,
            request.InvolvedOn,
            sequenceNumber,
            _tenantProvider.GetUserId());

        _dbContext.LocationInvolvements.Add(involvement);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return involvement.Id;
    }
}
