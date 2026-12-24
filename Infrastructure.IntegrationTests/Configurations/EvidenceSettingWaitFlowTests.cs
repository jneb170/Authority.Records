using FluentValidation;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.DeleteAgencyConfiguration;
using Modules.Records.Application.Configurations.Commands.ResetAgencySetting;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Queries.GetAgencySettings;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.Evidence;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Locations;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Infrastructure.IntegrationTests.Configurations;

/// <summary>
/// Roadmap 1.11, D27 through the real pipeline: what loosens how evidence is kept waits 30 days whichever way it is changed (set, reset,
/// deleted, imported, or by leaving the state), what tightens it does not, and the audit rows say both.
/// </summary>
public sealed class EvidenceSettingWaitFlowTests : MasterIndexHarness, IDisposable
{
    private const string Rules = ConfigurationKeys.EvidenceRetentionRules;
    private const string Witness = ConfigurationKeys.EvidenceIntakeWitness;
    private const string WitnessPending = ConfigurationKeys.EvidenceIntakeWitnessPending;
    private const string FormerStates = ConfigurationKeys.EvidenceFormerStates;

    private static readonly string[] Chief = [.. Permissions.Agency];
    private static readonly string[] WithoutEvidenceManage = [.. Permissions.Agency.Except([Permissions.EvidenceManage])];

    private readonly TestCustodyKeys _keys = new();

    public EvidenceSettingWaitFlowTests() => As(Chief);

    void IDisposable.Dispose()
    {
        Dispose();
        _keys.Dispose();
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(_keys.Ring);
        services.AddSingleton<IUserDirectory>(new Directory());
        services.AddSingleton<IAgencyNameLookup, Names>();
        services.AddSingleton<ISeparationOfDuties, NoSeparation>(); // no role changes here
        services.AddSingleton<IRoleAssignments, NoRoleAssignments>();
    }

    private sealed class NoSeparation : ISeparationOfDuties
    {
        public Task<AgencySeparation> ReadAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AgencySeparation(agencyId, [SeparationRules.UserAdminRestrictedIn(SeparationModes.Warn)]));

