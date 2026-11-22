using Modules.Records.Application.Involvements.ReportPersons;
using Modules.Records.Application.Names.Merging;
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

        // A retired name resolves to the record it was merged into.
        var name = await ActiveNames.FindAsync(_dbContext, request.NameId, _tenantProvider.GetJurisdictionId(), cancellationToken)
            ?? throw new InvalidOperationException("Name record not found.");

        await InvolvementRules.EnsureRoleAsync(_dbContext, MasterIndexTypes.Name, agencyId, request.RoleId, cancellationToken);

        var existing = await InvolvementRules.FindLinkedIdAsync(
            _dbContext, MasterIndexTypes.Name, request.OwnerType, request.OwnerId, name.Id, request.RoleId, cancellationToken);
        if (existing is { } existingId)
            return existingId;

        var sequenceNumber = await InvolvementRules.NextSequenceNumberAsync(
            _dbContext, MasterIndexTypes.Name, request.OwnerType, request.OwnerId, request.RoleId, cancellationToken);

        // The report keeps a copy of the person as the name record describes them now, and is
        // dated by the report unless a date is given, so the age at the time can be worked out.
        var userId = _tenantProvider.GetUserId();
        var snapshot = await ReportPersonRules.CaptureAsync(_dbContext, name, userId, cancellationToken);
        var involvedOn = request.InvolvedOn
            ?? await ReportPersonRules.ReportDateAsync(_dbContext, request.OwnerType, request.OwnerId, cancellationToken);

        var involvement = new NameInvolvement(
            _tenantProvider.GetJurisdictionId(),
            agencyId,
            request.OwnerType,
            request.OwnerId,
            name.Id,
            request.RoleId,
            involvedOn,
            sequenceNumber,
            userId,
            snapshot);

        return await InvolvementRules.SaveNewLinkAsync(_dbContext, involvement, cancellationToken);
    }
}
