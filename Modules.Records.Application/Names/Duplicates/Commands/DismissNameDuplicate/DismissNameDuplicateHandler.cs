using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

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

        var pair = await DuplicatePairsAsSeen.FindAsync(_db, request.CandidateId, cancellationToken);

        pair.Dismiss(userId, DateTime.UtcNow);
        await _db.SaveChangesAsync(cancellationToken);
    }
}
