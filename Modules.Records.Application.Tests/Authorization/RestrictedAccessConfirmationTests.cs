using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Common;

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
    public async Task Restricted_access_given_or_widened_needs_the_confirmation_and_nothing_else_does()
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
        var refused = RestrictedAccessConfirmation.Refusal(RestrictedAccessConfirmation.Needed(modules, Agency, widened), new StateProfile("TX"));
        Assert.Equal([Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive], refused.Permissions);
        Assert.Equal("confirmation-required", ConfirmationRequiredException.Code);
        Assert.Contains("restricted.juvenile, restricted.sensitive", refused.Message);
        Assert.Equal([Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive],
            await RequireAsync(RestrictedAccessConfirmation.Needed(modules, Agency, widened), confirmed: true));

        // Taking restricted access away, or narrowing it, needs nothing.
        Assert.Empty(await RequireAsync(RestrictedAccessConfirmation.Needed(modules, Agency, RoleGrants.Widened(after, before)), confirmed: false));
    }

    [Fact]
    public void A_permission_of_a_module_limited_to_units_needs_the_confirmation_in_that_agency_only()
    {
        var module = ModuleCatalog.ForPermission(Permissions.ReleaseRead)!;
        var modules = new LimitedModules { [module.Key] = Agency };
        KeyValuePair<string, PermissionScope>[] widened = [new(Permissions.ReleaseRead, PermissionScope.Agency)];

        Assert.Equal([Permissions.ReleaseRead], RestrictedAccessConfirmation.Needed(modules, Agency, widened));
        Assert.Empty(RestrictedAccessConfirmation.Needed(modules, Guid.NewGuid(), widened));
    }

    [Fact]
    public void The_refusal_says_why_restricted_access_is_kept_apart_with_the_law_of_the_agencys_state_alone()
    {
        string[] needed = [Permissions.CaseRead, Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive];

        var texas = RestrictedAccessConfirmation.Refusal(needed, new StateProfile("TX"));
        Assert.Equal(needed, texas.Permissions);
        // A permission that only a module's limit to units brings here has no reason of its own.
        Assert.Equal([Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive], texas.Reasons.Keys.Order(StringComparer.Ordinal));
        Assert.EndsWith("(Family Code 58.008(b)(2))", texas.Reasons[Permissions.RestrictedJuvenile]);

        var elsewhere = RestrictedAccessConfirmation.Refusal(needed, new StateProfile("NM"));
        Assert.StartsWith("Opens records about children", elsewhere.Reasons[Permissions.RestrictedJuvenile]);
        Assert.DoesNotContain("Family Code", elsewhere.Reasons[Permissions.RestrictedJuvenile]);
    }

    // Confirmed, or with nothing to confirm, it reads nothing: the agency's state is read only for a refusal.
    private static Task<IReadOnlyList<string>> RequireAsync(IReadOnlyList<string> needed, bool confirmed)
        => RestrictedAccessConfirmation.RequireAsync(null!, Agency, needed, confirmed, CancellationToken.None);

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
