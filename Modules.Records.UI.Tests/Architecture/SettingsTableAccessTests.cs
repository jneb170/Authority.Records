using System.Text.RegularExpressions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Tests.Architecture;

/// <summary>
/// Roadmap 3.11, D10: a setting's value is read in one place, <see cref="AgencySettings"/>, which resolves it through the
/// layers (the agency's, the region's, the state's, the product's). Code that queried the table itself would see the
/// agency's row alone, and once a region can hold a value it would ignore a stricter one in silence. So these are the only
/// source files that may touch the table, and the only ones that may ask for the stored row in place of the value in use,
/// each with why. An entry whose file no longer needs it fails too, so a list only shrinks or grows on purpose.
/// </summary>
public sealed partial class SettingsTableAccessTests
{
    /// <summary>The files that may name the settings table, by path from the repository root.</summary>
    private static readonly Dictionary<string, string> TableFiles = new(StringComparer.Ordinal)
    {
        ["Modules.Records.Application/Configurations/Settings/AgencySettings.cs"] = "The reader.",

        ["Modules.Records.Application/Abstractions/IApplicationDbContext.cs"] = "Declares the table.",
        ["Shared.Infrastructure/Persistence/AppDbContext.cs"] = "Declares the table.",
        ["Shared.Infrastructure/Persistence/Configurations/AgencyConfigurationEntityConfiguration.cs"] = "Maps the table.",
        ["Modules.Records.Application/CourtOrderRegister/CourtOrderStoreCatalog.cs"] = "Names every table, to say this one holds no person's data.",

        ["Modules.Records.Application/Configurations/Commands/SetAgencyConfiguration/SetAgencyConfigurationHandler.cs"] = "Writes: sets a value.",
        ["Modules.Records.Application/Configurations/Commands/ResetAgencySetting/ResetAgencySettingCommand.cs"] = "Writes: resets a value.",
        ["Modules.Records.Application/Hotkeys/AgencyHotkeyRequests.cs"] = "Writes: an agency's own shortcuts.",
        ["Modules.Records.Application/Configurations/ByRole/RoleOrderCommands.cs"] = "Writes: resets the order of the agency's roles.",
        ["Modules.Records.Application/Configurations/Commands/DeleteAgencyConfiguration/DeleteAgencyConfigurationHandler.cs"] = "Writes: deletes a row.",
        ["Modules.Records.Application/Admin/Commands/SetAuditSettings/SetAuditSettingsCommand.cs"] = "Writes: sets the audit log's settings.",
        ["Modules.Records.Application/Configurations/Transfer/ImportAgencyConfigurationCommand.cs"] = "Writes: imports a configuration.",
        ["Modules.Records.Application/Configurations/Setup/AgencyDefaults.cs"] = "Writes: a new agency's missing rows.",
        ["Modules.Records.Application/Configurations/Settings/SettingWaits.cs"] = "Writes: a setting whose loosening waits, and the change that waits.",
        ["Modules.Records.Application/Interfaces/Connections/InterfaceSecondPersonRequests.cs"] =
            "Writes: a second person ends the agency's requirement of one for its interfaces; the proposal is on the row.",

        ["Modules.Records.Application/Configurations/Queries/GetAgencyConfiguration/GetAgencyConfigurationHandler.cs"] =
            "Returns one row as stored; what the pages' clock reads through it is held by a test here.",
        ["Modules.Records.Application/Configurations/Queries/GetAgencyConfigurations/GetAgencyConfigurationsHandler.cs"] = "Returns the rows as stored.",
        ["Modules.Records.Application/Admin/Queries/GetAuditLogs/AuditLogQueryExecutor.cs"] = "Reads row ids, to leave the audit settings' changes out.",

        ["Modules.Records.Application/Reports/Facts/ReportFactsWork.cs"] = "Lists which agencies exist, no value.",
        ["Shared.Infrastructure/Reports/ReportFactsWorker.cs"] = "Lists which jurisdictions exist, no value.",
        ["Shared.Infrastructure/Persistence/LegacyRoleBasis.cs"] = "Start-up step: lists which agencies exist, no value.",
        ["Shared.Infrastructure/Persistence/RecordTimeBackfill.cs"] = "Start-up step: fills old records' times from the stored time zone.",
        ["Shared.Infrastructure/Persistence/EditedRoleInterfaceGrant.cs"] = "Start-up step: a one-time grant that depends on a stored value.",
        ["Shared.Infrastructure/Persistence/StrayRegionSettingRows.cs"] = "Start-up step: takes away rows from before an agency could hold them.",

        ["Modules.Records.UI/Demo/DemoSeeder.cs"] = "Seeds the demo.",
        ["Modules.Records.UI/Demo/DemoDataset.cs"] = "Seeds the demo.",
        ["Modules.Records.UI/Demo/DemoNibrsSubmissions.cs"] = "Seeds the demo.",
        ["Modules.Records.UI/Demo/DemoPublicOutputs.cs"] = "Seeds the demo.",
        ["Modules.Records.UI/Demo/DemoAddedFields.cs"] = "Seeds the demo.",
        ["Modules.Records.UI/Demo/DemoRelease.cs"] = "Seeds the demo: asks whether the demo agency ever set its fee rates, before the settings command sets them.",
    };

