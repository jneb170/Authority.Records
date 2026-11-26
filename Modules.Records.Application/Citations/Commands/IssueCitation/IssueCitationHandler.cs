using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Citations.Commands.IssueCitation;

/// <summary>
/// Issues a citation. The aggregate refuses unless every element the law and the agency's
/// <c>CitationIssueRequiredFields</c> setting require is present (issue #124), and (the aggregate's rule) the caller
/// holds the citation's lock, as on the page, where Issue is offered only in Modify.
/// </summary>
public sealed class IssueCitationHandler : IRequestHandler<IssueCitationCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;

    public IssueCitationHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
    }

    public async Task Handle(IssueCitationCommand request, CancellationToken cancellationToken)
    {
        var citation = await _dbContext.Citations
            .FirstOrDefaultAsync(c =>
                c.Id == request.CitationId &&
                c.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Citation not found.");

        var facts = await CitationIssueReadiness.LoadFactsAsync(_dbContext, citation, cancellationToken);
        var policy = await CitationIssueReadiness.LoadPolicyAsync(_dbContext, citation.AgencyId, cancellationToken);

        citation.Issue(_modificationContext, facts, policy);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
