using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.PropertyItems.Commands.SoftDeletePropertyItem;

/// <summary>
/// Deletes a property item (soft delete; it can be restored). Supervisory, because an item is shared
/// by the jurisdiction's agencies (roadmap 1.10, D15).
/// </summary>
[RequiresPermission(Permissions.PropertyDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.PropertyItem, SubjectKey = nameof(PropertyItemId))]
public sealed record SoftDeletePropertyItemCommand(Guid PropertyItemId) : IRequest;

public sealed class SoftDeletePropertyItemHandler : IRequestHandler<SoftDeletePropertyItemCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public SoftDeletePropertyItemHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task Handle(SoftDeletePropertyItemCommand request, CancellationToken cancellationToken)
    {
        var item = await PropertyItemRules.FindAsync(_dbContext, _tenantProvider, request.PropertyItemId, cancellationToken);

        // Someone is editing it, perhaps in another agency: their save would land on a deleted item.
        var timeout = await LockTimeoutResolver.ResolveAsync(
            _dbContext, item.LockedByAgencyId ?? _tenantProvider.GetAgencyId(), cancellationToken);
        if (item.IsLockedByAnother(_tenantProvider.GetUserId(), timeout))
            throw new DomainException("record.locked", "Someone is editing this property item. Try again when they have finished.");

        await PropertyItemRules.EnsureNotOnReportsAsync(_dbContext, item.Id, cancellationToken);
        item.SoftDelete(_tenantProvider.GetUserId());
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