    /// <summary>
    /// The files that may name the region's table (roadmap 3.11 PR 4a): the one reader, the one writer, and what declares it.
    /// A region's value read on its own would pass over the agency's, and its lock and its state's floor with it.
    /// </summary>
    private static readonly Dictionary<string, string> RegionTableFiles = new(StringComparer.Ordinal)
    {
        ["Modules.Records.Application/Configurations/Settings/AgencySettings.cs"] = "The reader.",
        ["Modules.Records.Application/Configurations/Commands/RegionSettingRows.cs"] = "The writer: the region's commands go through it.",
        ["Modules.Records.Application/Abstractions/Permissions.cs"] = "Declares the permission of the same name; no table here.",

        ["Modules.Records.Application/Abstractions/IApplicationDbContext.cs"] = "Declares the table.",
        ["Shared.Infrastructure/Persistence/AppDbContext.cs"] = "Declares the table.",
        ["Shared.Infrastructure/Persistence/Configurations/JurisdictionSettingConfiguration.cs"] = "Maps the table.",
        ["Modules.Records.Application/CourtOrderRegister/CourtOrderStoreCatalog.cs"] = "Names every table, to say this one holds no person's data.",
    };

    /// <summary>
    /// The files that may name the region's old table. It holds the Maps key alone, which stays there, being a credential (D13):
    /// its other columns moved to rows (D12) and are gone.
    /// </summary>
    private static readonly Dictionary<string, string> OldRegionTableFiles = new(StringComparer.Ordinal)
    {
        ["Modules.Records.Application/Configurations/Commands/UpdateJurisdictionGoogleMapsApiKey/UpdateJurisdictionGoogleMapsApiKeyHandler.cs"] = "The Maps key.",
        ["Modules.Records.Application/Locations/Queries/GetLocationMapSettings/GetLocationMapSettingsQuery.cs"] = "The Maps key.",
        ["Modules.Records.UI/Services/GoogleMapsConfigService.cs"] = "The Maps key.",

        ["Modules.Records.Application/Abstractions/IApplicationDbContext.cs"] = "Declares the table.",
        ["Modules.Records.Domain/Abstractions/IJurisdictionConfigurationRepository.cs"] = "Declares its repository, for the Maps key.",
        ["Shared.Infrastructure/Jurisdiction/JurisdictionConfigurationRepository.cs"] = "Its repository, for the Maps key.",
        ["Shared.Infrastructure/DependencyInjection.cs"] = "Registers its repository.",
        ["Shared.Infrastructure/Persistence/AppDbContext.cs"] = "Declares and maps the table.",
        ["Modules.Records.Application/CourtOrderRegister/CourtOrderStoreCatalog.cs"] = "Names every table, to say this one holds no person's data.",
    };

