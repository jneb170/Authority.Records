using FluentValidation;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;

namespace Infrastructure.IntegrationTests.Configurations;

/// <summary>
/// Roadmap 1.26, export and import against the real <c>AppDbContext</c> on SQLite: a configuration exported from one
/// agency and imported into another gives the same effective settings, all or nothing, audited under the target.
/// </summary>
public sealed class AgencyConfigurationTransferFlowTests : IDisposable
{
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyA = Guid.NewGuid();
    private static readonly Guid AgencyB = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<SqliteTestAppDbContext> _options;
    private readonly Tenant _tenant = new();

    public AgencyConfigurationTransferFlowTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<SqliteTestAppDbContext>().UseSqlite(_connection).Options;
        using var context = CreateContext();
        context.Database.EnsureCreated();
    }

    [Fact]
    public async Task Export_from_one_agency_and_import_into_another_gives_the_same_effective_settings()
    {
        _tenant.AgencyId = AgencyA;
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        await SetAsync(ConfigurationKeys.TimeZoneId, "America/Denver");
        await SetAsync(ConfigurationKeys.AdultCriminalAge, "18");
        await SetAsync(ConfigurationKeys.CaseStalledAfterDays, "21");
        await SetAsync(ConfigurationKeys.IncidentFormat, "yyyy-xxxxx");
        var document = await ExportAsync();

        _tenant.AgencyId = AgencyB;
        await SetAsync(ConfigurationKeys.AgencyState, "TX");
        await SetAsync(ConfigurationKeys.TimeZoneId, "America/Chicago");
        await SetAsync(ConfigurationKeys.LockTimeoutSeconds, "600"); // absent from the file: reset
        var preview = await PreviewAsync(document, changeStateAndTimeZone: true);
        Assert.True(preview.CanImport);
        Assert.True(preview.StateOrTimeZoneDiffers);
        Assert.Equal(ImportRowKind.ResetToDefault, preview.Rows.Single(r => r.Key == ConfigurationKeys.LockTimeoutSeconds).Kind);
        Assert.Equal(ImportRowKind.Change, preview.Rows.Single(r => r.Key == ConfigurationKeys.AgencyState).Kind);

        var result = await ImportAsync(document, preview.BaseFingerprint, changeStateAndTimeZone: true);
        Assert.Equal(1, result.Reset);

        var a = await ReadAsync(AgencyA);
        var b = await ReadAsync(AgencyB);
        foreach (var definition in SettingsCatalog.All.Where(d => d.Scope == SettingScope.Agency && !d.IdentifiesAgency && SettingLayerRules.HeldByAgency(d)))
        {
            // The shortcuts are read by the reader of what a person sees (roadmap 3.11, D3).
            if (definition.Purpose == SettingPurpose.Experience)
                Assert.Equal(MySettings.Over(a).Effective(definition.Key), MySettings.Over(b).Effective(definition.Key));
            else
                Assert.Equal(a.Effective(definition.Key), b.Effective(definition.Key));
        }
        Assert.Null(b.StoredValue(ConfigurationKeys.LockTimeoutSeconds));

        // Each change is its own audit entry, filed under the agency imported into.
        await using var read = CreateContext();
        var audit = await read.AuditLogReadModels.IgnoreQueryFilters()
            .Where(x => x.RecordType == "Configuration" && x.AgencyId == AgencyB && x.Message.Contains("By import"))
            .Select(x => new { x.Message, x.UserId })
            .ToListAsync();
        Assert.Contains(audit, x => x.Message.Contains(ConfigurationKeys.CaseStalledAfterDays) && x.Message.Contains("\"21\""));
        Assert.Contains(audit, x => x.Message.Contains(ConfigurationKeys.LockTimeoutSeconds) && x.Message.Contains("reset to the default"));
        Assert.Contains(audit, x => x.Message.Contains(ConfigurationKeys.AgencyState) && x.Message.Contains("changed from \"TX\" to \"OK\""));
        Assert.All(audit, x => Assert.Equal(UserId, x.UserId));

        // Importing the same file again changes nothing.
        var again = await PreviewAsync(document, changeStateAndTimeZone: true);
        Assert.All(again.Rows, r => Assert.Equal(ImportRowKind.Unchanged, r.Kind));
    }

    [Fact]
    public async Task An_export_lists_what_the_agency_has_from_its_region_and_an_import_never_writes_it_nor_past_a_lock()
    {
        // Roadmap 3.11 PR 7 (D17). The test system's region: a limit, a locked shortcut, a default the agency changed, and the
        // region's own setting.
        await RegionAsync(
            (ConfigurationKeys.SessionIdleLockMinutes, "20", true), (ConfigurationKeys.HotkeyNew, "Alt+K", true),
            (ConfigurationKeys.MustCloseAllArrests, "On", false), (ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, "On", false));
        _tenant.AgencyId = AgencyA;
        await SetAsync(ConfigurationKeys.MustCloseAllArrests, "Off");
        await StoreAsync(AgencyA, ConfigurationKeys.SessionIdleLockMinutes, "25"); // from before the region's limit: put aside

        // Through the file, as it is read back.
        var json = System.Text.Json.JsonSerializer.Serialize(await ExportAsync(), Web);
        var document = System.Text.Json.JsonSerializer.Deserialize<AgencyConfigurationDocument>(json, Web)!;
        Assert.Equal([ConfigurationSections.Settings], document.Sections);
        Assert.Contains(new ExportedSetting(ConfigurationKeys.MustCloseAllArrests, "Off"), document.Settings!);
        Assert.Contains(new ExportedSetting(ConfigurationKeys.SessionIdleLockMinutes, "25"), document.Settings!);
        Assert.Equal(
            [
                new(ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, "On", false),
                new(ConfigurationKeys.HotkeyNew, "Alt+K", true),
                new(ConfigurationKeys.SessionIdleLockMinutes, "20", true),
            ],
            document.Inherited!.OrderBy(i => i.Key, StringComparer.Ordinal));

        // Into an agency of the same region: its lock keeps the looser value out, and what both have from it is no row.
        _tenant.AgencyId = AgencyB;
        var regions = await RegionRowsAsync();
        var preview = await PreviewAsync(document, changeStateAndTimeZone: false);
        Assert.Equal(ImportRowKind.Skipped, preview.Rows.Single(r => r.Key == ConfigurationKeys.SessionIdleLockMinutes).Kind);
        Assert.DoesNotContain(preview.Rows, r => r.Key is ConfigurationKeys.HotkeyNew or ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier);
        var result = await ImportAsync(document, preview.BaseFingerprint, changeStateAndTimeZone: false);
        Assert.Equal((1, 0, 0), (result.Added, result.Changed, result.Reset));

        var b = await ReadAsync(AgencyB);
        Assert.Equal("Off", b.Effective(ConfigurationKeys.MustCloseAllArrests));
        Assert.Null(b.StoredValue(ConfigurationKeys.SessionIdleLockMinutes));
        Assert.Equal("20", b.Effective(ConfigurationKeys.SessionIdleLockMinutes));
        Assert.Equal(regions, await RegionRowsAsync());
    }

    /// <summary>Roadmap 3.11 PR 10 (D20): a lock over the roles' and people's own travels with its value, and only for a setting that can have one.</summary>
    [Fact]
    public async Task An_agencys_locks_travel_with_their_values()
    {
        _tenant.AgencyId = AgencyA;
        await SetAsync(ConfigurationKeys.StartingScreen, StartingScreens.Search, locked: true);
        await SetAsync(ConfigurationKeys.HotkeySave, "Alt+J", locked: false);
        await SetAsync(ConfigurationKeys.CaseStalledAfterDays, "21");
        var json = System.Text.Json.JsonSerializer.Serialize(await ExportAsync(), Web);
        Assert.Contains("""{"key":"CaseStalledAfterDays","value":"21"}""", json, StringComparison.Ordinal);
        var document = System.Text.Json.JsonSerializer.Deserialize<AgencyConfigurationDocument>(json, Web)!;
        Assert.Contains(new ExportedSetting(ConfigurationKeys.StartingScreen, StartingScreens.Search, true), document.Settings!);

        _tenant.AgencyId = AgencyB;
        await SetAsync(ConfigurationKeys.HotkeySave, "Alt+J", locked: true);
        var preview = await PreviewAsync(document, changeStateAndTimeZone: false);
        // A lock placed after the preview is a change like any other.
        await SetAsync(ConfigurationKeys.HotkeyModify, "Alt+M", locked: true);
        await Assert.ThrowsAnyAsync<Exception>(() => ImportAsync(document, preview.BaseFingerprint, changeStateAndTimeZone: false));
        preview = await PreviewAsync(document, changeStateAndTimeZone: false);
        await ImportAsync(document, preview.BaseFingerprint, changeStateAndTimeZone: false);

        await using var db = CreateContext();
        var stored = await db.AgencyConfigurations.IgnoreQueryFilters().AsNoTracking().Where(c => c.AgencyId == AgencyB).ToListAsync();
        Assert.Equal(
            [
                (ConfigurationKeys.CaseStalledAfterDays, "21", false, false), (ConfigurationKeys.HotkeyModify, "Alt+M", false, true),
                (ConfigurationKeys.HotkeySave, "Alt+J", false, false), (ConfigurationKeys.StartingScreen, StartingScreens.Search, true, false),
            ],
            stored.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => (c.Key, c.Value, c.Locked, c.IsDeleted)));
        var again = await PreviewAsync(document, changeStateAndTimeZone: false);
        Assert.All(again.Rows, r => Assert.Equal(ImportRowKind.Unchanged, r.Kind));
    }

    [Fact]
    public async Task A_file_from_before_the_regions_values_were_listed_imports_as_it_did_and_an_earlier_version_reads_a_new_one()
    {
        var old = System.Text.Json.JsonSerializer.Deserialize<AgencyConfigurationDocument>(
            """
            { "format": "authority-records.agency-configuration", "version": 1, "exportedAtUtc": "2026-11-27T14:00:00Z",
              "source": { "agencyName": "Old PD", "state": "TX" }, "sections": ["settings"],
              "settings": [ { "key": "AgencyState", "value": "TX" }, { "key": "TimeZoneId", "value": "America/Chicago" }, { "key": "CaseStalledAfterDays", "value": "21" } ] }
            """, Web)!;
        Assert.Null(old.Inherited);
        Assert.True(new AgencyConfigurationDocumentValidator().Validate(old).IsValid);

        await RegionAsync((ConfigurationKeys.SessionIdleLockMinutes, "20", true));
        _tenant.AgencyId = AgencyB;
        var preview = await PreviewAsync(old, changeStateAndTimeZone: false);
        Assert.DoesNotContain(preview.Rows, r => r.Key == ConfigurationKeys.SessionIdleLockMinutes);
        Assert.Equal(1, (await ImportAsync(old, preview.BaseFingerprint, changeStateAndTimeZone: false)).Added);

        // What an earlier version checks: the same version, and no section it does not know.
        var now = await ExportAsync();
        Assert.Equal(1, now.Version);
        // "chargeSearch" came with post-MVP item 11: a version from before it refuses a file that lists it, so such a file is
        // imported there with the section taken off the list.
        Assert.All(now.Sections, s => Assert.Contains(s, new[] { "settings", "picklists", "roles", "chargeSearch" }));
        Assert.NotEmpty(now.Inherited!);
    }

    [Fact]
    public async Task A_lock_the_region_places_after_the_preview_refuses_the_import_until_it_is_previewed_again()
    {
        _tenant.AgencyId = AgencyA;
        await SetAsync(ConfigurationKeys.SessionIdleLockMinutes, "25", new AdminUser());
        var document = await ExportAsync();
        _tenant.AgencyId = AgencyB;
        var preview = await PreviewAsync(document, changeStateAndTimeZone: false);
        Assert.Equal(ImportRowKind.Add, preview.Rows.Single(r => r.Key == ConfigurationKeys.SessionIdleLockMinutes).Kind);

        await RegionAsync((ConfigurationKeys.SessionIdleLockMinutes, "20", true));
        var refused = await Assert.ThrowsAsync<DomainException>(() => ImportAsync(document, preview.BaseFingerprint, changeStateAndTimeZone: false));
        Assert.Equal(ImportAgencyConfigurationCommand.ConfigurationChangedCode, refused.Code);
        Assert.Null((await ReadAsync(AgencyB)).StoredValue(ConfigurationKeys.SessionIdleLockMinutes));

        var again = await PreviewAsync(document, changeStateAndTimeZone: false);
        Assert.Equal(ImportRowKind.Skipped, again.Rows.Single(r => r.Key == ConfigurationKeys.SessionIdleLockMinutes).Kind);
        await ImportAsync(document, again.BaseFingerprint, changeStateAndTimeZone: false);
        Assert.Null((await ReadAsync(AgencyB)).StoredValue(ConfigurationKeys.SessionIdleLockMinutes));
    }

    private static readonly System.Text.Json.JsonSerializerOptions Web = new(System.Text.Json.JsonSerializerDefaults.Web);

    private async Task RegionAsync(params (string Key, string Value, bool Locked)[] values)
    {
        await using var db = CreateContext();
        db.JurisdictionSettings.AddRange(values.Select(v => new JurisdictionSetting(JurisdictionId, v.Key, v.Value, v.Locked)));
        await db.SaveChangesAsync();
    }

    private async Task<List<(string, string, bool)>> RegionRowsAsync()
    {
        await using var db = CreateContext();
        return (await db.JurisdictionSettings.AsNoTracking().OrderBy(s => s.Key).ToListAsync()).Select(s => (s.Key, s.Value, s.Locked)).ToList();
    }

    [Fact]
    public async Task Without_the_flag_the_agency_keeps_its_state_and_time_zone_and_values_meet_its_floors()
    {
        _tenant.AgencyId = AgencyA;
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        await SetAsync(ConfigurationKeys.TimeZoneId, "America/Denver");
        await SetAsync(ConfigurationKeys.CaseStalledAfterDays, "21");
        var document = await ExportAsync();

        _tenant.AgencyId = AgencyB;
        await SetAsync(ConfigurationKeys.AgencyState, "TX");
        await SetAsync(ConfigurationKeys.TimeZoneId, "America/Chicago");
        var preview = await PreviewAsync(document, changeStateAndTimeZone: false);
        Assert.Equal(ImportRowKind.Skipped, preview.Rows.Single(r => r.Key == ConfigurationKeys.AgencyState).Kind);
        Assert.Equal(ImportRowKind.Skipped, preview.Rows.Single(r => r.Key == ConfigurationKeys.TimeZoneId).Kind);

        await ImportAsync(document, preview.BaseFingerprint, changeStateAndTimeZone: false);
        var b = await ReadAsync(AgencyB);
        Assert.Equal("TX", b.State.Code);
        Assert.Equal("America/Chicago", b.Effective(ConfigurationKeys.TimeZoneId));
        Assert.Equal("21", b.Effective(ConfigurationKeys.CaseStalledAfterDays));
    }

    [Fact]
    public async Task A_setting_that_needs_a_stricter_permission_is_neither_imported_nor_reset_by_an_administrator_without_it()
    {
        // The court order register's two-person rule (roadmap 1.20, D32) is changed only with court-order.confirm as
        // well as admin.config, and an import is one more way to change a setting.
        const string key = ConfigurationKeys.CourtOrderConfirmation;
        _tenant.AgencyId = AgencyB;
        var withoutIt = await ExportAsync();
        _tenant.AgencyId = AgencyA;
        await SetAsync(key, CourtOrders.SameUserMayConfirm, new AdminAndRecordsUser());
        var switchedOff = await ExportAsync();
        Assert.Contains(switchedOff.Settings!, s => s.Key == key && s.Value == CourtOrders.SameUserMayConfirm);

        // A file that switches the rule off does not switch it off for an administrator who may not confirm.
        _tenant.AgencyId = AgencyB;
        var preview = await PreviewAsync(switchedOff, changeStateAndTimeZone: false);
        var row = preview.Rows.Single(r => r.Key == key);
        Assert.Equal(ImportRowKind.Skipped, row.Kind);
        Assert.Contains(Permissions.CourtOrderConfirm, row.Reason);
        await ImportAsync(switchedOff, preview.BaseFingerprint, changeStateAndTimeZone: false);
        Assert.Equal(CourtOrders.AnotherUser, (await ReadAsync(AgencyB)).Effective(key));

        // Nor does a file without the setting reset a value the agency stored.
        await SetAsync(key, CourtOrders.SameUserMayConfirm, new AdminAndRecordsUser());
        preview = await PreviewAsync(withoutIt, changeStateAndTimeZone: false);
        Assert.Equal(ImportRowKind.Skipped, preview.Rows.Single(r => r.Key == key).Kind);
        await ImportAsync(withoutIt, preview.BaseFingerprint, changeStateAndTimeZone: false);
        Assert.Equal(CourtOrders.SameUserMayConfirm, (await ReadAsync(AgencyB)).Effective(key));

        // Someone who holds both permissions imports it either way: the same file resets the stored value, and the
        // other file sets it again.
        var both = new AdminAndRecordsUser();
        preview = await PreviewAsync(withoutIt, changeStateAndTimeZone: false, both);
        Assert.Equal(ImportRowKind.ResetToDefault, preview.Rows.Single(r => r.Key == key).Kind);
        await ImportAsync(withoutIt, preview.BaseFingerprint, changeStateAndTimeZone: false, user: both);
        Assert.Equal(CourtOrders.AnotherUser, (await ReadAsync(AgencyB)).Effective(key));

        preview = await PreviewAsync(switchedOff, changeStateAndTimeZone: false, both);
        Assert.NotEqual(ImportRowKind.Skipped, preview.Rows.Single(r => r.Key == key).Kind);
        await ImportAsync(switchedOff, preview.BaseFingerprint, changeStateAndTimeZone: false, user: both);
        Assert.Equal(CourtOrders.SameUserMayConfirm, (await ReadAsync(AgencyB)).Effective(key));
    }

    [Fact]
    public async Task A_value_under_the_target_states_floor_refuses_the_whole_import()
    {
        // Oklahoma has no adult-age floor of its own; Texas law sets 17 (Penal Code 8.07).
        _tenant.AgencyId = AgencyA;
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        await SetAsync(ConfigurationKeys.AdultCriminalAge, "16");
        await SetAsync(ConfigurationKeys.CaseStalledAfterDays, "21");
        var document = await ExportAsync();

        _tenant.AgencyId = AgencyB;
        await SetAsync(ConfigurationKeys.AgencyState, "TX");
        var preview = await PreviewAsync(document, changeStateAndTimeZone: false);
        Assert.False(preview.CanImport);
        Assert.Equal(ImportRowKind.Refused, preview.Rows.Single(r => r.Key == ConfigurationKeys.AdultCriminalAge).Kind);

        var refused = await Assert.ThrowsAsync<ValidationException>(() => ImportAsync(document, preview.BaseFingerprint, false));
        Assert.Contains(refused.Errors, e => e.PropertyName == ConfigurationKeys.AdultCriminalAge);
        // All or nothing: the valid row was not applied either.
        Assert.Null((await ReadAsync(AgencyB)).StoredValue(ConfigurationKeys.CaseStalledAfterDays));
    }

    [Fact]
    public async Task An_import_after_the_agency_changed_is_refused_until_previewed_again()
    {
        _tenant.AgencyId = AgencyA;
        await SetAsync(ConfigurationKeys.CaseStalledAfterDays, "21");
        var document = await ExportAsync();

        _tenant.AgencyId = AgencyB;
        var preview = await PreviewAsync(document, false);
        await SetAsync(ConfigurationKeys.CaseStalledAfterDays, "9");

        var changed = await Assert.ThrowsAsync<DomainException>(() => ImportAsync(document, preview.BaseFingerprint, false));
        Assert.Equal(ImportAgencyConfigurationCommand.ConfigurationChangedCode, changed.Code);
        Assert.Equal("9", (await ReadAsync(AgencyB)).StoredValue(ConfigurationKeys.CaseStalledAfterDays));
    }

    [Fact]
    public async Task Moving_to_the_files_state_resets_a_value_under_its_floor()
    {
        // A Texas starter file, imported by an Oklahoma agency whose adult age (16) Texas law does not allow.
        _tenant.AgencyId = AgencyA;
        await SetAsync(ConfigurationKeys.AgencyState, "TX");
        var document = await ExportAsync();

        _tenant.AgencyId = AgencyB;
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        await SetAsync(ConfigurationKeys.AdultCriminalAge, "16");
        var preview = await PreviewAsync(document, changeStateAndTimeZone: true);
        Assert.Equal(ImportRowKind.ResetToDefault, preview.Rows.Single(r => r.Key == ConfigurationKeys.AdultCriminalAge).Kind);
        await ImportAsync(document, preview.BaseFingerprint, changeStateAndTimeZone: true);

        var b = await ReadAsync(AgencyB);
        Assert.Equal("TX", b.State.Code);
        Assert.Equal("17", b.Effective(ConfigurationKeys.AdultCriminalAge));
    }

    [Fact]
    public async Task An_import_with_another_choice_of_state_than_its_preview_is_refused()
    {
        _tenant.AgencyId = AgencyA;
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        var document = await ExportAsync();

        _tenant.AgencyId = AgencyB;
        var preview = await PreviewAsync(document, changeStateAndTimeZone: false);
        var changed = await Assert.ThrowsAsync<DomainException>(() => ImportAsync(document, preview.BaseFingerprint, changeStateAndTimeZone: true));
        Assert.Equal(ImportAgencyConfigurationCommand.ConfigurationChangedCode, changed.Code);
        Assert.Equal("TX", (await ReadAsync(AgencyB)).State.Code);
    }

    [Fact]
    public async Task A_setting_reset_earlier_is_restored_rather_than_added_twice()
    {
        _tenant.AgencyId = AgencyB;
        await SetAsync(ConfigurationKeys.CaseStalledAfterDays, "14");
        var empty = await ExportAsync();
        var reset = await PreviewAsync(empty with { Settings = empty.Settings!.Where(s => s.Key != ConfigurationKeys.CaseStalledAfterDays).ToList() }, false);
        await ImportAsync(empty with { Settings = empty.Settings!.Where(s => s.Key != ConfigurationKeys.CaseStalledAfterDays).ToList() }, reset.BaseFingerprint, false);

        var withValue = empty with { Settings = [.. empty.Settings!.Where(s => s.Key != ConfigurationKeys.CaseStalledAfterDays), new ExportedSetting(ConfigurationKeys.CaseStalledAfterDays, "30")] };
        var add = await PreviewAsync(withValue, false);
        Assert.Equal(ImportRowKind.Add, add.Rows.Single(r => r.Key == ConfigurationKeys.CaseStalledAfterDays).Kind);
        await ImportAsync(withValue, add.BaseFingerprint, false);

        await using var read = CreateContext();
        var rows = await read.AgencyConfigurations.IgnoreQueryFilters()
            .Where(c => c.AgencyId == AgencyB && c.Key == ConfigurationKeys.CaseStalledAfterDays)
            .ToListAsync();
        var row = Assert.Single(rows);
        Assert.False(row.IsDeleted);
        Assert.Equal("30", row.Value);
        Assert.Contains(await read.AuditLogReadModels.IgnoreQueryFilters().Select(a => a.Message).ToListAsync(),
            m => m == $"Configuration {ConfigurationKeys.CaseStalledAfterDays} set to \"30\" (was the default). By import of a configuration file.");
    }

    [Fact]
    public async Task The_settings_that_identify_an_agency_are_neither_exported_nor_imported()
    {
        _tenant.AgencyId = AgencyA;
        await SetAsync(ConfigurationKeys.AgencyOri, "TX1111111");
        await SetAsync(ConfigurationKeys.PrintHeaderText, "Agency A Police");
        var document = await ExportAsync();
        Assert.DoesNotContain(document.Settings!, s => s.Key is ConfigurationKeys.AgencyOri or ConfigurationKeys.PrintHeaderText);

        // A hand-made file that names another ORI changes nothing, and leaving it out resets nothing.
        _tenant.AgencyId = AgencyB;
        await SetAsync(ConfigurationKeys.AgencyOri, "TX2222222");
        var withOri = document with { Settings = [.. document.Settings!, new ExportedSetting(ConfigurationKeys.AgencyOri, "TX1111111")] };
        var preview = await PreviewAsync(withOri, false);
        Assert.Equal(ImportRowKind.Skipped, preview.Rows.Single(r => r.Key == ConfigurationKeys.AgencyOri).Kind);
        await ImportAsync(withOri, preview.BaseFingerprint, false);
        Assert.Equal("TX2222222", (await ReadAsync(AgencyB)).StoredValue(ConfigurationKeys.AgencyOri));

        var without = await PreviewAsync(document, false);
        Assert.DoesNotContain(without.Rows, r => r.Key == ConfigurationKeys.AgencyOri);
    }

    [Fact]
    public async Task The_audit_settings_are_neither_exported_nor_imported_nor_reset_by_an_import()
    {
        // Roadmap 1.4 PR 5c (D20): an audit manager changes them with the audit settings command only.
        _tenant.AgencyId = AgencyA;
        await StoreAsync(AgencyA, ConfigurationKeys.AuditAccessRetentionDays, "3650");
        var document = await ExportAsync();
        Assert.DoesNotContain(document.Settings!, s => SettingsCatalog.Find(s.Key)?.Scope == SettingScope.Audit);

        _tenant.AgencyId = AgencyB;
        await StoreAsync(AgencyB, ConfigurationKeys.AuditPurgeSuspended, "true");
        var edited = document with { Settings = [.. document.Settings!, new ExportedSetting(ConfigurationKeys.AuditAccessRetentionDays, "365")] };
        var preview = await PreviewAsync(edited, false);
        Assert.Equal(ImportRowKind.Skipped, preview.Rows.Single(r => r.Key == ConfigurationKeys.AuditAccessRetentionDays).Kind);
        Assert.DoesNotContain(preview.Rows, r => r.Key == ConfigurationKeys.AuditPurgeSuspended);
        await ImportAsync(edited, preview.BaseFingerprint, false);

        var settings = await ReadAsync(AgencyB);
        Assert.Null(settings.StoredValue(ConfigurationKeys.AuditAccessRetentionDays));
        Assert.Equal("true", settings.StoredValue(ConfigurationKeys.AuditPurgeSuspended));
        // And the agency settings command refuses them, whoever asks.
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => SetAsync(ConfigurationKeys.AuditPurgeSuspended, "false"));
    }

    // ---- Letter wording (roadmap 3.4) ----

    private async Task WordingAsync(Guid agencyId, string kind, string? opening, string? closing, bool reviewed = false)
    {
        await using var db = CreateContext();
        var row = await db.ReleaseLetterWordings.FirstOrDefaultAsync(w => w.AgencyId == agencyId && w.Kind == kind);
        if (row is null)
        {
            row = ReleaseLetterWording.For(JurisdictionId, agencyId, kind, UserId, DateTime.UtcNow);
            db.ReleaseLetterWordings.Add(row);
        }
        row.SetText(opening, closing, UserId, DateTime.UtcNow);
        if (reviewed)
        {
            var (opens, closes) = ReleaseLetterWording.Effective(row, kind, StateProfile.Texas);
            row.MarkReviewed(StateProfile.Texas, ReleaseLetters.WordingFingerprint(kind, StateProfile.Texas, opens, closes), UserId, DateTime.UtcNow);
        }
        await db.SaveChangesAsync();
    }

    private async Task<List<(string Kind, string? Opening, string? Closing, bool Reviewed)>> WordingsAsync(Guid agencyId)
    {
        await using var db = CreateContext();
        return [.. (await db.ReleaseLetterWordings.Where(w => w.AgencyId == agencyId).ToListAsync())
            .OrderBy(w => w.Kind, StringComparer.Ordinal)
            .Select(w => (w.Kind, w.Opening, w.Closing, w.IsReviewed(StateProfile.Texas)))];
    }

    [Fact]
    public async Task The_wording_of_letters_travels_without_the_attorneys_review_and_only_from_an_agency_that_wrote_some()
    {
        // An agency on the supplied wording exports no letters section, so its file leaves another agency's wording alone.
        _tenant.AgencyId = AgencyB;
        await WordingAsync(AgencyB, ReleaseLetters.MoreTime, "B's own opening.", null, reviewed: true);
        await WordingAsync(AgencyB, ReleaseLetters.NoRecords, null, "B's own closing.", reviewed: true);
        _tenant.AgencyId = AgencyA;
        var plain = await ExportAsync();
        Assert.DoesNotContain(ConfigurationSections.Letters, plain.Sections);
        Assert.Null(plain.Letters);
        _tenant.AgencyId = AgencyB;
        Assert.DoesNotContain((await PreviewAsync(plain, false)).Rows, r => r.Section == ConfigurationSections.Letters);

        // Agency A writes its own: the file carries the text, never the review.
        _tenant.AgencyId = AgencyA;
        await WordingAsync(AgencyA, ReleaseLetters.MoreTime, "A's opening.", "A's closing.", reviewed: true);
        await WordingAsync(AgencyA, ReleaseLetters.Clarification, "A asks.", null);
        var json = System.Text.Json.JsonSerializer.Serialize(await ExportAsync(), Web);
        Assert.DoesNotContain("review", json, StringComparison.OrdinalIgnoreCase);
        var document = System.Text.Json.JsonSerializer.Deserialize<AgencyConfigurationDocument>(json, Web)!;
        Assert.True(new AgencyConfigurationDocumentValidator().Validate(document).IsValid);
        Assert.Contains(ConfigurationSections.Letters, document.Sections);
        Assert.Equal(
            [new ExportedLetterWording(ReleaseLetters.Clarification, "A asks.", null), new ExportedLetterWording(ReleaseLetters.MoreTime, "A's opening.", "A's closing.")],
            document.Letters!.OrderBy(l => l.Kind, StringComparer.Ordinal));

        // Into B: one letter changes, one is new, and B's own text for a letter the file leaves out goes back to the supplied one.
        _tenant.AgencyId = AgencyB;
        var preview = await PreviewAsync(document, false);
        var rows = preview.Rows.Where(r => r.Section == ConfigurationSections.Letters).ToDictionary(r => r.Key, r => r.Kind);
        Assert.Equal(ImportRowKind.Change, rows[ReleaseLetters.MoreTime]);
        Assert.Equal(ImportRowKind.Add, rows[ReleaseLetters.Clarification]);
        Assert.Equal(ImportRowKind.ResetToDefault, rows[ReleaseLetters.NoRecords]);

        // A file whose letters section is not listed writes none of it.
        var settingsOnly = document with { Sections = [ConfigurationSections.Settings] };
        await ImportAsync(settingsOnly, (await PreviewAsync(settingsOnly, false)).BaseFingerprint, false);
        Assert.Contains((ReleaseLetters.MoreTime, "B's own opening.", null, true), await WordingsAsync(AgencyB));

        preview = await PreviewAsync(document, false);
        await ImportAsync(document, preview.BaseFingerprint, false);
        Assert.Equal(
            [
                (ReleaseLetters.Clarification, "A asks.", null, false),
                (ReleaseLetters.MoreTime, "A's opening.", "A's closing.", false),
                (ReleaseLetters.NoRecords, null, null, false),
            ],
            await WordingsAsync(AgencyB));
        // The same file again changes nothing.
        Assert.All((await PreviewAsync(document, false)).Rows.Where(r => r.Section == ConfigurationSections.Letters),
            r => Assert.Equal(ImportRowKind.Unchanged, r.Kind));
        // A's review is A's: the import left it.
        _tenant.AgencyId = AgencyA;
        Assert.Contains((ReleaseLetters.MoreTime, "A's opening.", "A's closing.", true), await WordingsAsync(AgencyA));
    }

    [Fact]
    public async Task A_letter_the_target_state_does_not_write_or_this_version_does_not_know_is_skipped_and_too_long_a_text_refused()
    {
        _tenant.AgencyId = AgencyA;
        await WordingAsync(AgencyA, ReleaseLetters.RulingNotice, "A's opening.", null);
        var document = await ExportAsync() with
        {
            Letters =
            [
                new ExportedLetterWording(ReleaseLetters.RulingNotice, "A's opening.", null),
                new ExportedLetterWording("FeeEstimate", "From a later version.", null),
                new ExportedLetterWording(ReleaseLetters.NoRecords, new string('x', ReleaseLetters.WordingMaxLength + 1), null),
            ],
        };

        _tenant.AgencyId = AgencyB;
        await StoreAsync(AgencyB, ConfigurationKeys.AgencyState, "OK");
        var rows = (await PreviewAsync(document, false)).Rows.Where(r => r.Section == ConfigurationSections.Letters).ToDictionary(r => r.Key, r => r.Kind);
        Assert.Equal(ImportRowKind.Skipped, rows[ReleaseLetters.RulingNotice]);
        Assert.Equal(ImportRowKind.Skipped, rows["FeeEstimate"]);
        Assert.Equal(ImportRowKind.Refused, rows[ReleaseLetters.NoRecords]);
    }

    private async Task StoreAsync(Guid agencyId, string key, string value)
    {
        await using var db = CreateContext();
        db.AgencyConfigurations.Add(new Modules.Records.Domain.Entities.AgencyConfiguration(JurisdictionId, agencyId, key, value));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task An_export_leaves_out_the_retired_organization_lists()
    {
        // Roadmap 1.13 PR 2 (D4): their items stay in the table, switched off, but a new file never carries them, so no import
        // can offer them back (an older file's are skipped).
        _tenant.AgencyId = AgencyA;
        await using (var db = CreateContext())
        {
            db.PicklistItems.Add(new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.ArrestType, "ONVIEW", "On view", 1));
            db.PicklistItems.Add(new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.Retired.OrganizationType, "Gang", "Gang", 1));
            var off = new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.Retired.OrganizationInvolvementRole, "Owner", "Owner", 1);
            off.Deactivate();
            db.PicklistItems.Add(off);
            db.PicklistSettings.Add(new PicklistSetting(JurisdictionId, AgencyA, PicklistTypes.Retired.OrganizationType, true));
            await db.SaveChangesAsync();
        }

        var document = await ExportAsync(new AdminUser());

        Assert.Contains(document.Picklists!, p => p.Type == PicklistTypes.ArrestType);
        Assert.All(PicklistTypes.Retired.SwitchedOff, type => Assert.DoesNotContain(document.Picklists!, p => p.Type == type));
    }

    [Fact]
    public async Task Picklists_and_roles_travel_and_absent_items_are_switched_off_not_deleted()
    {
        _tenant.AgencyId = AgencyA;
        await using (var db = CreateContext())
        {
            db.PicklistItems.Add(new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.ArrestType, "ONVIEW", "On view", 1));
            db.PicklistItems.Add(new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.ArrestType, "WARRANT", "Warrant", 2));
            db.PicklistSettings.Add(new PicklistSetting(JurisdictionId, AgencyA, PicklistTypes.ArrestType, true));
            db.PicklistItems.Add(new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.Sex, "M", "Male", 1));
            var officer = AgencyRole.Create(JurisdictionId, AgencyA, RoleNames.Officer);
            officer.SetPermissions(RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.IncidentDelete && p != Permissions.CitationWrite).ToList(),
                RolePermissions.For(RoleNames.Officer));
            db.AgencyRoles.Add(officer);
            await db.SaveChangesAsync();
        }
        var document = await ExportAsync(new AdminUser());
        Assert.Contains(ConfigurationSections.Picklists, document.Sections);
        Assert.Contains(ConfigurationSections.Roles, document.Sections);
        // An official code table is named, not copied.
        var sex = Assert.Single(document.Picklists!, p => p.Type == PicklistTypes.Sex);
        Assert.True(sex.Official);
        Assert.Empty(sex.Items!);

        _tenant.AgencyId = AgencyB;
        await using (var db = CreateContext())
        {
            db.PicklistItems.Add(new PicklistItem(JurisdictionId, AgencyB, PicklistTypes.ArrestType, "onview", "On-view", 9));
            db.PicklistItems.Add(new PicklistItem(JurisdictionId, AgencyB, PicklistTypes.ArrestType, "OLD", "Old type", 3));
            await db.SaveChangesAsync();
        }
        var preview = await PreviewAsync(document, false);
        Assert.True(preview.CanImport);
        Assert.Equal(ImportRowKind.Deactivate, preview.Rows.Single(r => r.Key == "ArrestType: OLD").Kind);
        var result = await ImportAsync(document, preview.BaseFingerprint, false, document.Sections);
        Assert.Equal(1, result.Deactivated);
        // The roles changed, so the agency's cached role permissions are dropped.
        lock (DefaultRoles.Invalidated) Assert.Contains(AgencyB, DefaultRoles.Invalidated);

        await using var read = CreateContext();
        var items = await read.PicklistItems.Where(i => i.AgencyId == AgencyB && i.PicklistType == PicklistTypes.ArrestType).ToListAsync();
        Assert.Equal(3, items.Count); // nothing deleted
        var onView = Assert.Single(items, i => i.Value == "onview"); // matched without case, value kept
        Assert.Equal(("On view", 1, true), (onView.Label, onView.SortOrder, onView.IsActive));
        Assert.True(items.Single(i => i.Value == "WARRANT").IsActive);
        Assert.False(items.Single(i => i.Value == "OLD").IsActive);
        Assert.True((await read.PicklistSettings.SingleAsync(s => s.AgencyId == AgencyB && s.PicklistType == PicklistTypes.ArrestType)).IsRequired);

        var role = await read.AgencyRoles.SingleAsync(r => r.AgencyId == AgencyB && r.RoleName == RoleNames.Officer);
        Assert.DoesNotContain(Permissions.CitationWrite, role.EffectivePermissions(RolePermissions.For(RoleNames.Officer)));
        Assert.Contains(await read.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.AgencyId == AgencyB && a.RecordType == "Role").Select(a => a.Message).ToListAsync(),
            m => m.Contains(RoleNames.Officer));
        // Picklist changes say which item and what changed.
        var picklistAudit = await read.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.AgencyId == AgencyB && a.RecordType == "Picklist").Select(a => a.Message).ToListAsync();
        Assert.Contains(picklistAudit, m => m == "Picklist ArrestType: item \"OLD\" (\"Old type\") switched off.");
        Assert.Contains(picklistAudit, m => m == "Picklist ArrestType: item \"onview\" relabelled from \"On-view\" to \"On view\".");
        Assert.Contains(picklistAudit, m => m.StartsWith("Picklist ArrestType: a value is now required"));

        // Importing the same file again changes nothing.
        var again = await PreviewAsync(document, false);
        Assert.All(again.Rows.Where(r => r.Section != ConfigurationSections.Settings && r.Key != PicklistTypes.Sex),
            r => Assert.Equal(ImportRowKind.Unchanged, r.Kind));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_an_import_takes_from_a_role_is_not_offered_back_as_gained_by_its_default(bool editedBefore)
    {
        // Roadmap 1.3R, R9: agency B never changed Officer, or changed it before its default gained anything and was given what
        // it gained since by a change no editor saw the defaults for, so the role holds it.
        var gained = RolePermissions.For(RoleNames.Officer)
            .Except(RolePermissions.AsOfRoleEditor(RoleNames.Officer).Select(AgencyRole.PermissionOf)).ToList();
        Assert.Contains(Permissions.FieldContactRead, gained);
        _tenant.AgencyId = AgencyA;
        var file = await ExportAsync(new AdminUser()) with
        {
            Roles = [new ExportedRole(RoleNames.Officer, [.. RolePermissions.For(RoleNames.Officer).Except(gained)])],
        };
        _tenant.AgencyId = AgencyB;
        if (editedBefore)
            await StoreEditedRoleAsync(RoleNames.Officer, without: Permissions.CitationWrite);

        await ImportAsync(file, (await PreviewAsync(file, false)).BaseFingerprint, false);

        await using var read = CreateContext();
        var officer = await read.AgencyRoles.SingleAsync(r => r.AgencyId == AgencyB && r.RoleName == RoleNames.Officer);
        Assert.DoesNotContain(Permissions.FieldContactRead, Modules.Records.Application.Roles.RoleGrants.Held(officer).Keys);
        Assert.Empty(Modules.Records.Application.Roles.PendingDefaults.Of(RoleNames.Officer, officer));
    }

    /// <summary>A role of agency B with a row of its own: its default now less <paramref name="without"/>, last saved against no default.</summary>
    private async Task StoreEditedRoleAsync(string role, string without)
    {
        await using var db = CreateContext();
        var row = AgencyRole.Create(JurisdictionId, AgencyB, role);
        var defaults = Modules.Records.Application.Roles.RoleGrants.StoredDefaults(role);
        row.SetPermissions([.. defaults.Where(g => AgencyRole.PermissionOf(g) != without)], defaults);
        Assert.Null(row.DefaultsSeen);
        db.AgencyRoles.Add(row);
        await db.SaveChangesAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_import_that_changes_a_role_the_importer_holds_says_so_on_its_row(bool editedBefore)
    {
        // Roadmap 1.3R, R24, as a save on the Roles screen does.
        _tenant.AgencyId = AgencyA;
        var own = await ExportAsync(new AdminUser()) with
        {
            Roles = [new ExportedRole(RoleNames.Admin, [.. RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.NameMerge)])],
        };
        _tenant.AgencyId = AgencyB;
        if (editedBefore)
            await StoreEditedRoleAsync(RoleNames.Admin, without: Permissions.NameWrite);

        await ImportAsync(own, (await PreviewAsync(own, false)).BaseFingerprint, false);

        await using var read = CreateContext();
        Assert.Contains(await read.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.AgencyId == AgencyB && a.RecordType == "Role").Select(a => a.Message).ToListAsync(),
            m => m.StartsWith("Role Admin changed (changes the editor's own access)") && m.Contains("removed name.merge"));
    }

    [Fact]
    public async Task An_import_does_not_switch_on_what_a_role_keeps_and_the_importer_does_not_hold()
    {
        // Agency B's role keeps evidence.custody without evidence.read, which grants nothing (1.3, D34); the file adds the read.
        _tenant.AgencyId = AgencyA;
        var file = await ExportAsync(new AdminUser()) with
        {
            Roles = [new ExportedRole(RoleNames.EvidenceTechnician, [.. RolePermissions.For(RoleNames.EvidenceTechnician)])],
        };
        _tenant.AgencyId = AgencyB;
        await StoreEditedRoleAsync(RoleNames.EvidenceTechnician, without: Permissions.EvidenceRead);

        var row = (await PreviewAsync(file, false)).Rows.Single(r => r.Section == ConfigurationSections.Roles && r.Key == RoleNames.EvidenceTechnician);

        Assert.Equal(ImportRowKind.Refused, row.Kind);
        Assert.Contains("evidence.custody", row.Reason);
    }

    [Fact]
    public async Task A_grant_travels_with_its_scope_and_an_import_gives_no_scope_the_importer_cannot()
    {
        // Roadmap 1.3, PR 5: a role's grant is a permission and its scope, written permission@scope in the file (D24).
        _tenant.AgencyId = AgencyA;
        await using (var db = CreateContext())
        {
            var officer = AgencyRole.Create(JurisdictionId, AgencyA, RoleNames.Officer);
            officer.SetPermissions(RolePermissions.For(RoleNames.Officer)
                    .Select(p => p == Permissions.IncidentRead ? "incident.read@unit" : p).ToList(),
                RolePermissions.For(RoleNames.Officer));
            db.AgencyRoles.Add(officer);
            await db.SaveChangesAsync();
        }
        var document = await ExportAsync(new AdminUser());
        var exported = Assert.Single(document.Roles!, r => r.Role == RoleNames.Officer);
        Assert.Contains("incident.read@unit", exported.Permissions!);
        Assert.DoesNotContain(Permissions.IncidentRead, exported.Permissions!);

        _tenant.AgencyId = AgencyB;
        var preview = await PreviewAsync(document, false);
        var row = preview.Rows.Single(r => r.Section == ConfigurationSections.Roles && r.Key == RoleNames.Officer);
        Assert.Equal(ImportRowKind.Change, row.Kind);
        Assert.Contains("incident.read@unit", row.IncomingValue);
        await ImportAsync(document, preview.BaseFingerprint, false);
        await using (var read = CreateContext())
        {
            var stored = await read.AgencyRoles.SingleAsync(r => r.AgencyId == AgencyB && r.RoleName == RoleNames.Officer);
            Assert.Contains("incident.read@unit", stored.EffectiveGrants(RolePermissions.For(RoleNames.Officer)));
            // The importer holds Admin, not Officer: nothing of their own changed (1.3R, R24).
            Assert.DoesNotContain(await read.AuditLogReadModels.IgnoreQueryFilters()
                .Where(a => a.AgencyId == AgencyB && a.RecordType == "Role").Select(a => a.Message).ToListAsync(),
                m => m.Contains("own access"));
        }

        // A scope a permission does not take, or one that cannot be read, is refused by name.
        // (records.read is held agency-wide only since PR 5's third part, which gave the commands on records their scopes.)
        foreach (var grant in new[] { "records.read@unit", "incident.read@nearby" })
        {
            var bad = document with
            {
                Roles = [new ExportedRole(RoleNames.Officer, [.. RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.RecordsRead && p != Permissions.IncidentRead), grant])],
            };
            var refused = (await PreviewAsync(bad, false)).Rows.Single(r => r.Section == ConfigurationSections.Roles && r.Key == RoleNames.Officer);
            Assert.Equal(ImportRowKind.Refused, refused.Kind);
            Assert.Contains(grant[..grant.IndexOf('@')], refused.Reason);
        }

        // Widening the stored unit scope back to agency is a grant; an importer who reads incidents at unit scope cannot make it.
        var widen = document with
        {
            Roles = [new ExportedRole(RoleNames.Officer, [.. RolePermissions.For(RoleNames.Officer)])],
        };
        var narrowImporter = new ScopedAdmin(new Dictionary<string, PermissionScope> { [Permissions.IncidentRead] = PermissionScope.Unit });
        var widened = (await PreviewAsync(widen, false, narrowImporter)).Rows.Single(r => r.Section == ConfigurationSections.Roles && r.Key == RoleNames.Officer);
        Assert.Equal(ImportRowKind.Refused, widened.Kind);
        Assert.Contains("incident.read at agency scope (you hold it at unit)", widened.Reason);
        Assert.NotEqual(ImportRowKind.Refused, (await PreviewAsync(widen, false)).Rows.Single(r => r.Section == ConfigurationSections.Roles && r.Key == RoleNames.Officer).Kind);
    }

    [Fact]
    public async Task A_role_import_is_held_to_the_separation_rules_all_its_roles_together_and_a_retired_permission_is_left_out()
    {
        // Roadmap 1.3 PR 7c: the import's roles are checked together, before anything is saved, so a refusal keeps every role
        // as it was. Classic A3b: a file from before demo.test-data was retired imports without it.
        _tenant.AgencyId = AgencyB;
        var document = await ExportAsync(new AdminUser());
        var withApproval = document with
        {
            Roles =
            [
                new ExportedRole(RoleNames.Officer, [.. RolePermissions.For(RoleNames.Officer), Permissions.IncidentApprove, "demo.test-data"]),
                new ExportedRole(RoleNames.Records, [.. RolePermissions.For(RoleNames.Records).Where(p => p != Permissions.NameMerge)]),
            ],
        };
        var preview = await PreviewAsync(withApproval, false);
        var officerRow = preview.Rows.Single(r => r.Section == ConfigurationSections.Roles && r.Key == RoleNames.Officer);
        Assert.Equal(ImportRowKind.Change, officerRow.Kind);
        Assert.DoesNotContain("demo.test-data", officerRow.IncomingValue);

        // The preview runs the same check: under a rule that refuses, each role row the file changes is shown refused, in the
        // rule's words, and the file cannot be imported.
        var refusedPreview = await PreviewAsync(withApproval, false, separation: new RefusingSeparation());
        Assert.False(refusedPreview.CanImport);
        Assert.All(refusedPreview.Rows.Where(r => r.Section == ConfigurationSections.Roles && r.Key is RoleNames.Officer or RoleNames.Records),
            r => Assert.Equal((ImportRowKind.Refused, "Refused for the test."), (r.Kind, r.Reason)));
        Assert.Equal(preview.BaseFingerprint, refusedPreview.BaseFingerprint);

        var refusing = new RefusingSeparation();
        await Assert.ThrowsAsync<Modules.Records.Application.Roles.SeparationOfDutiesRefusedException>(() =>
            ImportAsync(withApproval, preview.BaseFingerprint, false, separation: refusing));
        var asked = Assert.Single(refusing.Asked);
        Assert.Equal(AgencyB, asked.AgencyId);
        Assert.Equal([RoleNames.Officer, RoleNames.Records], asked.Changes.Keys.Order(StringComparer.Ordinal));
        Assert.Contains(Permissions.IncidentApprove, asked.Changes[RoleNames.Officer].After);
        Assert.DoesNotContain(Permissions.IncidentApprove, asked.Changes[RoleNames.Officer].Before);
        Assert.DoesNotContain("demo.test-data", asked.Changes[RoleNames.Officer].After);
        Assert.DoesNotContain(Permissions.NameMerge, asked.Changes[RoleNames.Records].After);
        await using (var read = CreateContext())
            Assert.False(await read.AgencyRoles.AnyAsync(r => r.AgencyId == AgencyB && (r.RoleName == RoleNames.Officer || r.RoleName == RoleNames.Records)
                                                              && r.Permissions != null && r.Permissions.Contains(Permissions.IncidentApprove)));

        // Allowed, the roles are saved, the retired name not among them; not while a user save holds the gate the role and user
        // saves share (1.3 PR 7c).
        Task<ConfigurationImportResult> waiting;
        using (await Modules.Records.Application.Roles.LastAdministratorRule.SerializeAsync(default))
        {
            waiting = ImportAsync(withApproval, preview.BaseFingerprint, false);
            Assert.False(waiting.IsCompleted);
        }
        await waiting.WaitAsync(TimeSpan.FromMinutes(1));
        await using (var read = CreateContext())
        {
            var officer = await read.AgencyRoles.SingleAsync(r => r.AgencyId == AgencyB && r.RoleName == RoleNames.Officer);
            Assert.Contains(Permissions.IncidentApprove, officer.Permissions!.Split(' '));
            Assert.DoesNotContain("demo.test-data", officer.Permissions!.Split(' '));
        }
    }

    /// <summary>Refuses every role change, recording what it was asked.</summary>
    private sealed class RefusingSeparation : Modules.Records.Application.Roles.ISeparationOfDuties
    {
        public List<(Guid AgencyId, IReadOnlyDictionary<string, Modules.Records.Application.Roles.RolePermissionChange> Changes)> Asked { get; } = [];

        public Task<Modules.Records.Application.Roles.AgencySeparation> ReadAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            new NoSeparation().ReadAsync(agencyId, cancellationToken);

        public Task ThrowIfRoleChangesConflictAsync(
            Guid agencyId, IReadOnlyDictionary<string, Modules.Records.Application.Roles.RolePermissionChange> changes,
            CancellationToken cancellationToken = default)
        {
            Asked.Add((agencyId, changes));
            throw new Modules.Records.Application.Roles.SeparationOfDutiesRefusedException("pair", "Refused for the test.");
        }

        public Task ThrowIfUserChangeConflictsAsync(UserRoleAccount before, UserRoleAccount after, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private async Task SetAsync(string key, string value, ICurrentUserContext? user = null, bool? locked = null)
    {
        await using var db = CreateContext();
        await new SetAgencyConfigurationHandler(db, _tenant, new DefaultRoles(), user)
            .Handle(new SetAgencyConfigurationCommand(key, value, locked), CancellationToken.None);
    }

    private async Task<AgencyConfigurationDocument> ExportAsync(ICurrentUserContext? user = null)
    {
        await using var db = CreateContext();
        return await new ExportAgencyConfigurationHandler(db, _tenant, new DefaultRoles(), new Names(), user)
            .Handle(new ExportAgencyConfigurationQuery(), CancellationToken.None);
    }

    [Fact]
    public async Task A_retired_role_is_left_as_it_is_whether_the_file_names_it_or_not_and_retiring_one_after_the_preview_is_a_change()
    {
        // Roadmap 1.3R PR 3a (R5): a retired role grants nothing and keeps its grants until reinstated, which is held to D37 and
        // R10 for whoever holds it then; an import neither writes its grants nor resets it.
        _tenant.AgencyId = AgencyA;
        var document = await ExportAsync(new AdminUser());
        var officerGrants = RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.IncidentRead).ToList();
        document = document with
        {
            Roles = [new ExportedRole(RoleNames.Officer, officerGrants), new ExportedRole(RoleNames.Records, [.. RolePermissions.For(RoleNames.Records)])],
        };

        _tenant.AgencyId = AgencyB;
        var retiredAt = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        await using (var db = CreateContext())
        {
            var officer = AgencyRole.Create(JurisdictionId, AgencyB, RoleNames.Officer);
            officer.Retire(retiredAt);
            // Changed and retired, and left out of the file: not reset.
            var dispatcher = AgencyRole.Create(JurisdictionId, AgencyB, RoleNames.Dispatcher);
            dispatcher.SetPermissions([Permissions.IncidentRead], RolePermissions.For(RoleNames.Dispatcher));
            dispatcher.Retire(retiredAt);
            db.AgencyRoles.AddRange(officer, dispatcher);
            await db.SaveChangesAsync();
        }

        var preview = await PreviewAsync(document, false);
        var rows = preview.Rows.Where(r => r.Section == ConfigurationSections.Roles).ToDictionary(r => r.Key);
        Assert.Equal(ImportRowKind.Skipped, rows[RoleNames.Officer].Kind);
        Assert.Contains("Retired", rows[RoleNames.Officer].Reason);
        Assert.Equal(ImportRowKind.Skipped, rows[RoleNames.Dispatcher].Kind);
        Assert.NotEqual(ImportRowKind.Skipped, rows[RoleNames.Records].Kind);

        await ImportAsync(document, preview.BaseFingerprint, false);
        await using (var read = CreateContext())
        {
            var officer = await read.AgencyRoles.SingleAsync(r => r.AgencyId == AgencyB && r.RoleName == RoleNames.Officer);
            Assert.Null(officer.Permissions);
            Assert.True(officer.IsRetired);
            var dispatcher = await read.AgencyRoles.SingleAsync(r => r.AgencyId == AgencyB && r.RoleName == RoleNames.Dispatcher);
            Assert.Equal(Permissions.IncidentRead, dispatcher.Permissions);
        }

        // Retiring a role the preview planned to change makes the import stale: it is refused until previewed again.
        // Records without a permission nothing else of it requires (D34), so the row is a change, not a refusal.
        var recordsDefaults = RolePermissions.For(RoleNames.Records).Order(StringComparer.Ordinal).ToList();
        var dropped = recordsDefaults.First(p => !RolePermissions.LockedFor(RoleNames.Records).Contains(p)
            && PermissionCatalog.MissingRequirements(recordsDefaults.Where(q => q != p)) is null);
        var records = document with { Roles = [new ExportedRole(RoleNames.Records, [.. recordsDefaults.Where(p => p != dropped)])] };
        var planned = await PreviewAsync(records, false);
        Assert.Equal(ImportRowKind.Change, planned.Rows.Single(r => r.Section == ConfigurationSections.Roles && r.Key == RoleNames.Records).Kind);
        await using (var db = CreateContext())
        {
            var row = await db.AgencyRoles.SingleOrDefaultAsync(r => r.AgencyId == AgencyB && r.RoleName == RoleNames.Records);
            if (row is null)
                db.AgencyRoles.Add(row = AgencyRole.Create(JurisdictionId, AgencyB, RoleNames.Records));
            row.Retire(retiredAt);
            await db.SaveChangesAsync();
        }
        var stale = await Assert.ThrowsAsync<DomainException>(() => ImportAsync(records, planned.BaseFingerprint, false));
        Assert.Equal(ImportAgencyConfigurationCommand.ConfigurationChangedCode, stale.Code);
    }

    [Fact]
    public async Task A_role_retired_after_the_plan_was_read_is_refused_at_the_save()
    {
        // Roadmap 1.3R PR 3a (R5), round 2 of #714's review: the import reads the plan, then takes the role saves' gate and reads
        // each role again for the save. A role another administrator retired in between (the retire holding the gate) reads as
        // retired only there, so the plan's fingerprint still matches and the save-time read is what refuses it.
        _tenant.AgencyId = AgencyA;
        var document = await ExportAsync(new AdminUser());
        var recordsDefaults = RolePermissions.For(RoleNames.Records).Order(StringComparer.Ordinal).ToList();
        var dropped = recordsDefaults.First(p => !RolePermissions.LockedFor(RoleNames.Records).Contains(p)
            && PermissionCatalog.MissingRequirements(recordsDefaults.Where(q => q != p)) is null);
        document = document with { Roles = [new ExportedRole(RoleNames.Records, recordsDefaults)] };

        _tenant.AgencyId = AgencyB;
        await using (var db = CreateContext())
        {
            var records = AgencyRole.Create(JurisdictionId, AgencyB, RoleNames.Records);
            records.SetPermissions(recordsDefaults.Where(p => p != dropped).ToList(), recordsDefaults);
            db.AgencyRoles.Add(records);
            await db.SaveChangesAsync();
        }
        var preview = await PreviewAsync(document, false);
        Assert.NotEqual(ImportRowKind.Unchanged, preview.Rows.Single(r => r.Section == ConfigurationSections.Roles && r.Key == RoleNames.Records).Kind);

        var retiring = new RetiredAtTheSaveRead(RoleNames.Records);
        var options = new DbContextOptionsBuilder<SqliteTestAppDbContext>().UseSqlite(_connection).AddInterceptors(retiring).Options;
        await using (var db = new SqliteTestAppDbContext(options, _tenant, new TestDomainEventDispatcher()))
        {
            var stale = await Assert.ThrowsAsync<DomainException>(() => new ImportAgencyConfigurationHandler(db, _tenant, new DefaultRoles(), new NoSeparation(), NoAccountsRoleStore.LastAdministrator(new DefaultRoles()), new NoRoleAssignments(), new AdminUser())
                .Handle(new ImportAgencyConfigurationCommand(document, document.Sections, preview.BaseFingerprint, false), CancellationToken.None));
            Assert.Equal(ImportAgencyConfigurationCommand.ConfigurationChangedCode, stale.Code);
        }
        Assert.Equal(1, retiring.Retired);

        // Nothing was saved, and the same fingerprint imports once nothing retires the role: the plan was not what refused it.
        await using (var read = CreateContext())
        {
            var records = await read.AgencyRoles.SingleAsync(r => r.AgencyId == AgencyB && r.RoleName == RoleNames.Records);
            Assert.False(records.IsRetired);
            Assert.True(records.IsCustomized);
        }
        await ImportAsync(document, preview.BaseFingerprint, false);
        await using (var read = CreateContext())
            Assert.False((await read.AgencyRoles.SingleAsync(r => r.AgencyId == AgencyB && r.RoleName == RoleNames.Records)).IsCustomized);
    }

    /// <summary>
    /// Retires <paramref name="role"/> as a tracking query materializes its row (the import's save-time read; the plan reads
    /// without tracking), as if another administrator had retired it between the two reads.
    /// </summary>
    private sealed class RetiredAtTheSaveRead(string role) : IMaterializationInterceptor
    {
        public int Retired { get; private set; }

        public object InitializedInstance(MaterializationInterceptionData materializationData, object entity)
        {
            if (entity is AgencyRole row && row.RoleName == role && !row.IsRetired
                && materializationData.QueryTrackingBehavior == QueryTrackingBehavior.TrackAll)
            {
                row.Retire(new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc));
                Retired++;
            }
            return entity;
        }
    }

    private async Task<ConfigurationImportPreview> PreviewAsync(
        AgencyConfigurationDocument document, bool changeStateAndTimeZone, ICurrentUserContext? user = null,
        Modules.Records.Application.Roles.ISeparationOfDuties? separation = null)
    {
        await using var db = CreateContext();
        return await new PreviewAgencyConfigurationImportHandler(db, _tenant, new DefaultRoles(), separation ?? new NoSeparation(), NoAccountsRoleStore.LastAdministrator(new DefaultRoles()), new NoRoleAssignments(), user ?? new AdminUser())
            .Handle(new PreviewAgencyConfigurationImportQuery(document, changeStateAndTimeZone), CancellationToken.None);
    }

    private async Task<ConfigurationImportResult> ImportAsync(
        AgencyConfigurationDocument document, string fingerprint, bool changeStateAndTimeZone, IReadOnlyList<string>? sections = null,
        ICurrentUserContext? user = null, Modules.Records.Application.Roles.ISeparationOfDuties? separation = null)
    {
        await using var db = CreateContext();
        return await new ImportAgencyConfigurationHandler(db, _tenant, new DefaultRoles(), separation ?? new NoSeparation(), NoAccountsRoleStore.LastAdministrator(new DefaultRoles()), new NoRoleAssignments(), user ?? new AdminUser())
            .Handle(new ImportAgencyConfigurationCommand(document, sections ?? document.Sections, fingerprint, changeStateAndTimeZone), CancellationToken.None);
    }

    private async Task<AgencySettings> ReadAsync(Guid agencyId)
    {
        await using var db = CreateContext();
        return await AgencySettings.ReadAsync(db, agencyId, CancellationToken.None);
    }

    private SqliteTestAppDbContext CreateContext() => new(_options, _tenant, new TestDomainEventDispatcher());

    public void Dispose() => _connection.Dispose();

    private sealed class Tenant : ITenantProvider
    {
        public Guid AgencyId { get; set; } = AgencyA;
        public Guid GetJurisdictionId() => JurisdictionId;
        public Guid GetAgencyId() => AgencyId;
        public Guid GetUserId() => UserId;
        public void SetJurisdictionId(Guid id) { }
    }

    private sealed class DefaultRoles : IAgencyRolePermissions
    {
        public static readonly List<Guid> Invalidated = [];
        public IReadOnlySet<string> For(Guid agencyId, string role) => RolePermissions.For(role);
        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) => RolePermissions.IsGranted(permission, isInRole);
        public void Invalidate(Guid agencyId) { lock (Invalidated) Invalidated.Add(agencyId); }
    }

    private sealed class AdminUser : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => roleName == RoleNames.Admin;
        public bool IsDemoUser => false;
    }

    /// <summary>An administrator who holds some permissions at a scope narrower than agency (roadmap 1.3, PR 5).</summary>
    private sealed class ScopedAdmin(IReadOnlyDictionary<string, PermissionScope> scopes) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => roleName == RoleNames.Admin;
        public PermissionScope? ScopeOf(string permission)
            => !((ICurrentUserContext)this).HasPermission(permission) ? null : scopes.TryGetValue(permission, out var scope) ? scope : PermissionScope.Agency;
        public bool IsDemoUser => false;
    }

    /// <summary>Someone who holds both admin.config and the records unit's restricted permissions.</summary>
    private sealed class AdminAndRecordsUser : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => roleName is RoleNames.Admin or RoleNames.Records;
        public bool IsDemoUser => false;
    }

    private sealed class Names : IAgencyNameLookup
    {
        public Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(agencyId == AgencyA ? "Agency A" : "Agency B");
    }

    /// <summary>No separation rule enforced (the import's own rules are tested here; its separation check in SeparationRulesTests).</summary>
    private sealed class NoSeparation : Modules.Records.Application.Roles.ISeparationOfDuties
    {
        public Task<Modules.Records.Application.Roles.AgencySeparation> ReadAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Modules.Records.Application.Roles.AgencySeparation(agencyId,
                [Modules.Records.Application.Roles.SeparationRules.UserAdminRestrictedIn(SeparationModes.Warn)]));

        public Task ThrowIfRoleChangesConflictAsync(
            Guid agencyId, IReadOnlyDictionary<string, Modules.Records.Application.Roles.RolePermissionChange> changes,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task ThrowIfUserChangeConflictsAsync(UserRoleAccount before, UserRoleAccount after, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
