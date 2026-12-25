using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.Tests.Configurations;

/// <summary>
/// The field contact settings (roadmap 1.17 PR 2, Settings): their defaults in every state, the two legal floors kept whatever
/// is stored, the ranges, and who changes the ones that decide a removal. <c>SettingsCatalogTests</c> holds the rest.
/// </summary>
public sealed class FieldContactSettingsTests
{
    private static readonly string[] Keys =
    [
        ConfigurationKeys.FieldContactBasisRequiredKinds, ConfigurationKeys.FieldContactJuvenileRestrictionRoles,
        ConfigurationKeys.FieldContactReview, ConfigurationKeys.FieldContactRetentionMonths,
        ConfigurationKeys.FieldContactJuvenileRetentionMonths, ConfigurationKeys.FieldContactDisposalConfirmation,
        ConfigurationKeys.FieldContactSearchPurpose,
    ];

    [Fact]
    public void The_seven_settings_are_the_field_contacts_area_with_the_same_defaults_in_every_state()
    {
        Assert.Equal(Keys.Order(StringComparer.Ordinal),
            SettingsCatalog.All.Where(d => d.Area == SettingAreas.FieldContacts).Select(d => d.Key).Order(StringComparer.Ordinal));
        Assert.Contains(SettingAreas.FieldContacts, SettingAreas.All);
        // Stop data is Texas's alone for now, with no setting (the owner's ruling of 20 December 2026, A3).
        Assert.Null(SettingsCatalog.Find("FieldContactStopData"));

        foreach (var state in new[] { StateProfile.Texas, StateProfile.FromConfigValue("OK"), StateProfile.FromConfigValue("CO") })
        {
            Assert.Equal(
                ["Detention,MotorVehicleStop", "Contacted,Driver,Passenger,Companion", "DetentionsAndNotableStops", "36", "12", "AnotherUser", "Off"],
                Keys.Select(k => SettingsCatalog.Get(k).Resolve(null, state)));
            Assert.All(Keys, k => Assert.True(SettingsCatalog.Get(k).Applies(state)));
        }
    }

    [Theory]
    [InlineData("None", "Detention,MotorVehicleStop")]
    [InlineData("Observation", "Observation,Detention,MotorVehicleStop")]
    [InlineData("consensual, detention", "Consensual,Detention,MotorVehicleStop")]
    [InlineData("MotorVehicleStop,Consensual,Observation", "Observation,Consensual,Detention,MotorVehicleStop")]
    public void A_detention_and_a_stop_always_need_their_basis(string stored, string used)
        => FloorIsKept(ConfigurationKeys.FieldContactBasisRequiredKinds, stored, used);

    [Theory]
    [InlineData("None", "Contacted,Driver")]
    [InlineData("Companion", "Contacted,Driver,Companion")]
    [InlineData("passenger", "Contacted,Driver,Passenger")]
    public void A_child_contacted_or_driving_always_makes_it_a_juvenile_record(string stored, string used)
        => FloorIsKept(ConfigurationKeys.FieldContactJuvenileRestrictionRoles, stored, used);

    private static void FloorIsKept(string key, string stored, string used)
    {
        var definition = SettingsCatalog.Get(key);
        Assert.Null(definition.Validate(stored));
        // Saved with the floor, and read with it where an import or an older version stored less.
        Assert.Equal(used, definition.Canonical(stored));
        Assert.Equal(used, definition.Resolve(stored, StateProfile.Texas));
        Assert.NotNull(definition.LegalBasis(StateProfile.Texas));
    }

    [Theory]
    [InlineData(ConfigurationKeys.FieldContactBasisRequiredKinds, "Interview", "Detention,MotorVehicleStop")]
    [InlineData(ConfigurationKeys.FieldContactBasisRequiredKinds, "2", "Detention,MotorVehicleStop")]
    [InlineData(ConfigurationKeys.FieldContactBasisRequiredKinds, " , ", "Detention,MotorVehicleStop")]
    // One that cannot be read restricts by every role, the default, rather than by fewer.
    [InlineData(ConfigurationKeys.FieldContactJuvenileRestrictionRoles, "Contacted,Witness", "Contacted,Driver,Passenger,Companion")]
    [InlineData(ConfigurationKeys.FieldContactJuvenileRestrictionRoles, "1", "Contacted,Driver,Passenger,Companion")]
    [InlineData(ConfigurationKeys.FieldContactReview, "detentions", "DetentionsAndNotableStops")]
    [InlineData(ConfigurationKeys.FieldContactRetentionMonths, "11", "36")]
    [InlineData(ConfigurationKeys.FieldContactRetentionMonths, "61", "36")]
    [InlineData(ConfigurationKeys.FieldContactRetentionMonths, "0", "36")]
    [InlineData(ConfigurationKeys.FieldContactJuvenileRetentionMonths, "5", "12")]
    [InlineData(ConfigurationKeys.FieldContactJuvenileRetentionMonths, "61", "12")]
    [InlineData(ConfigurationKeys.FieldContactDisposalConfirmation, "Nobody", "AnotherUser")]
    [InlineData(ConfigurationKeys.FieldContactSearchPurpose, "Yes", "Off")]
    public void A_value_that_is_not_one_of_the_settings_is_refused_and_one_stored_anyway_reads_as_the_default(string key, string value, string used)
    {
        var definition = SettingsCatalog.Get(key);
        Assert.NotNull(definition.Validate(value));
        Assert.Equal(used, definition.Resolve(value, StateProfile.Texas));
    }

    [Theory]
    [InlineData(ConfigurationKeys.FieldContactRetentionMonths, 12, 60)]
    [InlineData(ConfigurationKeys.FieldContactJuvenileRetentionMonths, 6, 60)]
    public void The_retention_periods_take_their_range(string key, int lowest, int highest)
    {
        var definition = SettingsCatalog.Get(key);
        Assert.Equal((lowest, highest), (definition.Minimum, definition.Maximum));
        Assert.All(new[] { lowest, highest }, months => Assert.Null(definition.Validate(months.ToString())));
    }

    [Fact]
    public void The_settings_that_decide_a_removal_need_fieldcontact_manage_besides_admin_config()
    {
        string[] removal =
        [
            ConfigurationKeys.FieldContactRetentionMonths, ConfigurationKeys.FieldContactJuvenileRetentionMonths,
            ConfigurationKeys.FieldContactDisposalConfirmation,
        ];
        Assert.All(Keys, k => Assert.Equal(
            removal.Contains(k) ? Permissions.FieldContactManage : Permissions.AdminConfig, SettingsCatalog.Get(k).Permission));
        // Until the PR that reads it, the page says that nothing does, and of no other.
        Assert.All(Keys, k => Assert.Equal(
            k == ConfigurationKeys.FieldContactDisposalConfirmation, SettingsCatalog.Get(k).Description.Contains("Not acted on yet.")));
    }

    [Fact]
    public void None_is_for_a_region_to_set()
        => Assert.All(Keys, k => Assert.Equal(SettingLayers.Agency, SettingsCatalog.Get(k).Layers));
}