    /// <summary>
    /// The files that may name the table of what each person chose for themselves (D25): the one reader, the one writer, and what
    /// declares it. A person's row read on its own would pass over a lock above it, and a rule must never read one at all (D3).
    /// </summary>
    private static readonly Dictionary<string, string> UserTableFiles = new(StringComparer.Ordinal)
    {
        ["Modules.Records.Application/Configurations/Settings/MySettings.cs"] = "The reader.",
        ["Modules.Records.Application/Configurations/Mine/OwnSettings.cs"] = "The writer: a person's own commands go through it.",

        ["Modules.Records.Application/Abstractions/IApplicationDbContext.cs"] = "Declares the table.",
        ["Shared.Infrastructure/Persistence/AppDbContext.cs"] = "Declares the table.",
        ["Shared.Infrastructure/Persistence/Configurations/UserSettingConfiguration.cs"] = "Maps the table.",
        ["Modules.Records.Application/CourtOrderRegister/CourtOrderStoreCatalog.cs"] = "Names every table, to say this one holds no person's data.",
    };

    /// <summary>
    /// The files that may name the table of what an agency gave the people of a role (D22): the one reader, the one writer, and what
    /// declares it. A role's row read on its own would pass over a lock above it, and a rule must never read one (D3, D24).
    /// </summary>
    private static readonly Dictionary<string, string> RoleTableFiles = new(StringComparer.Ordinal)
    {
        ["Modules.Records.Application/Configurations/Settings/MySettings.cs"] = "The reader.",
        ["Modules.Records.Application/Configurations/ByRole/RoleSettingCommands.cs"] = "The writer: sets and resets a role's value.",
        ["Modules.Records.UI/Demo/DemoRoles.cs"] = "Demo seed: asks whether the demo agency ever gave the records clerks a value, before the writer gives one.",

        ["Modules.Records.Application/Abstractions/IApplicationDbContext.cs"] = "Declares the table.",
        ["Shared.Infrastructure/Persistence/AppDbContext.cs"] = "Declares the table.",
        ["Shared.Infrastructure/Persistence/Configurations/AgencyRoleSettingConfiguration.cs"] = "Maps the table.",
        ["Modules.Records.Application/CourtOrderRegister/CourtOrderStoreCatalog.cs"] = "Names every table, to say this one holds no person's data.",
    };

    /// <summary>
    /// The files that may name the narrative templates of the layers other than the agency's, or who hid one (D32): the one reader,
    /// which puts them together with the agency's own, the three writers, and what declares them. One read on its own would offer a
    /// person a template that is somebody else's, or that a layer above them hid.
    /// </summary>
    private static readonly Dictionary<string, string> TemplateTableFiles = new(StringComparer.Ordinal)
    {
        ["Modules.Records.Application/Narratives/Templates/TemplateLayers.cs"] = "The reader; also the one writer of who hides what.",
        ["Modules.Records.Application/Narratives/Templates/RegionNarrativeTemplateRequests.cs"] = "Writes: the region's.",
        ["Modules.Records.Application/Narratives/Templates/NarrativeTemplateRequests.cs"] = "Writes: a role's, beside the agency's own.",
        ["Modules.Records.Application/Narratives/Templates/OwnNarrativeTemplateRequests.cs"] = "Writes: a person's own.",
        ["Modules.Records.Application/Narratives/Templates/DepartedNarrativeTemplateRequests.cs"] = "Counts and deletes, unread, those of somebody who has left, an agency's or a former jurisdiction administrator.",

        ["Modules.Records.Application/Abstractions/IApplicationDbContext.cs"] = "Declares the tables.",
        ["Shared.Infrastructure/Persistence/AppDbContext.cs"] = "Declares the tables.",
        ["Shared.Infrastructure/Persistence/Configurations/LayerNarrativeTemplateConfigurations.cs"] = "Maps the tables.",
        ["Modules.Records.Application/CourtOrderRegister/CourtOrderStoreCatalog.cs"] = "Names every table, to say these hold no person's data.",
    };

