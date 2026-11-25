using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Roles.Commands.SetAgencyRolePermissions;

public sealed class SetAgencyRolePermissionsHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IAgencyRolePermissions roles) : IRequestHandler<SetAgencyRolePermissionsCommand, long>
{
    internal const string ChangedMeanwhile =
        "Someone else changed this role at the same time. Reload the roles and try again.";

    public async Task<long> Handle(SetAgencyRolePermissionsCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var agencyId = tenant.GetAgencyId();
        if (agencyId == Guid.Empty)
            throw new InvalidOperationException("Choose an agency before changing its roles.");

        var row = await db.AgencyRoles
            .FirstOrDefaultAsync(r => r.AgencyId == agencyId && r.RoleName == request.RoleName, cancellationToken);
        if ((row?.Version ?? 0) != request.ExpectedVersion)
            throw new InvalidOperationException(ChangedMeanwhile);

        var defaults = RolePermissions.For(request.RoleName).ToArray();
        if (row is null)
        {
            row = AgencyRole.Create(jurisdictionId, agencyId, request.RoleName);
            row.SetPermissions(request.Permissions, defaults);

            // Choosing the default for a role never changed changes nothing, and needs no row.
            if (!row.IsCustomized)
                return 0;
            db.AgencyRoles.Add(row);
        }
        else
        {
            row.SetPermissions(request.Permissions, defaults);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || request.ExpectedVersion == 0)
        {
            // Lost a race: another save changed the row, or created it (the unique index) first.
            throw new InvalidOperationException(ChangedMeanwhile, ex);
        }
        finally
        {
            roles.Invalidate(agencyId);
        }

        return row.Version;
    }
}
