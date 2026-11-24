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
        // An issued citation was checked against the agency's settings when it was issued, and those
        // settings are not recorded with it. Re-checking it against today's settings would mark a
        // citation the defendant already holds "not valid" after the agency tightened a setting, so
        // only the legal minimum is checked once it is issued.
        var policy = citation.IsIssued
            ? CitationIssuePolicy.LegalMinimum
            : await CitationIssueReadiness.LoadPolicyAsync(_dbContext, citation.AgencyId, cancellationToken);
        return citation.GetIssueProblems(facts, policy);
    }
}
