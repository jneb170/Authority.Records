using Modules.Records.Application.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Mugshots.Commands.UnlinkMugshotFromOwner;

public sealed class UnlinkMugshotFromOwnerHandler : IRequestHandler<UnlinkMugshotFromOwnerCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IMugshotStorageService _storageService;
    private readonly IModificationContext _modificationContext;
    private readonly ICurrentUserContext _currentUser;

    public UnlinkMugshotFromOwnerHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IMugshotStorageService storageService,
        IModificationContext modificationContext,
        ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _storageService = storageService;
        _modificationContext = modificationContext;
        _currentUser = currentUser;
    }

    public async Task Handle(UnlinkMugshotFromOwnerCommand request, CancellationToken cancellationToken)
    {
        MugshotOwnerRules.EnsureMayWritePhotos(_currentUser, request.OwnerType);
        var userId = _tenantProvider.GetUserId();

        await AgencyRecordAccess.EnsureCanAccessOwnerAsync(
            _dbContext, request.OwnerType, request.OwnerId, cancellationToken);
        await MugshotOwnerRules.EnsureMayChangePhotosAsync(_dbContext, request.OwnerType, request.OwnerId, _modificationContext, cancellationToken);

        // One of a sealed record is the custodian's alone (3.3 D18): to anybody else it is not there, on a name's record either.
        var hidden = await SealedMugshots.HiddenAsync(_dbContext, [request.MugshotId], cancellationToken);
        var link = hidden.Count > 0 ? null : await _dbContext.MugshotLinks
            .FirstOrDefaultAsync(l =>
                l.MugshotId == request.MugshotId &&
                l.OwnerType == request.OwnerType &&
                l.OwnerId == request.OwnerId,
                cancellationToken);
        if (link is null)
            throw new InvalidOperationException("Mugshot link not found.");

        var wasPrimary = link.IsPrimary;
        link.Unlink(userId);
        _dbContext.MugshotLinks.Remove(link);
        await _dbContext.SaveChangesAsync(cancellationToken);

        if (wasPrimary)
        {
            var replacement = await _dbContext.MugshotLinks
                .Where(l => l.OwnerType == request.OwnerType && l.OwnerId == request.OwnerId)
                .OrderBy(l => l.DisplayOrder)
                .ThenBy(l => l.LinkedAtUtc)
                .FirstOrDefaultAsync(cancellationToken);

            if (replacement is not null)
            {
                replacement.SetPrimary(true);
                await _dbContext.SaveChangesAsync(cancellationToken);
            }
        }

        var hasRemainingLinks = await _dbContext.MugshotLinks
            .AnyAsync(l => l.MugshotId == request.MugshotId, cancellationToken);

        if (hasRemainingLinks)
        {
            return;
        }

        var mugshot = await _dbContext.Mugshots
            .FirstOrDefaultAsync(m => m.Id == request.MugshotId, cancellationToken);

        if (mugshot is null)
        {
            return;
        }

        mugshot.SoftDelete(userId);
        await _dbContext.SaveChangesAsync(cancellationToken);
        await _storageService.DeleteAsync(mugshot.StoragePath, cancellationToken);
    }
}
