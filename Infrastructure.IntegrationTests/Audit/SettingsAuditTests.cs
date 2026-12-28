using System.Text.Json;
using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Commands.UpdateJurisdictionGoogleMapsApiKey;
using Modules.Records.Application.Configurations.Region;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Audit;

/// <summary>
/// Roadmap 1.4 PR 4c through the real MediatR pipeline on in-memory SQLite: a jurisdiction setting that is not an
/// aggregate (a region's value, the Google Maps key) writes a change row saying what changed, in its own save and
/// without the key; and the agency settings export (#288) is an Export naming the agency.
/// </summary>
public sealed class SettingsAuditTests : IDisposable
{
    private const string MapsKey = "AIzaSyD-SECRET-maps-key-0123456789";

    private readonly SqliteConnection _connection;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly ServiceProvider _provider;

    /// <summary>What the signed-in user holds: a jurisdiction administrator's permissions unless a test says otherwise.</summary>
    private IReadOnlySet<string> _held = RolePermissions.For(RoleNames.Admin).Append(Permissions.JurisdictionSettings).ToHashSet(StringComparer.Ordinal);

    public SettingsAuditTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection), ServiceLifetime.Transient);
        services.AddTransient<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<ITenantProvider>(_ => new FixedTenant(_jurisdictionId, _agencyId, _userId));
        services.AddScoped<IModificationContext>(_ => new UserModificationContext(_userId));
        services.AddScoped<ICurrentUserContext>(_ => new Holding(_held));
        services.AddSingleton<IAgencyDirectory>(new Configurations.FixedAgencies(_jurisdictionId, (_agencyId, "Alder Police")));
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddScoped<IAgencyNameLookup, NoAgencyNames>();
        services.AddApplication();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task A_region_setting_change_is_a_change_row_naming_what_changed()
    {
        await Send(new SetRegionSettingCommand(ConfigurationKeys.HotkeyNew, "Alt+B", Locked: false));

        var row = Assert.Single(await RowsAsync(r => r.EventType == "RegionSettingChanged"));
        Assert.Equal(AuditCategories.Change, row.Category);
        Assert.Equal(("Configuration", "Updated"), (row.RecordType, row.ActionType));
        // The jurisdiction's own setting, shared by its agencies: shown to each of them, so the row has no agency.
        Assert.Equal((_jurisdictionId, (Guid?)null, _userId), (row.JurisdictionId!.Value, row.AgencyId, row.UserId!.Value));
        var payload = JsonDocument.Parse(row.Payload).RootElement;
        Assert.Equal(("HotkeyNew", "Alt+B"), (payload.GetProperty("Key").GetString(), payload.GetProperty("To").GetString()));
        Assert.Equal(JsonValueKind.Null, payload.GetProperty("From").ValueKind);

        // The change row is the record of a successful change, so the request writes no access row of its own (D5).
        Assert.Empty(await RowsAsync(r => r.RequestName == nameof(SetRegionSettingCommand)));

        // Saving the same value again changes nothing, and says nothing changed.
        await Send(new SetRegionSettingCommand(ConfigurationKeys.HotkeyNew, "Alt+B", Locked: false));
        Assert.Single(await RowsAsync(r => r.EventType == "RegionSettingChanged"));

        // Back to the default is a change, from the old value to none.
        await Send(new ResetRegionSettingCommand(ConfigurationKeys.HotkeyNew));
        var reset = (await RowsAsync(r => r.EventType == "RegionSettingChanged")).OrderBy(r => r.OccurredOnUtc).Last();
        Assert.EndsWith("changed from Alt+B to the default.", reset.Message, StringComparison.Ordinal);
    }

    /// <summary>A refused try is on record too, by its request, without the value: it was typed, whatever it was.</summary>
    [Fact]
    public async Task A_refused_region_change_is_recorded_without_its_value()
    {
        _held = RolePermissions.For(RoleNames.Admin);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SetRegionSettingCommand(ConfigurationKeys.HotkeyNew, "SECRET", Locked: true)));

        var row = Assert.Single(await RowsAsync(r => r.RequestName == nameof(SetRegionSettingCommand)));
        Assert.Equal(AuditOutcomes.Denied, row.Outcome);
        Assert.DoesNotContain("SECRET", row.Payload + row.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_maps_key_change_says_set_replaced_or_removed_and_never_holds_the_key()
    {
        await Send(new UpdateJurisdictionGoogleMapsApiKeyCommand(MapsKey));
        await Send(new UpdateJurisdictionGoogleMapsApiKeyCommand(MapsKey));
        await Send(new UpdateJurisdictionGoogleMapsApiKeyCommand(MapsKey + "-rotated"));
        await Send(new UpdateJurisdictionGoogleMapsApiKeyCommand(null));

        var rows = (await RowsAsync(r => r.EventType == "JurisdictionGoogleMapsKeyChanged")).OrderBy(r => r.OccurredOnUtc).ToList();
        Assert.Equal(["Google Maps key set.", "Google Maps key replaced.", "Google Maps key removed."], rows.Select(r => r.Message));
        Assert.All(rows, r => Assert.Equal((AuditCategories.Change, "Warning"), (r.Category, r.Severity)));

        // Nowhere in the trail, the access rows of the unchanged save included.
        var all = await RowsAsync(_ => true);
        Assert.DoesNotContain(all, r => r.Payload.Contains("SECRET", StringComparison.Ordinal) || r.Message.Contains("SECRET", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_settings_export_is_an_export_naming_the_agency()
    {
        var document = await Send(new ExportAgencyConfigurationQuery());

        var row = Assert.Single(await RowsAsync(r => r.RequestName == nameof(ExportAgencyConfigurationQuery)));
        Assert.Equal((nameof(AuditKind.Export), AuditOutcomes.Succeeded), (row.Category, row.Outcome));
        // One record, so it is the row's own subject.
        Assert.Equal((AuditSubjects.Agency, _agencyId, 1), (row.RecordType, row.AggregateId, row.SubjectCount));

        // The file itself names no agency: what the row names is never in it, nor read from one.
        var file = JsonSerializer.Serialize(document);
        Assert.DoesNotContain(_agencyId.ToString(), file, StringComparison.OrdinalIgnoreCase);
        var claiming = $"{{\"ExportedFromAgencyId\":\"{Guid.NewGuid()}\"," + file[1..];
        Assert.Null(JsonSerializer.Deserialize<AgencyConfigurationDocument>(claiming)!.ExportedFromAgencyId);
    }

    private async Task<List<AuditLogReadModel>> RowsAsync(Func<AuditLogReadModel, bool> where)
    {
        await using var db = Db();
        return (await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().ToListAsync()).Where(where).ToList();
    }

    private AppDbContext Db() => _provider.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>();

    private async Task<T> Send<T>(IRequest<T> request)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    private async Task Send(IRequest request)
    {
        using var scope = _provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    private sealed class Holding(IReadOnlySet<string> permissions) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => roleName == RoleNames.Admin;
        public bool HasPermission(string permission) => permissions.Contains(permission);
        public bool IsDemoUser => false;
    }

    private sealed class FixedTenant(Guid jurisdiction, Guid agency, Guid user) : ITenantProvider
    {
        public Guid GetAgencyId() => agency;
        public Guid GetJurisdictionId() => jurisdiction;
        public Guid GetUserId() => user;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class NoAgencyNames : IAgencyNameLookup
    {
        public Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }
}
