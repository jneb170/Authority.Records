using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Mine;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// A person's own settings (roadmap 3.11 PR 8) saved from two of their devices at the same moment, on a real PostgreSQL built by
/// the migrations: the second save lands between the first one's read and its write. The unique key keeps one row; the same choice twice is no
/// failure, and a different one is refused as a conflict, not a database error, so the person makes it again.
/// </summary>
public sealed class PostgresUserSettingTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;
    private static readonly Guid User = Guid.NewGuid();

    public PostgresUserSettingTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;
        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.Migrate();
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    public void Dispose() => _database?.Dispose();

    private PostgresTestDatabase Database => _database!;

    private static SetMySettingsCommand Theme(string? value) => new([new MySettingChange(ConfigurationKeys.Theme, value)]);

    [PostgresFact]
    public async Task The_same_choice_made_twice_at_once_is_kept_once()
    {
        var mine = await RaceAsync(first: "dark", rival: "dark");

        Assert.Equal(new MySettingDto(ConfigurationKeys.Theme, "dark", SettingSource.User, null), mine.Settings.Single(s => s.Key == ConfigurationKeys.Theme));
        Assert.Equal(["dark"], await StoredAsync());
    }

    [PostgresFact]
    public async Task Another_choice_made_at_the_same_moment_is_refused_as_a_conflict()
    {
        var refused = await Assert.ThrowsAsync<RecordVersionConflictException>(() => RaceAsync(first: "dark", rival: "light"));

        Assert.Equal(RecordVersionConflictException.ConflictCode, refused.Code);
        Assert.Equal(["light"], await StoredAsync());
    }

    [PostgresFact]
    public async Task Taking_a_choice_away_twice_at_once_is_no_failure()
    {
        await SaveAsync("dark");

        var mine = await RaceAsync(first: null, rival: null);

        Assert.Equal(SettingSource.Default, mine.Settings.Single(s => s.Key == ConfigurationKeys.Theme).Source);
        Assert.Empty(await StoredAsync());
    }

    /// <summary>The rows of one person are found by the person alone; another in the same region keeps theirs, and another region's never show.</summary>
    [PostgresFact]
    public async Task Each_person_has_one_row_a_setting()
    {
        await using (var setup = Database.CreateAppContext())
        {
            setup.UserSettings.AddRange(
                new UserSetting(Database.TenantId, Guid.NewGuid(), ConfigurationKeys.Theme, "light", DateTime.UtcNow),
                new UserSetting(Guid.NewGuid(), User, ConfigurationKeys.Theme, "light", DateTime.UtcNow));
            await setup.SaveChangesAsync();
        }

        await SaveAsync("dark");

        await using var context = Database.CreateAppContext();
        var mine = await new GetMySettingsHandler(context, Tenant, new Person()).Handle(new GetMySettingsQuery(), CancellationToken.None);
        Assert.Equal("dark", mine.Settings.Single(s => s.Key == ConfigurationKeys.Theme).Value);
        Assert.Equal(3, await context.UserSettings.IgnoreQueryFilters().CountAsync());
        context.UserSettings.Add(new UserSetting(Database.TenantId, User, ConfigurationKeys.Theme, "light", DateTime.UtcNow));
        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
    }

    private UserTenant Tenant => new(Database.TenantId, Database.AgencyId, User);

    private async Task SaveAsync(string? value)
    {
        await using var context = Database.CreateAppContext();
        await new SetMySettingsHandler(context, Tenant, new Person()).Handle(Theme(value), CancellationToken.None);
    }

    /// <summary>Saves <paramref name="first"/>, with <paramref name="rival"/> saved on another connection in the middle of it.</summary>
    private async Task<MySettingsDto> RaceAsync(string? first, string? rival)
    {
        var interceptor = new RivalBeforeSave(() => SaveAsync(rival));
        await using var context = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).AddInterceptors(interceptor).Options,
            new TestTenantProvider(Database.TenantId, Database.AgencyId), new TestDomainEventDispatcher());
        try
        {
            return await new SetMySettingsHandler(context, Tenant, new Person()).Handle(Theme(first), CancellationToken.None);
        }
        finally
        {
            Assert.True(interceptor.Ran);
        }
    }

    private async Task<List<string>> StoredAsync()
    {
        await using var context = Database.CreateAppContext();
        return await context.UserSettings.Where(s => s.UserId == User).Select(s => s.Value).ToListAsync();
    }

    private sealed class RivalBeforeSave(Func<Task> rival) : SaveChangesInterceptor
    {
        public bool Ran { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!Ran)
            {
                Ran = true;
                await rival();
            }
            return result;
        }
    }

    private sealed class UserTenant(Guid jurisdictionId, Guid agencyId, Guid userId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => jurisdictionId;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => userId;
        public void SetJurisdictionId(Guid id) { }
    }

    private sealed class Person : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => true;
        public bool IsDemoUser => false;
    }
}