    /// <summary>
    /// The files that may name the order of the agency's roles (D21). It decides whose settings somebody with several roles gets
    /// and nothing about access, so nothing that grants, checks or assigns a role may read it.
    /// </summary>
    private static readonly Dictionary<string, string> RoleOrderFiles = new(StringComparer.Ordinal)
    {
        ["Modules.Records.Domain/Common/ConfigurationKeys.cs"] = "Its key.",
        ["Modules.Records.Application/Configurations/Settings/SettingsCatalog.cs"] = "Declares it.",
        ["Modules.Records.Application/Configurations/Settings/SettingLayerRules.cs"] = "Why it has a permission of its own.",
        ["Modules.Records.Application/Roles/RoleOrder.cs"] = "Its rules.",
        ["Modules.Records.Application/Configurations/Settings/MySettings.cs"] = "Whose settings a person gets.",
        ["Modules.Records.Application/Configurations/ByRole/RoleOrderCommands.cs"] = "Changes it.",
        ["Modules.Records.Application/Configurations/ByRole/GetRoleSettingsQuery.cs"] = "Shows it.",
        ["Shared.Infrastructure/Audit/AuditLogEntryFactory.cs"] = "Says a change of it in the audit trail.",
    };

    /// <summary>
    /// The files that may read an experience setting (D19): only what shows a person their own screens. A validator, a
    /// permission check or a record's handler here would make a rule depend on who asks.
    /// </summary>
    private static readonly Dictionary<string, string> ExperienceReaders = new(StringComparer.Ordinal)
    {
        ["Modules.Records.Application/Configurations/Settings/MySettings.cs"] = "The reader.",
        ["Modules.Records.Application/Configurations/Settings/AgencyLayers.cs"] =
            "An agency's whole configuration, both kinds with no user (D3), for the files below.",
        ["Modules.Records.Application/Configurations/Settings/AgencySettings.cs"] = "Makes that for a new agency, over itself.",
        ["Modules.Records.Application/Configurations/Setup/AgencyDefaults.cs"] = "Which choice a new agency stores.",
        ["Modules.Records.Application/Configurations/Setup/GetAgencySetupDefaultsQuery.cs"] = "What a new agency has from its region.",
        ["Modules.Records.Application/Configurations/Transfer/ExportAgencyConfigurationQuery.cs"] = "The values an export lists as the region's.",
        ["Modules.Records.Application/Configurations/Transfer/ConfigurationImportPlan.cs"] = "Which of a file's values the region's lock keeps out.",
        ["Modules.Records.Application/Configurations/Transfer/ConfigurationImportPlan.Layers.cs"] = "Where a file's agency and this one differ by their regions.",
        ["Modules.Records.Application/Hotkeys/MyHotkeys.cs"] = "The keys a person presses, for the screens that listen for them.",
        ["Modules.Records.Application/Configurations/Mine/MySettingRequests.cs"] = "A person's own settings, on their page.",
        ["Modules.Records.Application/Configurations/Mine/OwnSettings.cs"] = "What a lock or another shortcut leaves a person to choose.",
        ["Modules.Records.Application/Hotkeys/AgencyHotkeyRequests.cs"] = "The agency's keyboard shortcuts, on the page that sets them.",
        ["Modules.Records.Application/Hotkeys/AgencyShortcuts.cs"] = "Whether two of an agency's shortcuts would be the same keys.",
        ["Modules.Records.Application/Configurations/ByRole/RoleSettingCommands.cs"] = "Whether a lock above would keep a role's value out of use.",
        ["Modules.Records.Application/Configurations/ByRole/GetRoleSettingsQuery.cs"] = "What the people of each role have, for the screen that sets it.",
        ["Modules.Records.Application/Configurations/Region/RegionAgencies.cs"] = "Which agencies use the region's shortcuts, on the region's page.",
    };

