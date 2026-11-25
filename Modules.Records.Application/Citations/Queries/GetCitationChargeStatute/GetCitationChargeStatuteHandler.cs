using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Citations.Queries.GetCitationChargeStatute;

public sealed class GetCitationChargeStatuteHandler : IRequestHandler<GetCitationChargeStatuteQuery, CitationChargeStatuteDto?>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public GetCitationChargeStatuteHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<CitationChargeStatuteDto?> Handle(GetCitationChargeStatuteQuery request, CancellationToken cancellationToken)
    {
        var agencyId = _tenantProvider.GetAgencyId();
        if (agencyId == Guid.Empty)
            return null;

        var found = await _dbContext.Citations.AsNoTracking().AnyAsync(c =>
            c.Id == request.CitationId &&
            c.JurisdictionId == _tenantProvider.GetJurisdictionId() &&
            c.AgencyId == agencyId,
            cancellationToken);

        return found
            ? await CitationChargeStatutes.LoadAsync(_dbContext, request.CitationId, cancellationToken)
            : null;
    }
}
