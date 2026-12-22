using FluentValidation.TestHelper;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Setup;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Configurations;

/// <summary>
/// Roadmap 3.11 PR 7 (D17): what a region's values and locks, and the states' defaults, do to an import's preview, and to what
/// the setup of a new agency stores.
/// </summary>
public sealed class ConfigurationImportLayersTests
{
    private const string IdleLock = ConfigurationKeys.SessionIdleLockMinutes;
    private const string CloseRule = ConfigurationKeys.MustCloseAllArrests;

    [Theory]
    // A limit lets a stricter value through and keeps a looser one out (D8).
    [InlineData("10", ImportRowKind.Add)]
    [InlineData("20", ImportRowKind.Add)]
    [InlineData("25", ImportRowKind.Skipped)]
    public void A_value_looser_than_the_regions_limit_is_reported_and_not_written(string inFile, ImportRowKind expected)
    {
        var preview = Plan(File((IdleLock, inFile), (ConfigurationKeys.CaseStalledAfterDays, "21")), Agency([new(IdleLock, "20", Locked: true)]));

        var row = Row(preview, IdleLock);
        Assert.Equal((expected, inFile, "20"), (row.Kind, row.IncomingValue, row.RegionValue));
        if (expected == ImportRowKind.Skipped)
            Assert.Equal("Your region limits \"Idle lock (minutes)\" to 20. Your agency may choose a stricter value (lower), not a looser one. It is not imported.", row.Reason);
        else
            Assert.Null(row.Reason);
        // The rest of the file is imported.
        Assert.Equal(ImportRowKind.Add, Row(preview, ConfigurationKeys.CaseStalledAfterDays).Kind);
        Assert.True(preview.CanImport);
    }

    [Fact]
    public void A_locked_value_keeps_every_value_of_the_file_out_a_shortcut_too_and_without_the_lock_it_is_only_a_default()
    {
        var file = File((CloseRule, "On"), (ConfigurationKeys.HotkeyNew, "Alt+J"));
        RegionSetting[] region = [new(CloseRule, "Off", Locked: true), new(ConfigurationKeys.HotkeyNew, "Alt+K", Locked: true)];

        var locked = Plan(file, Agency(region));
        Assert.All(locked.Rows, r => Assert.Equal(ImportRowKind.Skipped, r.Kind));
        Assert.Contains("locked it, so your agency can't choose its own. It is not imported.", Row(locked, CloseRule).Reason, StringComparison.Ordinal);
        Assert.Contains("to Alt+K and locked it", Row(locked, ConfigurationKeys.HotkeyNew).Reason, StringComparison.Ordinal);

        var unlocked = Plan(file, Agency([.. region.Select(r => r with { Locked = false })]));
        Assert.All(unlocked.Rows, r => Assert.Equal((ImportRowKind.Add, null), (r.Kind, r.Reason)));
    }

