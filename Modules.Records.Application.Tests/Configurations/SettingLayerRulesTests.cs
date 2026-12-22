using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Tests.Infrastructure;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Configurations;

/// <summary>
/// Roadmap 3.11 PR 1: every setting declares its layers, its purpose and, where law or the CJIS Security Policy bounds it,
/// which way is stricter (D3, D4, D5, D8, D18); the rule reader resolves through the layers and says where each value came
/// from (D6, D29), and with nothing above the agency its answer is today's to the character.
/// </summary>
public sealed class SettingLayerRulesTests
{
    private static readonly StateProfile Oklahoma = new("OK");

    private static SettingContext Context(StateProfile state) => new(state, Guid.NewGuid(), new DefaultAgencyRoles());

    // ---- The declarations (D3, D4, D5, D8) --------------------------------------------------------------------------

    [Fact]
    public void Every_setting_keeps_the_layer_rules()
    {
        var problems = SettingsCatalog.All.SelectMany(SettingLayerRules.Problems).ToList();
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Every_setting_is_the_agencys_alone_until_the_readers_are_moved()
    {
        // D10: no setting takes the region layer while any reader of it queries the table itself (PRs 2 and 3), and the
        // role and user layers have no table before PRs 8 and 10. PR 4a changes this test with the seven region values.
        Assert.All(SettingsCatalog.All, d =>
        {
            Assert.Equal(SettingLayers.Agency, d.Layers);
            Assert.Equal(SettingPurpose.Rule, d.Purpose);
        });
    }

    [Fact]
    public void The_settings_bounded_by_law_or_cjis_declare_which_way_is_stricter()
    {
        var declared = SettingsCatalog.All.Where(d => d.StricterIs is not null)
            .ToDictionary(d => d.Key, d => (d.StricterIs!.Value, d.NoLimit));

        Assert.Equal(
            new Dictionary<string, (Stricter, int?)>
            {
                [ConfigurationKeys.AdultCriminalAge] = (Stricter.Higher, null),
                [ConfigurationKeys.CitationMinimumDaysToAppearance] = (Stricter.Higher, null),
                [ConfigurationKeys.ReleaseResponseDays] = (Stricter.Lower, 0),
                [ConfigurationKeys.SessionAbsoluteLimitHours] = (Stricter.Lower, null),
                [ConfigurationKeys.SessionIdleLockMinutes] = (Stricter.Lower, null),
                [ConfigurationKeys.PasswordMinimumLength] = (Stricter.Higher, null),
                [ConfigurationKeys.AuditAccessRetentionDays] = (Stricter.Higher, null),
                [ConfigurationKeys.InterfaceCallDays] = (Stricter.Higher, null),
                [ConfigurationKeys.InterfaceKeyLifetimeDays] = (Stricter.Lower, null),
                [ConfigurationKeys.WarrantFirstValidationDays] = (Stricter.Lower, null),
                [ConfigurationKeys.WarrantValidationMonths] = (Stricter.Lower, null),
            }.OrderBy(p => p.Key, StringComparer.Ordinal),
            declared.OrderBy(p => p.Key, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(Stricter.Lower, 10, 20, true)]
    [InlineData(Stricter.Lower, 20, 10, false)]
    [InlineData(Stricter.Lower, 15, 15, true)]
    [InlineData(Stricter.Higher, 18, 17, true)]
    [InlineData(Stricter.Higher, 17, 18, false)]
    [InlineData(Stricter.Higher, 17, 17, true)]
    public void A_value_is_as_strict_in_the_declared_direction(Stricter direction, int value, int than, bool expected) =>
        Assert.Equal(expected, Bounded(direction).IsAtLeastAsStrict(value, than));

    [Theory]
    [InlineData(5, 10, true)]
    [InlineData(10, 5, false)]
    [InlineData(5, 0, true)]   // any target is stricter than none: with 0 the law's date applies
    [InlineData(0, 5, false)]
    [InlineData(0, 0, true)]
    public void No_limit_is_the_loosest_value_whichever_way_is_stricter(int value, int than, bool expected) =>
        Assert.Equal(expected, SettingsCatalog.Get(ConfigurationKeys.ReleaseResponseDays).IsAtLeastAsStrict(value, than));

    [Fact]
    public void A_setting_with_no_direction_has_no_stricter_value() =>
        Assert.Throws<InvalidOperationException>(() => SettingsCatalog.Get(ConfigurationKeys.CaseStalledAfterDays).IsAtLeastAsStrict(5, 10));

    [Fact]
    public void Each_agency_check_listed_as_the_states_only_reads_the_state_and_nothing_else()
    {
        foreach (var key in SettingLayerRules.AgencyChecksOfTheStateOnly)
        {
            var d = SettingsCatalog.Get(key);
            Assert.NotNull(d.CheckForAgency);
            foreach (var state in new[] { StateProfile.Texas, Oklahoma })
            {
                foreach (var value in SampleValues(d, state))
                {
                    var canonical = d.Canonical(value);
                    var answers = new[]
                    {
                        d.CheckForAgency!(canonical, new SettingContext(state, Guid.NewGuid(), new DefaultAgencyRoles())),
                        d.CheckForAgency!(canonical, new SettingContext(state, Guid.NewGuid(), new NoRoles(), NibrsCargoTheftLocked: true)),
                    };
                    Assert.True(answers[0] == answers[1], $"{key} \"{value}\" in {state.Code}: {answers[0]} / {answers[1]}");
                }
            }

            // The samples reach both sides of each Texas check, so the comparison above is not of two nulls only.
            var texasAnswers = SampleValues(d, StateProfile.Texas)
                .Select(v => d.CheckForAgency!(d.Canonical(v), Context(StateProfile.Texas))).ToList();
            Assert.True(texasAnswers.Any(a => a is null) && texasAnswers.Any(a => a is not null), $"{key}: the samples never pass or never fail");
        }
    }

    [Fact]
    public void A_region_layer_is_refused_on_a_setting_that_belongs_to_one_agency()
    {
        foreach (var key in new[]
                 {
                     ConfigurationKeys.AgencyState, ConfigurationKeys.AgencyOri, ConfigurationKeys.ReadModelRebuildSchedule,
                     ConfigurationKeys.AuditAccessRetentionDays, ConfigurationKeys.OrganizationScope, ConfigurationKeys.LockTakeoverRoles,
                     ConfigurationKeys.NibrsReportsCargoTheft, ConfigurationKeys.SessionIdleLockMinutes, ConfigurationKeys.SealedWarrantNotice,
                     ConfigurationKeys.JuvenileRestrictionRoles,
                 })
        {
            var regional = SettingsCatalog.Get(key) with { Layers = SettingLayers.Region | SettingLayers.Agency };
            Assert.Contains(SettingLayerRules.Problems(regional), p => p.Contains("takes the region layer", StringComparison.Ordinal));
        }

        // A plain rule an agency would share with its region, and one whose agency check reads only the state.
        foreach (var key in new[] { ConfigurationKeys.CaseStalledAfterDays, ConfigurationKeys.CitationMinimumDaysToAppearance })
            Assert.Empty(SettingLayerRules.Problems(SettingsCatalog.Get(key) with { Layers = SettingLayers.Region | SettingLayers.Agency }));
    }

    [Fact]
    public void Each_setting_marked_by_name_is_in_the_catalog_with_a_reason()
    {
        foreach (var (key, why) in SettingLayerRules.MarkedByName)
        {
            Assert.NotNull(SettingsCatalog.Find(key));
            Assert.False(string.IsNullOrWhiteSpace(why), key);
        }
    }

    [Fact]
    public void A_rule_setting_cannot_be_held_by_a_role_or_a_user()
    {
        var d = SettingsCatalog.Get(ConfigurationKeys.CaseStalledAfterDays);
        Assert.Contains(SettingLayerRules.Problems(d with { Layers = SettingLayers.Agency | SettingLayers.Role }), p => p.Contains("(D3)"));
        Assert.Contains(SettingLayerRules.Problems(d with { Layers = SettingLayers.User }), p => p.Contains("(D3)"));
        Assert.Contains(SettingLayerRules.Problems(d with { Layers = SettingLayers.None }), p => p.Contains("(D4)"));
    }

    [Fact]
    public void An_experience_setting_has_no_legal_basis_floor_or_typed_text_and_needs_admin_config()
    {
        var plain = Experience();
        Assert.Empty(SettingLayerRules.Problems(plain));

        Assert.NotEmpty(SettingLayerRules.Problems(plain with { LegalBasisFor = _ => "A law." }));
        Assert.NotEmpty(SettingLayerRules.Problems(plain with { StateMinimum = _ => 3 }));
        Assert.NotEmpty(SettingLayerRules.Problems(plain with { Permission = Permissions.AdminUsers }));
        Assert.NotEmpty(SettingLayerRules.Problems(plain with { Kind = SettingKind.Text }));
        Assert.NotEmpty(SettingLayerRules.Problems(plain with { CheckForAgency = (_, _) => null }));
        Assert.NotEmpty(SettingLayerRules.Problems(plain with { Required = true }));
    }

    [Fact]
    public void A_stricter_direction_is_declared_only_where_it_means_something()
    {
        // A text setting has no direction; a floor makes a higher value stricter; a bound whole number must say which way.
        Assert.NotEmpty(SettingLayerRules.Problems(SettingsCatalog.Get(ConfigurationKeys.CitationFineAlternativesNotice) with { StricterIs = Stricter.Lower }));
        Assert.NotEmpty(SettingLayerRules.Problems(SettingsCatalog.Get(ConfigurationKeys.AdultCriminalAge) with { StricterIs = Stricter.Lower }));
        Assert.NotEmpty(SettingLayerRules.Problems(SettingsCatalog.Get(ConfigurationKeys.SessionIdleLockMinutes) with { StricterIs = null }));
        Assert.NotEmpty(SettingLayerRules.Problems(SettingsCatalog.Get(ConfigurationKeys.CaseStalledAfterDays) with { NoLimit = 0 }));
    }

    // ---- The rule reader (D3, D6) -------------------------------------------------------------------------------------

    [Fact]
    public void With_nothing_above_the_agency_the_chain_gives_todays_value_for_every_setting_and_stored_value()
    {
        foreach (var d in SettingsCatalog.All.Where(d => d.Purpose == SettingPurpose.Rule))
        {
            foreach (var stateCode in new[] { UsStates.Texas, "OK", "CA" })
            {
                foreach (var stored in StoredValues(d, new StateProfile(stateCode)))
                {
                    var rows = new List<StoredSetting>();
                    if (d.Key != ConfigurationKeys.AgencyState)
                        rows.Add(new StoredSetting(ConfigurationKeys.AgencyState, stateCode, null));
                    if (stored is not null)
                        rows.Add(new StoredSetting(d.Key, stored, null));
                    var settings = AgencySettings.From(rows);
                    var expected = d.Resolve(stored, settings.State);

                    // In PR 1 the chain is the agency's row over the default, so these hold the reader to Resolve until
                    // PR 4a puts the region between them.
                    Assert.True(expected == settings.Effective(d.Key), $"{d.Key} \"{stored}\" in {stateCode}: Effective");
                    var context = Context(settings.State);
                    var inUse = settings.InUse(d.Key, context);
                    Assert.True(expected == inUse.Value, $"{d.Key} \"{stored}\" in {stateCode}: InUse");

                    // The source: unset is never the agency's; a value every rule accepts always is (pinned to the default
                    // included); a refused value the default replaces is not.
                    var why = $"{d.Key} \"{stored}\" in {stateCode}: Source {inUse.Source}";
                    if (stored is null)
                        Assert.True(inUse.Source != SettingSource.Agency, why);
                    else if (d.Validate(stored, context) is null)
                        Assert.True(inUse.Source == SettingSource.Agency, why);
                    else if (expected == d.Resolve(null, settings.State))
                        Assert.True(inUse.Source != SettingSource.Agency, why);
                }
            }
        }
    }

    [Fact]
    public void An_unset_value_is_the_states_only_where_the_state_changes_it()
    {
        var texas = AgencySettings.From([new StoredSetting(ConfigurationKeys.AgencyState, UsStates.Texas, null)]);
        var oklahoma = AgencySettings.From([new StoredSetting(ConfigurationKeys.AgencyState, "OK", null)]);

        // Texas: a person under 17 is a child (Family Code 51.02(2)); elsewhere the product's 18.
        Assert.Equal(new SettingInUse("17", SettingSource.State), texas.InUse(ConfigurationKeys.AdultCriminalAge, Context(texas.State)));
        Assert.Equal(new SettingInUse("18", SettingSource.Default), oklahoma.InUse(ConfigurationKeys.AdultCriminalAge, Context(oklahoma.State)));

        // The Texas floor of 10 days is Texas's, though the product's own default is also 10: the agency cannot go below it.
        // Elsewhere there is no floor, and the same 10 is the product's.
        Assert.Equal(new SettingInUse("10", SettingSource.State), texas.InUse(ConfigurationKeys.CitationMinimumDaysToAppearance, Context(texas.State)));
        Assert.Equal(new SettingInUse("10", SettingSource.Default), oklahoma.InUse(ConfigurationKeys.CitationMinimumDaysToAppearance, Context(oklahoma.State)));

        // A product default above the state's floor is the product's.
        var higherDefault = SettingsCatalog.Get(ConfigurationKeys.CitationMinimumDaysToAppearance) with { DefaultFor = _ => "14", ResolveWith = null };
        Assert.Equal(SettingSource.Default, higherDefault.InheritedSource(StateProfile.Texas));

        // A Texas-only notice is Texas's in Texas, and absent, the product's, elsewhere.
        Assert.Equal(SettingSource.State, texas.InUse(ConfigurationKeys.CitationFineAlternativesNotice, Context(texas.State)).Source);
        Assert.Equal(new SettingInUse(null, SettingSource.Default), oklahoma.InUse(ConfigurationKeys.CitationFineAlternativesNotice, Context(oklahoma.State)));
    }

    [Fact]
    public void Outside_texas_no_unset_value_is_the_states()
    {
        // Texas first, any state: only Texas's rules are on file, so another state's agency inherits the product's own
        // defaults, and its page never names its state as the source of a value.
        foreach (var stateCode in UsStates.All.Select(s => s.Code).Where(c => c != UsStates.Texas))
        {
            var state = new StateProfile(stateCode);
            foreach (var d in SettingsCatalog.All.Where(d => d.Scope == SettingScope.Agency))
                Assert.True(d.InheritedSource(state) == SettingSource.Default, $"{d.Key} in {stateCode}");
        }
    }

    [Fact]
    public void A_stored_value_is_the_agencys_when_it_is_in_use_and_not_when_the_default_replaces_it()
    {
        var texas = StateProfile.Texas;
        var context = Context(texas);

        // Accepted, and accepted though equal to the default (pinned).
        Assert.Equal(new SettingInUse("14", SettingSource.Agency), SettingsCatalog.Get(ConfigurationKeys.CaseStalledAfterDays).InUse("14", context));
        var age = SettingsCatalog.Get(ConfigurationKeys.AdultCriminalAge);
        Assert.Equal(new SettingInUse("17", SettingSource.Agency), age.InUse("17", context));
        Assert.Equal(new SettingInUse("18", SettingSource.Agency), age.InUse("18", context));

        // Under the Texas floor: refused, and the reader uses the floor instead, which is Texas's.
        Assert.NotNull(age.Validate("16", context));
        Assert.Equal(new SettingInUse("17", SettingSource.State), age.InUse("16", context));
        var appearance = SettingsCatalog.Get(ConfigurationKeys.CitationMinimumDaysToAppearance);
        Assert.NotNull(appearance.Validate("5", context));
        Assert.Equal(new SettingInUse("10", SettingSource.State), appearance.InUse("5", context));

        // Unreadable: the default replaces it.
        Assert.Equal(SettingSource.Default, SettingsCatalog.Get(ConfigurationKeys.CaseStalledAfterDays).InUse("soon", context).Source);

        // Refused, but the lock code still uses it (stored before the 60-second minimum): what is in use is the agency's.
        var lockTimeout = SettingsCatalog.Get(ConfigurationKeys.LockTimeoutSeconds);
        Assert.NotNull(lockTimeout.Validate("30", context));
        Assert.Equal(new SettingInUse("30", SettingSource.Agency), lockTimeout.InUse("30", context));
    }

    [Fact]
    public void The_rule_reader_refuses_an_experience_setting()
    {
        var settings = AgencySettings.From([]);
        var experience = Experience();

        var effective = Assert.Throws<InvalidOperationException>(() => settings.Effective(experience));
        Assert.Contains("experience setting", effective.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => settings.InUse(experience, Context(settings.State)));

        // The same setting declared as a rule is read.
        Assert.Equal("Home", settings.Effective(experience with { Purpose = SettingPurpose.Rule }));
    }

    // ---- Helpers ------------------------------------------------------------------------------------------------------

    private static SettingDefinition Bounded(Stricter direction) =>
        SettingsCatalog.Get(ConfigurationKeys.SessionIdleLockMinutes) with { StricterIs = direction };

    /// <summary>A starting screen, as PR 11 declares one: an experience setting held by the agency, a role and a user.</summary>
    private static SettingDefinition Experience() => new()
    {
        Key = "StartingScreen",
        Area = SettingAreas.AgencyAndState,
        Title = "Starting screen",
        Description = "The screen a person sees after signing in.",
        Kind = SettingKind.Choice,
        AllowedValues = [new SettingChoice("Home", "Home"), new SettingChoice("Search", "Search")],
        DefaultFor = _ => "Home",
        Purpose = SettingPurpose.Experience,
        Layers = SettingLayers.Agency | SettingLayers.Role | SettingLayers.User,
    };

    /// <summary>Unset, the default, every allowed value, and values that are refused, unreadable, out of range or lenient.</summary>
    private static IEnumerable<string?> StoredValues(SettingDefinition d, StateProfile state)
    {
        yield return null;
        foreach (var value in SampleValues(d, state))
            yield return value;
    }

    private static IEnumerable<string> SampleValues(SettingDefinition d, StateProfile state)
    {
        if (d.Default(state) is { } defaultValue)
        {
            yield return defaultValue;
            yield return $" {defaultValue} ";
        }
        foreach (var choice in d.AllowedValues)
            yield return choice.Code;
        if (d.AllowedValues.Count > 1)
            yield return string.Join(",", d.AllowedValues.Take(2).Select(c => c.Code));
        foreach (var value in new[] { "", " ", "not a value", "-1", "0", "1", "16", "17", "30", "60", "99999", "1.5", "None" })
            yield return value;
        // Dates, for the records release lists: the Friday before Independence Day 2026 (a Saturday), a Tuesday that is no
        // observed holiday, and eleven days in one year (over the Texas limit of ten nonbusiness days).
        yield return "2026-07-03";
        yield return "2026-07-07";
        yield return string.Join(",", Enumerable.Range(1, 11).Select(d => $"2026-08-{d:00}"));
        if (d.Minimum is { } min)
            yield return (min - 1).ToString();
        if (d.Maximum is { } max)
            yield return (max + 1).ToString();
    }

    private sealed class NoRoles : IAgencyRolePermissions
    {
        public IReadOnlySet<string> For(Guid agencyId, string role) => new HashSet<string>();
        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) => false;
        public void Invalidate(Guid agencyId) { }
    }
}
