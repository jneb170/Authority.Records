using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Citations.Commands.IssueCitation;

/// <summary>
/// Issues a citation. The aggregate refuses unless every element the law and the agency's
/// <c>CitationIssueRequiredFields</c> setting require is present (issue #124), and the caller must hold the citation's
/// lock, as on the page, where Issue is offered only in Modify.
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

        // Issuing cannot be undone, and the page offers it only to the user editing the citation: it needs the caller's
        // own live lock (1.25 slice C), as an arrest's archive does. Another user's live lock is refused as record.locked.
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_dbContext, citation.AgencyId, cancellationToken);
        RecordLockRules.EnsureHeldByCaller(citation, _modificationContext.UserId, lockTimeout, "citation", "issued");

        var facts = await CitationIssueReadiness.LoadFactsAsync(_dbContext, citation, cancellationToken);
        var policy = await CitationIssueReadiness.LoadPolicyAsync(_dbContext, citation.AgencyId, cancellationToken);

        citation.Issue(_modificationContext, facts, policy);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
