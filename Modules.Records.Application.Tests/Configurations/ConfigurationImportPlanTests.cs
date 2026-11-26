using FluentValidation.TestHelper;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Configurations;

/// <summary>Roadmap 1.26, import preview: the row each kind of setting gets, and the checks on the file itself.</summary>
public sealed class ConfigurationImportPlanTests
{
    private static readonly Guid AgencyId = Guid.NewGuid();

    private static AgencyConfigurationDocument Document(params (string Key, string Value)[] settings) =>
        new(AgencyConfigurationDocument.FormatName, AgencyConfigurationDocument.CurrentVersion, DateTime.UtcNow,
            new ConfigurationSource("Source PD", "TX"), [ConfigurationSections.Settings],
            settings.Select(s => new ExportedSetting(s.Key, s.Value)).ToList());

    private static AgencySettings Stored(params (string Key, string Value)[] rows) =>
        AgencySettings.From(rows.Select(r => new StoredSetting(r.Key, r.Value, DateTime.UtcNow)));

    private static ConfigurationImportPreview Plan(AgencyConfigurationDocument document, AgencySettings target, bool changeStateAndTimeZone = false, ICurrentUserContext? user = null) =>
        ConfigurationImportPlan.Build(document, changeStateAndTimeZone, target, AgencyId, new DefaultRoles(), user ?? new User(RoleNames.Admin));

    private static ImportRow Row(ConfigurationImportPreview preview, string key) => preview.Rows.Single(r => r.Key == key);

    [Fact]
    public void Each_row_kind()
    {
        var preview = Plan(
            Document(
                (ConfigurationKeys.CaseStalledAfterDays, "21"),
                (ConfigurationKeys.CaseSupplementIntervalDays, "30"),
                (ConfigurationKeys.CaseSolvabilityThreshold, "5"),
                ("FavouriteColour", "Blue"),
                (ConfigurationKeys.ReadModelRebuildSchedule, "x")),
            Stored(
                (ConfigurationKeys.CaseSupplementIntervalDays, "30"),
                (ConfigurationKeys.CaseSolvabilityThreshold, "2"),
                (ConfigurationKeys.LockTimeoutSeconds, "900"),
                ("RetiredKey", "x")));

        Assert.Equal(ImportRowKind.Add, Row(preview, ConfigurationKeys.CaseStalledAfterDays).Kind);
        Assert.Equal(ImportRowKind.Unchanged, Row(preview, ConfigurationKeys.CaseSupplementIntervalDays).Kind);
        var change = Row(preview, ConfigurationKeys.CaseSolvabilityThreshold);
        Assert.Equal((ImportRowKind.Change, "2", "5"), (change.Kind, change.CurrentValue, change.IncomingValue));
        Assert.Equal(ImportRowKind.ResetToDefault, Row(preview, ConfigurationKeys.LockTimeoutSeconds).Kind);
        Assert.Equal(ImportRowKind.Refused, Row(preview, "FavouriteColour").Kind);
        Assert.Equal(ImportRowKind.Skipped, Row(preview, ConfigurationKeys.ReadModelRebuildSchedule).Kind);
        Assert.Equal(ImportRowKind.Skipped, Row(preview, "RetiredKey").Kind);
        Assert.False(preview.CanImport);
    }

    [Fact]
    public void Values_are_compared_in_their_stored_form()
    {
        var preview = Plan(Document((ConfigurationKeys.CaseStalledAfterDays, " 021 ")), Stored((ConfigurationKeys.CaseStalledAfterDays, "21")));
        var row = Row(preview, ConfigurationKeys.CaseStalledAfterDays);
        Assert.Equal((ImportRowKind.Unchanged, "21"), (row.Kind, row.IncomingValue));
    }

    [Fact]
    public void A_required_setting_the_file_leaves_out_is_kept()
    {
        var preview = Plan(Document(), Stored((ConfigurationKeys.TimeZoneId, "America/Denver")));
        Assert.Equal(ImportRowKind.Skipped, Row(preview, ConfigurationKeys.TimeZoneId).Kind);
        Assert.True(preview.CanImport);
    }

    [Fact]
    public void A_setting_for_another_states_form_is_skipped_not_refused()
    {
        // The Texas citation's notice means nothing to an Oklahoma agency; the rest of the file still imports.
        var preview = Plan(
            Document((ConfigurationKeys.CitationFineAlternativesNotice, "Notice."), (ConfigurationKeys.CaseStalledAfterDays, "21")),
            Stored((ConfigurationKeys.AgencyState, "OK")));
        Assert.Equal(ImportRowKind.Skipped, Row(preview, ConfigurationKeys.CitationFineAlternativesNotice).Kind);
        Assert.True(preview.CanImport);
    }

