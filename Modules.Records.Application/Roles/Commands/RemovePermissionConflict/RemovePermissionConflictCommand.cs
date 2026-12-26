using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Roles.Commands.RemovePermissionConflict;

/// <summary>
/// Removes one of the agency's pairs of permissions (roadmap 1.3 PR 7c; <c>DELETE /api/v1/permission-conflicts/{id}</c>): the
/// row is deleted and its change row names the pair and the mode it had. 404 for a pair the agency does not have.
/// </summary>
[RequiresPermission(Permissions.AdminRoles)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record RemovePermissionConflictCommand(Guid Id) : IRequest<Unit>;

public sealed class RemovePermissionConflictHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<RemovePermissionConflictCommand, Unit>
{
    /// <summary>The answer for a pair the agency does not have (404).</summary>
    public const string NotFound = "Separation rule not found.";

    public async Task<Unit> Handle(RemovePermissionConflictCommand request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var pair = await db.PermissionConflicts.FirstOrDefaultAsync(c => c.Id == request.Id && c.AgencyId == agencyId, cancellationToken)
                   ?? throw new InvalidOperationException(NotFound);
        pair.MarkRemoved();
        db.PermissionConflicts.Remove(pair);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            // Removed, or changed, by someone else meanwhile.
            throw new InvalidOperationException(NotFound, ex);
        }
        return Unit.Value;
    }
}