    /// <summary>
    /// The files that may ask for the agency's own row, by <see cref="AgencySettings.StoredValue"/> or in the list of them
    /// (<see cref="AgencySettings.StoredRows"/>). A reader that acts on a value asks
    /// <see cref="AgencySettings.Effective(string)"/>, which the region's value joins.
    /// </summary>
    private static readonly Dictionary<string, string> StoredValueFiles = new(StringComparer.Ordinal)
    {
        ["Modules.Records.Application/Configurations/Queries/GetAgencySettings/GetAgencySettingsQuery.cs"] = "The settings page shows the row beside the value in use.",
        ["Modules.Records.UI/Pages/Admin/Configurations.razor"] = "The settings page itself: the row that query answered with, to edit it.",
        ["Modules.Records.Application/Admin/Queries/GetAuditSettings/GetAuditSettingsQuery.cs"] = "The audit settings' page, the same.",
        ["Modules.Records.Application/Configurations/Commands/SetAgencyConfiguration/SetAgencyConfigurationHandler.cs"] =
            "Checks the agency's other rows against the state it moves to.",
        ["Modules.Records.Application/Configurations/Transfer/ExportAgencyConfigurationQuery.cs"] = "Exports the agency's own rows.",
        ["Modules.Records.Application/Configurations/Transfer/ConfigurationImportPlan.cs"] = "Compares the agency's own rows with the file's.",
        ["Modules.Records.Application/Configurations/Transfer/ConfigurationTarget.cs"] = "Fingerprints the agency's own rows, to see a change since the preview.",
        ["Modules.Records.Application/Configurations/Settings/SettingWaits.cs"] = "Compares the agency's own row with the value to store.",
        ["Modules.Records.Application/Configurations/ByRole/RoleOrderCommands.cs"] = "Compares the agency's own order with the one to store.",
        ["Modules.Records.Application/Reports/Queries/GetAnalyticsHotSpotsQuery.cs"] =
            "Asks whether the agency set a map start at all: the default, the middle of the country, would size its squares wrongly.",
        ["Modules.Records.Application/Geofile/AreaLayerRequests.cs"] =
            "Asks the same: every boundary file would be far from the middle of the country.",
        ["Modules.Records.Application/Retention/RetentionStateChange.cs"] =
            "Asks whether the agency wrote a rule that lets records go: the value in use hides one that its present state overrules.",
    };

    [Fact]
    public void Only_the_listed_files_touch_the_settings_table() =>
        AssertOnly(TableFiles, SettingsTable(),
            "read a setting through AgencySettings (ReadAsync, or ReadEveryAgencyAsync and ReadAgenciesAsync for many agencies), " +
            "which resolves it through the layers");

    [Fact]
    public void Only_the_listed_files_touch_the_regions_table() =>
        AssertOnly(RegionTableFiles, RegionTable(), "read the value in use through AgencySettings or MySettings, and write a region's through RegionSettingRows");

    [Fact]
    public void Only_the_listed_files_touch_the_regions_old_table() =>
        AssertOnly(OldRegionTableFiles, OldRegionTable(), "read the region's values through AgencySettings or MySettings: this table is for the Maps key alone");

    [Fact]
    public void Only_the_listed_files_touch_the_table_of_peoples_own_settings() =>
        AssertOnly(UserTableFiles, UserTable(), "read a person's setting through MySettings.ReadMineAsync, and change it through SetMySettingsCommand");

    [Fact]
    public void Only_the_listed_files_touch_the_table_of_roles_settings() =>
        AssertOnly(RoleTableFiles, RoleTable(), "read the value in use through MySettings, and change a role's through SetRoleSettingCommand");

    [Fact]
    public void Only_the_listed_files_touch_the_tables_of_the_layers_narrative_templates() =>
        AssertOnly(TemplateTableFiles, TemplateTables(), "read the templates a person is offered through TemplateLayers.ReadMineAsync");

    [Fact]
    public void Nothing_that_decides_access_names_the_order_of_the_roles() =>
        AssertOnly(RoleOrderFiles, RoleOrderName(), "leave the order of the roles out of it: what a person may do comes from all their roles, whatever their order (D21, D24)");

    [Fact]
    public void Only_the_listed_files_read_an_experience_setting() =>
        AssertOnly(ExperienceReaders, ExperienceReader(), "read a rule through AgencySettings, which is the same for everyone in the agency");

    [Fact]
    public void Only_the_listed_files_ask_for_the_stored_row() =>
        AssertOnly(StoredValueFiles, StoredValueCall(), "act on AgencySettings.Effective, the value in use, not on the agency's own row");