        public Task ThrowIfRoleChangesConflictAsync(
            Guid agencyId, IReadOnlyDictionary<string, RolePermissionChange> changes, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task ThrowIfUserChangeConflictsAsync(UserRoleAccount before, UserRoleAccount after, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class Names : IAgencyNameLookup
    {
        public Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult<string?>("Alder Police");
    }

    private sealed class Directory : IUserDirectory
    {
        public Task<IReadOnlyList<AgencyUserDto>> GetAgencyUsersAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AgencyUserDto>>([]);

        public Task<bool> BelongsToAgencyAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(userId == UserA && agencyId == AgencyA);
    }

    private void As(string[] permissions)
    {
        ActAs(UserA, AgencyA);
        ActWith(permissions.ToHashSet());
    }

    private Task SetAsync(string key, string value) => Send(new SetAgencyConfigurationCommand(key, value));

    /// <summary>The value stored under the key now, or null for none.</summary>
    private async Task<string?> StoredAsync(string key)
    {
        await using var db = CreateDb();
        return await db.AgencyConfigurations.Where(c => c.AgencyId == AgencyA && c.Key == key).Select(c => c.Value).SingleOrDefaultAsync();
    }

    private async Task<AgencySettingDto> ShownAsync(string key) =>
        (await Send(new GetAgencySettingsQuery())).Areas.SelectMany(a => a.Settings).Single(s => s.Key == key);

    private async Task<List<string>> AuditAsync()
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.Where(a => a.RecordType == "Configuration" && a.AgencyId == AgencyA)
            .OrderBy(a => a.OccurredOnUtc).Select(a => a.Message).ToListAsync();
    }

    private static void AssertWaitsThirtyDays(string? stored, string? value)
    {
        var change = Assert.IsType<WaitingChange>(WaitingChange.Find(stored));
        Assert.Equal(value, change.Value);
        Assert.InRange(change.TakesEffectAtUtc, DateTime.UtcNow.AddDays(30).AddMinutes(-5), DateTime.UtcNow.AddDays(30));
    }

    [Fact]
    public async Task A_looser_value_waits_beside_the_one_in_use_and_the_settings_page_and_the_audit_say_so()
    {
        await SetAsync(Witness, "Firearm,Drugs,Currency"); // stricter than the default
        Assert.Null(await StoredAsync(WitnessPending));
        await SetAsync(Witness, "Drugs");
        Assert.Equal("Firearm,Drugs,Currency", await StoredAsync(Witness));
        AssertWaitsThirtyDays(await StoredAsync(WitnessPending), "Drugs");

        var shown = await ShownAsync(Witness);
        Assert.Equal(("Firearm,Drugs,Currency", "Drugs"), (shown.StoredValue, shown.Waiting!.Value));
        Assert.Contains(await AuditAsync(), m => m.StartsWith($"Configuration {Witness} changes on ", StringComparison.Ordinal) && m.Contains("UTC to \"Drugs\": "));

        // The same again starts nothing again; the value in use withdraws it.
        var waiting = await StoredAsync(WitnessPending);
        await SetAsync(Witness, "Drugs");
        Assert.Equal(waiting, await StoredAsync(WitnessPending));
        await SetAsync(Witness, "Firearm,Drugs,Currency");
        Assert.Null(await StoredAsync(WitnessPending));
        Assert.Null((await ShownAsync(Witness)).Waiting);
        Assert.Contains(await AuditAsync(), m => m.StartsWith($"Configuration {Witness}: the waiting change was withdrawn before it took effect (was ", StringComparison.Ordinal));

        // And it can wait again: the withdrawn row is taken up.
        await SetAsync(Witness, "None");
        AssertWaitsThirtyDays(await StoredAsync(WitnessPending), "None");
    }

    [Fact]
    public async Task A_change_whose_time_has_come_is_in_use_and_the_next_save_stores_it_and_says_when_it_took_effect()
    {
        await SetAsync(Witness, "Firearm,Drugs,Currency");
        await SetAsync(Witness, "Drugs");
        await using (var db = CreateDb())
            await db.AgencyConfigurations.Where(c => c.AgencyId == AgencyA && c.Key == WitnessPending)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Value, "2026-01-01T00:00:00Z Drugs"));
        Assert.Equal("Drugs", (await SettingsAsync()).Effective(Witness));

        await SetAsync(Witness, "Firearm,Drugs");
        Assert.Equal("Firearm,Drugs", await StoredAsync(Witness));
        Assert.Null(await StoredAsync(WitnessPending));
        Assert.Contains($"Configuration {Witness}: the change that waited took effect on 2026-01-01 00:00 UTC (was \"2026-01-01T00:00:00Z Drugs\").", await AuditAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Going_back_to_a_looser_default_waits_whether_reset_or_deleted(bool reset)
    {
        Task Remove(string key) => reset ? Send(new ResetAgencySettingCommand(key)) : Send(new DeleteAgencyConfigurationCommand(key));
        await SetAsync(Rules, "General=ReportClosed:400,ForDestruction=Intake:5");
        // The rules that changed and no other: a stored value names all twelve.
        Assert.Contains($"Configuration {Rules} changed: General from ReportClosed:90 to ReportClosed:400, ForDestruction from Intake:0 to Intake:5.", await AuditAsync());
        await Remove(Rules);
        Assert.Contains("General=ReportClosed:400", await StoredAsync(Rules));
        AssertWaitsThirtyDays(await StoredAsync(ConfigurationKeys.EvidenceRetentionRulesPending), null);
        Assert.Contains(await AuditAsync(), m => m.StartsWith($"Configuration {Rules} changes on ", StringComparison.Ordinal) && m.Contains("UTC to its default: "));

        // A default that is the stricter applies at once, and withdraws a looser value that waits.
        await SetAsync(Witness, "None");
        await Remove(Witness);
        Assert.Null(await StoredAsync(Witness));
        Assert.Null(await StoredAsync(WitnessPending));
    }

    [Theory]
    [InlineData(WitnessPending, "2020-01-01T00:00:00Z None")]
    [InlineData(ConfigurationKeys.EvidenceCategoryClassesPending, "2020-01-01T00:00:00Z None")]
    [InlineData(ConfigurationKeys.EvidenceRetentionRulesPending, "2020-01-01T00:00:00Z")]
    [InlineData(FormerStates, "OK 2020-01-01T00:00:00Z")]
    public async Task What_the_application_keeps_beside_them_is_nobodys_to_write_or_remove(string key, string value)
    {
        await SetAsync(Witness, "None");
        var waiting = await StoredAsync(WitnessPending);
        foreach (var act in new Func<Task>[]
                 { () => SetAsync(key, value), () => Send(new ResetAgencySettingCommand(key)), () => Send(new DeleteAgencyConfigurationCommand(key)) })
            Assert.Contains("kept by the application", (await Assert.ThrowsAsync<ValidationException>(act)).Message);
        Assert.Equal(waiting, await StoredAsync(WitnessPending));
        Assert.DoesNotContain((await Send(new GetAgencySettingsQuery())).UnrecognisedKeys, k => k.Key == WitnessPending);
    }

    [Fact]
    public async Task Without_evidence_manage_none_of_them_is_changed_and_nothing_waits()
    {
        As(WithoutEvidenceManage);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SetAsync(Rules, "General=ReportClosed:10"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ResetAgencySettingCommand(Rules)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new DeleteAgencyConfigurationCommand(Rules)));
        Assert.Null(await StoredAsync(ConfigurationKeys.EvidenceRetentionRulesPending));
    }

