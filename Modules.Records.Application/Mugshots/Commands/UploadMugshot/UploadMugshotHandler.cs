using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Mugshots.Commands.UploadMugshot;

public sealed class UploadMugshotHandler : IRequestHandler<UploadMugshotCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IMugshotStorageService _storageService;
    private readonly IModificationContext _modificationContext;
    private readonly ICurrentUserContext _currentUser;

    public UploadMugshotHandler(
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

    public async Task<Guid> Handle(UploadMugshotCommand request, CancellationToken cancellationToken)
    {
        MugshotOwnerRules.EnsureMayWritePhotos(_currentUser, request.OwnerType);
        await EnsureOwnerExistsAsync(request.OwnerType, request.OwnerId, cancellationToken);
        await MugshotOwnerRules.EnsureMayChangePhotosAsync(_dbContext, request.OwnerType, request.OwnerId, _modificationContext, cancellationToken);

        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        var mugshotId = Guid.NewGuid();
        // The type the bytes are, which the validator held to an image the gallery serves; a browser's declared type
        // follows the file's extension, which can be wrong.
        var contentType = MugshotImages.DetectContentType(request.Content) ?? request.ContentType;
        var saveResult = await _storageService.SaveAsync(
            jurisdictionId,
            mugshotId,
            request.Content,
            request.FileName,
            contentType,
            cancellationToken);

        try
        {
            var mugshot = new Mugshot(
                mugshotId,
                jurisdictionId,
                agencyId,
                request.FileName,
                contentType,
                saveResult.FileSizeBytes,
                saveResult.StoragePath,
                MugshotUrls.For(mugshotId),
                request.CapturedAtUtc ?? DateTime.UtcNow);

            // The photo and its link are written in one save, so the photo's own audit row names the record it is on (roadmap
            // 1.3, PR 4c: each row is stamped with its record when written, and kept withheld after the photo leaves it).
            _dbContext.Mugshots.Add(mugshot);

            var existingLinks = await _dbContext.MugshotLinks
                .Where(l => l.OwnerType == request.OwnerType && l.OwnerId == request.OwnerId)
                .OrderBy(l => l.DisplayOrder)
                .ToListAsync(cancellationToken);

            var shouldBePrimary = request.MakePrimary || existingLinks.Count == 0 || existingLinks.All(l => !l.IsPrimary);

            if (shouldBePrimary)
            {
                foreach (var existingLink in existingLinks.Where(l => l.IsPrimary))
                {
                    existingLink.SetPrimary(false);
                }
            }

            var link = new MugshotLink(
                jurisdictionId,
                mugshot.Id,
                request.OwnerType,
                request.OwnerId,
                _tenantProvider.GetUserId(),
                shouldBePrimary,
                existingLinks.Count);

            _dbContext.MugshotLinks.Add(link);
            await _dbContext.SaveChangesAsync(cancellationToken);

            return mugshot.Id;
        }
        catch
        {
            await _storageService.DeleteAsync(saveResult.StoragePath, CancellationToken.None);
            throw;
        }
    }

    private async Task EnsureOwnerExistsAsync(string ownerType, Guid ownerId, CancellationToken cancellationToken)
    {
        // The owner's read permission too (roadmap 1.3): no photos on a record the user cannot read.
        var exists = _dbContext.Access.CanReadOwner(ownerType) && ownerType switch
        {
            // A retired (merged) name is there: its edit rules refuse it with name.merged, as primary and remove do.
            MugshotOwnerTypes.Name => await _dbContext.Names.AnyAsync(n => n.Id == ownerId, cancellationToken),
            MugshotOwnerTypes.Arrest => await _dbContext.Arrests.AnyAsync(a => a.Id == ownerId, cancellationToken),
            _ => false
        };

        if (!exists)
        {
            throw new InvalidOperationException("The selected record could not be found for mugshot linking.");
        }
    }
}