    /// <summary>
    /// The Blazor pages' clock reads four time settings a row at a time (<c>GetAgencyConfigurationQuery</c>), which the scan
    /// above cannot tell from a page showing the row. It is right while those settings are the agency's alone; one that a
    /// region may hold has to be read in <c>AgencyClock</c> as the value in use first. A read by anything but a named key, or
    /// of every row, shows up here as itself and fails.
    /// </summary>
    [Fact]
    public void A_setting_the_pages_read_by_its_row_is_the_agencys_alone()
    {
        var read = Sources()
            .Where(f => f.Path.StartsWith("Modules.Records.UI/", StringComparison.Ordinal)
                        // The service the clock asks, which passes on whatever key it is given.
                        && f.Path != "Modules.Records.UI/Services/AgencyConfigurationService.cs")
            .SelectMany(f => RowRead().Matches(f.Code).Select(m => m.Groups["read"].Value.Replace("ConfigurationKeys.", "", StringComparison.Ordinal)))
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(
            [ConfigurationKeys.AmbiguousLocalTime, ConfigurationKeys.NonexistentLocalTime, ConfigurationKeys.TimeDisplayFormat, ConfigurationKeys.TimeZoneId],
            read);
        Assert.All(read, key => Assert.Equal(SettingLayers.Agency, SettingsCatalog.Get(key).Layers));
    }

    [Theory]
    [InlineData("        var rows = await db.AgencyConfigurations.IgnoreQueryFilters()", true)]
    [InlineData("            .Concat(_dbContext?.AgencyConfigurations.Select(c => c.Value))", true)]
    [InlineData("        var rows = db.Set<AgencyConfiguration>().AsNoTracking();", true)]
    [InlineData("        var row = await db.FindAsync<AgencyConfiguration>(id);", true)]
    [InlineData("        var rows = db.Set<Modules.Records.Domain.Entities.AgencyConfiguration>();", true)]
    [InlineData("        var rows = db.Set<global::Modules.Records.Domain.Entities.AgencyConfiguration>();", true)]
    [InlineData("        db.Database.SqlQueryRaw<string>(\"SELECT \\\"Value\\\" FROM \\\"AgencyConfigurations\\\"\")", true)]
    [InlineData("using Modules.Records.Application.Configurations.Queries.GetAgencyConfigurations;", false)]
    [InlineData("        _sender.Send(new GetAgencyConfigurationsQuery());", false)]
    [InlineData("        var row = new AgencyConfiguration(jurisdictionId, agencyId, key, value);", false)]
    [InlineData("    /// Reads <see cref=\"IApplicationDbContext.AgencyConfigurations\"/> itself.", false)]
    [InlineData("        // The rows of db.AgencyConfigurations, deleted ones left out.", false)]
    public void The_scan_finds_a_read_of_the_table_and_nothing_else(string line, bool found) =>
        Assert.Equal(found, SettingsTable().IsMatch(WithoutComments([line])));

    [Theory]
    [InlineData("            AgencyTimeZone.FromConfigValue(settings.StoredValue(ConfigurationKeys.TimeZoneId)),", true)]
    [InlineData("        var row = settings.StoredRows.FirstOrDefault(s => s.Key == key)?.Value;", true)]
    [InlineData("        var values = keys.Select(settings.StoredValue).ToList();", true)]
    [InlineData("        var stored = definition.StoredValues;", false)]
    public void The_scan_finds_a_call_for_the_stored_row_and_nothing_else(string line, bool found) =>
        Assert.Equal(found, StoredValueCall().IsMatch(WithoutComments([line])));

    private static void AssertOnly(Dictionary<string, string> allowed, Regex matcher, string instead)
    {
        var matching = Sources().Where(f => matcher.IsMatch(f.Code)).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);

        var offenders = matching.Where(p => !allowed.ContainsKey(p)).Order(StringComparer.Ordinal).ToList();
        Assert.True(offenders.Count == 0,
            $"These files read the settings past the one reader (roadmap 3.11, D10). Please {instead}, or list the file here with why it must:\n" +
            string.Join("\n", offenders));

