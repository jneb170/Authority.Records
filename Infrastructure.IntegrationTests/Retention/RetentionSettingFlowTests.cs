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
using Modules.Records.Application.Retention;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Retention;

namespace Infrastructure.IntegrationTests.Retention;

/// <summary>
/// Roadmap 1.20R, D5 to D8 through the real pipeline: the agency's records schedule is changed with <c>retention.approve</c> alone, what
/// loosens it waits 30 days whichever way it is changed, a state's schedule holds, leaving a state does not let records go the same day,
/// and the audit rows say each. Every test has a database of its own.
/// </summary>
public sealed class RetentionSettingFlowTests : MasterIndexHarness, IDisposable
{
    private const string Reports = ConfigurationKeys.RecordsRetentionRulesIncidents;
    private const string ReportsPending = ConfigurationKeys.RecordsRetentionRulesIncidentsPending;
    private const string Arrests = ConfigurationKeys.RecordsRetentionRulesArrests;
    private const string FormerStates = ConfigurationKeys.RetentionFormerStates;
    private const string FiveYears = "E=5y|PS-1";

    private static readonly string[] Everything = [.. Permissions.Agency];
    private static readonly string[] WithoutApprove = [.. Permissions.Agency.Except([Permissions.RetentionApprove])];

    private readonly TestCustodyKeys _keys = new();

    public RetentionSettingFlowTests() => As(Everything);

    void IDisposable.Dispose()
    {
        Dispose();
        _keys.Dispose();
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(_keys.Ring);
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

    private void As(string[] permissions)
    {
        ActAs(UserA, AgencyA);
        ActWith(permissions.ToHashSet());
    }

    private Task SetAsync(string key, string value) => Send(new SetAgencyConfigurationCommand(key, value));

    private async Task<string?> StoredAsync(string key)
    {
        await using var db = CreateDb();
        return await db.AgencyConfigurations.Where(c => c.AgencyId == AgencyA && c.Key == key).Select(c => c.Value).SingleOrDefaultAsync();
    }

    private async Task<AgencySettings> SettingsAsync()
    {
        await using var db = CreateDb();
        return await AgencySettings.ReadAsync(db, AgencyA, CancellationToken.None);
    }

    private async Task<AgencySettingDto> ShownAsync(string key) =>
        (await Send(new GetAgencySettingsQuery())).Areas.SelectMany(a => a.Settings).Single(s => s.Key == key);

    private async Task<List<string>> AuditAsync()
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.Where(a => a.RecordType == "Configuration" && a.AgencyId == AgencyA)
            .OrderBy(a => a.OccurredOnUtc).Select(a => a.Message).ToListAsync();
    }

