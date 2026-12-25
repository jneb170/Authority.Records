using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.Common;

/// <summary>
/// The current user's <see cref="RecordAccess"/>, from <see cref="ICurrentUserContext.HasPermission"/> (the agency's
/// roles and modules) and the tenant's active agency. Resolves both on each read, lazily, so the database context
/// can depend on it without a cycle through the role and module caches, which load with a context of their own.
/// </summary>
internal sealed class CurrentRecordAccess(IServiceProvider services) : IRecordAccessContext
{
    public RecordAccess Current
    {
        get
        {
            var user = services.GetRequiredService<ICurrentUserContext>();
            var agencyId = AgencyId();
            var userId = UserId();
            return RecordAccess.For(agencyId, userId, user.HasPermission, () => CoveringUnits(agencyId, userId),
                user.ScopeOf, () => UnitsForScopes(agencyId, userId), () => NondisclosureByPermissionOnly(agencyId),
                () => FieldContactCutoffs(agencyId));
        }
    }

    // Whether a record under an order of nondisclosure is for holders of its permission alone (roadmap 1.20; 3.3 D15): the
    // agency's setting, cached with its structure, asked only for a user without the permission. Unknown without an agency or the
    // service, which closes such a record to them.
    private bool NondisclosureByPermissionOnly(Guid agencyId)
        => agencyId == Guid.Empty || services.GetService<IUserOrganization>() is not { } organization
           || organization.NondisclosureByPermissionOnly(agencyId);

    // When the agency's field contacts pass their retention period (roadmap 1.17, D19), asked only when contacts are read. Unknown
    // without an agency or the service, which reads only what is held.
    private FieldContactCutoffs FieldContactCutoffs(Guid agencyId)
        => agencyId == Guid.Empty || services.GetService<IUserOrganization>() is not { } organization
            ? Domain.FieldContacts.FieldContactCutoffs.Unknown
            : organization.FieldContactCutoffs(agencyId);

    // What unit and division scope cover for the user (roadmap 1.3, PR 5): asked only when they read something, or hold a
    // restricted-access permission, at one of them. Unknown (no unit covered) without a user, an agency or the service,
    // which fails closed.
    private ScopeUnits UnitsForScopes(Guid agencyId, Guid userId)
    {
        if (agencyId == Guid.Empty || userId == Guid.Empty || services.GetService<IUserOrganization>() is not { } organization)
            return ScopeUnits.Unknown;
        return For(organization, agencyId, userId);
    }

    /// <summary>The agency's <c>OrganizationScope</c> and the user's unit and division subtrees today.</summary>
    internal static ScopeUnits For(IUserOrganization organization, Guid agencyId, Guid userId)
    {
        if (!organization.ScopesByUnit(agencyId))
            return new ScopeUnits(false, [], []);
        var place = organization.For(agencyId, userId);
        return new ScopeUnits(true, [.. place.UnitSubtree], [.. place.DivisionSubtree]);
    }

    // The units whose place on an access list covers the user (roadmap 1.3, PR 4c): theirs today and every unit above.
    // Cached per agency by IUserOrganization; none without a user, an agency or the service (hand-built test hosts).
    private IReadOnlyCollection<Guid>? CoveringUnits(Guid agencyId, Guid userId)
    {
        if (agencyId == Guid.Empty || userId == Guid.Empty || services.GetService<IUserOrganization>() is not { } organization)
            return null;
        return organization.For(agencyId, userId).UnitsAndAncestors;
    }

    private Guid UserId()
    {
        try
        {
            return services.GetRequiredService<ITenantProvider>().GetUserId();
        }
        catch (InvalidOperationException)
        {
            return Guid.Empty;
        }
    }

    // HttpTenantProvider throws for a user with no agency claim (Super), who sees no agency's records.
    private Guid AgencyId()
    {
        try
        {
            return services.GetRequiredService<ITenantProvider>().GetAgencyId();
        }
        catch (InvalidOperationException)
        {
            return Guid.Empty;
        }
    }
}
