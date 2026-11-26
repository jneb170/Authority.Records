using MediatR;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.FinalizeArrest;

public sealed class FinalizeArrestHandler : IRequestHandler<FinalizeArrestCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public FinalizeArrestHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task Handle(FinalizeArrestCommand request, CancellationToken cancellationToken)
    {
        var arrest = await _dbContext.Arrests
            .FirstOrDefaultAsync(a =>
                a.Id == request.ArrestId &&
                a.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Arrest not found.");

        // The arrest page offers Finalize only on an open arrest, to the user editing it (1.25 slice B: the page's rule).
        if (arrest.Status != RecordStatus.Open)
            throw new DomainException("arrest.finalize.status", "Only an open arrest can be finalized.");
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_dbContext, arrest.AgencyId, cancellationToken);
        RecordLockRules.EnsureNotBeingEditedByAnother(arrest, _tenantProvider.GetUserId(), lockTimeout, "arrest", "finalized");

        arrest.Finalize();

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
