using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Tests.Infrastructure;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Configurations;

/// <summary>
/// Roadmap 3.11 PR 1: every setting declares its layers, its purpose and, where law or the CJIS Security Policy bounds it,
/// which way is stricter (D3, D4, D5, D8, D18); the rule reader resolves through the layers and says where each value came
/// from (D6, D29), and with nothing above the agency its answer is today's to the character. PR 4a puts the region's value
/// between the agency's and the state's (D6, D7, D9), with seven settings that take one.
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

    /// <summary>
    /// D8 and D12: the seven values the region has always held, the two session limits and what a shared location must carry (1.12), and nothing else, take its layer;
    /// every other setting is the agency's alone. A setting added to this list changes who may decide it, so it is added here on purpose.
    /// </summary>
    [Fact]
    public void Only_the_listed_settings_may_be_held_above_or_below_the_agency()
    {
        const SettingLayers shortcut = SettingLayers.Region | SettingLayers.Agency | SettingLayers.User;
        var expected = new Dictionary<string, (SettingLayers, SettingPurpose)>
        {
            [ConfigurationKeys.HotkeyNew] = (shortcut, SettingPurpose.Experience),
            [ConfigurationKeys.HotkeyModify] = (shortcut, SettingPurpose.Experience),
            [ConfigurationKeys.HotkeySave] = (shortcut, SettingPurpose.Experience),
            [ConfigurationKeys.HotkeyRelease] = (shortcut, SettingPurpose.Experience),
            // Each person's own (D26); an agency or a region that wants a default for them is a later decision.
            [ConfigurationKeys.Theme] = (SettingLayers.User, SettingPurpose.Experience),
            [ConfigurationKeys.Density] = (SettingLayers.User, SettingPurpose.Experience),
            // What an agency gives everyone, or a role, and a person chooses over (D20); and whose settings somebody with several roles gets (D21).
            [ConfigurationKeys.StartingScreen] = (SettingLayers.Agency | SettingLayers.Role | SettingLayers.User, SettingPurpose.Experience),
            [ConfigurationKeys.RoleOrder] = (SettingLayers.Agency, SettingPurpose.Experience),
            // What the home page shows of the work a person may do (Documents/specs/web-home.md): the agency's, a role's or a person's own.
            [ConfigurationKeys.HomeReviewWork] = (SettingLayers.Agency | SettingLayers.Role | SettingLayers.User, SettingPurpose.Experience),
            [ConfigurationKeys.HomeCaseQueues] = (SettingLayers.Agency | SettingLayers.Role | SettingLayers.User, SettingPurpose.Experience),
            [ConfigurationKeys.HomeRecordsWork] = (SettingLayers.Agency | SettingLayers.Role | SettingLayers.User, SettingPurpose.Experience),
            [ConfigurationKeys.HomeNewButtons] = (SettingLayers.Agency | SettingLayers.Role | SettingLayers.User, SettingPurpose.Experience),
            [ConfigurationKeys.HomeNumbers] = (SettingLayers.Agency | SettingLayers.Role | SettingLayers.User, SettingPurpose.Experience),
            // One name index for the region, so no agency of it may link names another way.
            [ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier] = (SettingLayers.Region, SettingPurpose.Rule),
            [ConfigurationKeys.MustCloseAllArrests] = (SettingLayers.Region | SettingLayers.Agency, SettingPurpose.Rule),
            // The region's agencies share the locations, so the region may say what each must carry (1.12, D2).
            [ConfigurationKeys.LocationRequiredFields] = (SettingLayers.Region | SettingLayers.Agency, SettingPurpose.Rule),
            [ConfigurationKeys.LocationDuplicateOnCreate] = (SettingLayers.Region | SettingLayers.Agency, SettingPurpose.Rule),
            [ConfigurationKeys.MustCloseAllCitations] = (SettingLayers.Region | SettingLayers.Agency, SettingPurpose.Rule),
            [ConfigurationKeys.SessionAbsoluteLimitHours] = (SettingLayers.Region | SettingLayers.Agency, SettingPurpose.Rule),
            [ConfigurationKeys.SessionIdleLockMinutes] = (SettingLayers.Region | SettingLayers.Agency, SettingPurpose.Rule),
            [ConfigurationKeys.PrivilegedReauthenticationMinutes] = (SettingLayers.Region | SettingLayers.Agency, SettingPurpose.Rule),
        };
        // Each person's own lists (PR 9b): what an agency's or a role's list should show is a later decision.
        foreach (var key in ListKeys)
            expected.Add(key, (SettingLayers.User, SettingPurpose.Experience));

        Assert.Equal(
            expected.OrderBy(p => p.Key, StringComparer.Ordinal),
            SettingsCatalog.All.Where(d => d.Layers != SettingLayers.Agency || d.Purpose != SettingPurpose.Rule)
                .ToDictionary(d => d.Key, d => (d.Layers, d.Purpose)).OrderBy(p => p.Key, StringComparer.Ordinal));

        // What an agency may not hold: the shared index's rule, a person's own theme, density and lists, and the citation close rule,
        // which nobody may set until citations can be closed.
        Assert.Equal([ConfigurationKeys.MustCloseAllCitations], SettingLayerRules.NotOpenYet.Keys);
        Assert.Equal(
            ListKeys.Concat([
                ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, ConfigurationKeys.Density, ConfigurationKeys.MustCloseAllCitations,
                ConfigurationKeys.Theme,
            ]).Order(StringComparer.Ordinal),
            SettingsCatalog.All.Where(d => !SettingLayerRules.HeldByAgency(d)).Select(d => d.Key).Order(StringComparer.Ordinal));
        Assert.Equal(
            expected.Where(p => p.Value.Item1.HasFlag(SettingLayers.Region) && p.Key != ConfigurationKeys.MustCloseAllCitations)
                .Select(p => p.Key).Order(StringComparer.Ordinal),
            SettingsCatalog.All.Where(SettingLayerRules.HeldByRegion).Select(d => d.Key).Order(StringComparer.Ordinal));
        // A lock means something only where a layer below could hold a value.
        Assert.Equal(
            [ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier],
            SettingsCatalog.All.Where(d => SettingLayerRules.HeldByRegion(d) && !SettingLayerRules.RegionMayLock(d)).Select(d => d.Key));
        // What a person keeps in UserSettings.
        Assert.Equal(
            ListKeys.Concat([
                ConfigurationKeys.Density, ConfigurationKeys.HotkeyModify, ConfigurationKeys.HotkeyNew, ConfigurationKeys.HotkeyRelease,
                ConfigurationKeys.HotkeySave, ConfigurationKeys.StartingScreen, ConfigurationKeys.Theme, .. HomeKeys,
            ]).Order(StringComparer.Ordinal),
            SettingsCatalog.All.Where(SettingLayerRules.HeldByUser).Select(d => d.Key).Order(StringComparer.Ordinal));
        // What an agency gives a role, and what it may lock (D20, D22): only a setting that a role or a person may hold, so never a rule.
        string[] byRole = [.. HomeKeys, ConfigurationKeys.StartingScreen];
        Assert.Equal(byRole.Order(StringComparer.Ordinal), SettingsCatalog.All.Where(SettingLayerRules.HeldByRole).Select(d => d.Key).Order(StringComparer.Ordinal));
        Assert.Equal(byRole.Order(StringComparer.Ordinal), SettingsCatalog.All.Where(SettingLayerRules.RoleMayLock).Select(d => d.Key).Order(StringComparer.Ordinal));
        string[] agencyLocks =
        [
            ConfigurationKeys.HotkeyModify, ConfigurationKeys.HotkeyNew, ConfigurationKeys.HotkeyRelease, ConfigurationKeys.HotkeySave,
            ConfigurationKeys.StartingScreen, .. HomeKeys,
        ];
        Assert.Equal(
            agencyLocks.Order(StringComparer.Ordinal),
            SettingsCatalog.All.Where(SettingLayerRules.AgencyMayLock).Select(d => d.Key).Order(StringComparer.Ordinal));
    }

    /// <summary>What the home page shows of the work a person may do (Documents/specs/web-home.md).</summary>
    private static readonly string[] HomeKeys =
    [
        ConfigurationKeys.HomeReviewWork, ConfigurationKeys.HomeCaseQueues, ConfigurationKeys.HomeRecordsWork,
        ConfigurationKeys.HomeNewButtons, ConfigurationKeys.HomeNumbers,
    ];

    /// <summary>The settings of the record lists: each list's columns, and the starting filter of those that have one.</summary>
    private static IEnumerable<string> ListKeys => ListSettings.All.SelectMany(l => l.FilterKey is { } filter ? new[] { l.ColumnsKey, filter } : [l.ColumnsKey]);

    /// <summary>D21: the role order is the one experience setting changed with a permission of its own, and why is said.</summary>
    [Fact]
    public void The_role_order_alone_is_an_experience_setting_with_a_permission_of_its_own()
    {
        Assert.Equal([ConfigurationKeys.RoleOrder], SettingLayerRules.ExperienceExceptions.Keys);
        Assert.Equal(Permissions.AdminRoles, SettingsCatalog.Get(ConfigurationKeys.RoleOrder).Permission);
        Assert.Equal([ConfigurationKeys.RoleOrder], SettingsCatalog.All.Where(d => d.Ordered).Select(d => d.Key));
    }

    [Fact]
    public void Who_can_open_a_screen_is_said_only_of_an_experience_settings_own_values()
    {
        var opened = new Dictionary<string, IReadOnlyList<string>> { ["Search"] = [Permissions.RecordsRead] };

        Assert.Empty(SettingLayerRules.Problems(Experience() with { OpenedBy = opened }));
        Assert.Contains("none of its values", Assert.Single(SettingLayerRules.Problems(
            Experience() with { OpenedBy = new Dictionary<string, IReadOnlyList<string>> { ["Map"] = [Permissions.RecordsRead] } })), StringComparison.Ordinal);
        Assert.Contains(SettingLayerRules.Problems(Experience() with { OpenedBy = opened, Purpose = SettingPurpose.Rule, Layers = SettingLayers.Agency }),
            p => p.Contains("what a person may open", StringComparison.Ordinal));
        Assert.Contains("not a list", Assert.Single(SettingLayerRules.Problems(Experience() with { Ordered = true })), StringComparison.Ordinal);
        // Every screen the catalog names is one of its setting's values and says who can open it.
        var screen = SettingsCatalog.Get(ConfigurationKeys.StartingScreen);
        Assert.Equal(StartingScreens.All, screen.AllowedValues.Select(v => v.Code));
        Assert.Equal(StartingScreens.All.Order(StringComparer.Ordinal), screen.OpenedBy.Keys.Order(StringComparer.Ordinal));
        Assert.All(screen.OpenedBy.Values.SelectMany(p => p), p => Assert.Contains(p, Permissions.Agency));
    }

    /// <summary>
    /// D18: a person's own value is one of a closed set (a choice, or keys a shortcut can be), so nothing typed, and nothing about
    /// anybody else, is ever stored in <c>UserSettings</c>; no order for a person's data has to look there.
    /// </summary>
    [Fact]
    public void A_persons_own_setting_takes_a_value_of_a_closed_set()
    {
        foreach (var d in SettingsCatalog.All.Where(SettingLayerRules.HeldByUser))
        {
            Assert.All(["Maria Garcia", "Maria", "Alt+Maria", "Alt+M Garcia"], typed => Assert.NotNull(d.Validate(typed)));
            Assert.Null(d.Validate(d.Default(StateProfile.Texas)!));
            if (d.Kind == SettingKind.KeyCombination)
                continue;
            Assert.All(d.AllowedValues!, v => Assert.Null(d.Validate(v.Code)));
            if (d.Kind == SettingKind.ChoiceList)
            {
                // Columns left out: any of them, all of them or none, and nothing typed among them.
                Assert.Equal(ListSettings.None, d.Default(StateProfile.Texas));
                Assert.Null(d.Validate(string.Join(",", d.AllowedValues!.Select(v => v.Code))));
                Assert.NotNull(d.Validate($"{d.AllowedValues![0].Code},Maria Garcia"));
                continue;
            }
            Assert.Equal(SettingKind.Choice, d.Kind);
            Assert.Contains(d.Default(StateProfile.Texas), d.AllowedValues!.Select(v => v.Code));
        }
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
                [ConfigurationKeys.PrivilegedReauthenticationMinutes] = (Stricter.Lower, null),
                [ConfigurationKeys.PasswordMinimumLength] = (Stricter.Higher, null),
                [ConfigurationKeys.PasswordMaxAgeDays] = (Stricter.Lower, null),
                [ConfigurationKeys.AuditAccessRetentionDays] = (Stricter.Higher, null),
                [ConfigurationKeys.InterfaceCallDays] = (Stricter.Higher, null),
                [ConfigurationKeys.InterfaceKeyLifetimeDays] = (Stricter.Lower, null),
                [ConfigurationKeys.LookupAnswerMinutes] = (Stricter.Lower, null),
                [ConfigurationKeys.LookupsPerHour] = (Stricter.Lower, null),
                [ConfigurationKeys.ArrestReportDays] = (Stricter.Lower, null),
                [ConfigurationKeys.ArrestMagistrateHours] = (Stricter.Lower, null),
                [ConfigurationKeys.ArrestMisdemeanorReleaseHours] = (Stricter.Lower, null),
                [ConfigurationKeys.ArrestFelonyReleaseHours] = (Stricter.Lower, null),
                [ConfigurationKeys.JuvenileProcessingHours] = (Stricter.Lower, null),
                [ConfigurationKeys.JuvenileReferralDays] = (Stricter.Lower, null),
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

    /// <summary>
    /// The requirement of a second person for an agency's interfaces ends with a second person of that agency (roadmap 1G.0 PR 23, second part, automatic
    /// acceptance A13): a region's value or lock would end it with one.
    /// </summary>
    [Fact]
    public void A_region_holds_no_requirement_of_a_second_person_for_interfaces()
    {
        var definition = SettingsCatalog.Find(ConfigurationKeys.InterfaceSecondPersonActivates)!;
        Assert.False(SettingLayerRules.HeldByRegion(definition));
        Assert.Equal(SettingScope.Agency, definition.Scope);
    }

    [Fact]
    public void A_region_layer_is_refused_on_a_setting_that_belongs_to_one_agency()
    {
        foreach (var key in new[]
                 {
                     ConfigurationKeys.AgencyState, ConfigurationKeys.AgencyOri, ConfigurationKeys.ReadModelRebuildSchedule,
                     ConfigurationKeys.AuditAccessRetentionDays, ConfigurationKeys.OrganizationScope, ConfigurationKeys.LockTakeoverRoles,
                     ConfigurationKeys.NibrsReportsCargoTheft, ConfigurationKeys.PasswordMinimumLength, ConfigurationKeys.PasswordMaxAgeDays,
                     ConfigurationKeys.SealedWarrantNotice, ConfigurationKeys.JuvenileRestrictionRoles,
                 })
        {
            var regional = SettingsCatalog.Get(key) with { Layers = SettingLayers.Region | SettingLayers.Agency };
            Assert.Contains(SettingLayerRules.Problems(regional), p => p.Contains("takes the region layer", StringComparison.Ordinal));
        }

        // A plain rule an agency would share with its region, and one whose agency check reads only the state (its default
        // differs by state, which is the next test's).
        foreach (var key in new[] { ConfigurationKeys.CaseStalledAfterDays, ConfigurationKeys.PseudonymOnScreens })
            Assert.DoesNotContain(SettingLayerRules.Problems(Regional(key)), p => p.Contains("(D5)", StringComparison.Ordinal));
    }

    /// <summary>
    /// D36: a region stores no value equal to the product's default, so where a state's default differs, that default would
    /// come back in the state's agencies in place of the value the region chose.
    /// </summary>
    [Fact]
    public void A_setting_whose_default_differs_by_state_may_not_take_the_region_layer_yet()
    {
        var age = SettingsCatalog.Get(ConfigurationKeys.AdultCriminalAge) with { Layers = SettingLayers.Region | SettingLayers.Agency };
        Assert.Contains(SettingLayerRules.Problems(age), p => p.Contains("(D36)", StringComparison.Ordinal));
        Assert.DoesNotContain(SettingLayerRules.Problems(age with { DefaultFor = _ => "18" }), p => p.Contains("(D36)", StringComparison.Ordinal));
    }

    [Fact]
    public void A_setting_named_to_take_the_region_layer_despite_a_mark_is_one_that_has_it_with_a_reason()
    {
        Assert.All(SettingLayerRules.RegionDespiteMarks, named =>
        {
            var d = SettingsCatalog.Get(named.Key);
            Assert.False(string.IsNullOrWhiteSpace(named.Value), named.Key);
            Assert.NotEmpty(SettingLayerRules.RegionMarks(d));
            Assert.True(SettingLayerRules.HeldByRegion(d), named.Key);
        });
    }

    // ---- The region's value and its lock (D7 to D9) -------------------------------------------------------------------

    /// <summary>
    /// "A rule setting, step by step": which value an agency uses, for a plain rule and for one with a stricter way. The
    /// citation's days to appear are at least 10 in Texas by law (its floor) and 10 by the product's default elsewhere; more
    /// is stricter.
    /// </summary>
    [Theory]
    // A plain rule: the region's until the agency has its own, or always once locked, whichever way the agency differs.
    [InlineData(ConfigurationKeys.CaseStalledAfterDays, "TX", null, "14", false, "14", SettingSource.Region)]
    [InlineData(ConfigurationKeys.CaseStalledAfterDays, "TX", "7", "14", false, "7", SettingSource.Agency)]
    [InlineData(ConfigurationKeys.CaseStalledAfterDays, "TX", "7", "14", true, "14", SettingSource.Region)]
    [InlineData(ConfigurationKeys.CaseStalledAfterDays, "TX", "14", "14", true, "14", SettingSource.Region)]
    // A region's value no reader takes is skipped, its lock with it; so is the agency's.
    [InlineData(ConfigurationKeys.CaseStalledAfterDays, "TX", "7", "soon", true, "7", SettingSource.Agency)]
    [InlineData(ConfigurationKeys.CaseStalledAfterDays, "TX", "soon", "14", false, "14", SettingSource.Region)]
    [InlineData(ConfigurationKeys.CaseStalledAfterDays, "TX", null, "soon", true, "30", SettingSource.Default)]
    // A limit: a stricter or equal agency keeps its own under the lock, a looser one does not.
    [InlineData(ConfigurationKeys.CitationMinimumDaysToAppearance, "OK", "20", "14", true, "20", SettingSource.Agency)]
    [InlineData(ConfigurationKeys.CitationMinimumDaysToAppearance, "OK", "14", "14", true, "14", SettingSource.Agency)]
    [InlineData(ConfigurationKeys.CitationMinimumDaysToAppearance, "OK", "12", "14", true, "14", SettingSource.Region)]
    [InlineData(ConfigurationKeys.CitationMinimumDaysToAppearance, "OK", "12", "14", false, "12", SettingSource.Agency)]
    // A region's value looser than the agency's default never counts, so its lock stops nobody.
    [InlineData(ConfigurationKeys.CitationMinimumDaysToAppearance, "OK", null, "5", true, "10", SettingSource.Default)]
    [InlineData(ConfigurationKeys.CitationMinimumDaysToAppearance, "OK", "7", "5", true, "7", SettingSource.Agency)]
    // Under one state's floor: skipped there, and the law's own minimum is what the agency has.
    [InlineData(ConfigurationKeys.CitationMinimumDaysToAppearance, "TX", null, "5", true, "10", SettingSource.State)]
    [InlineData(ConfigurationKeys.CitationMinimumDaysToAppearance, "TX", "5", "14", false, "14", SettingSource.Region)]
    // "No limit" is the loosest value there is, however small its number.
    [InlineData(ConfigurationKeys.ReleaseResponseDays, "OK", "0", "5", true, "5", SettingSource.Region)]
    [InlineData(ConfigurationKeys.ReleaseResponseDays, "OK", "3", "5", true, "3", SettingSource.Agency)]
    public void The_value_in_use_follows_the_regions_value_and_its_lock(
        string key, string state, string? agencys, string regions, bool locked, string inUse, SettingSource source)
    {
        var d = SettingsCatalog.Get(key) with { Layers = SettingLayers.Region | SettingLayers.Agency };
        Assert.Equal(new SettingInUse(inUse, source), d.InUse(agencys, new RegionSetting(key, regions, locked), Context(new StateProfile(state))));
    }

    /// <summary>
    /// D8, for every setting with a stricter way and every value it takes: with a region's value an agency is never held to
    /// something looser than without one, unless it chose so itself where the region left it free to.
    /// </summary>
    [Fact]
    public void A_regions_value_never_loosens_a_bounded_setting()
    {
        var compared = 0;
        foreach (var d in SettingsCatalog.All.Where(d => d.StricterIs is not null && d.Scope == SettingScope.Agency))
        foreach (var state in new[] { StateProfile.Texas, Oklahoma })
        {
            var context = Context(state);
            var values = SampleValues(d, state).Where(v => int.TryParse(d.Resolve(v, state), out _)).Distinct().ToList();
            foreach (var regions in values)
            foreach (var own in values.Append(null))
            {
                var locked = int.Parse(d.InUse(own, new RegionSetting(d.Key, regions, true), context).Value!);
                var free = int.Parse(d.InUse(own, new RegionSetting(d.Key, regions, false), context).Value!);
                // No value at all (a deadline this state does not have) is the loosest there is: any region's value is stricter.
                if (d.InUse(own, context).Value is not { } alone)
                    continue;
                var without = int.Parse(alone);
                Assert.True(d.IsAtLeastAsStrict(locked, without), $"{d.Key} in {state.Code}: agency \"{own}\", region \"{regions}\" locked: {without} became {locked}");
                Assert.True(d.IsAtLeastAsStrict(free, without), $"{d.Key} in {state.Code}: agency \"{own}\", region \"{regions}\": {without} became {free}");
                compared++;
            }
        }
        Assert.True(compared > 100, $"only {compared} combinations were compared");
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
                    // A row under a key that is not the agency's to hold is not its value: the answer is the unset one.
                    var held = SettingLayerRules.HeldByAgency(d) ? stored : null;
                    var expected = d.Resolve(held, settings.State);

                    Assert.True(expected == settings.Effective(d.Key), $"{d.Key} \"{stored}\" in {stateCode}: Effective");
                    var context = Context(settings.State);
                    var inUse = settings.InUse(d.Key, context);
                    Assert.True(expected == inUse.Value, $"{d.Key} \"{stored}\" in {stateCode}: InUse");

                    // The source: unset is never the agency's; a value every rule accepts always is (pinned to the default
                    // included); a refused value the default replaces is not.
                    var why = $"{d.Key} \"{stored}\" in {stateCode}: Source {inUse.Source}";
                    if (held is null)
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

    // ---- The region's value (D6, D7, D9) --------------------------------------------------------------------------------

    /// <summary>
    /// The chain on a setting a region may share with its agencies (a stalled-case reminder in days, product default 30):
    /// the agency's own value, unless the region locked its; else the region's; else the default.
    /// </summary>
    [Theory]
    [InlineData(null, null, false, "30", SettingSource.Default)]
    [InlineData("14", null, false, "14", SettingSource.Agency)]
    [InlineData(null, "21", false, "21", SettingSource.Region)]
    [InlineData("14", "21", false, "14", SettingSource.Agency)]
    [InlineData("21", "21", false, "21", SettingSource.Agency)]
    [InlineData("14", "21", true, "21", SettingSource.Region)]
    [InlineData(null, "21", true, "21", SettingSource.Region)]
    // An agency row nobody can read is no value, so the region's applies, not the product's.
    [InlineData("soon", "21", false, "21", SettingSource.Region)]
    // A region value nobody can read is no value either, and its lock goes with it.
    [InlineData("14", "soon", true, "14", SettingSource.Agency)]
    [InlineData(null, "soon", true, "30", SettingSource.Default)]
    public void The_regions_value_sits_between_the_agencys_and_the_default(
        string? agency, string? region, bool locked, string expected, SettingSource source)
    {
        var d = Regional(ConfigurationKeys.CaseStalledAfterDays);
        var settings = Settings(UsStates.Texas, d, agency, region, locked);

        Assert.Equal(expected, settings.Effective(d));
        Assert.Equal(new SettingInUse(expected, source), settings.InUse(d, Context(settings.State)));
    }

    /// <summary>
    /// D9: a region that spans states sets one value, and each agency's own state judges it. Texas has an agency show a
    /// victim's pseudonym on all its own records, so a region's Off is not a Texas agency's, and neither is its lock; an
    /// agency outside Texas has the region's Off.
    /// </summary>
    [Fact]
    public void A_regions_value_an_agencys_state_refuses_is_skipped_for_that_agency_with_its_lock()
    {
        const string On = PseudonymScreens.On, Off = PseudonymScreens.Off;
        var d = Regional(ConfigurationKeys.PseudonymOnScreens);
        SettingInUse InUse(string state, string? agency, string region, bool locked)
        {
            var settings = Settings(state, d, agency, region, locked);
            Assert.Equal(settings.InUse(d, Context(settings.State)).Value, settings.Effective(d));
            return settings.InUse(d, Context(settings.State));
        }

        Assert.Equal(new SettingInUse(On, SettingSource.State), InUse(UsStates.Texas, null, Off, locked: false));
        Assert.Equal(new SettingInUse(On, SettingSource.State), InUse(UsStates.Texas, null, Off, locked: true));
        Assert.Equal(new SettingInUse(On, SettingSource.Agency), InUse(UsStates.Texas, On, Off, locked: true));
        Assert.Equal(new SettingInUse(On, SettingSource.Region), InUse(UsStates.Texas, On, On, locked: true));

        Assert.Equal(new SettingInUse(Off, SettingSource.Region), InUse("NM", null, Off, locked: false));
        Assert.Equal(new SettingInUse(Off, SettingSource.Region), InUse("NM", On, Off, locked: true));
        Assert.Equal(new SettingInUse(On, SettingSource.Agency), InUse("NM", On, Off, locked: false));
    }

    /// <summary>With no region row the answer is today's, whatever the setting and the stored value (acceptance criterion 1).</summary>
    [Fact]
    public void A_region_with_no_value_of_a_setting_changes_nothing()
    {
        foreach (var key in new[] { ConfigurationKeys.CaseStalledAfterDays, ConfigurationKeys.PseudonymOnScreens, ConfigurationKeys.CitationFineAlternativesNotice })
        {
            var d = Regional(key);
            foreach (var state in new[] { UsStates.Texas, "OK" })
            {
                foreach (var stored in StoredValues(d, new StateProfile(state)))
                {
                    var with = Settings(state, d, stored, region: null, locked: false);
                    var without = AgencySettings.From(with.StoredRows);
                    Assert.Equal(without.InUse(SettingsCatalog.Get(key), Context(without.State)), with.InUse(d, Context(with.State)));
                }
            }
        }
    }

    [Fact]
    public void A_region_row_under_a_key_that_is_not_the_regions_is_never_read()
    {
        var settings = AgencySettings.From([], [new RegionSetting(ConfigurationKeys.CaseStalledAfterDays, "7", Locked: true)]);

        Assert.Equal("30", settings.Effective(ConfigurationKeys.CaseStalledAfterDays));
        Assert.Equal(SettingSource.Default, settings.InUse(ConfigurationKeys.CaseStalledAfterDays, Context(settings.State)).Source);
    }

    /// <summary>
    /// D15: name linking is the region's alone, and so is the citation close rule until citations can be closed. A row an
    /// agency holds under one all the same (a hand edit of the table, or a file from a newer version) neither loosens nor
    /// tightens anything.
    /// </summary>
    [Theory]
    [InlineData(ConfigurationKeys.MustCloseAllCitations)]
    [InlineData(ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier)]
    public void An_agencys_row_under_a_value_only_the_region_holds_is_not_read(string key)
    {
        Assert.Equal("On", AgencySettings.From([new StoredSetting(key, "Off", null)], [new RegionSetting(key, "On")]).Effective(key));
        var none = AgencySettings.From([new StoredSetting(key, "On", null)]);
        Assert.Equal("Off", none.Effective(key));
        Assert.Null(none.StoredValue(key));
        Assert.Equal(SettingSource.Default, none.InUse(key, Context(none.State)).Source);
    }

    // ---- Helpers ------------------------------------------------------------------------------------------------------

    /// <summary>A catalog setting that is the agency's alone, as it will read once its region may hold it too (PR 5 on).</summary>
    private static SettingDefinition Regional(string key)
    {
        var d = SettingsCatalog.Get(key) with { Layers = SettingLayers.Region | SettingLayers.Agency };
        // How a value is resolved does not wait for what D36 has to settle first about where one is kept.
        Assert.DoesNotContain(SettingLayerRules.Problems(d), p => !p.Contains("(D36)", StringComparison.Ordinal));
        return d;
    }

    private static AgencySettings Settings(string state, SettingDefinition d, string? agency, string? region, bool locked)
    {
        var rows = new List<StoredSetting> { new(ConfigurationKeys.AgencyState, state, null) };
        if (agency is not null)
            rows.Add(new StoredSetting(d.Key, agency, null));
        return AgencySettings.From(rows, region is null ? null : [new RegionSetting(d.Key, region, locked)]);
    }

    private static SettingDefinition Bounded(Stricter direction) =>
        SettingsCatalog.Get(ConfigurationKeys.SessionIdleLockMinutes) with { StricterIs = direction };

    /// <summary>A setting much like the catalog's starting screen: an experience setting held by the agency, a role and a user.</summary>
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
