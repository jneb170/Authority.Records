using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Citations.Queries.GetCitationIssueProblems;

public sealed class GetCitationIssueProblemsHandler : IRequestHandler<GetCitationIssueProblemsQuery, IReadOnlyList<CitationIssueProblem>?>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public GetCitationIssueProblemsHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<IReadOnlyList<CitationIssueProblem>?> Handle(GetCitationIssueProblemsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = _tenantProvider.GetAgencyId();
        if (agencyId == Guid.Empty)
            return null;

        var citation = await _dbContext.Citations.AsNoTracking()
            .FirstOrDefaultAsync(c =>
                c.Id == request.CitationId &&
                c.JurisdictionId == _tenantProvider.GetJurisdictionId() &&
                c.AgencyId == agencyId,
                cancellationToken);
        if (citation is null)
            return null;

        var facts = await CitationIssueReadiness.LoadFactsAsync(_dbContext, citation, cancellationToken);
        var policy = await CitationIssueReadiness.LoadPolicyAsync(_dbContext, citation.AgencyId, cancellationToken);
        return citation.GetIssueProblems(facts, policy);
    }
}