        var stale = allowed.Keys.Where(p => !matching.Contains(p)).Order(StringComparer.Ordinal).ToList();
        Assert.True(stale.Count == 0, "These files are listed but no longer need it. Take them off the list:\n" + string.Join("\n", stale));
    }

    /// <summary>Every source file of the product's projects: not the tests', a migration's or a built one.</summary>
    internal static IEnumerable<(string Path, string Code)> Sources()
    {
        var root = RepositoryRoot();
        foreach (var project in Directory.EnumerateDirectories(root)
                     .Where(d => !d.EndsWith("Tests", StringComparison.Ordinal) && Directory.EnumerateFiles(d, "*.csproj").Any()))
            foreach (var file in Directory.EnumerateFiles(project, "*.*", SearchOption.AllDirectories)
                         .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal)
                                     || f.EndsWith(".cshtml", StringComparison.Ordinal)))
            {
                var path = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (!path.Contains("/bin/", StringComparison.Ordinal) && !path.Contains("/obj/", StringComparison.Ordinal)
                    && !path.Contains("/Migrations/", StringComparison.Ordinal))
                    yield return (path, WithoutComments(File.ReadLines(file)));
            }
    }

    /// <summary>The code without the lines that are only a comment, which may name the table, as the reader's own does.</summary>
    private static string WithoutComments(IEnumerable<string> lines) =>
        string.Join('\n', lines.Where(l => !CommentLine().IsMatch(l)));

    /// <summary>
    /// The table's name on its own (the context's property, or quoted in SQL) or its entity as a type argument
    /// (<c>Set</c>, <c>FindAsync</c>); a longer name that ends the same way, such as the query that lists the rows, is not it.
    /// </summary>
    [GeneratedRegex(@"\bAgencyConfigurations\b|<\s*(global::)?([\w.]+\.)?AgencyConfiguration\s*>")]
    private static partial Regex SettingsTable();

    // Permissions.JurisdictionSettings is the permission (jurisdiction.settings), not the table.
    [GeneratedRegex(@"(?<!\bPermissions\.)\bJurisdictionSettings\b|<\s*(global::)?([\w.]+\.)?JurisdictionSetting\s*>")]
    private static partial Regex RegionTable();

    [GeneratedRegex(@"\bJurisdictionConfigurations\b|\bIJurisdictionConfigurationRepository\b|<\s*(global::)?([\w.]+\.)?JurisdictionConfiguration\s*>")]
    private static partial Regex OldRegionTable();

    [GeneratedRegex(@"\bUserSettings\b|<\s*(global::)?([\w.]+\.)?UserSetting\s*>")]
    private static partial Regex UserTable();

    [GeneratedRegex(@"\bAgencyRoleSettings\b|<\s*(global::)?([\w.]+\.)?AgencyRoleSetting\s*>")]
    private static partial Regex RoleTable();

    [GeneratedRegex(@"\b(Layer|Hidden)NarrativeTemplates\b|<\s*(global::)?([\w.]+\.)?(Layer|Hidden)NarrativeTemplate\s*>")]
    private static partial Regex TemplateTables();

    // Not the RoleOrder(role) methods that sort officers of record and case assignees by the part they played.
    [GeneratedRegex(@"\bRoleOrder\b(?!\()|\bOrderOf\b")]
    private static partial Regex RoleOrderName();

    [GeneratedRegex(@"\bMySettings\b|\bAgencyLayers\b|\bLayersByState\b")]
    private static partial Regex ExperienceReader();

    [GeneratedRegex(@"\.(StoredValue|StoredRows)\b")]
    private static partial Regex StoredValueCall();

    [GeneratedRegex(@"onfig\w*Service\.(GetAsync\((?<read>[^)]*)\)|(?<read>GetAllAsync))|new GetAgencyConfigurationQuery\((?<read>[^)]*)\)|new (?<read>GetAgencyConfigurationsQuery)\b")]
    private static partial Regex RowRead();

    [GeneratedRegex(@"^\s*(//|/\*|\*|@\*)")]
    private static partial Regex CommentLine();

    internal static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }
}