    [Fact]
    public async Task A_rule_under_the_states_law_is_refused_but_one_already_stored_is_no_bar_to_a_move_to_the_state()
    {
        var refused = await Assert.ThrowsAsync<ValidationException>(() => SetAsync(Rules, "SexualAssaultKit=Intake:365"));
        Assert.Contains("art. 38.43(c-1)", refused.Message);

        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        await SetAsync(Rules, "SexualAssaultKit=Intake:365"); // looser than the default, so it waits
        Assert.Null(await StoredAsync(Rules));
        // The floor counts whatever is stored (EvidenceRetentionTests), so the move need not wait out a change that would put the rule right.
        await SetAsync(ConfigurationKeys.AgencyState, "TX");
        Assert.Contains((await SettingsAsync()).EvidenceFloors, f => f.YearsFromIntake == 40);
        await Assert.ThrowsAsync<ValidationException>(() => SetAsync(Rules, "SexualAssaultKit=Intake:365"));
    }

    [Fact]
    public async Task Values_stored_before_the_agency_came_to_the_state_are_shown_and_exported_as_the_law_raises_them()
    {
        const string categories = ConfigurationKeys.EvidenceCategoryClasses;
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        await SetAsync(categories, "BiologicalSample=General,Bike=Weapon");
        await SetAsync(Rules, "General=ReportClosed:400,SexualAssaultKit=Intake:365");
        string[] pending = [ConfigurationKeys.EvidenceCategoryClassesPending, ConfigurationKeys.EvidenceRetentionRulesPending];
        await using (var db = CreateDb())
            foreach (var row in await db.AgencyConfigurations.Where(c => c.AgencyId == AgencyA && pending.Contains(c.Key)).ToListAsync())
            {
                var due = "2026-01-01T00:00:00Z" + row.Value[20..]; // their 30 days ran out there
                Assert.Equal(1, await db.AgencyConfigurations.Where(c => c.Id == row.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.Value, due)));
            }
        Assert.Contains("SexualAssaultKit=Intake:365", (await ShownAsync(Rules)).EffectiveValue!);
        await SetAsync(ConfigurationKeys.AgencyState, "TX");

