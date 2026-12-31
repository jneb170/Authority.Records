using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Roadmap 1.17 PR 2 (<c>Documents/specs/1.17-field-interviews.md</c>, D1, D16, A13): the five field contact permissions, the
/// roles that hold them by default, what each needs beside it, and the switchable module they come with.
/// </summary>
public sealed class FieldContactPermissionDefaultsTests
{
    private const string Read = Permissions.FieldContactRead;
    private const string Write = Permissions.FieldContactWrite;
    private const string Review = Permissions.FieldContactReview;
    private const string Delete = Permissions.FieldContactDelete;
    private const string Manage = Permissions.FieldContactManage;
    private static readonly string[] FieldContact = [Read, Write, Review, Delete, Manage];

    private static bool IsFieldContact(string permission) => permission.StartsWith("fieldcontact.", StringComparison.Ordinal);

    [Fact]
    public void The_five_permissions_are_in_the_catalogue_and_the_switchable_field_contacts_module()
    {
        Assert.Equal(FieldContact.Order(StringComparer.Ordinal), Permissions.All.Where(IsFieldContact).Order(StringComparer.Ordinal));
        Assert.All(FieldContact, p =>
        {
            Assert.Contains(p, Permissions.Agency);
            Assert.Equal("Field contacts", Assert.Single(PermissionCatalog.AgencyPermissions, i => i.Permission == p).Area);
            Assert.Equal(ModuleCatalog.FieldContacts, ModuleCatalog.ForPermission(p)?.Key);
        });
        var module = ModuleCatalog.Find(ModuleCatalog.FieldContacts)!;
        Assert.True(module.Switchable);
        Assert.Empty(module.DependsOn);
        Assert.Equal("Field contacts", module.Name);
    }

    [Fact]
    public void Every_field_contact_act_needs_field_contact_read_and_none_is_restricted_access()
    {
        Assert.All(FieldContact.Where(p => p != Read), p => Assert.Equal([Read], PermissionCatalog.Requires(p)));
        Assert.Empty(PermissionCatalog.Requires(Read));
        Assert.DoesNotContain(FieldContact, RolePermissions.RestrictedAccess.Contains);
    }

    /// <summary>
    /// Contacts are restrictable since PR 3, so an agency can narrow who reads and works on them as it can for a report; every
    /// role holds them agency-wide until it does (A13). Managing them is agency-wide only: a retention schedule is the agency's.
    /// </summary>
    [Fact]
    public void Each_is_given_agency_wide_and_can_be_narrowed_except_managing_them()
    {
        Assert.All(FieldContact, p => Assert.All(RolePermissions.RolesWith(p), role => Assert.Equal(PermissionScope.Agency, RolePermissions.ScopeFor(role, p))));
        Assert.All(FieldContact.Where(p => p != Manage), p => Assert.Equal(PermissionScopes.AllowedFor(Permissions.CitationRead).Order(), PermissionScopes.AllowedFor(p).Order()));
        Assert.Contains(PermissionScope.Own, PermissionScopes.AllowedFor(Read));
        Assert.Equal([PermissionScope.Agency], PermissionScopes.AllowedFor(Manage));
    }

    public static TheoryData<string, string[]> Defaults() => new()
    {
        { RoleNames.Officer, [Read, Write] },
        { RoleNames.Investigator, [Read, Write] },
        { RoleNames.InvestigationsSupervisor, [Read, Write] },
        { RoleNames.Supervisor, [Read, Write, Review, Delete] },
        { RoleNames.Records, [Read, Write, Manage] },
        { RoleNames.RecordsSupervisor, [Read, Write, Manage] },
        { RoleNames.Command, [Read] },
        { RoleNames.Analyst, [Read] },
        { RoleNames.Admin, [Read, Write, Review, Delete, Manage] },
        // No investigative use for who officers spoke to.
        { RoleNames.Dispatcher, [] },
        { RoleNames.EvidenceTechnician, [] },
        { RoleNames.InternalAffairs, [] },
        { RoleNames.Auditor, [] },
        { RoleNames.CustodianOfRecords, [] },
        { RoleNames.RecordsManagementOfficer, [] },
        { RoleNames.Super, [] },
    };

    [Theory]
    [MemberData(nameof(Defaults))]
    public void Each_role_holds_the_field_contact_permissions_the_spec_gives_it(string role, string[] expected)
        => Assert.Equal(expected.Order(StringComparer.Ordinal), RolePermissions.For(role).Where(IsFieldContact).Order(StringComparer.Ordinal));

    [Fact]
    public void The_table_names_every_role()
        => Assert.Equal(RoleNames.All.Order(StringComparer.Ordinal), Defaults().Select(row => (string)row[0]).Order(StringComparer.Ordinal));

    [Fact]
    public void A_role_on_the_legacy_basis_holds_what_its_default_gained()
    {
        foreach (var role in RoleNames.BeforeDefaultRoleSet)
        {
            Assert.DoesNotContain(RolePermissions.Legacy(role), IsFieldContact);
            var legacy = AgencyRole.Create(Guid.NewGuid(), Guid.NewGuid(), role);
            legacy.KeepOnLegacyBasis([]);
            var held = RoleGrants.Held(legacy);
            Assert.All(RolePermissions.For(role).Where(IsFieldContact), p => Assert.True(held.ContainsKey(p), $"{role} {p}"));
        }
    }

    [Fact]
    public void Deleted_contacts_are_seen_with_the_delete_permission_only()
    {
        Assert.True(Access(Read).CanReadFieldContacts);
        Assert.False(Access(Read, Write, Review, Manage).CanSeeDeletedFieldContacts);
        Assert.True(Access(Read, Delete).CanSeeDeletedFieldContacts);
        // records.read, the read of every other record, is not enough, and neither is a delete without the read.
        Assert.False(Access(Permissions.RecordsRead, Permissions.IncidentRead).CanReadFieldContacts);
        Assert.False(Access(Delete).CanSeeDeletedFieldContacts);
    }

    private static RecordAccess Access(params string[] held) => RecordAccess.For(Guid.NewGuid(), Guid.NewGuid(), held.Contains);
}