    /// <summary>Lets the time of the change that waits come.</summary>
    private async Task DueAsync(string pendingKey)
    {
        await using var db = CreateDb();
        var row = await db.AgencyConfigurations.SingleAsync(c => c.AgencyId == AgencyA && c.Key == pendingKey);
        var due = "2026-01-01T00:00:00Z" + row.Value[20..];
        await db.AgencyConfigurations.Where(c => c.Id == row.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.Value, due));
    }

    private static string Written(string value) => SettingsCatalog.Get(Reports).Canonical(value)!;

    [Fact]
    public async Task The_first_period_waits_thirty_days_and_is_then_in_force()
    {
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        await SetAsync(Reports, FiveYears);
        Assert.Null(await StoredAsync(Reports));
        var waits = Assert.IsType<WaitingChange>(WaitingChange.Find(await StoredAsync(ReportsPending)));
        Assert.Equal(Written(FiveYears), waits.Value);
        Assert.InRange(waits.TakesEffectAtUtc, DateTime.UtcNow.AddDays(30).AddMinutes(-5), DateTime.UtcNow.AddDays(30));
        Assert.True(AgencyRetention.Of(await SettingsAsync()).Rule(RetentionSeries.IncidentFamily, RetentionBand.E).IsKeep);
        var shown = await ShownAsync(Reports);
        Assert.Equal((RetentionRuleSet.Incidents.DefaultValue, waits.Value), (shown.EffectiveValue, shown.Waiting!.Value));

        await DueAsync(ReportsPending);
        Assert.Equal(5, AgencyRetention.Of(await SettingsAsync()).Rule(RetentionSeries.IncidentFamily, RetentionBand.E).Years);

        // Longer at once, and the row says which rule changed and from what.
        await SetAsync(Reports, "E=9y|PS-1");
        Assert.Equal(Written("E=9y|PS-1"), await StoredAsync(Reports));
        Assert.Null(await StoredAsync(ReportsPending));
        await SetAsync(Reports, "E=10y|PS-1");
        var audit = await AuditAsync();
        Assert.Contains(audit, m => m.StartsWith($"Configuration {Reports}: the change that waited took effect on 2026-01-01 00:00 UTC", StringComparison.Ordinal));
        Assert.Contains($"Configuration {Reports} changed: E from 9y|PS-1 to 10y|PS-1.", audit);
        Assert.Contains(audit, m => m.StartsWith($"Configuration {Reports} changes on ", StringComparison.Ordinal)
            && m.Contains("what a change loosens of how records are kept waits", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Removing_a_schedule_keeps_everything_again_at_once(bool reset)
    {
        Task Remove(string key) => reset ? Send(new ResetAgencySettingCommand(key)) : Send(new DeleteAgencyConfigurationCommand(key));
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        await SetAsync(Reports, FiveYears);
        await DueAsync(ReportsPending);
        await SetAsync(Reports, "D=8y|PS-1,E=5y|PS-1"); // a second change, which waits
        Assert.NotNull(await StoredAsync(ReportsPending));
        await Remove(Reports);
        Assert.Null(await StoredAsync(Reports));
        Assert.Null(await StoredAsync(ReportsPending));
        Assert.True(RetentionRuleSet.KeepsEverything(RetentionRuleSet.Incidents.FromSetting((await SettingsAsync()).Effective(Reports))));

        // Going back to a second person is stricter, and going back to fewer days than the agency set is looser.
        await SetAsync(ConfigurationKeys.RetentionReviewDays, "60");
        await Remove(ConfigurationKeys.RetentionReviewDays);
        Assert.Equal("60", (await SettingsAsync()).Effective(ConfigurationKeys.RetentionReviewDays));
        Assert.Null(Assert.IsType<WaitingChange>(WaitingChange.Find(await StoredAsync(ConfigurationKeys.RetentionReviewDaysPending))).Value);
    }

    [Theory]
    [InlineData(Reports, FiveYears)]
    [InlineData(Arrests, FiveYears)]
    [InlineData(ConfigurationKeys.RecordsRetentionRulesCitations, FiveYears)]
    [InlineData(ConfigurationKeys.RecordsRetentionRulesOther, "IndexEntry=1y|GR-1")]
    [InlineData(ConfigurationKeys.RetentionOffenseBands, "E=23C")]
    [InlineData(ConfigurationKeys.RetentionApproval, "SameUserMayApprove")]
    [InlineData(ConfigurationKeys.RetentionReviewDays, "60")]
    [InlineData(ConfigurationKeys.RetentionHoldReviewMonths, "24")]
    public async Task Without_retention_approve_nothing_of_the_schedule_is_changed(string key, string value)
    {
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        As(WithoutApprove);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SetAsync(key, value));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ResetAgencySettingCommand(key)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new DeleteAgencyConfigurationCommand(key)));
        Assert.Null(await StoredAsync(key));
    }

    [Theory]
    [InlineData(ReportsPending, "2020-01-01T00:00:00Z E=1y|PS-1")]
    [InlineData(ConfigurationKeys.RetentionApprovalPending, "2020-01-01T00:00:00Z SameUserMayApprove")]
    [InlineData(FormerStates, "OK 2020-01-01T00:00:00Z")]
    public async Task What_the_application_keeps_beside_them_is_nobodys_to_write_or_remove(string key, string value)
    {
        foreach (var act in new Func<Task>[]
                 { () => SetAsync(key, value), () => Send(new ResetAgencySettingCommand(key)), () => Send(new DeleteAgencyConfigurationCommand(key)) })
            Assert.Contains("kept by the application", (await Assert.ThrowsAsync<ValidationException>(act)).Message);
        Assert.Null(await StoredAsync(key));
    }

    [Fact]
    public async Task In_Texas_no_rule_goes_under_the_states_schedule_whether_saved_there_or_elsewhere()
    {
        // The state the agency is in unless it says otherwise.
        async Task<string> RefusedAsync(string key, string value) => (await Assert.ThrowsAsync<ValidationException>(() => SetAsync(key, value))).Message;
        Assert.Contains("D can't be less than 2y", await RefusedAsync(Reports, "C=10y|PS4125-05b|KeepUncleared,D=1y|PS4125-05b|KeepUncleared,E=1y|PS4125-05b|KeepUncleared"));
        Assert.Contains("N can only be Keep", await RefusedAsync(Reports, "N=3y|PS4150-07"));
        Assert.Contains("E can't say NotOnStateSchedule", await RefusedAsync(Reports, $"{FiveYears}|KeepUncleared|NotOnStateSchedule"));
        Assert.Contains("E must say KeepUncleared", await RefusedAsync(Reports, FiveYears));
        Assert.Contains("E can't say WithoutConclusion", await RefusedAsync(Arrests, $"{FiveYears}|WithoutConclusion"));
        Assert.Contains("90D can't be in a lesser band", await RefusedAsync(ConfigurationKeys.RetentionOffenseBands, "D=90D"));

        // What the settings page offers is the schedule's least, and is saved as it is, to start in 30 days.
        const string least = "A=50y|PS4125-05b,B=10y|PS4125-05b,C=10y|PS4125-05b|KeepUncleared,D=2y|PS4125-05b|KeepUncleared,E=1y|PS4125-05b|KeepUncleared,N=Keep";
        Assert.Contains(least, (await ShownAsync(Reports)).LegalBasis);
        Assert.Equal(RetentionRuleSet.Incidents.DefaultValue, (await ShownAsync(Reports)).EffectiveValue);
        await SetAsync(Reports, least);
        Assert.Equal(least, WaitingChange.Find(await StoredAsync(ReportsPending))!.Value);
        await SetAsync(Reports, RetentionRuleSet.Incidents.DefaultValue);

        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        await SetAsync(Reports, "E=0y|PS-1,N=1y|PS-1");
        await DueAsync(ReportsPending);
        Assert.Equal(0, AgencyRetention.Of(await SettingsAsync()).Rule(RetentionSeries.IncidentFamily, RetentionBand.E).Years);
        await SetAsync(ConfigurationKeys.AgencyState, "TX");
        var rules = AgencyRetention.Of(await SettingsAsync());
        Assert.Equal((1, true), (rules.Rule(RetentionSeries.IncidentFamily, RetentionBand.E).Years, rules.Rule(RetentionSeries.IncidentFamily, RetentionBand.E).UnclearedKeeps));
        Assert.True(rules.Rule(RetentionSeries.IncidentFamily, RetentionBand.N).IsKeep);
        Assert.Equal(Written("E=1y|PS-1|KeepUncleared"), (await ShownAsync(Reports)).EffectiveValue);
        // What the settings page then shows can be saved.
        await SetAsync(Reports, (await ShownAsync(Reports)).EffectiveValue!);
        Assert.Null(await StoredAsync(ReportsPending));
    }

    [Fact]
    public async Task An_agency_whose_schedule_lets_records_go_leaves_its_state_with_retention_approve_and_keeps_the_states_schedule_thirty_days()
    {
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        await SetAsync(Reports, $"{FiveYears},N=1y|PS-1");
        Assert.Null(await StoredAsync(FormerStates)); // it kept everything when it left Texas, so nothing was let go
        await DueAsync(ReportsPending);
        Assert.Equal(RetentionBand.A, AgencyRetention.Of(await SettingsAsync()).BandOfCharge(OffenseLevel.ClassCMisdemeanor));
        await SetAsync(ConfigurationKeys.AgencyState, "TX");
        // Texas tells offenses apart more finely than the state it came from, which counts for the thirty days as well.
        Assert.Equal("OK", Assert.Single(FormerState.Read(await StoredAsync(FormerStates))).Code);
        Assert.Equal(RetentionBand.A, AgencyRetention.Of(await SettingsAsync()).BandOfCharge(OffenseLevel.ClassCMisdemeanor));

        As(WithoutApprove);
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SetAsync(ConfigurationKeys.AgencyState, "OK"));
        Assert.Equal(RetentionStateChange.Refusal, refused.Message);
        Assert.Equal("OK", Assert.Single(FormerState.Read(await StoredAsync(FormerStates))).Code);
        await SetAsync(ConfigurationKeys.AgencyState, "TX"); // the state it has is no change

        As(Everything);
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        var former = Assert.Single(FormerState.Read(await StoredAsync(FormerStates)));
        Assert.Equal("TX", former.Code);
        Assert.InRange(former.UntilUtc, DateTime.UtcNow.AddDays(30).AddMinutes(-5), DateTime.UtcNow.AddDays(30));
        Assert.True(AgencyRetention.Of(await SettingsAsync()).Rule(RetentionSeries.IncidentFamily, RetentionBand.N).IsKeep);
        Assert.Contains(await AuditAsync(), m => m.StartsWith("The agency left a state while its records schedule let records go.", StringComparison.Ordinal) && m.Contains("Texas "));

        // On to another state: Texas's time is neither shortened nor started again. And back: it is the state again.
        await SetAsync(ConfigurationKeys.AgencyState, "NM");
        Assert.Equal([former], FormerState.Read(await StoredAsync(FormerStates)).Where(s => s.Code == "TX"));
        await SetAsync(ConfigurationKeys.AgencyState, "TX");
        Assert.Equal(["OK", "NM"], FormerState.Read(await StoredAsync(FormerStates)).Select(s => s.Code));
    }

    [Fact]
    public async Task An_agency_that_keeps_every_record_changes_its_state_as_before()
    {
        As(WithoutApprove);
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        Assert.Equal("OK", await StoredAsync(ConfigurationKeys.AgencyState));
        Assert.Null(await StoredAsync(FormerStates));
    }

    [Fact]
    public async Task An_import_waits_too_and_carries_neither_what_waits_nor_the_former_states()
    {
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        var own = await Send(new ExportAgencyConfigurationQuery());
        var document = own with
        {
            Sections = [ConfigurationSections.Settings],
            Settings = [.. own.Settings!.Where(s => s.Key != Reports), new ExportedSetting(Reports, FiveYears)],
            Picklists = null,
            Roles = null,
        };
        As(WithoutApprove);
        Assert.Equal(ImportRowKind.Skipped, (await Send(new PreviewAgencyConfigurationImportQuery(document, true))).Rows.Single(r => r.Key == Reports).Kind);

        As(Everything);
        var preview = await Send(new PreviewAgencyConfigurationImportQuery(document, true));
        await Send(new ImportAgencyConfigurationCommand(document, document.Sections, preview.BaseFingerprint, true));
        Assert.Equal(Written(FiveYears), WaitingChange.Find(await StoredAsync(ReportsPending))!.Value);
        Assert.True(AgencyRetention.Of(await SettingsAsync()).Rule(RetentionSeries.IncidentFamily, RetentionBand.E).IsKeep);
        var export = await Send(new ExportAgencyConfigurationQuery());
        Assert.DoesNotContain(export.Settings!, s => s.Key == ReportsPending || s.Key == FormerStates);
    }
}