        var file = (await Send(new ExportAgencyConfigurationQuery())).Settings.ToDictionary(s => s.Key, s => s.Value);
        foreach (var (key, part) in new[] { (categories, "BiologicalSample=Biological"), (categories, "Bike=Weapon"),
                     (Rules, "General=ReportClosed:400"), (Rules, "SexualAssaultKit=Intake:14610") })
        {
            Assert.Contains(part, file[key].Split(','));
            Assert.Contains(part, (await ShownAsync(key)).EffectiveValue!.Split(','));
            await SetAsync(key, file[key]); // no rule refuses it
        }
    }

    // ---- Leaving the state ----

    [Fact]
    public async Task An_agency_that_holds_evidence_leaves_its_state_with_evidence_manage_and_keeps_its_rules_for_thirty_days()
    {
        await TakeEvidenceInAsync();
        As(WithoutEvidenceManage);
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SetAsync(ConfigurationKeys.AgencyState, "OK"));
        Assert.Equal(EvidenceStateChange.Refusal, refused.Message);
        Assert.Null(await StoredAsync(FormerStates));
        // The state it has already is no change.
        await SetAsync(ConfigurationKeys.AgencyState, "TX");

        As(Chief);
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        var former = Assert.Single(FormerState.Read(await StoredAsync(FormerStates)));
        Assert.Equal("TX", former.Code);
        Assert.InRange(former.UntilUtc, DateTime.UtcNow.AddDays(30).AddMinutes(-5), DateTime.UtcNow.AddDays(30));
        Assert.Contains(await AuditAsync(), m => m.StartsWith("The agency left a state while it held evidence.", StringComparison.Ordinal) && m.Contains("Texas "));
        Assert.Equal(2, (await SettingsAsync()).EvidenceFloors.Count);

        // From Oklahoma, which has no rules of its own here, on to another: Texas's time is not shortened. And back: it is the state again.
        await SetAsync(ConfigurationKeys.AgencyState, "NM");
        Assert.Equal([former], FormerState.Read(await StoredAsync(FormerStates)));
        await SetAsync(ConfigurationKeys.AgencyState, "TX");
        Assert.Null(await StoredAsync(FormerStates));
    }

    [Fact]
    public async Task An_agency_that_holds_none_changes_its_state_as_before()
    {
        As(WithoutEvidenceManage);
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        Assert.Null(await StoredAsync(FormerStates));

        // Nor does one whose evidence is all gone.
        As(Chief);
        await SetAsync(ConfigurationKeys.AgencyState, "TX");
        var item = await TakeEvidenceInAsync();
        await using (var db = CreateDb())
            await db.EvidenceItems.Where(i => i.Id == item).ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, EvidenceStatus.Disposed));
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        Assert.Null(await StoredAsync(FormerStates));
    }

    // ---- By import ----

    [Fact]
    public async Task An_import_waits_too_and_says_so_in_its_audit_rows()
    {
        await TakeEvidenceInAsync();
        await SetAsync(Witness, "Firearm,Drugs,Currency");
        var document = await FileAsync(("AgencyState", "OK"), (Witness, "Drugs"), (Rules, "General=ReportClosed:400,Weapon=ReportClosed:30,SexualAssaultKit=Intake:365"));
        var result = await ImportAsync(document);
        Assert.True(result.Changed + result.Added >= 3);

        Assert.Equal("Firearm,Drugs,Currency", await StoredAsync(Witness));
        AssertWaitsThirtyDays(await StoredAsync(WitnessPending), "Drugs");
        var (now, later) = (EvidenceRetentionRules.FromSetting(await StoredAsync(Rules)),
            EvidenceRetentionRules.FromSetting(WaitingChange.Find(await StoredAsync(ConfigurationKeys.EvidenceRetentionRulesPending))!.Value));
        Assert.Equal((400, 90), (now["General"].Days, now["Weapon"].Days));
        Assert.Equal((400, 30, 365), (later["General"].Days, later["Weapon"].Days, later["SexualAssaultKit"].Days));
        Assert.Equal("TX", Assert.Single(FormerState.Read(await StoredAsync(FormerStates))).Code);

        var audit = await AuditAsync();
        Assert.Contains(audit, m => m.StartsWith($"Configuration {Witness} changes on ", StringComparison.Ordinal) && m.EndsWith("By import of a configuration file.", StringComparison.Ordinal));
        Assert.Contains(audit, m => m.StartsWith("The agency left a state", StringComparison.Ordinal) && m.EndsWith("By import of a configuration file.", StringComparison.Ordinal));

        // The same file again changes nothing, and neither carries nor shows what waits to another agency.
        var again = await Send(new PreviewAgencyConfigurationImportQuery(document, true));
        Assert.DoesNotContain(again.Rows, r => r.Kind is ImportRowKind.Add or ImportRowKind.Change or ImportRowKind.ResetToDefault);
        var export = await Send(new ExportAgencyConfigurationQuery());
        Assert.Equal("Firearm,Drugs,Currency", export.Settings!.Single(s => s.Key == Witness).Value);
        Assert.DoesNotContain(export.Settings!, s => s.Key == WitnessPending || s.Key == FormerStates);
    }

    [Fact]
    public async Task An_import_that_leaves_the_state_is_refused_without_evidence_manage_while_the_agency_holds_evidence()
    {
        await TakeEvidenceInAsync();
        var document = await FileAsync(("AgencyState", "OK"));
        As(WithoutEvidenceManage);
        var preview = await Send(new PreviewAgencyConfigurationImportQuery(document, true));
        Assert.False(preview.CanImport);
        await Assert.ThrowsAnyAsync<Exception>(() => ImportAsync(document));
        Assert.Null(await StoredAsync(ConfigurationKeys.AgencyState));
        Assert.Null(await StoredAsync(FormerStates));
    }

    // ---- Who reads it ----

    [Fact]
    public async Task A_bulk_read_of_one_of_them_takes_the_change_whose_time_has_come()
    {
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, Witness, "Drugs,Currency"));
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, WitnessPending, "2026-01-01T00:00:00Z Drugs"));
            await db.SaveChangesAsync();
        }
        await using var read = CreateDb();
        var many = await AgencySettings.ReadAgenciesAsync(read, [AgencyA], [Witness], anyJurisdiction: false, CancellationToken.None);
        Assert.Equal("Drugs", many.For(JurisdictionId, AgencyA).Effective(Witness));
        Assert.Equal("Drugs", AgencySettings.Read(read, AgencyA).Effective(Witness));
        Assert.Equal("Drugs", AgencySettings.ReadOf(read, JurisdictionId, AgencyA).Effective(Witness));

        // The next save tidies the rows: the value in use is the setting's own.
        await SetAsync(Witness, "Firearm,Drugs");
        Assert.Equal(("Firearm,Drugs", null), (await StoredAsync(Witness), await StoredAsync(WitnessPending)));
    }

    private async Task<AgencySettings> SettingsAsync()
    {
        await using var db = CreateDb();
        return await AgencySettings.ReadAsync(db, AgencyA, CancellationToken.None);
    }

    /// <summary>This agency's own configuration with some settings changed: a file another agency could have given it.</summary>
    private async Task<AgencyConfigurationDocument> FileAsync(params (string Key, string Value)[] settings)
    {
        var own = await Send(new ExportAgencyConfigurationQuery());
        return own with
        {
            Sections = [ConfigurationSections.Settings],
            Settings = [.. own.Settings!.Where(s => settings.All(n => n.Key != s.Key)), .. settings.Select(s => new ExportedSetting(s.Key, s.Value))],
            Picklists = null,
            Roles = null,
        };
    }

    private async Task<ConfigurationImportResult> ImportAsync(AgencyConfigurationDocument document)
    {
        var preview = await Send(new PreviewAgencyConfigurationImportQuery(document, true));
        return await Send(new ImportAgencyConfigurationCommand(document, document.Sections, preview.BaseFingerprint, true));
    }

    private async Task<Guid> TakeEvidenceInAsync()
    {
        await Send(new SeedEvidenceDefaultsCommand());
        await using var db = CreateDb();
        var drop = await db.EvidenceStorageLocations.Where(l => l.AgencyId == AgencyA && l.Code == "MAIN-DROP").Select(l => l.Id).SingleAsync();
        var incident = await CreateIncidentAsync();
        var property = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "07", IsIdentifiable = true, SerialNumberState = PropertySerialStates.Known, SerialNumber = "WAIT000001",
        }))).Id;
        var entry = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, property,
            await RoleAsync(PicklistTypes.PropertyInvolvementRole, NibrsCodes.LossSeized), null));
        return (await Send(new TakeEvidenceInCommand(InvolvementOwnerTypes.Incident, incident, entry, EvidenceCustodyReason.Evidence,
            EvidenceCategories.GeneralEvidence, new EvidenceValuesInput(1, "PaperBag", "S-1"), DropOffLocationId: drop))).Id;
    }
}
