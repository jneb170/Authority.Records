namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Which modules (<see cref="ModuleCatalog"/>) each agency uses (roadmap 1.3). A module the agency never changed is
/// on. A module switched off, or one it depends on switched off, takes every one of its permissions away from
/// everyone in the agency: <see cref="IAgencyRolePermissions.IsGranted"/> asks <see cref="Allows"/>, so the request
/// guard, the page policies, the nav links and the API all agree.
/// </summary>
/// <remarks>Synchronous and cached per agency, like the roles; <see cref="Invalidate"/> drops an agency's entry.</remarks>
public interface IAgencyModules
{
    /// <summary>True when the agency chose to keep <paramref name="moduleKey"/> on (its own setting, ignoring dependencies).</summary>
    bool IsSwitchedOn(Guid agencyId, string moduleKey);

    /// <summary>True when <paramref name="moduleKey"/> and every module it depends on are on in the agency.</summary>
    bool IsEnabled(Guid agencyId, string moduleKey);

    /// <summary>
    /// True when the module <paramref name="permission"/> belongs to is enabled in the agency and not limited to units.
    /// A permission in no module (the Super role's) is allowed. With no agency (<see cref="Guid.Empty"/>) a switchable
    /// module's permission is refused, because no agency chose to use it; a core module's is allowed, so a
    /// jurisdiction's first administrator can create its first agency. A module limited to units is refused here,
    /// because there is no user to place: use the overload that names the user.
    /// </summary>
    bool Allows(Guid agencyId, string permission);

    /// <summary>
    /// As <see cref="Allows(Guid, string)"/>, and a module limited to units is allowed when
    /// <paramref name="userId"/> is assigned today to one of those units or a unit beneath one.
    /// </summary>
    bool Allows(Guid agencyId, Guid userId, string permission);

    /// <summary>The units <paramref name="moduleKey"/> is limited to in the agency; null when it is not limited.</summary>
    IReadOnlySet<Guid>? LimitedTo(Guid agencyId, string moduleKey);

    /// <summary>Forgets the cached modules of <paramref name="agencyId"/>, after one of them changed.</summary>
    void Invalidate(Guid agencyId);
}
