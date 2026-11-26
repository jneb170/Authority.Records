using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Citations.Queries.GetCitationIssueWarnings;

public sealed class GetCitationIssueWarningsHandler : IRequestHandler<GetCitationIssueWarningsQuery, IReadOnlyList<CitationIssueProblem>?>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public GetCitationIssueWarningsHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<IReadOnlyList<CitationIssueProblem>?> Handle(GetCitationIssueWarningsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = _tenantProvider.GetAgencyId();
        if (agencyId == Guid.Empty)
            return null;

        var citation = await _dbContext.Citations.AsNoTracking()
            .Where(c =>
                c.Id == request.CitationId &&
                c.JurisdictionId == _tenantProvider.GetJurisdictionId() &&
                c.AgencyId == agencyId)
            .Select(c => new { c.IsIssued, c.IssueDate })
            .FirstOrDefaultAsync(cancellationToken);
        if (citation is null)
            return null;
        if (!citation.IsIssued)
            return [];

        var appearance = await _dbContext.CitationOffenseDetails.AsNoTracking()
            .Where(o => o.CitationId == request.CitationId)
            .Select(o => new { o.CourtAppearanceDateTime, o.DefendantDemandedEarlierHearing })
            .FirstOrDefaultAsync(cancellationToken);
        var state = (await AgencyStateSettings.GetAsync(_dbContext, agencyId, cancellationToken)).State;

        return CitationIssueRequirements.IssuedWarnings(
            citation.IssueDate, appearance?.CourtAppearanceDateTime, state, appearance?.DefendantDemandedEarlierHearing ?? false);
    }
}
