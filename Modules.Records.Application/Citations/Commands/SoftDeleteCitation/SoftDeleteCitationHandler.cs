using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Citations.Commands.SoftDeleteCitation;

public sealed class SoftDeleteCitationHandler : IRequestHandler<SoftDeleteCitationCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;

    public SoftDeleteCitationHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
    }

    public async Task Handle(SoftDeleteCitationCommand request, CancellationToken cancellationToken)
    {
        var citation = await _dbContext.Citations
            .FirstOrDefaultAsync(c =>
                c.Id == request.CitationId &&
                c.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Citation not found.");

        // Drafts only (roadmap 1.3, D31), and never under another user's live lock.
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_dbContext, citation.AgencyId, cancellationToken);
        citation.Delete(_modificationContext, lockTimeout);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
