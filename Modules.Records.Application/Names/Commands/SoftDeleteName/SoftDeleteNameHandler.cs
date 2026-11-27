using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Warrants;

namespace Modules.Records.Application.Names.Commands.SoftDeleteName;

public sealed class SoftDeleteNameHandler : IRequestHandler<SoftDeleteNameCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public SoftDeleteNameHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task Handle(SoftDeleteNameCommand request, CancellationToken cancellationToken)
    {
        var name = await _dbContext.Names
            .FirstOrDefaultAsync(n =>
                n.Id == request.NameId &&
                n.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Name record not found.");

        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_dbContext, _tenantProvider.GetAgencyId(), cancellationToken);
        RecordLockRules.EnsureNotBeingEditedByAnother(name, _tenantProvider.GetUserId(), lockTimeout, "name", "deleted");

        // Roadmap 1.16, D27: a name with an active warrant in any agency of the jurisdiction keeps it, or the warrant would
        // drop off every surface and the officer would be told there is none. A protective check: it reads every
        // agency's warrants whatever the caller may see, and its refusal names no record type (merge instead).
        var nameId = name.Id;
        var jurisdictionId = name.JurisdictionId;
        if (await _dbContext.Warrants.AsNoTracking()
                .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
                .AnyAsync(w => w.JurisdictionId == jurisdictionId && !w.IsDeleted && w.SubjectNameId == nameId
                               && w.WarrantStatus == WarrantStatus.Active, cancellationToken))
            throw new DomainException("name.delete.linked",
                "This name is linked to records that keep it, so it cannot be deleted. Merge it into the right name instead.");

        name.SoftDelete(_tenantProvider.GetUserId());

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
