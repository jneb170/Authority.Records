using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Roles.Commands.SetAgencyRolePermissions;

public sealed class SetAgencyRolePermissionsHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IAgencyRolePermissions roles,
    ICurrentUserContext currentUser) : IRequestHandler<SetAgencyRolePermissionsCommand, long>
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

        // Nobody grants what they do not hold (roadmap 1.3, D37): every permission this change adds to the role, a reset
        // to the default included, must be one the editor's roles grant in this agency. Removing is always allowed. The
        // code's defaults set an agency up; Super holds no admin.roles. "Holds" is by role, before module switches and
        // unit limits: an administrator outside the unit a module is limited to, or of an agency that switched a module
        // off, still holds its permissions by role and may prepare the roles that use it.
        var current = row?.EffectivePermissions(defaults) ?? (IReadOnlySet<string>)defaults.ToHashSet(StringComparer.Ordinal);
        var held = roles.GrantedBy(agencyId, currentUser.IsInRole);
        var unheld = request.Permissions
            .Where(p => !current.Contains(p) && !held.Contains(p))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        if (unheld.Count > 0)
            throw new UnauthorizedAccessException(
                $"You can only give a role permissions you hold yourself. You don't hold: {string.Join(", ", unheld)}.");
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
