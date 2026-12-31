using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Roadmap 1G.1 PR 18a (<c>Documents/specs/1G.1-state-and-national-lookups.md</c>, D6 and "Permissions"): the eight lookup permissions, the roles that hold each by default, the seven
/// that are restricted access, and the module. The requests that use some of them come with later parts, so <c>RequestRolesBaseline.tsv</c> does not hold those yet.
/// </summary>
public sealed class LookupPermissionDefaultsTests
{
    private static readonly string[] Lookups =
    [
        Permissions.LookupAnswers, Permissions.LookupAudit, Permissions.LookupConfigure, Permissions.LookupDisseminate, Permissions.LookupFile, Permissions.LookupHistory,
        Permissions.LookupOperators, Permissions.LookupRun,
    ];

    private static readonly string[] Work = [Permissions.LookupAnswers, Permissions.LookupFile, Permissions.LookupRun];

    private static bool OfLookups(string permission) => permission.StartsWith("lookup.", StringComparison.Ordinal);

    public static TheoryData<string, string[]> Defaults() => new()
    {
        { RoleNames.Officer, Work },
        { RoleNames.Investigator, Work },
        { RoleNames.Records, Work },
        { RoleNames.EvidenceTechnician, Work },
        { RoleNames.Supervisor, [Permissions.LookupAnswers, Permissions.LookupDisseminate, Permissions.LookupFile, Permissions.LookupRun] },
        { RoleNames.InvestigationsSupervisor, [Permissions.LookupAnswers, Permissions.LookupDisseminate, Permissions.LookupFile, Permissions.LookupRun] },
        { RoleNames.RecordsSupervisor, [.. Lookups.Where(p => p != Permissions.LookupHistory)] },
        { RoleNames.Dispatcher, [Permissions.LookupRun] },
        { RoleNames.Command, [Permissions.LookupAnswers, Permissions.LookupAudit] },
        { RoleNames.Auditor, [Permissions.LookupAudit] },
        { RoleNames.Admin, [Permissions.LookupConfigure] },
        { RoleNames.Analyst, [] },
        { RoleNames.CustodianOfRecords, [] },
        { RoleNames.InternalAffairs, [] },
        { RoleNames.RecordsManagementOfficer, [] },
        { RoleNames.Super, [] },
    };

    [Theory]
    [MemberData(nameof(Defaults))]
    public void Each_role_holds_the_lookup_permissions_the_spec_gives_it(string role, string[] expected) =>
        Assert.Equal(expected, RolePermissions.For(role).Where(OfLookups).Order(StringComparer.Ordinal));

    [Fact]
    public void Every_default_role_is_in_the_table() =>
        Assert.Equal(RoleNames.All.Order(StringComparer.Ordinal), Defaults().Select(d => (string)d[0]).Order(StringComparer.Ordinal));

    [Fact]
    public void All_but_the_settings_are_restricted_access_and_all_are_in_the_switchable_module()
    {
        Assert.Equal(Lookups, Permissions.All.Where(OfLookups).Order(StringComparer.Ordinal));
        Assert.Equal(Lookups.Where(p => p != Permissions.LookupConfigure), RolePermissions.RestrictedAccess.Where(OfLookups).Order(StringComparer.Ordinal));
        Assert.All(Lookups, p =>
        {
            Assert.Contains(p, Permissions.Agency);
            Assert.Equal(ModuleCatalog.Lookups, ModuleCatalog.ForPermission(p)?.Key);
            // Agency-wide or not held at all: nobody asks "for their own".
            Assert.Equal([PermissionScope.Agency], PermissionScopes.AllowedFor(p));
        });
        Assert.True(ModuleCatalog.Find(ModuleCatalog.Lookups)!.Switchable);
    }

    /// <summary>An agency that kept the roles it had before the default set changed gets them as its roles' defaults have them now.</summary>
    [Fact]
    public void A_role_on_the_legacy_basis_holds_what_its_default_does()
    {
        foreach (var role in RoleNames.BeforeDefaultRoleSet)
        {
            var legacy = AgencyRole.Create(Guid.NewGuid(), Guid.NewGuid(), role);
            legacy.KeepOnLegacyBasis([]);
            Assert.Equal(RolePermissions.For(role).Where(OfLookups).Order(StringComparer.Ordinal), RoleGrants.Held(legacy).Keys.Where(OfLookups).Order(StringComparer.Ordinal));
        }
    }
}
