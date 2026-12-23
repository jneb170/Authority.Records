using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Mugshots.Commands.SetPrimaryMugshot;

public sealed class SetPrimaryMugshotHandler : IRequestHandler<SetPrimaryMugshotCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly IModificationContext _modificationContext;
    private readonly ICurrentUserContext _currentUser;

    public SetPrimaryMugshotHandler(IApplicationDbContext dbContext, IModificationContext modificationContext, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _modificationContext = modificationContext;
        _currentUser = currentUser;
    }

    public async Task Handle(SetPrimaryMugshotCommand request, CancellationToken cancellationToken)
    {
        MugshotOwnerRules.EnsureMayWritePhotos(_currentUser, request.OwnerType);
        await AgencyRecordAccess.EnsureCanAccessOwnerAsync(
            _dbContext, request.OwnerType, request.OwnerId, cancellationToken);
        await MugshotOwnerRules.EnsureMayChangePhotosAsync(_dbContext, request.OwnerType, request.OwnerId, _modificationContext, cancellationToken);

        var links = await _dbContext.MugshotLinks
            .Where(l => l.OwnerType == request.OwnerType && l.OwnerId == request.OwnerId)
            .ToListAsync(cancellationToken);

        var hidden = await SealedMugshots.HiddenAsync(_dbContext, [request.MugshotId], cancellationToken);
        var target = links.FirstOrDefault(l => l.MugshotId == request.MugshotId && !hidden.Contains(l.MugshotId))
            ?? throw new InvalidOperationException("Mugshot link not found.");

        foreach (var link in links)
        {
            link.SetPrimary(link.Id == target.Id);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
