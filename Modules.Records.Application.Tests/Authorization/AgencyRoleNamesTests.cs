using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Roadmap 1.3R PR 3a: an agency's roles are its default roles, keyed by their code names, and its custom roles, keyed
/// <c>custom-</c> and twelve lower-case letters and digits (R1), so a custom key can never be a default key, <c>Super</c> or an
/// Identity role; and the defaults as roles became data are frozen for the rows saved before (R9).
/// </summary>
public sealed class AgencyRoleNamesTests
{
    [Theory]
    [InlineData("custom-abcdef123456", true)]
    [InlineData("custom-000000000000", true)]
    [InlineData("custom-ABCDEF123456", false)]
    [InlineData("custom-abcdef12345", false)]
    [InlineData("custom-abcdef1234567", false)]
    [InlineData("custom-abcdef-12345", false)]
    [InlineData("custom-abcdef123456\n", false)]
    [InlineData(" custom-abcdef123456", false)]
    [InlineData("Custom-abcdef123456", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_custom_key_is_custom_and_twelve_lower_case_letters_and_digits(string? key, bool isCustom)
        => Assert.Equal(isCustom, AgencyRoleNames.IsCustomKey(key));

    [Fact]
    public void No_default_key_nor_Super_is_a_custom_key_and_only_the_agency_roles_are_default_keys()
    {
        foreach (var role in RoleNames.All)
        {
            Assert.False(AgencyRoleNames.IsCustomKey(role), role);
            Assert.Equal(role != RoleNames.Super, AgencyRoleNames.IsDefaultKey(role));
            Assert.Equal(role != RoleNames.Super, AgencyRoleNames.IsRoleKey(role));
        }
        Assert.False(AgencyRoleNames.IsDefaultKey("officer"));
        Assert.True(AgencyRoleNames.IsRoleKey("custom-abcdef123456"));
    }

    [Fact]
    public void A_row_counts_by_its_default_key_or_as_a_well_formed_custom_role()
    {
        var jurisdiction = Guid.NewGuid();
        var agency = Guid.NewGuid();
        Assert.True(AgencyRoleNames.Counts(AgencyRole.Create(jurisdiction, agency, RoleNames.Officer)));
        Assert.True(AgencyRoleNames.Counts(AgencyRole.CreateCustom(jurisdiction, agency, "custom-abcdef123456", "Reserve", null, null, [], null)));
        Assert.False(AgencyRoleNames.Counts(AgencyRole.Create(jurisdiction, agency, "Ghost")));
        Assert.False(AgencyRoleNames.Counts(AgencyRole.Create(jurisdiction, agency, "custom-abcdef123456")));
        Assert.False(AgencyRoleNames.Counts(AgencyRole.CreateCustom(jurisdiction, agency, "custom-x", "Odd", null, null, [], null)));
    }

    [Fact]
    public void The_name_shown_is_the_agencys_else_the_codes()
    {
        var row = AgencyRole.Create(Guid.NewGuid(), Guid.NewGuid(), RoleNames.Officer);
        Assert.Equal("Patrol officer", AgencyRoleNames.NameShown(RoleNames.Officer, null));
        Assert.Equal("Patrol officer", AgencyRoleNames.NameShown(RoleNames.Officer, row));
        row.Rename("Deputy", null);
        Assert.Equal("Deputy", AgencyRoleNames.NameShown(RoleNames.Officer, row));
    }

    /// <summary>The agency roles there were then. A default role added since has none: no row of it was saved before.</summary>
    private static readonly string[] RolesThen = [.. RoleNames.Agency.Except([RoleNames.CustodianOfRecords, RoleNames.RecordsManagementOfficer])];

    [Fact]
    public void The_defaults_as_roles_became_data_are_frozen_for_every_agency_role_of_then_and_read_as_grants()
    {
        Assert.Empty(RolePermissions.AsOfRoleEditor(RoleNames.CustodianOfRecords));
        Assert.Empty(RolePermissions.AsOfRoleEditor(RoleNames.RecordsManagementOfficer));
        foreach (var role in RolesThen)
        {
            var frozen = RolePermissions.AsOfRoleEditor(role);
            Assert.NotEmpty(frozen);
            foreach (var (permission, scope) in PermissionScopes.Read(frozen))
            {
                Assert.True(Permissions.Agency.Contains(permission) || Permissions.Retired.Contains(permission), $"{role}: {permission}");
                Assert.Contains(scope, PermissionScopes.AllowedFor(permission));
            }
        }
        Assert.Empty(RolePermissions.AsOfRoleEditor(RoleNames.Super));
        Assert.Empty(RolePermissions.AsOfRoleEditor("custom-abcdef123456"));
    }

    [Fact]
    public void The_frozen_defaults_are_exactly_those_roles_as_data_shipped_with()
    {
        // Pinned (R9): each default role's grants as stored when 1.3R PR 3a shipped, which a row saved before then is read
        // against. They never change: a release that changes a default leaves these as they are.
        var counts = RolesThen.ToDictionary(r => r, r => RolePermissions.AsOfRoleEditor(r).Count);
        Assert.Equal(new Dictionary<string, int>
        {
            [RoleNames.Admin] = 74, [RoleNames.Command] = 29, [RoleNames.Supervisor] = 66, [RoleNames.Officer] = 29,
            [RoleNames.Investigator] = 30, [RoleNames.InvestigationsSupervisor] = 29, [RoleNames.Dispatcher] = 12,
            [RoleNames.Records] = 52, [RoleNames.RecordsSupervisor] = 59, [RoleNames.EvidenceTechnician] = 20,
            [RoleNames.InternalAffairs] = 21, [RoleNames.Analyst] = 18, [RoleNames.Auditor] = 5,
        }, counts);
        var text = string.Concat(RolesThen.Select(r =>
            $"{r}:{string.Join(' ', RolePermissions.AsOfRoleEditor(r).Order(StringComparer.Ordinal))}\n"));
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
        Assert.Equal("6b8e31e7fbd5eee7ca449a235318a9f6995a13ed98d41ed4699520c1d7ea8b93", hash);
    }

    [Fact]
    public void A_row_saved_before_roles_were_data_was_saved_against_the_frozen_defaults()
    {
        var officer = AgencyRole.Create(Guid.NewGuid(), Guid.NewGuid(), RoleNames.Officer);
        Assert.True(RoleGrants.DefaultsSeen(officer).SetEquals(RolePermissions.AsOfRoleEditor(RoleNames.Officer)));

        officer.SetPermissions(["incident.read"], ["incident.read", "records.route"], savedByEditor: true);
        Assert.True(RoleGrants.DefaultsSeen(officer).SetEquals(["incident.read", "records.route"]));

        var empty = AgencyRole.CreateCustom(Guid.NewGuid(), Guid.NewGuid(), "custom-abcdef123456", "Volunteer", null, null, [], null);
        Assert.Empty(RoleGrants.DefaultsSeen(empty));
        Assert.Empty(RoleGrants.DefaultsOf(empty.RoleName, empty));
        Assert.Equal(RoleGrants.Defaults(RoleNames.Officer), RoleGrants.DefaultsOf(RoleNames.Officer, null));
    }

    // Roadmap 1.3R PR 3a, second part: R4's names, R18's limit and the key a create makes (R1).

    private static readonly Guid Agency = Guid.NewGuid();

    public static TheoryData<string> EveryReservedName()
    {
        // Distinct, since a key that is its own display name (Dispatcher) would repeat a case xUnit then skips.
        var names = new List<string>();
        foreach (var key in RoleNames.Agency)
            names.AddRange([key, key.ToUpperInvariant(), RoleNames.DisplayName(key), "  " + RoleNames.DisplayName(key).ToLowerInvariant() + " "]);
        names.AddRange([RoleNames.Super, "super"]);
        var data = new TheoryData<string>();
        foreach (var name in names.Distinct(StringComparer.Ordinal))
            data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(EveryReservedName))]
    public void No_custom_role_may_take_a_default_roles_key_or_code_name_nor_Super_case_ignored(string name)
        => Assert.NotNull(AgencyRoleNames.NameRefusal(name, key: null, []));

    [Fact]
    public void A_default_role_may_keep_its_own_key_or_code_name_but_not_another_defaults_whatever_the_agency_renamed_it()
    {
        Assert.Null(AgencyRoleNames.NameRefusal(RoleNames.DisplayName(RoleNames.Officer), RoleNames.Officer, []));
        Assert.Null(AgencyRoleNames.NameRefusal("officer", RoleNames.Officer, []));
        Assert.NotNull(AgencyRoleNames.NameRefusal(RoleNames.DisplayName(RoleNames.Supervisor), RoleNames.Officer, []));

        // Supervisor renamed "Sergeant": its code name stays reserved, and "Sergeant" is now taken.
        var sergeant = AgencyRole.Create(Guid.NewGuid(), Agency, RoleNames.Supervisor);
        sergeant.Rename("Sergeant", null);
        Assert.NotNull(AgencyRoleNames.NameRefusal(RoleNames.DisplayName(RoleNames.Supervisor), key: null, [sergeant]));
        Assert.NotNull(AgencyRoleNames.NameRefusal("SERGEANT", key: null, [sergeant]));
        Assert.Null(AgencyRoleNames.NameRefusal("Sergeant", RoleNames.Supervisor, [sergeant]));
    }

    [Fact]
    public void A_name_is_unique_among_the_agencys_roles_retired_ones_included_case_ignored_but_its_own()
    {
        var reserve = AgencyRole.CreateCustom(Guid.NewGuid(), Agency, "custom-abcdef123456", "Reserve officer", null, null, [], null);
        var retired = AgencyRole.CreateCustom(Guid.NewGuid(), Agency, "custom-000000000002", "Dispatcher trainee", null, null, [], null);
        retired.Retire(new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc));
        AgencyRole[] rows = [reserve, retired];

        Assert.Contains("Reserve officer", AgencyRoleNames.NameRefusal("reserve OFFICER", key: null, rows));
        Assert.Contains("retired", AgencyRoleNames.NameRefusal("Dispatcher Trainee", key: null, rows));
        Assert.Null(AgencyRoleNames.NameRefusal("Reserve Officer", reserve.RoleName, rows));
        Assert.Null(AgencyRoleNames.NameRefusal("Volunteer", key: null, rows));

        // A row that is not one of the agency's roles (a key the code no longer knows) holds no name.
        var stray = AgencyRole.Create(Guid.NewGuid(), Agency, "Chaplain");
        stray.Rename("Volunteer", null);
        Assert.Null(AgencyRoleNames.NameRefusal("Volunteer", key: null, [stray]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" A ")]
    [InlineData("Reserve \"officer\"")]
    [InlineData("Reserve\u202Eofficer")]
    [InlineData("none")] // what a setting that lists roles reads as no role, and as a key (1.3R, R16)
    [InlineData("custom-abcdef123456")]
    public void A_name_is_two_to_sixty_characters_trimmed_with_no_quote_nor_control_character_and_reads_as_no_other_thing(string? name)
        => Assert.NotNull(AgencyRoleNames.NameRefusal(name, key: null, []));

    [Fact]
    public void Sixty_characters_is_the_longest_name_and_four_hundred_the_longest_description()
    {
        Assert.Null(AgencyRoleNames.NameRefusal(new string('a', 60), key: null, []));
        Assert.NotNull(AgencyRoleNames.NameRefusal(new string('a', 61), key: null, []));
        Assert.Null(AgencyRoleNames.NameRefusal("Ab", key: null, []));
        Assert.Null(AgencyRoleNames.DescriptionRefusal(new string('a', 400)));
        Assert.Null(AgencyRoleNames.DescriptionRefusal(null));
        Assert.NotNull(AgencyRoleNames.DescriptionRefusal(new string('a', 401)));
        Assert.NotNull(AgencyRoleNames.DescriptionRefusal("Line one\nline two"));
        Assert.NotNull(AgencyRoleNames.DescriptionRefusal("Says \"hello\""));
    }

    [Fact]
    public void A_new_key_is_a_custom_key_and_the_limit_is_fifty()
    {
        for (var i = 0; i < 20; i++)
        {
            var key = AgencyRoleNames.NewCustomKey();
            Assert.True(AgencyRoleNames.IsCustomKey(key), key);
            Assert.False(AgencyRoleNames.IsDefaultKey(key));
        }
        Assert.Equal(50, AgencyRoleNames.MaxCustomRoles);
    }

    [Theory]
    [InlineData("Reserve  officer")]
    [InlineData("Reserve\u00A0officer")]
    [InlineData("Reserve\u2003officer")]
    [InlineData("Reserve \u201Cofficer\u201D")]
    [InlineData("Reserve \u00ABofficer\u00BB")]
    [InlineData("Reserve \u2036officer")]
    [InlineData("Reserve \u02BAofficer")]
    [InlineData("Reserve \u2E42officer")]
    [InlineData("Reserve \u301Fofficer")]
    [InlineData("Reserve \uFF02officer")]
    [InlineData("Chief\u2019s aide")]
    [InlineData("\u2018Reserve\u2019 officer")]
    [InlineData("Reserve \u2039officer\u203A")]
    public void A_name_that_looks_like_another_or_closes_an_audit_rows_quotes_is_refused(string name)
        => Assert.NotNull(AgencyRoleNames.NameRefusal(name, key: null, []));

    [Theory]
    [InlineData("Patrol \u201Cdeputies\u201D")]
    [InlineData("ok\u201D. Role Admin retired: \u201Cx")]
    [InlineData("Reserve \u2033officer")]
    [InlineData("Reserve \u2036officer")]
    [InlineData("Reserve \u02BAofficer")]
    [InlineData("Reserve \u2E42officer")]
    [InlineData("Reserve \u301Fofficer")]
    [InlineData("Reserve \uFF02officer")]
    public void A_description_holding_a_double_quotation_mark_or_one_that_reads_as_it_is_refused(string description)
        => Assert.NotNull(AgencyRoleNames.DescriptionRefusal(description));

    [Theory]
    [InlineData("The chief\u2019s aides")]
    [InlineData("The chief's aides")]
    [InlineData("\u2018Reserve\u2019 officers")]
    public void A_description_may_hold_an_apostrophe_or_a_single_quotation_mark_which_closes_no_double_quote(string description)
        => Assert.Null(AgencyRoleNames.DescriptionRefusal(description));

    [Fact]
    public void An_ordinary_apostrophe_is_allowed_in_a_name()
        => Assert.Null(AgencyRoleNames.NameRefusal("Chief's aide", key: null, []));

    [Fact]
    public void The_Super_roles_name_is_reserved_too()
    {
        Assert.NotNull(AgencyRoleNames.NameRefusal(RoleNames.DisplayName(RoleNames.Super), key: null, []));
        Assert.NotNull(AgencyRoleNames.NameRefusal(RoleNames.DisplayName(RoleNames.Super).ToUpperInvariant(), key: null, []));
    }
}
