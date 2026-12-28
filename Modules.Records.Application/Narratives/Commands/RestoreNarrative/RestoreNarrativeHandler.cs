using Modules.Records.Application.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.RestoreNarrative;

public sealed class RestoreNarrativeHandler : IRequestHandler<RestoreNarrativeCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public RestoreNarrativeHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser    = currentUser;
    }

    public async Task Handle(RestoreNarrativeCommand request, CancellationToken cancellationToken)
    {
        // Soft-deleted records are excluded by the global query filter, so bypass it to find one.
        var narrative = await _dbContext.Narratives
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .FirstOrDefaultAsync(n =>
                n.Id == request.NarrativeId &&
                n.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Narrative record not found.");

        await AgencyRecordAccess.EnsureCanAccessNarrativeAsync(_dbContext, narrative.Id, cancellationToken);
        await IncidentNarrativeGuard.EnsureCanChangeAsync(
            _dbContext, _currentUser, _tenantProvider.GetUserId(), narrative.Id, narrative.CreatedBy, NarrativeChange.Remove, cancellationToken);

        await IncidentNarrativeGuard.EnsureReplacesAloneAsync(_dbContext, narrative.Id, cancellationToken);

        narrative.Restore(_tenantProvider.GetUserId());

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
