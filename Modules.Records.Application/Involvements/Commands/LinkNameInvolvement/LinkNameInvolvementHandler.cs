using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;

public sealed class LinkNameInvolvementHandler : IRequestHandler<LinkNameInvolvementCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public LinkNameInvolvementHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<Guid> Handle(LinkNameInvolvementCommand request, CancellationToken cancellationToken)
    {
        var agencyId = await InvolvementRules.ResolveWritableOwnerAgencyAsync(
            _dbContext, request.OwnerType, request.OwnerId, cancellationToken);

        if (!await _dbContext.Names.AnyAsync(n => n.Id == request.NameId, cancellationToken))
            throw new InvalidOperationException("Name record not found.");

        await InvolvementRules.EnsureRoleAsync(_dbContext, MasterIndexTypes.Name, agencyId, request.RoleId, cancellationToken);

        var existing = await _dbContext.NameInvolvements
            .Where(x => x.OwnerType == request.OwnerType
                        && x.OwnerId == request.OwnerId
                        && x.NameId == request.NameId
                        && x.RoleId == request.RoleId)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (existing is { } existingId)
            return existingId;

        var sequenceNumber = await InvolvementRules.NextSequenceNumberAsync(
            _dbContext, MasterIndexTypes.Name, request.OwnerType, request.OwnerId, request.RoleId, cancellationToken);

        var involvement = new NameInvolvement(
            _tenantProvider.GetJurisdictionId(),
            agencyId,
            request.OwnerType,
            request.OwnerId,
            request.NameId,
            request.RoleId,
            request.InvolvedOn,
            sequenceNumber,
            _tenantProvider.GetUserId());

        _dbContext.NameInvolvements.Add(involvement);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return involvement.Id;
    }
}
