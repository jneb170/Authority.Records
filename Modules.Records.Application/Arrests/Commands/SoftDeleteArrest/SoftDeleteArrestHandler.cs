using MediatR;
using Modules.Records.Application.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;

public sealed class SoftDeleteArrestHandler : IRequestHandler<SoftDeleteArrestCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;

    public SoftDeleteArrestHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
    }

    public async Task Handle(SoftDeleteArrestCommand request, CancellationToken cancellationToken)
    {
        var arrest = await _dbContext.Arrests
            .FirstOrDefaultAsync(a =>
                a.Id == request.ArrestId &&
                a.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Arrest not found.");

        // Drafts only, then never under another user's live lock (the page offers it only to the user editing the
        // arrest): both in the aggregate, as for incidents.
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_dbContext, arrest.AgencyId, cancellationToken);
        arrest.Delete(_tenantProvider.GetUserId(), lockTimeout);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
