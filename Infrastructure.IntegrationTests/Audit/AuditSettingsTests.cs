using FluentValidation;
using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin;
using Modules.Records.Application.Admin.Commands.SetAuditSettings;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Admin.Queries.GetAuditSettings;
using Modules.Records.Application.Configurations.Commands.DeleteAgencyConfiguration;
using Modules.Records.Application.Configurations.Commands.ResetAgencySetting;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Queries.GetAgencyConfiguration;
using Modules.Records.Application.Configurations.Queries.GetAgencyConfigurations;
using Modules.Records.Application.Picklists.Queries.GetPicklistItems;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Audit;

/// <summary>
/// Roadmap 1.4 PR 5c through the real MediatR pipeline on in-memory SQLite: the audit log's own settings are changed only by
/// <see cref="SetAuditSettingsCommand"/> under audit.manage, within their floors, and every attempt and change is seen only
/// by those who manage the log (D20, CJIS AU-9(4)).
/// </summary>
public sealed class AuditSettingsTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly ServiceProvider _admin;
    private readonly ServiceProvider _command;

    public AuditSettingsTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _admin = Build(null, RoleNames.Admin);
        _command = Build(null, RoleNames.Command);

        using var scope = _admin.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    private ServiceProvider Build(Action<IServiceCollection>? configure, params string[] roles)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection));
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<ITenantProvider>(_ => new FixedTenant(_jurisdictionId, _agencyId, _userId));
        services.AddScoped<IModificationContext>(_ => new UserModificationContext(_userId));
        services.AddScoped<ICurrentUserContext>(_ => new TestCurrentUser(roles));
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddScoped<IUserLookupService, NoUserNames>();
        services.AddApplication();
        services.AddScoped<IAuditOrigin, WebOrigin>();
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task An_audit_manager_changes_the_settings_and_the_attempt_and_the_change_are_recorded()
    {
        var applied = await Send(_admin, new SetAuditSettingsCommand(AccessRetentionDays: 730, PurgeSuspended: true));

        Assert.Equal(new AuditSettings(730, PurgeSuspended: true, RecordReferenceReads: false), applied);
        await using var db = Db();
        var stored = await db.AgencyConfigurations.AsNoTracking().Where(c => c.AgencyId == _agencyId).ToDictionaryAsync(c => c.Key, c => c.Value);
        Assert.Equal("730", stored[ConfigurationKeys.AuditAccessRetentionDays]);
        Assert.Equal(AuditSettingValues.True, stored[ConfigurationKeys.AuditPurgeSuspended]);
        // Left null, so not stored: the default applies.
        Assert.False(stored.ContainsKey(ConfigurationKeys.AuditRecordReferenceReads));

        var attempt = Assert.Single(await RowsAsync(AuditCategories.AuditRead), r => r.RequestName == nameof(SetAuditSettingsCommand));
        Assert.Equal(AuditOutcomes.Succeeded, attempt.Outcome);
        Assert.Equal((_agencyId, _userId), (attempt.AgencyId, attempt.UserId));
        Assert.Contains("730", attempt.Payload);
        var changes = (await RowsAsync(AuditCategories.Change)).Where(r => r.Message.Contains("AuditAccessRetentionDays") || r.Message.Contains("AuditPurgeSuspended")).ToList();
        Assert.Equal(2, changes.Count);
        Assert.All(changes, c => Assert.Equal(attempt.CorrelationId, c.CorrelationId));
    }

    /// <summary>
    /// PR 5d: AuditRecordReferenceReads acts. A successful reference read is recorded while it is on, from the next read after
    /// the change (the pipeline's cache of it is dropped by the command), and not once it is off again.
    /// </summary>
    [Fact]
    public async Task Every_reference_read_is_recorded_from_the_next_one_after_it_is_turned_on_until_it_is_turned_off()
    {
        await Send(_admin, new GetPicklistItemsQuery("Sex"));
        Assert.Empty(await ReferenceRowsAsync());

        await Send(_admin, new SetAuditSettingsCommand(RecordReferenceReads: true));
        await Send(_admin, new GetPicklistItemsQuery("Sex"));
        var row = Assert.Single(await ReferenceRowsAsync());
        Assert.Equal((AuditOutcomes.Succeeded, _agencyId, _userId), (row.Outcome, row.AgencyId, row.UserId));

        await Send(_admin, new SetAuditSettingsCommand(RecordReferenceReads: false));
        await Send(_admin, new GetPicklistItemsQuery("Race"));
        Assert.Single(await ReferenceRowsAsync());
    }

    /// <summary>
    /// Retention is the only thing that removes audit entries (spec, "Retention"; PR 5d): the read-model rebuild and the outbox
    /// cleanup, run over a trail that holds change and access rows, leave every one of them.
    /// </summary>
    [Fact]
    public async Task The_read_model_rebuild_and_the_outbox_cleanup_leave_every_audit_entry()
    {
        await Send(_admin, new SetAuditSettingsCommand(AccessRetentionDays: 730, PurgeSuspended: true));
        await Send(_admin, new GetPicklistItemsQuery("Sex"));
        List<Guid> before;
        await using (var db = Db())
            before = await db.AuditLogReadModels.IgnoreQueryFilters().Select(a => a.Id).ToListAsync();
        Assert.NotEmpty(before);

        await Send(_admin, new Modules.Records.Application.Admin.Commands.RebuildReadModels.RebuildReadModelsCommand());
        using (var scope = _admin.CreateScope())
        {
            await new Shared.Infrastructure.Outbox.OutboxCleanupProcessor(
                    scope.ServiceProvider.GetRequiredService<AppDbContext>(),
                    Microsoft.Extensions.Logging.Abstractions.NullLogger<Shared.Infrastructure.Outbox.OutboxCleanupProcessor>.Instance)
                .CleanupAsync(TimeSpan.Zero);
        }

        await using (var db = Db())
        {
            var after = await db.AuditLogReadModels.IgnoreQueryFilters().Select(a => a.Id).ToListAsync();
            Assert.All(before, id => Assert.Contains(id, after));
        }
    }

    private async Task<List<AuditLogReadModel>> ReferenceRowsAsync() =>
        (await RowsAsync(AuditCategories.Of(AuditKind.Reference))).Where(r => r.RequestName == nameof(GetPicklistItemsQuery)).ToList();

    [Fact]
    public async Task A_change_updates_the_stored_value_and_saving_the_same_value_or_an_unset_default_records_no_change()
    {
        await Send(_admin, new SetAuditSettingsCommand(AccessRetentionDays: 730));
        await Send(_admin, new SetAuditSettingsCommand(AccessRetentionDays: 1460));
        var changesBefore = await ConfigurationChangeCountAsync();

        // The value it already has, and the default of one never set: nothing to store.
        var applied = await Send(_admin, new SetAuditSettingsCommand(AccessRetentionDays: 1460, PurgeSuspended: false, RecordReferenceReads: false));

        Assert.Equal(new AuditSettings(1460, false, false), applied);
        Assert.Equal(changesBefore, await ConfigurationChangeCountAsync());
        await using var db = Db();
        Assert.Equal(1, await db.AgencyConfigurations.CountAsync(c => c.AgencyId == _agencyId));
        Assert.Equal("1460", (await db.AgencyConfigurations.SingleAsync(c => c.AgencyId == _agencyId)).Value);
    }

    [Theory]
    [InlineData(364)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(36501)]
    public async Task A_retention_outside_its_range_is_refused_and_recorded(int days)
    {
        // CJIS AU-11: never less than a year.
        var refused = await Assert.ThrowsAsync<ValidationException>(() => Send(_admin, new SetAuditSettingsCommand(AccessRetentionDays: days)));

        Assert.Contains(refused.Errors, e => e.PropertyName == nameof(SetAuditSettingsCommand.AccessRetentionDays));
        Assert.Equal(AuditOutcomes.Rejected, Assert.Single(await RowsAsync(AuditCategories.AuditRead)).Outcome);
        await using var db = Db();
        Assert.False(await db.AgencyConfigurations.AnyAsync(c => c.AgencyId == _agencyId));
    }

    [Fact]
    public async Task Nothing_to_change_is_refused()
        => await Assert.ThrowsAsync<ValidationException>(() => Send(_admin, new SetAuditSettingsCommand()));

    [Fact]
    public async Task Command_reads_the_log_but_cannot_read_or_change_its_settings()
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(_command, new SetAuditSettingsCommand(PurgeSuspended: true)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(_command, new GetAuditSettingsQuery()));

        var refusals = await RowsAsync(AuditCategories.AuditRead);
        Assert.Equal(2, refusals.Count);
        Assert.All(refusals, r => Assert.Equal(AuditOutcomes.Denied, r.Outcome));
        await using var db = Db();
        Assert.False(await db.AgencyConfigurations.AnyAsync(c => c.AgencyId == _agencyId));
    }

    [Fact]
    public async Task The_agency_settings_commands_refuse_the_audit_settings_even_for_an_audit_manager()
    {
        // The Admin holds admin.config and audit.manage: only the audit settings command writes them, so each change is an
        // audit-read row only audit managers see.
        foreach (var key in AuditSettings.Keys)
        {
            // A value the setting takes, so the refusal is the only error.
            var value = key switch
            {
                ConfigurationKeys.AuditAccessRetentionDays => "400",
                ConfigurationKeys.AuditIdentifierLookupsPerHour => "5",
                _ => "true",
            };
            var set = await Assert.ThrowsAsync<ValidationException>(() => Send(_admin, new SetAgencyConfigurationCommand(key, value)));
            Assert.Contains("audit setting", Assert.Single(set.Errors).ErrorMessage);
            await Assert.ThrowsAsync<ValidationException>(() => Send(_admin, new ResetAgencySettingCommand(key)));
            await Assert.ThrowsAsync<ValidationException>(() => Send(_admin, new DeleteAgencyConfigurationCommand(key)));
        }

        await Send(_admin, new SetAuditSettingsCommand(AccessRetentionDays: 400));
        await Assert.ThrowsAsync<ValidationException>(() => Send(_admin, new ResetAgencySettingCommand(ConfigurationKeys.AuditAccessRetentionDays)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(_admin, new DeleteAgencyConfigurationCommand(ConfigurationKeys.AuditAccessRetentionDays)));
        Assert.Equal(400, (await Send(_admin, new GetAuditSettingsQuery())).Effective.AccessRetentionDays);
    }

    [Fact]
    public async Task The_settings_view_gives_each_setting_its_default_floor_and_stored_value()
    {
        await Send(_admin, new SetAuditSettingsCommand(RecordReferenceReads: true));

        var view = await Send(_admin, new GetAuditSettingsQuery());

        Assert.Equal(AuditSettings.Keys, view.Settings.Select(s => s.Key));
        var retention = view.Settings[0];
        Assert.Equal((365, 36500, "1095", null, "1095"), (retention.Minimum, retention.Maximum, retention.DefaultValue, retention.StoredValue, retention.EffectiveValue));
        Assert.NotNull(retention.LegalBasis);
        var references = view.Settings[2];
        Assert.Equal((AuditSettingValues.False, AuditSettingValues.True, AuditSettingValues.True), (references.DefaultValue, references.StoredValue, references.EffectiveValue));
        Assert.NotNull(references.ChangedAtUtc);
        Assert.Equal(new AuditSettings(1095, false, true), view.Effective);
    }

    [Fact]
    public async Task The_raw_configuration_reads_leave_the_audit_settings_out()
    {
        // config.read is every role's: the audit settings are read only with audit.manage (D20).
        await Send(_admin, new SetAuditSettingsCommand(PurgeSuspended: true));
        await Send(_admin, new SetAgencyConfigurationCommand(ConfigurationKeys.LockTimeoutSeconds, "600"));

        Assert.Null(await Send(_command, new GetAgencyConfigurationQuery(ConfigurationKeys.AuditPurgeSuspended)));
        var all = await Send(_command, new GetAgencyConfigurationsQuery());
        Assert.DoesNotContain(all, c => AuditSettings.Keys.Contains(c.Key));
        Assert.Contains(all, c => c.Key == ConfigurationKeys.LockTimeoutSeconds);
    }

    [Fact]
    public async Task A_stored_retention_under_the_floor_reads_as_the_default()
    {
        // Written straight into the table, past the command: the application never keeps access entries less than a year.
        await using (var db = Db())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(_jurisdictionId, _agencyId, ConfigurationKeys.AuditAccessRetentionDays, "30"));
            db.AgencyConfigurations.Add(new AgencyConfiguration(_jurisdictionId, _agencyId, ConfigurationKeys.AuditPurgeSuspended, "perhaps"));
            await db.SaveChangesAsync();
        }

        var effective = (await Send(_admin, new GetAuditSettingsQuery())).Effective;

        Assert.Equal(new AuditSettings(ConfigurationKeys.DefaultAuditAccessRetentionDays, false, false), effective);
        // And the command replaces it.
        Assert.Equal(500, (await Send(_admin, new SetAuditSettingsCommand(AccessRetentionDays: 500))).AccessRetentionDays);
    }

    [Fact]
    public async Task A_reset_setting_is_restored_rather_than_added_again()
    {
        await Send(_admin, new SetAuditSettingsCommand(PurgeSuspended: true));
        await using (var db = Db())
        {
            var row = await db.AgencyConfigurations.SingleAsync(c => c.Key == ConfigurationKeys.AuditPurgeSuspended);
            row.SoftDelete(_userId);
            await db.SaveChangesAsync();
        }

        Assert.True((await Send(_admin, new SetAuditSettingsCommand(PurgeSuspended: true))).PurgeSuspended);

        await using var check = Db();
        var rows = await check.AgencyConfigurations.IgnoreQueryFilters().Where(c => c.Key == ConfigurationKeys.AuditPurgeSuspended).ToListAsync();
        Assert.False(Assert.Single(rows).IsDeleted);
    }

    [Fact]
    public async Task Only_audit_managers_see_the_settings_being_changed()
    {
        // D20: a reader of the log being looked into must not learn that removing entries was suspended.
        await Send(_admin, new SetAuditSettingsCommand(PurgeSuspended: true));
        await Send(_admin, new SetAgencyConfigurationCommand(ConfigurationKeys.LockTimeoutSeconds, "600"));

        var commandSees = await Send(_command, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)));
        var managerSees = await Send(_admin, new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)));

        var attempt = Assert.Single(await RowsAsync(AuditCategories.AuditRead), r => r.RequestName == nameof(SetAuditSettingsCommand));
        Assert.Equal("Managed the audit log (SetAuditSettings).", attempt.Message);
        var change = Assert.Single(await RowsAsync(AuditCategories.Change), r => r.Message.Contains(ConfigurationKeys.AuditPurgeSuspended));
        Assert.DoesNotContain(commandSees.Items, i => i.Id == attempt.Id || i.Id == change.Id);
        Assert.DoesNotContain(commandSees.Items, i => i.Message.Contains(ConfigurationKeys.AuditPurgeSuspended));
        // An ordinary setting's change is still every audit reader's.
        Assert.Contains(commandSees.Items, i => i.Message.Contains(ConfigurationKeys.LockTimeoutSeconds));
        Assert.Contains(managerSees.Items, i => i.Id == attempt.Id);
        Assert.Contains(managerSees.Items, i => i.Id == change.Id);
    }

    [Fact]
    public async Task A_change_is_not_undone_or_refused_when_its_audit_read_row_cannot_be_written()
    {
        // D10: the change is committed with its change rows before the access row is written.
        await using var failing = Build(services => services.AddScoped<IAuditWriter, FailingWriter>(), RoleNames.Admin);

        var applied = await Send(failing, new SetAuditSettingsCommand(AccessRetentionDays: 800));

        Assert.Equal(800, applied.AccessRetentionDays);
        Assert.Single((await RowsAsync(AuditCategories.Change)).Where(r => r.Message.Contains(ConfigurationKeys.AuditAccessRetentionDays)));
        // A read of the settings still is refused without its row (D9).
        await Assert.ThrowsAsync<AuditUnavailableException>(() => Send(failing, new GetAuditSettingsQuery()));
    }

    private async Task<int> ConfigurationChangeCountAsync()
    {
        await using var db = Db();
        return await db.AuditLogReadModels.CountAsync(r => r.Category == AuditCategories.Change && r.RecordType == "Configuration");
    }

    private async Task<List<AuditLogReadModel>> RowsAsync(string category)
    {
        await using var db = Db();
        return await db.AuditLogReadModels.AsNoTracking().Where(a => a.Category == category).ToListAsync();
    }

    private AppDbContext Db() => _admin.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>();

    private static async Task<T> Send<T>(ServiceProvider provider, IRequest<T> request)
    {
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    private static async Task Send(ServiceProvider provider, IRequest request)
    {
        using var scope = provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    public void Dispose()
    {
        _admin.Dispose();
        _command.Dispose();
        _connection.Dispose();
    }

    private sealed class WebOrigin : IAuditOrigin
    {
        public string Source => AuditSources.Web;
        public string? ClientAddress => "198.51.100.7";
        public string? SessionId => "sid-5c";
    }

    private sealed class FailingWriter : IAuditWriter
    {
        public Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The audit table is unavailable.");
    }

    private sealed class NoUserNames : IUserLookupService
    {
        public Task<string?> GetDisplayNameAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<Dictionary<Guid, string>> GetDisplayNamesAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Dictionary<Guid, string>());
    }

    private sealed class FixedTenant(Guid jurisdiction, Guid agency, Guid user) : ITenantProvider
    {
        public Guid GetAgencyId() => agency;
        public Guid GetJurisdictionId() => jurisdiction;
        public Guid GetUserId() => user;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }
}
