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

    public SetPrimaryMugshotHandler(IApplicationDbContext dbContext, IModificationContext modificationContext)
    {
        _dbContext = dbContext;
        _modificationContext = modificationContext;
    }

    public async Task Handle(SetPrimaryMugshotCommand request, CancellationToken cancellationToken)
    {
        await AgencyRecordAccess.EnsureCanAccessOwnerAsync(
            _dbContext, request.OwnerType, request.OwnerId, cancellationToken);
        await MugshotOwnerRules.EnsureMayChangePhotosAsync(_dbContext, request.OwnerType, request.OwnerId, _modificationContext, cancellationToken);

        var links = await _dbContext.MugshotLinks
            .Where(l => l.OwnerType == request.OwnerType && l.OwnerId == request.OwnerId)
            .ToListAsync(cancellationToken);

        var target = links.FirstOrDefault(l => l.MugshotId == request.MugshotId)
            ?? throw new InvalidOperationException("Mugshot link not found.");

        foreach (var link in links)
        {
            link.SetPrimary(link.Id == target.Id);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
