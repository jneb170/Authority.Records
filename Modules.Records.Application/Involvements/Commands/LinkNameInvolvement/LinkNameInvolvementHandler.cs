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
        // Nor an archived incident, as the person's row and refresh refuse it (1.25 slice F review): the page could not
        // add anyone to one, since an archived incident takes no lock and so never enters modify mode.
        await ReportPersonRules.EnsureReportMayChangeAsync(_dbContext, request.OwnerType, request.OwnerId, replacingCopy: false, cancellationToken);

        // The report copies the name record's details (roadmap 1.3, 1.25 slice F): a reader of names only, as the page's
        // name picker is, and refused as the name not being there, as a new link to an arrest is.
        if (!_dbContext.Access.CanReadNames)
            throw new InvalidOperationException("Name record not found.");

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

        // The report keeps a copy of the person as the name record describes them now.
        var userId = _tenantProvider.GetUserId();
        var snapshot = await ReportPersonRules.CaptureAsync(_dbContext, name, userId, cancellationToken);

        var involvement = new NameInvolvement(
            _tenantProvider.GetJurisdictionId(),
            agencyId,
            request.OwnerType,
            request.OwnerId,
            name.Id,
            request.RoleId,
            request.InvolvedOn,
            sequenceNumber,
            userId,
            snapshot);

        return await InvolvementRules.SaveNewLinkAsync(_dbContext, involvement, cancellationToken);
    }
}
