using FluentValidation.TestHelper;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Evidence;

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

    private static ConfigurationTarget Target(
        AgencySettings settings, IReadOnlyList<StoredPicklistItem>? items = null, IReadOnlyDictionary<string, IReadOnlySet<string>>? roles = null,
        IReadOnlyDictionary<string, bool>? required = null) =>
        new(settings, items ?? [], required ?? new Dictionary<string, bool>(), roles ?? new Dictionary<string, IReadOnlySet<string>>());

    private static ConfigurationImportPreview Plan(AgencyConfigurationDocument document, AgencySettings target, bool changeStateAndTimeZone = false, ICurrentUserContext? user = null) =>
        ConfigurationImportPlan.Build(document, null, changeStateAndTimeZone, Target(target), AgencyId, new DefaultRoles(), user ?? new User(RoleNames.Admin));

    private static ConfigurationImportPreview Plan(AgencyConfigurationDocument document, ConfigurationTarget target, ICurrentUserContext? user = null) =>
        ConfigurationImportPlan.Build(document, null, false, target, AgencyId, new DefaultRoles(), user ?? new User(RoleNames.Admin));

    private static string Fingerprint(AgencySettings settings, AgencyConfigurationDocument? document = null, bool changeStateAndTimeZone = false) =>
        Target(settings).Fingerprint(document, document?.Sections ?? [], changeStateAndTimeZone);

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
    public void An_audit_setting_is_never_imported_nor_reset_by_an_import()
    {
        // Roadmap 1.4 PR 5c (D20): only an audit manager changes the audit settings, through the audit settings command. An
        // export never holds one, so a file that does was edited; one that leaves it out says nothing about it.
        var preview = Plan(
            Document((ConfigurationKeys.AuditAccessRetentionDays, "365"), (ConfigurationKeys.AuditPurgeSuspended, "false")),
            Stored((ConfigurationKeys.AuditAccessRetentionDays, "3650"), (ConfigurationKeys.AuditPurgeSuspended, "true"),
                (ConfigurationKeys.AuditRecordReferenceReads, "true")));

        Assert.Equal(ImportRowKind.Skipped, Row(preview, ConfigurationKeys.AuditAccessRetentionDays).Kind);
        Assert.Equal(ImportRowKind.Skipped, Row(preview, ConfigurationKeys.AuditPurgeSuspended).Kind);
        // The preview takes admin.config only: it never shows the agency's value of an audit setting, which takes
        // audit.manage to read (a hand-made file naming AuditPurgeSuspended must not tell the importer a hold is on).
        Assert.Null(Row(preview, ConfigurationKeys.AuditPurgeSuspended).CurrentValue);
        Assert.Null(Row(preview, ConfigurationKeys.AuditAccessRetentionDays).CurrentValue);
        Assert.DoesNotContain(preview.Rows, r => r.Key == ConfigurationKeys.AuditRecordReferenceReads);
        Assert.DoesNotContain(preview.Rows, r => r.Kind is ImportRowKind.Add or ImportRowKind.Change or ImportRowKind.ResetToDefault
            && r.Key.StartsWith("Audit", StringComparison.Ordinal));
    }

    [Fact]
    public void A_regions_value_is_never_imported_nor_reset_by_an_import()
    {
        // Roadmap 3.11 (D15, D17): name linking is the region's, and nobody may set the citation close rule yet. An export
        // never holds one, so a file that does was edited or is from a newer version: the row says why it was left alone,
        // and the rest of the file is still imported.
        var preview = Plan(
            Document((ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, "On"), (ConfigurationKeys.CaseStalledAfterDays, "21")),
            Stored((ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, "Off"), (ConfigurationKeys.MustCloseAllCitations, "On")));

        var row = Row(preview, ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier);
        Assert.Equal((ImportRowKind.Skipped, null), (row.Kind, row.CurrentValue));
        Assert.Contains("is set for the whole region", row.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(preview.Rows, r => r.Key == ConfigurationKeys.MustCloseAllCitations);
        Assert.Equal(ImportRowKind.Add, Row(preview, ConfigurationKeys.CaseStalledAfterDays).Kind);
        Assert.True(preview.CanImport);
    }

    /// <summary>Roadmap 3.11 PR 8 (D26): a theme is each person's own, so a file that holds one was edited: left out, with why.</summary>
    [Fact]
    public void A_persons_own_setting_is_never_imported()
    {
        var preview = Plan(Document((ConfigurationKeys.Theme, "dark"), (ConfigurationKeys.CaseStalledAfterDays, "21")), Stored());

        var row = Row(preview, ConfigurationKeys.Theme);
        Assert.Equal(ImportRowKind.Skipped, row.Kind);
        Assert.Equal("Screen theme is each person's own choice, not the agency's. It is never imported.", row.Reason);
        Assert.Equal(ImportRowKind.Add, Row(preview, ConfigurationKeys.CaseStalledAfterDays).Kind);
    }

    /// <summary>Two actions never share their keys after an import: judged on the whole file, so two may still change places.</summary>
    [Fact]
    public void An_import_leaves_out_a_shortcut_whose_keys_another_action_would_have()
    {
        // Modify is on F2 by default, so New cannot have it; the rest of the file is still imported.
        var taken = Plan(Document((ConfigurationKeys.HotkeyNew, "F2"), (ConfigurationKeys.CaseStalledAfterDays, "21")), Stored());
        var left = Row(taken, ConfigurationKeys.HotkeyNew);
        Assert.Equal(ImportRowKind.Skipped, left.Kind);
        Assert.Contains("F2 is already used for Modify", left.Reason, StringComparison.Ordinal);
        Assert.Contains("left as it is", left.Reason, StringComparison.Ordinal);
        Assert.Equal(ImportRowKind.Add, Row(taken, ConfigurationKeys.CaseStalledAfterDays).Kind);
        Assert.True(taken.CanImport);

        // Two in the file that would share, and a reset onto keys the agency gave to another action.
        var both = Plan(Document((ConfigurationKeys.HotkeyNew, "Alt+J"), (ConfigurationKeys.HotkeySave, "Alt+J")), Stored());
        Assert.Equal([ImportRowKind.Add, ImportRowKind.Skipped], both.Rows.Select(r => r.Kind).Order());
        var reset = Plan(Document((ConfigurationKeys.HotkeyNew, "Alt+S")), Stored((ConfigurationKeys.HotkeyNew, "Alt+S"), (ConfigurationKeys.HotkeySave, "Alt+J")));
        Assert.Equal(ImportRowKind.Skipped, Row(reset, ConfigurationKeys.HotkeySave).Kind);

        // Changing places is no clash.
        var swapped = Plan(Document((ConfigurationKeys.HotkeyModify, "Alt+S"), (ConfigurationKeys.HotkeySave, "F2")), Stored());
        Assert.All(swapped.Rows, r => Assert.Equal(ImportRowKind.Add, r.Kind));
    }

    [Fact]
    public void An_agencys_own_shortcuts_and_close_rule_are_imported_and_reset_as_its_other_settings_are()
    {
        // Roadmap 3.11 PR 5 (D15): an agency may hold these now, so its file does. A shortcut the browser keeps for itself is
        // refused in a file as it is on the page.
        var preview = Plan(
            Document((ConfigurationKeys.MustCloseAllArrests, "On"), (ConfigurationKeys.HotkeySave, "alt+q")),
            Stored((ConfigurationKeys.MustCloseAllArrests, "Off"), (ConfigurationKeys.HotkeyNew, "Alt+J")));

        Assert.Equal((ImportRowKind.Change, "Off", "On"), Kinds(ConfigurationKeys.MustCloseAllArrests));
        Assert.Equal((ImportRowKind.Add, null, "Alt+Q"), Kinds(ConfigurationKeys.HotkeySave));
        Assert.Equal((ImportRowKind.ResetToDefault, "Alt+J", null), Kinds(ConfigurationKeys.HotkeyNew));
        Assert.True(preview.CanImport);

        var refused = Plan(Document((ConfigurationKeys.HotkeySave, "Ctrl+S")), Stored());
        Assert.Equal(ImportRowKind.Refused, Row(refused, ConfigurationKeys.HotkeySave).Kind);

        (ImportRowKind, string?, string?) Kinds(string key) => Row(preview, key) is var row ? (row.Kind, row.CurrentValue, row.IncomingValue) : default;
    }

    [Fact]
    public void A_file_exported_before_print_sections_were_stored_as_those_left_out_imports_its_kept_lists_converted()
    {
        // A file from before #424's option 3 lists the sections kept. Each list is imported under its new key as the
        // sections left out, as the migration converted the stored lists: Property, added by #424, is never left out.
        var preview = Plan(
            Document(("IncidentPrintSections", "persons,offenses"), ("ArrestPrintSections", "photo,charges,incidents,narratives"),
                ("CasePrintSections", "none")),
            Stored((ConfigurationKeys.ArrestPrintSectionsOff, "photo")));

        var incident = Row(preview, ConfigurationKeys.IncidentPrintSectionsOff);
        Assert.Equal((ImportRowKind.Add, "narratives,links,case", "Incident report sections"), (incident.Kind, incident.IncomingValue, incident.Title));
        // The row says what the file holds, as its key and value are not the file's.
        Assert.Equal("The file holds IncidentPrintSections \"persons,offenses\", the sections kept, from before they were stored as the sections left out.",
            incident.Reason);
        var arrest = Row(preview, ConfigurationKeys.ArrestPrintSectionsOff);
        Assert.Equal((ImportRowKind.Change, "photo", PrintSections.None), (arrest.Kind, arrest.CurrentValue, arrest.IncomingValue));
        Assert.Equal("screening,activities,tasks,filings", Row(preview, ConfigurationKeys.CasePrintSectionsOff).IncomingValue);
        Assert.DoesNotContain(preview.Rows, r => LegacyKey(r.Key));
        Assert.True(preview.CanImport);
    }

    [Fact]
    public void A_file_switching_cargo_theft_off_is_refused_once_a_nibrs_file_reports_it()
    {
        // Roadmap 1.15, D8: the import runs the same rule as the set command.
        var document = Document((ConfigurationKeys.NibrsReportsCargoTheft, "No"));
        var sent = Target(Stored()) with { NibrsCargoTheftLocked = true };

        var refused = Row(Plan(document, sent), ConfigurationKeys.NibrsReportsCargoTheft);
        Assert.Equal(ImportRowKind.Refused, refused.Kind);
        Assert.Contains("error 178", refused.Reason);
        Assert.Equal(ImportRowKind.Add, Row(Plan(document, Target(Stored())), ConfigurationKeys.NibrsReportsCargoTheft).Kind);
    }

    [Fact]
    public void An_old_kept_list_the_rules_refuse_is_refused_under_its_new_key()
    {
        var preview = Plan(Document(("IncidentPrintSections", "weather")), Stored());

        var row = Row(preview, ConfigurationKeys.IncidentPrintSectionsOff);
        Assert.Equal((ImportRowKind.Refused, "weather"), (row.Kind, row.IncomingValue));
        Assert.Contains("'weather' is not a section of this report", row.Reason);
        Assert.EndsWith("The file holds IncidentPrintSections \"weather\", the sections kept, from before they were stored as the sections left out.", row.Reason);
        Assert.False(preview.CanImport);
    }

    [Fact]
    public void A_file_holding_both_keys_of_a_report_keeps_the_new_one_and_refuses_the_old_as_not_a_setting()
    {
        var preview = Plan(Document(("IncidentPrintSections", "persons"), (ConfigurationKeys.IncidentPrintSectionsOff, "links")), Stored());

        var kept = Row(preview, ConfigurationKeys.IncidentPrintSectionsOff);
        Assert.Equal((ImportRowKind.Add, "links", null), (kept.Kind, kept.IncomingValue, kept.Reason));
        Assert.Equal(ImportRowKind.Refused, Row(preview, "IncidentPrintSections").Kind);
    }

    [Fact]
    public void A_retired_setting_in_an_older_file_is_left_out_with_where_its_choice_went_and_its_stored_row_is_not_listed()
    {
        // The agency's own row stays for the release before, which still reads it (roadmap 1G.0 PR 22, A25).
        var stored = Stored((ConfigurationKeys.InterfaceCallDrafts, "Off"));

        var preview = Plan(Document((ConfigurationKeys.InterfaceCallDrafts, "On")), stored);

        var row = Row(preview, ConfigurationKeys.InterfaceCallDrafts);
        Assert.Equal((ImportRowKind.Skipped, "On", null), (row.Kind, row.IncomingValue, row.CurrentValue));
        Assert.Equal(ConfigurationKeys.RetiredSettings[ConfigurationKeys.InterfaceCallDrafts], row.Reason);
        Assert.Contains("Incoming data", row.Reason);
        Assert.DoesNotContain(preview.Rows, r => r.Kind == ImportRowKind.Refused);
        // A file that does not name it says nothing of the stored row either.
        Assert.DoesNotContain(Plan(Document(), stored).Rows, r => r.Key == ConfigurationKeys.InterfaceCallDrafts);
    }

    private static bool LegacyKey(string key) => Modules.Records.Application.Printing.LegacyPrintSectionSettings.Find(key) is not null;

    [Fact]
    public void A_setting_that_identifies_the_agency_is_never_imported_or_reset()
    {
        var preview = Plan(Document((ConfigurationKeys.AgencyOri, "TX1111111")), Stored((ConfigurationKeys.PrintHeaderText, "Our PD")));
        Assert.Equal(ImportRowKind.Skipped, Row(preview, ConfigurationKeys.AgencyOri).Kind);
        Assert.DoesNotContain(preview.Rows, r => r.Key == ConfigurationKeys.PrintHeaderText);
    }

    [Fact]
    public void A_section_the_file_does_not_list_is_not_compared()
    {
        var preview = Plan(Document((ConfigurationKeys.CaseStalledAfterDays, "21")) with { Sections = [] },
            Stored((ConfigurationKeys.LockTimeoutSeconds, "900")));
        Assert.Empty(preview.Rows);
    }

    [Fact]
    public void An_invalid_state_or_time_zone_is_refused_even_when_the_agency_keeps_its_own()
    {
        var preview = Plan(Document((ConfigurationKeys.AgencyState, "ZZZ"), (ConfigurationKeys.TimeZoneId, "Mars/Base")), Stored());
        Assert.Equal(ImportRowKind.Refused, Row(preview, ConfigurationKeys.AgencyState).Kind);
        Assert.Equal(ImportRowKind.Refused, Row(preview, ConfigurationKeys.TimeZoneId).Kind);
        Assert.False(preview.CanImport);
    }

    [Fact]
    public void A_list_in_another_order_is_unchanged()
    {
        var preview = Plan(Document((ConfigurationKeys.LockTakeoverRoles, "Admin,Supervisor")), Stored((ConfigurationKeys.LockTakeoverRoles, "Supervisor,Admin")));
        Assert.Equal(ImportRowKind.Unchanged, Row(preview, ConfigurationKeys.LockTakeoverRoles).Kind);
    }

    [Fact]
    public void A_value_longer_than_the_column_in_its_stored_form_is_refused()
    {
        var preview = Plan(Document((ConfigurationKeys.CaseFilingDisclosureLaw, new string('x', ConfigurationKeys.MaxValueLength + 1))), Stored());
        Assert.Equal(ImportRowKind.Refused, Row(preview, ConfigurationKeys.CaseFilingDisclosureLaw).Kind);
        // Spaces around it do not count, as on the settings page.
        var padded = Plan(Document((ConfigurationKeys.CaseStalledAfterDays, new string(' ', ConfigurationKeys.MaxValueLength) + "21")), Stored());
        Assert.Equal(ImportRowKind.Add, Row(padded, ConfigurationKeys.CaseStalledAfterDays).Kind);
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
        var a = Fingerprint(Stored((ConfigurationKeys.CaseStalledAfterDays, "21")));
        Assert.Equal(a, Fingerprint(Stored((ConfigurationKeys.CaseStalledAfterDays, "21"), (ConfigurationKeys.ReadModelRebuildSchedule, "x"))));
        // The audit settings are not the import's either (roadmap 1.4 PR 5c).
        Assert.Equal(a, Fingerprint(Stored((ConfigurationKeys.CaseStalledAfterDays, "21"), (ConfigurationKeys.AuditPurgeSuspended, "true"))));
        Assert.NotEqual(a, Fingerprint(Stored((ConfigurationKeys.CaseStalledAfterDays, "22"))));
        // The file and the choice of state and time zone are part of what the preview showed.
        var stored = Stored((ConfigurationKeys.CaseStalledAfterDays, "21"));
        var document = Document((ConfigurationKeys.CaseStalledAfterDays, "22"));
        Assert.NotEqual(Fingerprint(stored, document), Fingerprint(stored, document, changeStateAndTimeZone: true));
        Assert.NotEqual(Fingerprint(stored, document), Fingerprint(stored, Document((ConfigurationKeys.CaseStalledAfterDays, "23"))));
        // So are the region's shortcuts, which decide what is left out of an import (roadmap 3.11 PR 5): the keys and the lock.
        var region = new[] { ("Alt+G", false), ("Alt+G", true), ("Alt+J", false) }.Select(r => Fingerprint(
            stored.WithRegion(ConfigurationKeys.HotkeySave, new RegionSetting(ConfigurationKeys.HotkeySave, r.Item1, r.Item2)), document));
        Assert.Equal(4, region.Append(Fingerprint(stored, document)).Distinct().Count());
        // Key and value boundaries count: "ab"="c" is not "a"="bc".
        Assert.NotEqual(Fingerprint(Stored(("ab", "c"))), Fingerprint(Stored(("a", "bc"))));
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
        Assert.False(validator.Validate(good with { Settings = [new("A", new string('x', AgencyConfigurationDocument.MaxRawValueLength + 1))] }).IsValid);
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

    private static AgencyConfigurationDocument WithSections(
        IReadOnlyList<ExportedPicklist>? picklists = null, IReadOnlyList<ExportedRole>? roles = null) =>
        new(AgencyConfigurationDocument.FormatName, AgencyConfigurationDocument.CurrentVersion, DateTime.UtcNow,
            new ConfigurationSource("Source PD", "TX"),
            [.. picklists is null ? Array.Empty<string>() : [ConfigurationSections.Picklists], .. roles is null ? Array.Empty<string>() : [ConfigurationSections.Roles]],
            null, picklists, roles);

    /// <summary>The role's default grants as stored (scopes included, 1.3 PR 6), with a permission taken off (<c>-name</c>, at any scope) or added.</summary>
    private static IReadOnlySet<string> Perms(string role, params string[] change)
    {
        var set = Modules.Records.Application.Roles.RoleGrants.StoredDefaults(role).ToHashSet(StringComparer.Ordinal);
        foreach (var c in change)
            if (c.StartsWith('-')) set.RemoveWhere(g => PermissionScopes.PermissionOf(g) == c[1..]); else set.Add(c);
        return set;
    }

    [Fact]
    public void Roles_follow_the_roles_page_rules()
    {
        var preview = Plan(WithSections(roles:
            [
                new ExportedRole("Officer", [.. Perms(RoleNames.Officer, "-incident.write")]),
                new ExportedRole("Records", [.. RolePermissions.For(RoleNames.Records)]),
                new ExportedRole("Bailiff", ["incident.read"]),
                new ExportedRole("Super", ["incident.read"]),
                new ExportedRole("Analyst", ["incident.read", "incident.teleport"]),
                new ExportedRole("Admin", [.. Perms(RoleNames.Admin, "-admin.roles")]),
            ]), Target(Stored(), roles: new Dictionary<string, IReadOnlySet<string>> { ["Supervisor"] = Perms(RoleNames.Supervisor, "-case.work") }));

        Assert.Equal(ImportRowKind.Change, Row(preview, "Officer").Kind);
        Assert.Equal(ImportRowKind.Unchanged, Row(preview, "Records").Kind);
        Assert.Equal(ImportRowKind.Refused, Row(preview, "Bailiff").Kind);
        Assert.Equal(ImportRowKind.Refused, Row(preview, "Super").Kind);
        Assert.Contains("incident.teleport", Row(preview, "Analyst").Reason);
        Assert.Contains("admin.roles", Row(preview, "Admin").Reason);
        // Changed in the agency, left out of the file: back to its defaults.
        Assert.Equal(ImportRowKind.ResetToDefault, Row(preview, "Supervisor").Kind);
    }

    [Fact]
    public void A_role_never_gains_a_permission_the_importer_lacks()
    {
        var importer = new Holding(Permissions.AdminConfig, Permissions.AdminRoles, Permissions.IncidentRead);
        var preview = Plan(WithSections(roles:
            [
                new ExportedRole("Officer", [.. Perms(RoleNames.Officer, "admin.users")]),
                new ExportedRole("Dispatcher", [.. Perms(RoleNames.Dispatcher, "-property.read")]),
            ]), Target(Stored()), importer);

        var officer = Row(preview, "Officer");
        Assert.Equal(ImportRowKind.Refused, officer.Kind);
        Assert.Contains("admin.users", officer.Reason);
        // Taking a permission away needs nothing the importer lacks.
        Assert.Equal(ImportRowKind.Change, Row(preview, "Dispatcher").Kind);

        // Nor does a reset hand back a default permission the importer lacks.
        var reset = Plan(WithSections(roles: []),
            Target(Stored(), roles: new Dictionary<string, IReadOnlySet<string>> { ["Officer"] = Perms(RoleNames.Officer, "-incident.write") }), importer);
        Assert.Equal(ImportRowKind.Refused, Row(reset, "Officer").Kind);
    }

    [Fact]
    public void Picklists_are_matched_by_value_without_case_and_never_delete()
    {
        var stored = new List<StoredPicklistItem>
        {
            new(PicklistTypes.ArrestType, "ONVIEW", "On view", 1, true, false),
            new(PicklistTypes.ArrestType, "WARRANT", "Warrant", 2, true, false),
            new(PicklistTypes.ArrestType, "OLD", "Old type", 3, true, false),
            new(PicklistTypes.ArrestType, "GONE", "Already off", 4, false, false),
            new(PicklistTypes.PropertyInvolvementRole, "Stolen", "Stolen", 1, true, true),
        };
        var preview = Plan(WithSections(picklists:
            [
                new ExportedPicklist(PicklistTypes.ArrestType, true, false,
                [
                    new ExportedPicklistItem("onview", "On view", 1, true),
                    new ExportedPicklistItem("WARRANT", "Warrant arrest", 2, true),
                    new ExportedPicklistItem("SUMMONS", "Summons", 5, true),
                ]),
                new ExportedPicklist(PicklistTypes.PropertyInvolvementRole, null, false, []),
                new ExportedPicklist(PicklistTypes.Sex, null, true, [new ExportedPicklistItem("X", "X", 1, true)]),
                new ExportedPicklist("ShoeSize", null, false, []),
            ]), Target(Stored(), items: stored));

        Assert.Equal(ImportRowKind.Unchanged, Row(preview, "ArrestType: ONVIEW").Kind);
        Assert.Equal(ImportRowKind.Change, Row(preview, "ArrestType: WARRANT").Kind);
        Assert.Equal(ImportRowKind.Add, Row(preview, "ArrestType: SUMMONS").Kind);
        Assert.Equal(ImportRowKind.Deactivate, Row(preview, "ArrestType: OLD").Kind);
        Assert.DoesNotContain(preview.Rows, r => r.Key == "ArrestType: GONE");
        Assert.Equal(ImportRowKind.Change, Row(preview, "ArrestType").Kind);
        // A NIBRS type of loss stays on, an official code table is never imported, an unknown picklist is refused.
        Assert.Equal(ImportRowKind.Skipped, Row(preview, "PropertyInvolvementRole: Stolen").Kind);
        Assert.Equal(ImportRowKind.Skipped, Row(preview, PicklistTypes.Sex).Kind);
        Assert.Equal(ImportRowKind.Refused, Row(preview, "ShoeSize").Kind);
    }

    [Fact]
    public void A_file_from_before_the_organization_defaults_keeps_premises_on_and_follows_the_file_for_the_rest()
    {
        // Roadmap 1.13, A8: a file exported before PR 3a leaves out the new defaults. Premises stays on (rules hang on it), the
        // new alias types follow the file, and the identifier types are an official list the import never touches.
        var stored = new List<StoredPicklistItem>
        {
            new(PicklistTypes.NameAddressType, "Home", "Home", 0, true, false),
            new(PicklistTypes.NameAddressType, NameAddressTypes.Premises, "Premises (where it operates)", 5, true, true),
            new(PicklistTypes.AliasType, "Alias", "Alias (AKA)", 0, true, false),
            new(PicklistTypes.AliasType, AliasTypes.TradeName, "Trade name (DBA)", 5, true, false),
            new(PicklistTypes.NameIdentifierType, OrganizationIdentifierTypes.Fein, "Federal employer identification number", 16, true, false),
        };
        var preview = Plan(WithSections(picklists:
            [
                new ExportedPicklist(PicklistTypes.NameAddressType, null, false, [new ExportedPicklistItem("Home", "Home", 0, true)]),
                new ExportedPicklist(PicklistTypes.AliasType, null, false, [new ExportedPicklistItem("Alias", "Alias (AKA)", 0, true)]),
                new ExportedPicklist(PicklistTypes.NameIdentifierType, null, true, []),
            ]), Target(Stored(), items: stored));

        var premises = Row(preview, $"{PicklistTypes.NameAddressType}: {NameAddressTypes.Premises}");
        Assert.Equal(ImportRowKind.Skipped, premises.Kind);
        Assert.Equal("The address type of an organization's premises: it stays on.", premises.Reason);
        Assert.Equal(ImportRowKind.Deactivate, Row(preview, $"{PicklistTypes.AliasType}: {AliasTypes.TradeName}").Kind);
        Assert.Equal(ImportRowKind.Skipped, Row(preview, PicklistTypes.NameIdentifierType).Kind);

        // A file that switches it off is refused for that row, in the same words.
        var off = Plan(WithSections(picklists:
            [
                new ExportedPicklist(PicklistTypes.NameAddressType, null, false,
                    [new ExportedPicklistItem(NameAddressTypes.Premises, "Premises", 5, false)]),
            ]), Target(Stored(), items: stored));
        var refused = Row(off, $"{PicklistTypes.NameAddressType}: {NameAddressTypes.Premises}");
        Assert.Equal((ImportRowKind.Refused, "The address type of an organization's premises: it cannot be switched off. Its label can change."),
            (refused.Kind, refused.Reason));
    }

    [Fact]
    public void A_retired_organization_list_in_an_older_file_is_skipped_not_refused()
    {
        // Roadmap 1.13, D4: a file exported before the lists were retired names them with "Gang" on. Skipped, so the rest of the
        // file still imports and nothing switches an item back on.
        var stored = new List<StoredPicklistItem>
        {
            new(PicklistTypes.Retired.OrganizationType, "Gang", "Gang", 1, false, false),
            new(PicklistTypes.ArrestType, "ONVIEW", "On view", 1, true, false),
        };
        var preview = Plan(WithSections(picklists:
            [
                new ExportedPicklist(PicklistTypes.Retired.OrganizationType, true, false, [new ExportedPicklistItem("Gang", "Gang", 1, true)]),
                new ExportedPicklist(PicklistTypes.Retired.OrganizationInvolvementRole, null, false,
                    [new ExportedPicklistItem("SuspectGroup", "Suspect Group", 1, true)]),
                new ExportedPicklist(PicklistTypes.ArrestType, null, false, [new ExportedPicklistItem("ONVIEW", "On view", 1, true)]),
            ]), Target(Stored(), items: stored));

        Assert.Equal(ImportRowKind.Skipped, Row(preview, PicklistTypes.Retired.OrganizationType).Kind);
        Assert.Equal(ImportRowKind.Skipped, Row(preview, PicklistTypes.Retired.OrganizationInvolvementRole).Kind);
        Assert.DoesNotContain(preview.Rows, r => r.Key.StartsWith(PicklistTypes.Retired.OrganizationType + ":", StringComparison.Ordinal));
        Assert.DoesNotContain(preview.Rows, r => r.Kind == ImportRowKind.Refused);
        Assert.True(preview.CanImport);
    }

    [Fact]
    public void A_section_the_importer_may_not_change_is_skipped_whole()
    {
        var preview = Plan(WithSections(picklists: [new ExportedPicklist(PicklistTypes.ArrestType, null, false, [])], roles: []),
            Target(Stored()), new Holding(Permissions.AdminConfig));
        Assert.Equal(ImportRowKind.Skipped, Row(preview, ConfigurationSections.Picklists).Kind);
        Assert.Equal(ImportRowKind.Skipped, Row(preview, ConfigurationSections.Roles).Kind);
        Assert.Equal(2, preview.Rows.Count);
    }

    [Fact]
    public void Takeover_roles_are_checked_against_the_roles_after_the_import()
    {
        // The file takes records.write from the Supervisor while the agency's takeover roles name it.
        var document = WithSections(roles: [new ExportedRole("Supervisor", [.. Perms(RoleNames.Supervisor, "-records.write")])]);
        var preview = Plan(document, Target(Stored((ConfigurationKeys.LockTakeoverRoles, "Supervisor,Admin"))));
        Assert.Equal(ImportRowKind.Refused, Row(preview, ConfigurationKeys.LockTakeoverRoles).Kind);
    }

    [Fact]
    public void Takeover_roles_the_file_narrows_still_edit_records()
    {
        // The takeover rule asks whether the role edits records, not how widely, as the settings page does.
        var grants = Perms(RoleNames.Supervisor, "-records.write").Append("records.write@unit").ToList();
        var preview = Plan(WithSections(roles: [new ExportedRole("Supervisor", grants)]), Target(Stored((ConfigurationKeys.LockTakeoverRoles, "Supervisor,Admin"))));

        Assert.Equal(ImportRowKind.Change, Row(preview, "Supervisor").Kind);
        Assert.DoesNotContain(preview.Rows, r => r.Key == ConfigurationKeys.LockTakeoverRoles);
        Assert.True(preview.CanImport);
    }

    [Fact]
    public void Who_may_prepare_public_outputs_is_checked_by_what_the_file_gives_each_role_and_how_widely()
    {
        string[] prepares = [Permissions.IncidentRead, Permissions.ReportsPublic, Permissions.RestrictedSensitive];
        ImportRow Preparers(string juvenile) => Row(
            ConfigurationImportPlan.Build(
                WithSections(roles: [new ExportedRole(FileKey, [.. prepares, juvenile], "Press officer")]) with
                {
                    Sections = [ConfigurationSections.Settings, ConfigurationSections.Roles],
                    Settings = [new ExportedSetting(ConfigurationKeys.PublicOutputPreparerRoles, $"Command,{FileKey}")],
                },
                null, false, Target(Stored()), AgencyId, new DefaultRoles(),
                new Holding([.. prepares, Permissions.RestrictedJuvenile, Permissions.AdminConfig, Permissions.AdminRoles])),
            ConfigurationKeys.PublicOutputPreparerRoles);

        var agencyWide = Preparers(Permissions.RestrictedJuvenile);
        Assert.Equal((ImportRowKind.Add, "Command staff, Press officer"), (agencyWide.Kind, agencyWide.IncomingNames));
        // A preparer reads all of what leaves the agency, so one the file holds to a unit is refused, by its name.
        var narrower = Preparers($"{Permissions.RestrictedJuvenile}@unit");
        Assert.Equal(ImportRowKind.Refused, narrower.Kind);
        Assert.Contains($"Press officer does not hold {Permissions.RestrictedJuvenile} at agency scope", narrower.Reason);
    }

    [Fact]
    public void Takeover_roles_the_agency_keeps_are_checked_too_when_none_of_the_files_is_a_role_here()
    {
        // The file's value names only a role this agency will not have, so the agency keeps its own, which names the Supervisor.
        var document = WithSections(roles: [new ExportedRole("Supervisor", [.. Perms(RoleNames.Supervisor, "-records.write")])]) with
        {
            Sections = [ConfigurationSections.Settings, ConfigurationSections.Roles],
            Settings = [new ExportedSetting(ConfigurationKeys.LockTakeoverRoles, FileKey)],
        };
        var target = Target(Stored((ConfigurationKeys.LockTakeoverRoles, "Supervisor,Admin")));
        var row = Row(Plan(document, target), ConfigurationKeys.LockTakeoverRoles);
        Assert.Equal((ImportRowKind.Refused, "Supervisor,Admin"), (row.Kind, row.IncomingValue));
        Assert.Contains("Patrol supervisor cannot edit records", row.Reason);

        // While the roles it names still edit records, the value of the file is only left aside.
        var kept = Plan(document with { Roles = [] }, target);
        Assert.True(kept.CanImport);
        Assert.Equal(ImportRowKind.Skipped, Row(kept, ConfigurationKeys.LockTakeoverRoles).Kind);
    }

    [Fact]
    public void Takeover_roles_left_at_their_default_are_checked_too_when_the_settings_are_imported()
    {
        // The file names no takeover roles (so the default, Supervisor and Admin, applies) and takes records.write from the Supervisor.
        var document = WithSections(roles: [new ExportedRole("Supervisor", [.. Perms(RoleNames.Supervisor, "-records.write")])]) with
        {
            Sections = [ConfigurationSections.Settings, ConfigurationSections.Roles],
            Settings = [],
        };
        var preview = Plan(document, Target(Stored((ConfigurationKeys.LockTakeoverRoles, "Supervisor,Admin"))));
        Assert.Equal(ImportRowKind.Refused, Row(preview, ConfigurationKeys.LockTakeoverRoles).Kind);
    }

    [Fact]
    public void A_NIBRS_type_of_loss_cannot_arrive_switched_off()
    {
        var code = PropertyInvolvementRoles.OfficialLossTypes.First();
        var preview = Plan(WithSections(picklists:
            [new ExportedPicklist(PicklistTypes.PropertyInvolvementRole, null, false, [new ExportedPicklistItem(code, "Lost", 1, false)])]),
            Target(Stored()));
        Assert.Equal(ImportRowKind.Refused, Row(preview, $"{PicklistTypes.PropertyInvolvementRole}: {code}").Kind);
    }

    [Fact]
    public void A_picklist_twice_under_spaces_refuses_the_file_and_an_item_called_required_is_an_item()
    {
        var validator = new AgencyConfigurationDocumentValidator();
        Assert.False(validator.Validate(WithSections(picklists:
            [new ExportedPicklist("ArrestType", null, false, []), new ExportedPicklist(" ArrestType", null, false, [])])).IsValid);
        Assert.False(validator.Validate(WithSections(roles: [new ExportedRole(null!, [])])).IsValid); // a 400, not a crash

        var preview = Plan(WithSections(picklists:
            [new ExportedPicklist(PicklistTypes.ArrestType, true, false, [new ExportedPicklistItem("required", "Required arrest", 1, true)])]),
            Target(Stored(), required: new Dictionary<string, bool> { [PicklistTypes.ArrestType] = true }));
        Assert.Equal(ImportRowKind.Add, Row(preview, "ArrestType: required").Kind);
        Assert.Equal(ImportRowKind.Unchanged, Row(preview, PicklistTypes.ArrestType).Kind);
    }

    // ---- What waits (roadmap 1.11, D27) ----

    [Fact]
    public void What_an_import_loosens_of_the_evidence_settings_waits_and_the_row_says_so()
    {
        var evidence = new Holding(Permissions.AdminConfig, Permissions.EvidenceManage);
        var target = Stored((ConfigurationKeys.EvidenceIntakeWitness, "Drugs,Currency"), (ConfigurationKeys.EvidenceRetentionRules, "General=ReportClosed:400"));

        var looser = Plan(Document((ConfigurationKeys.EvidenceIntakeWitness, "Drugs")), target, user: evidence);
        var row = Row(looser, ConfigurationKeys.EvidenceIntakeWitness);
        Assert.Equal((ImportRowKind.Change, "Drugs,Currency", "Drugs"), (row.Kind, row.CurrentValue, row.IncomingValue));
        Assert.Contains("takes effect 30 days after the import", row.Reason);
        // The file leaves the rules out, so they go back to their default, which is looser.
        var reset = Row(looser, ConfigurationKeys.EvidenceRetentionRules);
        Assert.Equal(ImportRowKind.ResetToDefault, reset.Kind);
        Assert.Contains("takes effect 30 days after the import", reset.Reason);

        var stricter = Row(Plan(Document((ConfigurationKeys.EvidenceIntakeWitness, "Drugs,Currency,Firearm")), target, user: evidence), ConfigurationKeys.EvidenceIntakeWitness);
        Assert.Equal((ImportRowKind.Change, null), (stricter.Kind, stricter.Reason));
    }

    [Fact]
    public void An_import_leaves_the_change_that_waits_alone_when_it_is_the_files_and_withdraws_it_when_it_is_not()
    {
        var evidence = new Holding(Permissions.AdminConfig, Permissions.EvidenceManage);
        var waiting = new WaitingChange("Drugs", DateTime.UtcNow.AddDays(10));
        var target = Stored((ConfigurationKeys.EvidenceIntakeWitness, "Drugs,Currency"), (ConfigurationKeys.EvidenceIntakeWitnessPending, waiting.ToString()));

        var same = Row(Plan(Document((ConfigurationKeys.EvidenceIntakeWitness, "Drugs")), target, user: evidence), ConfigurationKeys.EvidenceIntakeWitness);
        Assert.Equal(ImportRowKind.Unchanged, same.Kind);
        Assert.Contains($"takes effect on {waiting.TakesEffectAtUtc:yyyy-MM-dd}", same.Reason);

        var own = Row(Plan(Document((ConfigurationKeys.EvidenceIntakeWitness, "Drugs,Currency")), target, user: evidence), ConfigurationKeys.EvidenceIntakeWitness);
        Assert.Equal((ImportRowKind.Change, "It also withdraws the change that waits."), (own.Kind, own.Reason));

        // At its default with only the change stored: a file without the setting means the default, and withdraws the change.
        var onlyWaiting = Stored((ConfigurationKeys.EvidenceIntakeWitnessPending, waiting.ToString()));
        var absent = Row(Plan(Document((ConfigurationKeys.CaseStalledAfterDays, "21")), onlyWaiting, user: evidence), ConfigurationKeys.EvidenceIntakeWitness);
        Assert.Equal((ImportRowKind.ResetToDefault, null, "It also withdraws the change that waits."), (absent.Kind, absent.CurrentValue, absent.Reason));

        // The companion itself is the application's: a file that names one is an edited one.
        Assert.Equal(ImportRowKind.Skipped, Row(Plan(Document((ConfigurationKeys.EvidenceIntakeWitnessPending, "2020-01-01T00:00:00Z None")), onlyWaiting, user: evidence),
            ConfigurationKeys.EvidenceIntakeWitnessPending).Kind);
        Assert.Equal(ImportRowKind.Skipped, Row(Plan(Document((ConfigurationKeys.EvidenceFormerStates, "OK 2020-01-01T00:00:00Z")), onlyWaiting, user: evidence),
            ConfigurationKeys.EvidenceFormerStates).Kind);
    }

    [Fact]
    public void Without_evidence_manage_an_import_leaves_the_evidence_settings_and_what_waits_alone()
    {
        var waiting = new WaitingChange("Drugs", DateTime.UtcNow.AddDays(10));
        var preview = Plan(Document((ConfigurationKeys.EvidenceRetentionRules, "General=Intake:1")),
            Stored((ConfigurationKeys.EvidenceIntakeWitnessPending, waiting.ToString())), user: new Holding(Permissions.AdminConfig));
        Assert.Equal(ImportRowKind.Skipped, Row(preview, ConfigurationKeys.EvidenceRetentionRules).Kind);
        Assert.Equal(ImportRowKind.Skipped, Row(preview, ConfigurationKeys.EvidenceIntakeWitness).Kind);
    }

    [Fact]
    public void An_import_that_changes_the_state_needs_evidence_manage_only_while_the_agency_holds_evidence()
    {
        var document = Document((ConfigurationKeys.AgencyState, "OK"));
        ImportRow State(bool holdsEvidence, bool change, params string[] permissions) => Row(
            ConfigurationImportPlan.Build(document, null, change, Target(Stored()) with { HoldsEvidence = holdsEvidence }, AgencyId, new DefaultRoles(), new Holding(permissions)),
            ConfigurationKeys.AgencyState);

        var refused = State(holdsEvidence: true, change: true, Permissions.AdminConfig);
        Assert.Equal((ImportRowKind.Refused, Modules.Records.Application.Evidence.EvidenceStateChange.Refusal), (refused.Kind, refused.Reason));
        Assert.Equal(ImportRowKind.Add, State(holdsEvidence: true, change: true, Permissions.AdminConfig, Permissions.EvidenceManage).Kind);
        Assert.Equal(ImportRowKind.Add, State(holdsEvidence: false, change: true, Permissions.AdminConfig).Kind);
        // The agency keeps its own state, so nothing is asked.
        Assert.Equal(ImportRowKind.Skipped, State(holdsEvidence: true, change: false, Permissions.AdminConfig).Kind);
    }

    [Fact]
    public void An_import_takes_retention_approve_for_the_records_schedule_and_for_leaving_a_state_while_it_lets_records_go()
    {
        const string key = ConfigurationKeys.RecordsRetentionRulesIncidents;
        const string rules = "E=5y|PS-1";
        var (holder, without) = (new Holding(Permissions.AdminConfig, Permissions.RetentionApprove), new Holding(Permissions.AdminConfig));
        var oklahoma = (ConfigurationKeys.AgencyState, "OK");
        var document = Document((key, rules));
        Assert.Equal(ImportRowKind.Skipped, Row(Plan(document, Stored(oklahoma), user: without), key).Kind);
        Assert.Equal(ImportRowKind.Add, Row(Plan(document, Stored(oklahoma), user: holder), key).Kind);
        // In Texas a rule goes by the state's schedule, which keeps every uncleared report.
        var texas = Row(Plan(document, Stored(), user: holder), key);
        Assert.Equal(ImportRowKind.Refused, texas.Kind);
        Assert.Contains("must say KeepUncleared", texas.Reason);
        Assert.Equal(ImportRowKind.Add, Row(Plan(Document((key, $"{rules}|KeepUncleared")), Stored(), user: holder), key).Kind);

        var toKansas = Document((ConfigurationKeys.AgencyState, "KS"));
        ImportRow State(Holding user, params (string, string)[] stored) =>
            Row(Plan(toKansas, Stored([oklahoma, .. stored]), changeStateAndTimeZone: true, user), ConfigurationKeys.AgencyState);
        var refused = State(without, (key, rules));
        Assert.Equal((ImportRowKind.Refused, Modules.Records.Application.Retention.RetentionStateChange.Refusal), (refused.Kind, refused.Reason));
        Assert.NotEqual(ImportRowKind.Refused, State(holder, (key, rules)).Kind);
        // A period that still waits would let records go too; an agency that keeps everything moves as before.
        Assert.Equal(ImportRowKind.Refused, State(without, (ConfigurationKeys.RecordsRetentionRulesIncidentsPending, new WaitingChange(rules, DateTime.UtcNow.AddDays(10)).ToString())).Kind);
        Assert.NotEqual(ImportRowKind.Refused, State(without).Kind);

        // What the application keeps beside them is nobody's to import.
        foreach (var (system, value) in new[]
                 { (ConfigurationKeys.RecordsRetentionRulesIncidentsPending, "2020-01-01T00:00:00Z " + rules), (ConfigurationKeys.RetentionFormerStates, "OK 2020-01-01T00:00:00Z") })
            Assert.Equal(ImportRowKind.Skipped, Row(Plan(Document((system, value)), Stored(oklahoma), user: holder), system).Kind);
    }

    [Fact]
    public void Rules_under_the_floor_of_the_state_the_agency_moves_to_are_refused()
    {
        var evidence = new Holding(Permissions.AdminConfig, Permissions.EvidenceManage);
        const string rules = "Biological=ReportClosed:90,General=ReportClosed:90";
        var toTexas = Plan(Document((ConfigurationKeys.AgencyState, "TX"), (ConfigurationKeys.EvidenceRetentionRules, rules)),
            Stored((ConfigurationKeys.AgencyState, "OK")), changeStateAndTimeZone: true, evidence);
        var row = Row(toTexas, ConfigurationKeys.EvidenceRetentionRules);
        Assert.Equal(ImportRowKind.Refused, row.Kind);
        Assert.Contains("38.43(c)", row.Reason);

        var stays = Plan(Document((ConfigurationKeys.EvidenceRetentionRules, rules)), Stored((ConfigurationKeys.AgencyState, "OK")), user: evidence);
        Assert.Equal(ImportRowKind.Add, Row(stays, ConfigurationKeys.EvidenceRetentionRules).Kind);

        // Kept because the importer may not change it, and under the new state's floor: no bar to the move, as the floor counts in its place.
        var kept = ConfigurationImportPlan.Build(Document((ConfigurationKeys.AgencyState, "TX")), null, true,
            Target(Stored((ConfigurationKeys.AgencyState, "OK"), (ConfigurationKeys.EvidenceRetentionRules, rules))), AgencyId, new DefaultRoles(), new Holding(Permissions.AdminConfig));
        Assert.Equal(ImportRowKind.Skipped, Row(kept, ConfigurationKeys.EvidenceRetentionRules).Kind);
    }

    [Fact]
    public void A_category_is_judged_by_the_rules_and_the_witness_that_the_same_file_brings()
    {
        var evidence = new Holding(Permissions.AdminConfig, Permissions.EvidenceManage);
        ImportRow Category(params (string Key, string Value)[] beside) =>
            Row(Plan(Document([(ConfigurationKeys.EvidenceCategoryClasses, $"{EvidenceCategoryClasses.DefaultValue},Photo=DigitalMedia"), .. beside]), Stored(), user: evidence),
                ConfigurationKeys.EvidenceCategoryClasses);

        Assert.Equal((ImportRowKind.Add, null), (Category().Kind, Category().Reason));
        Assert.Contains("takes effect 30 days after the import", Category((ConfigurationKeys.EvidenceRetentionRules, "DigitalMedia=ReportClosed:30")).Reason);
        Assert.Contains("takes effect 30 days after the import", Category((ConfigurationKeys.EvidenceIntakeWitness, "General")).Reason);
        Assert.Null(Category((ConfigurationKeys.EvidenceRetentionRules, "DigitalMedia=ReportClosed:120")).Reason);
    }

    [Fact]
    public void A_change_that_waits_is_part_of_the_fingerprint()
    {
        (string, string) own = (ConfigurationKeys.EvidenceIntakeWitness, "Drugs,Currency");
        var none = Fingerprint(Stored(own));
        var one = Fingerprint(Stored(own, (ConfigurationKeys.EvidenceIntakeWitnessPending, new WaitingChange("Drugs", DateTime.UtcNow.AddDays(10)).ToString())));
        Assert.NotEqual(none, one);
    }

    // ---- Roles an agency made for itself (roadmap 1.3R, R17); the round trip is in CustomRoleTransferTests ----

    private const string FileKey = "custom-abcdef123456";

    private static AgencyRole Own(string key, string name, params string[] grants) =>
        AgencyRole.CreateCustom(Guid.NewGuid(), AgencyId, key, name, null, null, grants, null);

    private static ConfigurationTarget With(params AgencyRole[] roles) =>
        new(Stored(), [], new Dictionary<string, bool>(), new Dictionary<string, IReadOnlySet<string>>(), StoredRoles: roles);

    private static ImportRow OnlyRow(ExportedRole role, ConfigurationTarget? target = null, ICurrentUserContext? user = null) =>
        Assert.Single(Plan(WithSections(roles: [role]), target ?? Target(Stored()), user).Rows);

    [Fact]
    public void A_role_of_the_files_own_is_new_here_under_the_same_key_each_time_it_is_previewed()
    {
        var role = new ExportedRole(FileKey, [Permissions.IncidentRead, Permissions.IncidentWrite], "Night sergeant", "Nights", RoleNames.Officer);
        var row = OnlyRow(role);

        Assert.Equal((ImportRowKind.Add, "Night sergeant"), (row.Kind, row.Title));
        Assert.Contains(Permissions.IncidentWrite, row.IncomingValue);
        Assert.Equal(row.Key, OnlyRow(role).Key);
        // Never a key the agency has used, a deleted role's included (R1), nor the file's.
        Assert.NotEqual(FileKey, row.Key);
        Assert.NotEqual(row.Key, OnlyRow(role, Target(Stored()) with { UsedRoleKeys = new HashSet<string> { row.Key } }).Key);
    }

    [Theory]
    [InlineData(null, "doesn't name this role")]
    [InlineData("N", "2 to 60 characters")]
    [InlineData("Supervisor", "is the name of one of the code's roles")]
    [InlineData("patrol OFFICER", "is the name of one of the code's roles")]
    [InlineData("Super", "is the name of one of the code's roles")]
    [InlineData("Night \"sergeant\"", "cannot hold")]
    public void A_role_of_the_files_own_cannot_pass_for_a_default_one(string? name, string because)
    {
        var row = OnlyRow(new ExportedRole(FileKey, [Permissions.IncidentRead], name));
        Assert.Equal(ImportRowKind.Refused, row.Kind);
        Assert.Contains(because, row.Reason);
    }

    [Fact]
    public void A_role_of_the_files_own_cannot_take_the_name_the_agency_gave_a_default_role()
    {
        var officer = AgencyRole.Create(Guid.NewGuid(), AgencyId, RoleNames.Officer);
        officer.Rename("Deputy", null);
        var row = OnlyRow(new ExportedRole(FileKey, [Permissions.IncidentRead], "deputy"), With(officer));
        Assert.Equal(ImportRowKind.Refused, row.Kind);
        Assert.Contains("Another role of the agency is called \"Deputy\"", row.Reason);
    }

    [Theory]
    [InlineData("incident.teleport", "is not a permission")]
    [InlineData("incident.read@nearby", "names no scope")]
    [InlineData("incident.write", "incident.read")] // needs it (D34)
    [InlineData("restricted.sealed", "Custodian of records")] // one role alone holds it (3.3 D18)
    [InlineData("incident.read incident.read@unit", "granted twice")]
    public void A_role_of_the_files_own_is_held_to_what_the_roles_page_refuses_any_role(string grants, string because)
    {
        var made = OnlyRow(new ExportedRole(FileKey, grants.Split(' '), "Night sergeant"), user: new Holding([.. Permissions.Agency]));
        Assert.Equal(ImportRowKind.Refused, made.Kind);
        Assert.Contains(because, made.Reason);
        var matched = OnlyRow(new ExportedRole(FileKey, grants.Split(' '), "Night sergeant"), With(Own("custom-000000000001", "Night sergeant")),
            new Holding([.. Permissions.Agency]));
        Assert.Equal((ImportRowKind.Refused, made.Reason), (matched.Kind, matched.Reason));
    }

    [Fact]
    public void A_role_made_from_an_import_says_what_it_is_based_on_only_by_a_default_role()
    {
        var row = OnlyRow(new ExportedRole(FileKey, [Permissions.IncidentRead], "Night sergeant", BasedOn: "custom-000000000001"));
        Assert.Equal(ImportRowKind.Refused, row.Kind);
        Assert.Contains("based on custom-000000000001", row.Reason);
    }

    [Fact]
    public void The_roles_an_import_makes_count_towards_the_most_an_agency_may_make()
    {
        // R18: 49 here, one of them retired, so the file's first is the last one there is room for.
        var here = Enumerable.Range(0, AgencyRoleNames.MaxCustomRoles - 1).Select(i => Own($"custom-{i:D12}", $"Role {i}")).ToArray();
        here[0].Retire(new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc));
        var preview = Plan(WithSections(roles:
            [
                new ExportedRole(FileKey, [Permissions.IncidentRead], "Night sergeant"),
                new ExportedRole("custom-abcdef123457", [Permissions.IncidentRead], "Day sergeant"),
                new ExportedRole("custom-abcdef123458", [Permissions.IncidentRead], "Role 7"),
            ]), With(here));

        Assert.Equal(ImportRowKind.Add, preview.Rows.Single(r => r.Title == "Night sergeant").Kind);
        var refused = preview.Rows.Single(r => r.Title == "Day sergeant");
        Assert.Equal((ImportRowKind.Refused, AgencyRoleNames.NoMoreRoles), (refused.Kind, refused.Reason));
        // One that is there already needs no room.
        Assert.Equal(ImportRowKind.Change, preview.Rows.Single(r => r.Title == "Role 7").Kind);
        Assert.Equal(3, preview.Rows.Count);
    }

    [Fact]
    public void A_default_role_keeps_the_agencys_name_whatever_the_file_calls_it()
    {
        var officer = AgencyRole.Create(Guid.NewGuid(), AgencyId, RoleNames.Officer);
        officer.Rename("Deputy", null);
        var row = OnlyRow(new ExportedRole(RoleNames.Officer, [.. Perms(RoleNames.Officer, "-incident.write")], "Trooper", Retired: true), With(officer));

        Assert.Equal((ImportRowKind.Change, "Deputy"), (row.Kind, row.Title));
        Assert.Contains("The file's agency calls it \"Trooper\"; your agency's name for it stays.", row.Reason);
        Assert.Contains("an import never retires a role", row.Reason);
    }

    [Theory]
    [InlineData("Deputy\". Nothing restricted is given.")]
    [InlineData("Deputy \u202Eelor")]
    [InlineData("Supervisor")] // another default role's
    public void What_no_role_could_be_called_is_not_repeated_from_the_file(string called)
    {
        var row = OnlyRow(new ExportedRole(RoleNames.Officer, [.. Perms(RoleNames.Officer, "-incident.write")], called));

        Assert.Equal("The file gives it a name no role can have, which is not used; your agency's name for it stays.", row.Reason);
    }

    [Fact]
    public void A_setting_names_the_files_roles_by_their_keys_here_and_leaves_out_one_this_agency_will_not_have()
    {
        var file = WithSections(roles:
            [
                new ExportedRole(FileKey, [Permissions.RecordsRead, Permissions.RecordsWrite], "Night sergeant"),
                new ExportedRole("custom-abcdef123457", [Permissions.RecordsRead, Permissions.RecordsWrite], "Old sergeant", Retired: true),
            ]) with
        {
            Sections = [ConfigurationSections.Settings, ConfigurationSections.Roles],
            Settings = [new ExportedSetting(ConfigurationKeys.LockTakeoverRoles, $"Supervisor,{FileKey},custom-abcdef123457")],
        };
        var preview = Plan(file, Target(Stored()));
        var made = preview.Rows.Single(r => r.Title == "Night sergeant");
        var setting = Row(preview, ConfigurationKeys.LockTakeoverRoles);

        Assert.True(preview.CanImport);
        Assert.Equal((ImportRowKind.Add, $"Supervisor,{made.Key}", "Patrol supervisor, Night sergeant"), (setting.Kind, setting.IncomingValue, setting.IncomingNames));
        // Which one, by what the file calls it, since the other role of its own is not left out.
        Assert.Equal("Left out, as your agency has made no such role: Old sergeant.", setting.Reason);

        // Without the roles, none of the file's own is a role here; what is left still applies.
        var settingsOnly = Row(ConfigurationImportPlan.Build(file, [ConfigurationSections.Settings], false, Target(Stored()), AgencyId, new DefaultRoles(),
            new User(RoleNames.Admin)), ConfigurationKeys.LockTakeoverRoles);
        Assert.Equal("Supervisor", settingsOnly.IncomingValue);
        Assert.Equal("Left out, as your agency has made no such role: Night sergeant, Old sergeant.", settingsOnly.Reason);
        // A name no role could have is not repeated: the key is.
        var crafted = Row(Plan(file with { Roles = [new ExportedRole(FileKey, [], "Supervisor\u200B", Retired: true)] }, Target(Stored())), ConfigurationKeys.LockTakeoverRoles);
        Assert.Equal($"Left out, as your agency has made no such role: {FileKey}, custom-abcdef123457.", crafted.Reason);
        // And one that edits no records is refused by the setting's rule, by its name.
        var reader = Row(Plan(file with { Roles = [new ExportedRole(FileKey, [Permissions.RecordsRead], "Night sergeant")] }, Target(Stored())),
            ConfigurationKeys.LockTakeoverRoles);
        Assert.Equal(ImportRowKind.Refused, reader.Kind);
        Assert.Contains("Night sergeant cannot edit records", reader.Reason);
    }

    [Fact]
    public void A_role_the_files_agency_retired_is_left_out_whatever_it_is_called()
    {
        // This agency calls its officers deputies, a name a new role could not have; nothing is made here, so nothing is refused.
        var officer = AgencyRole.Create(Guid.NewGuid(), AgencyId, RoleNames.Officer);
        officer.Rename("Deputy", null);
        ImportRow RetiredThere(string name)
        {
            var preview = Plan(WithSections(roles: [new ExportedRole(FileKey, [Permissions.IncidentRead], name, Retired: true)]), With(officer));
            Assert.True(preview.CanImport);
            return Assert.Single(preview.Rows);
        }

        var row = RetiredThere("Deputy");
        Assert.Equal((ImportRowKind.Skipped, FileKey, "Deputy", "Retired in the file's agency, so it is not made here."), (row.Kind, row.Key, row.Title, row.Reason));
        Assert.Equal(FileKey, RetiredThere("Patrol officer\u200B").Title);
    }

    [Theory]
    [InlineData("Night sergeant", "Night sergeant")]
    [InlineData("Jail (nights) - K-9 & traffic/DWI", "Jail (nights) - K-9 & traffic/DWI")]
    [InlineData("Récords clerk 2", "Récords clerk 2")]
    [InlineData("Supervisor, Admin", "the role \"Supervisor, Admin\"")]
    [InlineData("Supervisor; Admin", "the role \"Supervisor; Admin\"")]
    [InlineData("Supervisor\u201A Admin", "the role \"Supervisor\u201A Admin\"")] // a low quotation mark, drawn as a comma
    [InlineData("Supervisor\uFF0CAdmin", "the role \"Supervisor\uFF0CAdmin\"")] // a full-width comma
    [InlineData("Supervisor\u02CF Admin", "the role \"Supervisor\u02CF Admin\"")] // a modifier letter
    [InlineData("none", "the role \"none\"")]
    public void A_name_is_quoted_in_a_list_unless_it_is_plainly_one_name(string name, string shown) =>
        Assert.Equal(shown, NamedRoles.InAList(name));

    [Fact]
    public void The_fingerprint_follows_the_agencys_own_roles_and_the_names_of_all_of_them()
    {
        string Of(params AgencyRole[] roles) => With(roles).Fingerprint(null, [], false);
        var one = Own(FileKey, "Night sergeant", Permissions.IncidentRead);
        var renamed = Own(FileKey, "Day sergeant", Permissions.IncidentRead);
        var retired = Own(FileKey, "Night sergeant", Permissions.IncidentRead);
        retired.Retire(new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc));
        var officer = AgencyRole.Create(Guid.NewGuid(), AgencyId, RoleNames.Officer);
        officer.Rename("Deputy", null);

        string[] all = [Of(), Of(one), Of(renamed), Of(retired), Of(Own(FileKey, "Night sergeant", Permissions.NameRead)), Of(officer)];
        Assert.Equal(all.Length, all.Distinct().Count());
        Assert.Equal(Of(one), Of(Own(FileKey, "Night sergeant", Permissions.IncidentRead)));
    }

    [Fact]
    public void A_file_with_two_roles_of_one_name_is_refused()
    {
        var file = WithSections(roles:
            [
                new ExportedRole(FileKey, [Permissions.IncidentRead], "Night sergeant"),
                new ExportedRole("custom-abcdef123457", [Permissions.IncidentRead], " night Sergeant "),
            ]);
        Assert.Contains(new AgencyConfigurationDocumentValidator().TestValidate(file).Errors, e => e.ErrorMessage.Contains("the same name"));
        new AgencyConfigurationDocumentValidator().TestValidate(file with { Roles = [file.Roles![0]] }).ShouldNotHaveAnyValidationErrors();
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

    private sealed class User(string role) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => roleName == role;
        public bool IsDemoUser => false;
    }
}
