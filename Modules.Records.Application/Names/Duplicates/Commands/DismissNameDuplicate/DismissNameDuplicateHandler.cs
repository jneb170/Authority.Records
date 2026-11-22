using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Names.Duplicates.Commands.DismissNameDuplicate;

public sealed class DismissNameDuplicateHandler : IRequestHandler<DismissNameDuplicateCommand>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;

    public DismissNameDuplicateHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    {
        _db = db;
        _tenantProvider = tenantProvider;
    }

    public async Task Handle(DismissNameDuplicateCommand request, CancellationToken cancellationToken)
    {
        var userId = _tenantProvider.GetUserId();

        // The jurisdiction filter keeps another jurisdiction's pairs out of reach.
        var pair = await _db.NameDuplicateCandidates.FirstOrDefaultAsync(c => c.Id == request.CandidateId, cancellationToken)
            ?? throw new DomainException("duplicate.not-found", "That possible duplicate was not found.");

        pair.Dismiss(userId, DateTime.UtcNow);
        await _db.SaveChangesAsync(cancellationToken);
    }
}