    [Fact]
    public void The_state_and_time_zone_change_only_with_the_flag_and_the_floors_follow_the_incoming_state()
    {
        var document = Document((ConfigurationKeys.AgencyState, "OK"), (ConfigurationKeys.TimeZoneId, "America/Chicago"), (ConfigurationKeys.AdultCriminalAge, "16"));
        var texas = Stored((ConfigurationKeys.AgencyState, "TX"), (ConfigurationKeys.TimeZoneId, "America/Chicago"));

        var kept = Plan(document, texas);
        Assert.True(kept.StateOrTimeZoneDiffers);
        Assert.Equal(ImportRowKind.Skipped, Row(kept, ConfigurationKeys.AgencyState).Kind);
        Assert.Equal(ImportRowKind.Unchanged, Row(kept, ConfigurationKeys.TimeZoneId).Kind);
        // Checked against Texas, whose law sets 17.
        Assert.Equal(ImportRowKind.Refused, Row(kept, ConfigurationKeys.AdultCriminalAge).Kind);

        var moved = Plan(document, texas, changeStateAndTimeZone: true);
        Assert.Equal(ImportRowKind.Change, Row(moved, ConfigurationKeys.AgencyState).Kind);
        Assert.Equal(ImportRowKind.Add, Row(moved, ConfigurationKeys.AdultCriminalAge).Kind);
        Assert.True(moved.CanImport);
    }

    [Fact]
    public void An_invalid_incoming_state_is_refused_and_the_target_state_stays()
    {
        var preview = Plan(Document((ConfigurationKeys.AgencyState, "Texas"), (ConfigurationKeys.AdultCriminalAge, "16")),
            Stored((ConfigurationKeys.AgencyState, "TX")), changeStateAndTimeZone: true);
        Assert.Equal(ImportRowKind.Refused, Row(preview, ConfigurationKeys.AgencyState).Kind);
        Assert.Equal(ImportRowKind.Refused, Row(preview, ConfigurationKeys.AdultCriminalAge).Kind);
    }

    [Fact]
    public void A_takeover_role_that_cannot_edit_records_is_refused()
    {
        var preview = Plan(Document((ConfigurationKeys.LockTakeoverRoles, RoleNames.Analyst)), Stored());
        Assert.Equal(ImportRowKind.Refused, Row(preview, ConfigurationKeys.LockTakeoverRoles).Kind);
    }

    [Fact]
    public void The_fingerprint_follows_the_stored_agency_settings_only()
    {
        var a = ConfigurationImportPlan.Fingerprint(Stored((ConfigurationKeys.CaseStalledAfterDays, "21")));
        Assert.Equal(a, ConfigurationImportPlan.Fingerprint(Stored((ConfigurationKeys.CaseStalledAfterDays, "21"), (ConfigurationKeys.ReadModelRebuildSchedule, "x"))));
        Assert.NotEqual(a, ConfigurationImportPlan.Fingerprint(Stored((ConfigurationKeys.CaseStalledAfterDays, "22"))));
        // Key and value boundaries count: "ab"="c" is not "a"="bc".
        Assert.NotEqual(ConfigurationImportPlan.Fingerprint(Stored(("ab", "c"))), ConfigurationImportPlan.Fingerprint(Stored(("a", "bc"))));
    }

    [Fact]
    public void The_file_is_refused_when_it_is_not_one_this_build_reads()
    {
        var validator = new AgencyConfigurationDocumentValidator();
        var good = Document((ConfigurationKeys.CaseStalledAfterDays, "21"));
        validator.TestValidate(good).ShouldNotHaveAnyValidationErrors();

        validator.TestValidate(good with { Format = "something-else" }).ShouldHaveValidationErrorFor(d => d.Format);
        validator.TestValidate(good with { Version = 2 }).ShouldHaveValidationErrorFor(d => d.Version);
        validator.TestValidate(good with { Sections = ["settings", "settings"] }).ShouldHaveValidationErrorFor(d => d.Sections);
        validator.TestValidate(good with { Sections = ["users"] }).ShouldHaveValidationErrorFor(d => d.Sections);
        validator.TestValidate(good with { Settings = null }).ShouldHaveValidationErrorFor(d => d.Settings);
        Assert.False(validator.Validate(good with { Settings = [new("A", "1"), new("A", "2")] }).IsValid);
        Assert.False(validator.Validate(good with { Settings = [new("A", new string('x', ConfigurationKeys.MaxValueLength + 1))] }).IsValid);
        Assert.False(validator.Validate(good with { Settings = [null!] }).IsValid);
        Assert.False(validator.Validate(good with { Settings = Enumerable.Range(0, AgencyConfigurationDocument.MaxSettings + 1).Select(i => new ExportedSetting($"K{i}", "v")).ToList() }).IsValid);
    }

    [Fact]
    public void An_import_must_choose_sections_the_file_holds()
    {
        var validator = new ImportAgencyConfigurationCommandValidator();
        var document = Document();
        validator.TestValidate(new ImportAgencyConfigurationCommand(document, [ConfigurationSections.Settings], "abc")).ShouldNotHaveAnyValidationErrors();
        validator.TestValidate(new ImportAgencyConfigurationCommand(document, [], "abc")).ShouldHaveValidationErrorFor(c => c.Sections);
        Assert.False(validator.Validate(new ImportAgencyConfigurationCommand(document with { Sections = [] }, [ConfigurationSections.Settings], "abc")).IsValid);
        validator.TestValidate(new ImportAgencyConfigurationCommand(document, [ConfigurationSections.Settings], "")).ShouldHaveValidationErrorFor(c => c.BaseFingerprint);
    }

    private sealed class DefaultRoles : IAgencyRolePermissions
    {
        public IReadOnlySet<string> For(Guid agencyId, string role) => RolePermissions.For(role);
        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) => RolePermissions.IsGranted(permission, isInRole);
        public void Invalidate(Guid agencyId) { }
    }

    private sealed class User(string role) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => roleName == role;
        public bool IsDemoUser => false;
    }
}
