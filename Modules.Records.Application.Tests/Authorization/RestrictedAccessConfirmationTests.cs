using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Roadmap 1.3R, R10: of what a change widens, restricted access and the permissions of a module the agency limited to
/// units need the request's confirmation; without it the change is refused naming them, and with it they are what the audit
/// row names. A permission taken away or narrowed widens nothing.
/// </summary>
public sealed class RestrictedAccessConfirmationTests
{
    private static readonly Guid Agency = Guid.NewGuid();

    [Fact]
    public void Restricted_access_given_or_widened_needs_the_confirmation_and_nothing_else_does()
    {
        var modules = new LimitedModules();
        var before = new Dictionary<string, PermissionScope>
        {
            [Permissions.IncidentRead] = PermissionScope.Agency,
            [Permissions.RestrictedJuvenile] = PermissionScope.Unit,
        };
        var after = new Dictionary<string, PermissionScope>
        {
            [Permissions.IncidentRead] = PermissionScope.Agency,
            [Permissions.IncidentWrite] = PermissionScope.Agency,
            [Permissions.RestrictedJuvenile] = PermissionScope.Agency,
            [Permissions.RestrictedSensitive] = PermissionScope.Agency,
        };
        var widened = RoleGrants.Widened(before, after);

        Assert.Equal([Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive], RestrictedAccessConfirmation.Needed(modules, Agency, widened));
        var refused = Assert.Throws<ConfirmationRequiredException>(() => RestrictedAccessConfirmation.Require(modules, Agency, widened, confirmed: false));
        Assert.Equal([Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive], refused.Permissions);
        Assert.Equal("confirmation-required", ConfirmationRequiredException.Code);
        Assert.Contains("restricted.juvenile, restricted.sensitive", refused.Message);
        Assert.Equal([Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive],
            RestrictedAccessConfirmation.Require(modules, Agency, widened, confirmed: true));

        // Taking restricted access away, or narrowing it, needs nothing.
        Assert.Empty(RestrictedAccessConfirmation.Require(modules, Agency, RoleGrants.Widened(after, before), confirmed: false));
    }

    [Fact]
    public void A_permission_of_a_module_limited_to_units_needs_the_confirmation_in_that_agency_only()
    {
        var module = ModuleCatalog.ForPermission(Permissions.ReleaseRead)!;
        var modules = new LimitedModules { [module.Key] = Agency };
        KeyValuePair<string, PermissionScope>[] widened = [new(Permissions.ReleaseRead, PermissionScope.Agency)];

        Assert.Equal([Permissions.ReleaseRead], RestrictedAccessConfirmation.Needed(modules, Agency, widened));
        Assert.Throws<ConfirmationRequiredException>(() => RestrictedAccessConfirmation.Require(modules, Agency, widened, confirmed: false));
        Assert.Empty(RestrictedAccessConfirmation.Needed(modules, Guid.NewGuid(), widened));
    }

    private sealed class LimitedModules : Dictionary<string, Guid>, IAgencyModules
    {
        public bool IsSwitchedOn(Guid agencyId, string moduleKey) => true;
        public bool IsEnabled(Guid agencyId, string moduleKey) => true;
        public bool Allows(Guid agencyId, string permission) => true;
        public bool Allows(Guid agencyId, Guid userId, string permission) => true;

        public IReadOnlySet<Guid>? LimitedTo(Guid agencyId, string moduleKey)
            => TryGetValue(moduleKey, out var agency) && agency == agencyId ? new HashSet<Guid> { Guid.NewGuid() } : null;

        public void Invalidate(Guid agencyId) { }
    }
}
