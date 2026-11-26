using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.UI.Authorization;

namespace Modules.Records.UI.Tests.Authorization;

/// <summary>
/// The UI host's authorization for a test without a database: the page policies, decided against
/// <paramref name="roles"/> (by default the default role set) for a user whose active agency is <paramref name="agencyId"/>.
/// </summary>
internal static class TestAuthorization
{
    public static IServiceCollection AddPagePolicies(
        this IServiceCollection services, IAgencyRolePermissions? roles = null, Guid agencyId = default)
    {
        RecordsAuthorizationPolicies.RegisterPolicies(services);
        services.TryAddSingleton(roles ?? new DefaultRolesOnly());
        services.TryAddScoped<ITenantProvider>(_ => new FixedAgency(agencyId));
        return services;
    }

    /// <summary>An agency that never changed a role.</summary>
    internal class DefaultRolesOnly : IAgencyRolePermissions
    {
        public virtual IReadOnlySet<string> For(Guid agencyId, string role) => RolePermissions.For(role);

        public bool IsGranted(Guid agencyId, Guid userId, string permission, Func<string, bool> isInRole) => IsGranted(agencyId, permission, isInRole);


        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole)
            => RoleNames.All.Any(r => isInRole(r) && For(agencyId, r).Contains(permission));

        public void Invalidate(Guid agencyId) { }
    }

    private sealed class FixedAgency(Guid agencyId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => Guid.Empty;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => Guid.Empty;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }
}
