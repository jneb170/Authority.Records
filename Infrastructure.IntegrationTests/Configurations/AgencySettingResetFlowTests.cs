using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.ResetAgencySetting;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Queries.GetAgencySettings;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;

namespace Infrastructure.IntegrationTests.Configurations;

/// <summary>
/// Roadmap 1.26 against the real <c>AppDbContext</c> on SQLite: a setting reset to its default (soft deleted) can be
/// set again, which the unique index on (JurisdictionId, AgencyId, Key) used to refuse, and every step is audited
/// with the old and new value.
/// </summary>
public sealed class AgencySettingResetFlowTests : IDisposable
{
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<SqliteTestAppDbContext> _options;
    private readonly Tenant _tenant = new();

    public AgencySettingResetFlowTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<SqliteTestAppDbContext>().UseSqlite(_connection).Options;
        using var context = CreateContext();
        context.Database.EnsureCreated();
    }

    [Fact]
    public async Task A_reset_setting_can_be_set_again_and_each_step_is_audited()
    {
        await SetAsync(ConfigurationKeys.CaseStalledAfterDays, "14");
        await ResetAsync(ConfigurationKeys.CaseStalledAfterDays);
        await SetAsync(ConfigurationKeys.CaseStalledAfterDays, "21");

        await using var read = CreateContext();
        var rows = await read.AgencyConfigurations.IgnoreQueryFilters()
            .Where(c => c.AgencyId == AgencyId && c.Key == ConfigurationKeys.CaseStalledAfterDays)
            .ToListAsync();
        var row = Assert.Single(rows);
        Assert.False(row.IsDeleted);
        Assert.Equal("21", row.Value);

        var messages = await read.AuditLogReadModels
            .Where(a => a.RecordType == "Configuration")
            .OrderBy(a => a.OccurredOnUtc).ThenBy(a => a.AggregateVersion)
            .Select(a => a.Message)
            .ToListAsync();
        Assert.Contains(messages, m => m.Contains("set to \"14\""));
        Assert.Contains(messages, m => m.Contains("reset to the default (was \"14\")"));
        Assert.Contains(messages, m => m.Contains("set to \"21\" (was the default)"));
    }

    [Fact]
    public async Task The_settings_view_shows_default_changed_pinned_and_refused()
    {
        await SetAsync(ConfigurationKeys.CaseStalledAfterDays, "14");
        await SetAsync(ConfigurationKeys.CaseIntakeMode, CaseIntakeModes.Default);
        // Stored before the 60-second minimum: the lock code still uses it.
        await using (var context = CreateContext())
        {
            context.AgencyConfigurations.Add(new Modules.Records.Domain.Entities.AgencyConfiguration(JurisdictionId, AgencyId, ConfigurationKeys.LockTimeoutSeconds, "30"));
            context.AgencyConfigurations.Add(new Modules.Records.Domain.Entities.AgencyConfiguration(JurisdictionId, AgencyId, "RetiredKey", "x"));
            await context.SaveChangesAsync();
        }

        await using var db = CreateContext();
        var view = await new GetAgencySettingsHandler(db, _tenant, new DefaultRoles(), new AdminUser())
            .Handle(new GetAgencySettingsQuery(), CancellationToken.None);
        var settings = view.Areas.SelectMany(a => a.Settings).ToDictionary(s => s.Key);

        Assert.Equal(SettingStatus.Changed, settings[ConfigurationKeys.CaseStalledAfterDays].Status);
        Assert.Equal(SettingStatus.SetToDefault, settings[ConfigurationKeys.CaseIntakeMode].Status);
        Assert.Equal(SettingStatus.Default, settings[ConfigurationKeys.CaseSupplementIntervalDays].Status);
        Assert.Equal("30", settings[ConfigurationKeys.CaseSupplementIntervalDays].EffectiveValue);

        var lockTimeout = settings[ConfigurationKeys.LockTimeoutSeconds];
        Assert.Equal(SettingStatus.Refused, lockTimeout.Status);
        Assert.Equal("30", lockTimeout.EffectiveValue);
        Assert.NotNull(lockTimeout.Problem);

        Assert.DoesNotContain(ConfigurationKeys.ReadModelRebuildSchedule, settings.Keys);
        // The audit log's settings are an audit manager's, read and changed with the audit settings (roadmap 1.4 PR 5c).
        Assert.DoesNotContain(settings.Keys, k => SettingsCatalog.Find(k)?.Scope == SettingScope.Audit);
        Assert.Equal("RetiredKey", Assert.Single(view.UnrecognisedKeys).Key);
        // Every setting is the administrator's, except those that need a stricter permission as well: what readers
        // without the sealed-warrant permission see of sealed warrants (roadmap 1.16) is changed only by one who holds
        // it, the court order register's two-person rule (roadmap 1.20) only by one who may confirm in it, and the
        // public outputs' settings (roadmap 1.21, D40 and D41: the two-person rule, who prepares, and whether public
        // statistics count restricted records) only by one who may prepare and issue them. The records schedule (roadmap
        // 1.20R, D6) is changed only by one who may approve destroying what it lets go.
        string[] stricter =
        [
            ConfigurationKeys.SealedWarrantNotice, ConfigurationKeys.CourtOrderConfirmation, ConfigurationKeys.PublicOutputIssueSeparation,
            ConfigurationKeys.PublicOutputPreparerRoles, ConfigurationKeys.PublicStatisticsRestrictedRecords,
            ConfigurationKeys.RecordsRetentionRulesIncidents, ConfigurationKeys.RecordsRetentionRulesArrests,
            ConfigurationKeys.RecordsRetentionRulesCitations, ConfigurationKeys.RecordsRetentionRulesOther,
            ConfigurationKeys.RetentionOffenseBands, ConfigurationKeys.RetentionApproval, ConfigurationKeys.RetentionReviewDays,
            ConfigurationKeys.RetentionHoldReviewMonths,
        ];
        Assert.All(settings.Values.Where(s => !stricter.Contains(s.Key)), s => Assert.True(s.CanChange));
        Assert.All(stricter, key => Assert.False(settings[key].CanChange));
    }

    [Fact]
    public async Task The_settings_view_says_where_each_value_came_from()
    {
        // Roadmap 3.11 PR 1 (D29, D30): "Set by" is where the value in use came from. Who changed a value is stamped by the
        // audit interceptor, which this context has not: ConfigurationApiTests covers it on the real host.
        await SetAsync(ConfigurationKeys.CaseStalledAfterDays, "14");
        await using (var context = CreateContext())
        {
            // Under the Texas floor of 17: refused, and the reader uses the floor.
            context.AgencyConfigurations.Add(new Modules.Records.Domain.Entities.AgencyConfiguration(JurisdictionId, AgencyId, ConfigurationKeys.AdultCriminalAge, "16"));
            // Stored before the 60-second minimum: refused, but the lock code still uses it.
            context.AgencyConfigurations.Add(new Modules.Records.Domain.Entities.AgencyConfiguration(JurisdictionId, AgencyId, ConfigurationKeys.LockTimeoutSeconds, "30"));
            await context.SaveChangesAsync();
        }

        await using var db = CreateContext();
        var view = await new GetAgencySettingsHandler(db, _tenant, new DefaultRoles(), new AdminUser())
            .Handle(new GetAgencySettingsQuery(), CancellationToken.None);
        var settings = view.Areas.SelectMany(a => a.Settings).ToDictionary(s => s.Key);

        Assert.Equal(SettingSource.Agency, settings[ConfigurationKeys.CaseStalledAfterDays].Source);
        Assert.Equal(SettingSource.Default, settings[ConfigurationKeys.CaseSupplementIntervalDays].Source);
        Assert.Equal(SettingSource.State, settings[ConfigurationKeys.CitationFineAlternativesNotice].Source);

        var age = settings[ConfigurationKeys.AdultCriminalAge];
        Assert.Equal((SettingStatus.Refused, "17", SettingSource.State), (age.Status, age.EffectiveValue, age.Source));
        var lockTimeout = settings[ConfigurationKeys.LockTimeoutSeconds];
        Assert.Equal((SettingStatus.Refused, "30", SettingSource.Agency), (lockTimeout.Status, lockTimeout.EffectiveValue, lockTimeout.Source));
    }

    [Fact]
    public async Task A_setting_for_another_states_form_can_only_be_reset()
    {
        // Stored while the agency was in Texas, then the agency moved.
        await SetAsync(ConfigurationKeys.CitationFineAlternativesNotice, "Notice text.");
        await SetAsync(ConfigurationKeys.AgencyState, "OK");

        await using var db = CreateContext();
        var view = await new GetAgencySettingsHandler(db, _tenant, new DefaultRoles(), new AdminUser())
            .Handle(new GetAgencySettingsQuery(), CancellationToken.None);
        var notice = view.Areas.SelectMany(a => a.Settings).Single(s => s.Key == ConfigurationKeys.CitationFineAlternativesNotice);
        Assert.Equal(SettingStatus.Refused, notice.Status);
        Assert.False(notice.CanChange);
        Assert.StartsWith("The stored value \"Notice text.\" is no longer accepted:", notice.Problem);
    }

    private async Task SetAsync(string key, string value)
    {
        await using var db = CreateContext();
        await new SetAgencyConfigurationHandler(db, _tenant, new DefaultRoles())
            .Handle(new SetAgencyConfigurationCommand(key, value), CancellationToken.None);
    }

    private async Task ResetAsync(string key)
    {
        await using var db = CreateContext();
        await new ResetAgencySettingHandler(db, _tenant, new DefaultRoles()).Handle(new ResetAgencySettingCommand(key), CancellationToken.None);
    }

    private SqliteTestAppDbContext CreateContext() => new(_options, _tenant, new TestDomainEventDispatcher());

    public void Dispose() => _connection.Dispose();

    private sealed class Tenant : ITenantProvider
    {
        public Guid GetJurisdictionId() => JurisdictionId;
        public Guid GetAgencyId() => AgencyId;
        public Guid GetUserId() => UserId;
        public void SetJurisdictionId(Guid id) { }
    }

    private sealed class DefaultRoles : IAgencyRolePermissions
    {
        public IReadOnlySet<string> For(Guid agencyId, string role) => RolePermissions.For(role);
        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) => RolePermissions.IsGranted(permission, isInRole);
        public void Invalidate(Guid agencyId) { }
    }

    private sealed class AdminUser : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => roleName == RoleNames.Admin;
        public bool IsDemoUser => false;
    }
}