    [Fact]
    public void An_own_value_the_lock_keeps_out_is_said_to_be_kept_and_one_in_use_to_stay()
    {
        RegionSetting[] limit = [new(IdleLock, "20", Locked: true)];

        // The same value, already put aside: nothing to do, and said.
        var same = Row(Plan(File((IdleLock, "25")), Agency(limit, (IdleLock, "25"))), IdleLock);
        Assert.Equal(ImportRowKind.Unchanged, same.Kind);
        Assert.EndsWith("Your agency has this value already; it is kept and not used.", same.Reason, StringComparison.Ordinal);

        Assert.EndsWith("It is not imported; the value your agency has is kept and not used, as now.",
            Row(Plan(File((IdleLock, "25")), Agency(limit, (IdleLock, "28"))), IdleLock).Reason, StringComparison.Ordinal);
        Assert.EndsWith("It is not imported; your agency keeps the value it has.",
            Row(Plan(File((IdleLock, "25")), Agency(limit, (IdleLock, "10"))), IdleLock).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_value_the_file_leaves_out_goes_back_to_the_regions_and_the_preview_says_so()
    {
        var unlocked = Row(Plan(File(), Agency([new(CloseRule, "On")], (CloseRule, "Off"))), CloseRule);
        Assert.Equal((ImportRowKind.ResetToDefault, "Off", "On"), (unlocked.Kind, unlocked.CurrentValue, unlocked.RegionValue));
        Assert.Equal("Your agency goes back to its region's value, On.", unlocked.Reason);

        // One the lock had put aside is gone for good, so it does not wait for the lock's end.
        var locked = Row(Plan(File(), Agency([new(CloseRule, "On", Locked: true)], (CloseRule, "Off"))), CloseRule);
        Assert.Equal(ImportRowKind.ResetToDefault, locked.Kind);
        Assert.Contains("does not come back if the lock is lifted", locked.Reason, StringComparison.Ordinal);

        // With no region value it is the default, as before.
        var none = Row(Plan(File(), Agency([], (CloseRule, "On"))), CloseRule);
        Assert.Equal((ImportRowKind.ResetToDefault, null, null), (none.Kind, none.Reason, none.RegionValue));
    }

    [Fact]
    public void What_the_files_agency_had_from_its_region_is_compared_and_never_written()
    {
        var file = File() with
        {
            Inherited =
            [
                new(IdleLock, "15", Locked: true),
                new(CloseRule, "On", Locked: false),
                new(ConfigurationKeys.HotkeySave, "Alt+J", Locked: false),
                new(ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, "On", Locked: false),
            ],
        };
        var preview = Plan(file, Agency([new(CloseRule, "On"), new(ConfigurationKeys.HotkeySave, "Alt+K", Locked: true)]));

        var idle = Row(preview, IdleLock);
        Assert.Equal((ImportRowKind.Skipped, null, "15"), (idle.Kind, idle.CurrentValue, idle.IncomingValue));
        Assert.Equal("The file's agency had 15 from its region, which had locked it; yours will have 30 as the default. "
            + "An import never sets a region's value. Set it for your agency if it should have it too.", idle.Reason);
        // The same in both: nothing to say.
        Assert.Equal((ImportRowKind.Unchanged, null, "On"), (Row(preview, CloseRule).Kind, Row(preview, CloseRule).Reason, Row(preview, CloseRule).RegionValue));
        // One this agency's region locked, and one no agency may hold: the region's to change.
        Assert.Contains("yours will have Alt+K from its region. An import never sets a region's value. Only a region administrator can change this one.",
            Row(preview, ConfigurationKeys.HotkeySave).Reason, StringComparison.Ordinal);
        Assert.EndsWith("Only a region administrator can change this one.",
            Row(preview, ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier).Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(preview.Rows, r => r.Kind is ImportRowKind.Add or ImportRowKind.Change or ImportRowKind.ResetToDefault);
        Assert.True(preview.CanImport);
    }

    [Fact]
    public void A_setting_has_one_row_whatever_the_file_says_of_it_twice()
    {
        // Its agency's own value was put aside by its region's lock there; here it would come into use.
        var both = Row(Plan(File((IdleLock, "25")) with { Inherited = [new(IdleLock, "15", Locked: true)] }, Agency([])), IdleLock);
        Assert.Equal((ImportRowKind.Add, "25"), (both.Kind, both.IncomingValue));
        Assert.Equal("In the file's agency this value was not in use: its region had locked 15.", both.Reason);

        // The value its region had locked is the one it had: nothing was put aside.
        var alike = Row(Plan(File((CloseRule, "On")) with { Inherited = [new(CloseRule, "On", Locked: true)] }, Agency([])), CloseRule);
        Assert.Equal((ImportRowKind.Add, null), (alike.Kind, alike.Reason));

        // A key no region may hold here, with an own value beside it: the own value's row says what happens to it.
        var elsewhere = Row(Plan(File((ConfigurationKeys.CaseStalledAfterDays, "21"))
            with { Inherited = [new(ConfigurationKeys.CaseStalledAfterDays, "14", Locked: true)] }, Agency([])), ConfigurationKeys.CaseStalledAfterDays);
        Assert.Equal((ImportRowKind.Add, null), (elsewhere.Kind, elsewhere.Reason));

        // This agency's own is removed, and what it then has is not what the file's agency had.
        var reset = Row(Plan(File() with { Inherited = [new(IdleLock, "15", Locked: false)] }, Agency([new(IdleLock, "20")], (IdleLock, "10"))), IdleLock);
        Assert.Equal(ImportRowKind.ResetToDefault, reset.Kind);
        Assert.StartsWith("Your agency goes back to its region's value, 20. The file's agency had 15 from its region; yours will have 20 from its region.",
            reset.Reason, StringComparison.Ordinal);

        // An importer who may not change the setting keeps their agency's, and still sees the difference.
        var kept = Row(Plan(File() with { Inherited = [new(IdleLock, "15", Locked: false)] }, Agency([], (IdleLock, "10")),
            user: new Holding(Permissions.AdminConfig)), IdleLock);
        Assert.Equal(ImportRowKind.Skipped, kept.Kind);
        Assert.Contains("needs the admin.users permission", kept.Reason, StringComparison.Ordinal);
        Assert.Contains("yours will have 10 of its own", kept.Reason, StringComparison.Ordinal);
        Assert.EndsWith("Setting it for your agency needs the admin.users permission.", kept.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_key_no_region_may_hold_is_left_alone_and_shows_nothing_of_the_agencys()
    {
        // An audit setting's value takes audit.manage to read: a file edited to name one here must not make the preview say it.
        var file = File() with
        {
            Inherited = [new(ConfigurationKeys.AuditPurgeSuspended, "false", false), new("FromANewerVersion", "x", false), new(ConfigurationKeys.MustCloseAllCitations, "On", true)],
        };
        var preview = Plan(file, Agency([], (ConfigurationKeys.AuditPurgeSuspended, "true")));

        Assert.Equal(3, preview.Rows.Count);
        Assert.All(preview.Rows, r => Assert.Equal((ImportRowKind.Skipped, null, null), (r.Kind, r.CurrentValue, r.RegionValue)));
        Assert.True(preview.CanImport);
    }

    [Fact]
    public void Another_states_default_is_pointed_out_and_still_imported()
    {
        // The case of PR 3: an agency outside Texas starting from a Texas agency's file.
        var preview = Plan(File((ConfigurationKeys.AdultCriminalAge, "17"), (ConfigurationKeys.CaseStalledAfterDays, "21")), Agency([], (ConfigurationKeys.AgencyState, "CO")));
        var age = Row(preview, ConfigurationKeys.AdultCriminalAge);
        Assert.Equal(ImportRowKind.Add, age.Kind);
        Assert.Equal("This is the default in Texas, not in Colorado, where it is 18. Check that your agency means it: once stored, it stays until someone changes it.", age.Reason);
        Assert.Null(Row(preview, ConfigurationKeys.CaseStalledAfterDays).Reason);

        // It came with an earlier file and is stored already: said again, in a file from the agency's own state too.
        var stored = Row(Plan(File((ConfigurationKeys.AdultCriminalAge, "17")) with { Source = new("Pinned PD", "CO") },
            Agency([], (ConfigurationKeys.AgencyState, "CO"), (ConfigurationKeys.AdultCriminalAge, "17"))), ConfigurationKeys.AdultCriminalAge);
        Assert.Equal(ImportRowKind.Unchanged, stored.Kind);
        Assert.StartsWith("This is the default in Texas", stored.Reason, StringComparison.Ordinal);

        // The other way round: the product's default is named only as the file's state's.
        string? InTexas(string source) => Row(Plan(File((ConfigurationKeys.AdultCriminalAge, "18")) with { Source = new("Other PD", source) }, Agency([])),
            ConfigurationKeys.AdultCriminalAge).Reason;
        Assert.StartsWith("This is the default in Colorado, not in Texas, where it is 17.", InTexas("CO"), StringComparison.Ordinal);
        Assert.Null(InTexas("TX"));
        Assert.Null(InTexas("not a state"));

        // Taking the file's state makes its default this agency's.
        Assert.Null(Row(Plan(File((ConfigurationKeys.AgencyState, "TX"), (ConfigurationKeys.AdultCriminalAge, "17")),
            Agency([], (ConfigurationKeys.AgencyState, "CO")), changeState: true), ConfigurationKeys.AdultCriminalAge).Reason);
    }

    [Fact]
    public void A_notices_text_is_not_repeated_in_the_reason()
    {
        var texas = SettingsCatalog.Get(ConfigurationKeys.CaseFilingDisclosureLaw).Default(StateProfile.Texas)!;
        var row = Row(Plan(File((ConfigurationKeys.CaseFilingDisclosureLaw, texas)), Agency([], (ConfigurationKeys.AgencyState, "CO"))), ConfigurationKeys.CaseFilingDisclosureLaw);
        Assert.StartsWith("This is the default in Texas, not in Colorado. Check", row.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void The_fingerprint_follows_every_value_and_lock_of_the_region_and_what_the_file_says_of_its_own()
    {
        var file = File();
        string Of(AgencyConfigurationDocument document, params RegionSetting[] region) => Plan(document, Agency(region)).BaseFingerprint;

        var none = Of(file);
        var value = Of(file, new RegionSetting(IdleLock, "20"));
        Assert.Equal(value, Of(file, new RegionSetting(IdleLock, "20")));
        Assert.Equal(5, new[]
        {
            none, value, Of(file, new RegionSetting(IdleLock, "20", Locked: true)), Of(file, new RegionSetting(CloseRule, "On")),
            Of(file with { Inherited = [new(IdleLock, "15", true)] }),
        }.Distinct().Count());
    }

    [Fact]
    public void The_regions_values_in_a_file_are_held_to_the_bounds_of_its_settings()
    {
        var validator = new AgencyConfigurationDocumentValidator();
        void Refused(params InheritedSetting[] inherited) =>
            validator.TestValidate(File() with { Inherited = inherited }).ShouldHaveValidationErrorFor(d => d.Inherited);

        validator.TestValidate(File()).ShouldNotHaveAnyValidationErrors();
        validator.TestValidate(File() with { Inherited = [new(IdleLock, "15", true)] }).ShouldNotHaveAnyValidationErrors();
        Refused(new InheritedSetting(IdleLock, "15", true), new InheritedSetting(IdleLock, "20", true));
        Refused(new InheritedSetting(" ", "15", true));
        Refused(new InheritedSetting(IdleLock, null!, true));
        Refused(new InheritedSetting(IdleLock, new string('x', AgencyConfigurationDocument.MaxRawValueLength + 1), true));
        Refused((InheritedSetting)null!);
        Refused([.. Enumerable.Range(0, AgencyConfigurationDocument.MaxSettings + 1).Select(i => new InheritedSetting($"Key{i}", "x", false))]);
    }

    // ---- Setup

    [Fact]
    public void Setup_stores_a_choice_the_new_agency_would_not_have_anyway()
    {
        // The specification's case: the product's default chosen under a region that has another. (Setup asks for no setting a
        // region may hold today, so the rule is asked directly.)
        var limit = SettingsCatalog.Get(ConfigurationKeys.SessionAbsoluteLimitHours);
        var product = limit.Default(StateProfile.Texas)!;
        AgencyLayers Start(params RegionSetting[] region) => Agency(region).LayersByState();

        Assert.False(AgencyDefaults.Stores(limit, product, Start()));
        Assert.True(AgencyDefaults.Stores(limit, product, Start(new RegionSetting(limit.Key, "10"))));
        Assert.False(AgencyDefaults.Stores(limit, "10", Start(new RegionSetting(limit.Key, "10"))));
        Assert.True(AgencyDefaults.Stores(limit, "10", Start()));

        var save = SettingsCatalog.Get(ConfigurationKeys.HotkeySave);
        Assert.False(AgencyDefaults.Stores(save, "Alt+J", Start(new RegionSetting(save.Key, "Alt+J"))));
        Assert.True(AgencyDefaults.Stores(save, save.Default(StateProfile.Texas)!, Start(new RegionSetting(save.Key, "Alt+J"))));

        // A required one is always stored.
        Assert.True(AgencyDefaults.Stores(SettingsCatalog.Get(ConfigurationKeys.AgencyState), "TX", Start()));
    }

    [Fact]
    public void Setup_asks_for_no_setting_a_region_may_lock()
    {
        // If this fails, a region was given one of them: setup must then refuse a choice the region's lock keeps out of use
        // (AgencyLayers.LockRefusal), and its screens must say the value is locked, before this test is changed.
        Assert.DoesNotContain(AgencySetupChoices.Keys, key => SettingLayerRules.RegionMayLock(SettingsCatalog.Get(key)));
    }

    private static AgencyConfigurationDocument File(params (string Key, string Value)[] settings) =>
        new(AgencyConfigurationDocument.FormatName, AgencyConfigurationDocument.CurrentVersion, new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc),
            new ConfigurationSource("Source PD", "TX"), [ConfigurationSections.Settings],
            settings.Select(s => new ExportedSetting(s.Key, s.Value)).ToList());

    private static AgencySettings Agency(IEnumerable<RegionSetting> region, params (string Key, string Value)[] rows) =>
        AgencySettings.From(rows.Select(r => new StoredSetting(r.Key, r.Value, null)), region);

    private static ConfigurationImportPreview Plan(
        AgencyConfigurationDocument document, AgencySettings agency, bool changeState = false, ICurrentUserContext? user = null) =>
        ConfigurationImportPlan.Build(document, null, changeState,
            new ConfigurationTarget(agency, [], new Dictionary<string, bool>(), new Dictionary<string, IReadOnlySet<string>>()),
            Guid.NewGuid(), new DefaultRoles(), user ?? new Administrator());

    private static ImportRow Row(ConfigurationImportPreview preview, string key) => preview.Rows.Single(r => r.Key == key);

    private sealed class Administrator : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => roleName == RoleNames.Admin;
        public bool IsDemoUser => false;
    }

    private sealed class Holding(params string[] permissions) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => false;
        public bool HasPermission(string permission) => permissions.Contains(permission);
        public bool IsDemoUser => false;
    }

    private sealed class DefaultRoles : IAgencyRolePermissions
    {
        public IReadOnlySet<string> For(Guid agencyId, string role) => RolePermissions.For(role);
        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) => RolePermissions.IsGranted(permission, isInRole);
        public void Invalidate(Guid agencyId) { }
    }
}
