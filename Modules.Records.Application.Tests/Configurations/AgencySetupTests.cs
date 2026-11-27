using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Setup;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Configurations;

/// <summary>
/// Agency setup (roadmap 1.26): who holds the jurisdiction-level setup permission, and how the values setup asks for are
/// checked against the settings catalog for the chosen state.
/// </summary>
public sealed class AgencySetupTests
{
    private static readonly Guid HomeAgency = Guid.NewGuid();

    private static Func<string, bool> In(params string[] roles) => roles.Contains;

    [Fact]
    public void A_jurisdiction_admin_holds_setup_and_an_agency_admin_does_not()
    {
        Assert.True(RolePermissions.IsGrantedInJurisdiction(Permissions.AgencySetUp, Guid.Empty, In(RoleNames.Admin)));
        Assert.False(RolePermissions.IsGrantedInJurisdiction(Permissions.AgencySetUp, HomeAgency, In(RoleNames.Admin)));
        Assert.False(RolePermissions.IsGrantedInJurisdiction(Permissions.AgencySetUp, Guid.Empty, In(RoleNames.Supervisor, RoleNames.Officer)));
        // Super users get no tenant access, so not this either, even holding Admin as well.
        Assert.False(RolePermissions.IsGrantedInJurisdiction(Permissions.AgencySetUp, Guid.Empty, In(RoleNames.Super)));
        Assert.False(RolePermissions.IsGrantedInJurisdiction(Permissions.AgencySetUp, Guid.Empty, In(RoleNames.Super, RoleNames.Admin)));
    }

    [Fact]
    public void Super_powers_follow_the_Super_role_and_agency_permissions_are_not_jurisdiction_level()
    {
        Assert.True(RolePermissions.IsGrantedInJurisdiction(Permissions.SuperJurisdictions, Guid.Empty, In(RoleNames.Super)));
        Assert.False(RolePermissions.IsGrantedInJurisdiction(Permissions.SuperJurisdictions, Guid.Empty, In(RoleNames.Admin)));
        Assert.False(RolePermissions.IsGrantedInJurisdiction(Permissions.AdminAgencies, Guid.Empty, In(RoleNames.Admin)));
    }

    [Fact]
    public void Setup_is_decided_by_the_home_agency_whatever_agency_the_user_works_in()
    {
        var roles = new StoredRoles();
        // A jurisdiction admin working in an agency they set up keeps the power; that agency's Admin role never holds it.
        Assert.True(roles.IsGrantedToUser(HomeAgency, Guid.Empty, Guid.NewGuid(), Permissions.AgencySetUp, In(RoleNames.Admin)));
        Assert.False(roles.IsGrantedToUser(HomeAgency, HomeAgency, Guid.NewGuid(), Permissions.AgencySetUp, In(RoleNames.Admin)));
        Assert.Equal(0, roles.Asked);
        // Any other permission still asks the agency's roles.
        Assert.True(roles.IsGrantedToUser(HomeAgency, Guid.Empty, Guid.NewGuid(), Permissions.AdminAgencies, In(RoleNames.Admin)));
        Assert.Equal(1, roles.Asked);
    }

    [Fact]
    public void No_agency_role_and_no_default_role_set_holds_setup()
    {
        Assert.DoesNotContain(Permissions.AgencySetUp, Permissions.Agency);
        Assert.All(RoleNames.All, r => Assert.DoesNotContain(Permissions.AgencySetUp, RolePermissions.For(r)));
        Assert.Equal([RoleNames.Admin], RolePermissions.RolesWith(Permissions.AgencySetUp));
    }

    [Fact]
    public void Valid_choices_pass()
    {
        Assert.Empty(AgencyDefaults.Check(new AgencySetupChoices("tx", "America/Chicago", TimeDisplayFormats.Hour12, "yyyy-xxxxxx"), Guid.NewGuid(), new StoredRoles()));
        Assert.Empty(AgencyDefaults.Check(new AgencySetupChoices("OK", "Central Standard Time"), Guid.NewGuid(), new StoredRoles()));
    }

    [Fact]
    public void Each_refusal_is_keyed_by_its_field_and_names_the_setting()
    {
        var failures = AgencyDefaults.Check(new AgencySetupChoices("TX", "Mars/Olympus", "25h", IncidentFormat: "nonsense"), Guid.NewGuid(), new StoredRoles());
        var byField = failures.ToDictionary(f => f.PropertyName, f => f.ErrorMessage);
        Assert.StartsWith("Time zone must be an IANA time zone", byField[ConfigurationKeys.TimeZoneId]);
        Assert.StartsWith("Clock must be one of", byField[ConfigurationKeys.TimeDisplayFormat]);
        Assert.StartsWith("Incident number format", byField[ConfigurationKeys.IncidentFormat]);
        Assert.Equal(3, failures.Count);
    }

    [Theory]
    [InlineData("", "Choose the agency's state.")]
    [InlineData("ZZ", "State must be a two-letter US state or territory code")]
    public void A_missing_or_unknown_state_is_refused_alone(string state, string message)
    {
        var failure = Assert.Single(AgencyDefaults.Check(new AgencySetupChoices(state, "Mars/Olympus"), Guid.NewGuid(), new StoredRoles()));
        Assert.Equal(nameof(AgencySetupChoices.State), failure.PropertyName);
        Assert.StartsWith(message, failure.ErrorMessage);
    }

    [Fact]
    public void A_missing_time_zone_is_refused()
    {
        var failure = Assert.Single(AgencyDefaults.Check(new AgencySetupChoices("TX", " "), Guid.NewGuid(), new StoredRoles()));
        Assert.Equal(ConfigurationKeys.TimeZoneId, failure.PropertyName);
    }

    [Fact]
    public void Setup_seeds_no_official_code_table()
    {
        var seeded = AgencyDefaults.SeededPicklists().ToList();
        Assert.NotEmpty(seeded);
        Assert.DoesNotContain(seeded, Modules.Records.Application.Configurations.Transfer.OfficialPicklists.Contains);
        Assert.Contains(PicklistTypes.ArrestType, seeded);
    }

    private sealed class StoredRoles : IAgencyRolePermissions
    {
        public int Asked { get; private set; }
        public IReadOnlySet<string> For(Guid agencyId, string role) => RolePermissions.For(role);

        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole)
        {
            Asked++;
            return RolePermissions.IsGranted(permission, isInRole);
        }

        public void Invalidate(Guid agencyId) { }
    }
}

/// <summary>
/// The recommended number formats never write a run of nine or ten bare digits, which the audit trail masks as a social
/// security or telephone number wherever someone searches for it (roadmap 1.4, #295).
/// </summary>
public sealed class NumberFormatDefaultTests
{
    [Theory]
    [InlineData(ConfigurationKeys.DefaultIncidentFormat)]
    [InlineData(ConfigurationKeys.DefaultArrestFormat)]
    [InlineData(ConfigurationKeys.DefaultCitationFormat)]
    public void A_default_format_never_writes_nine_or_ten_bare_digits(string format)
    {
        foreach (var sequence in new long[] { 1, 42, 999_999, 1_000_000, 99_999_999 })
        {
            var number = Modules.Records.Domain.Common.Implementations.IncidentNumFormatter.Format(format, 2026, 11, 27, sequence);
            Assert.DoesNotMatch(@"(?<!\d)\d{9,10}(?!\d)", number);
        }
    }
}
