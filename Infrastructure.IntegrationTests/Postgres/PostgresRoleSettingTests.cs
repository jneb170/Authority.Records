using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.ByRole;
using Modules.Records.Application.Configurations.Mine;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// What an agency gives a role (roadmap 3.11 PR 10) on a real PostgreSQL built by the migrations: two administrators saving the same
/// role's value at the same moment, the same chain of layers as SQLite reads, and the lock column beside an image that does not know it.
/// </summary>
public sealed class PostgresRoleSettingTests : IDisposable
{
    private const string Screen = ConfigurationKeys.StartingScreen;
    private readonly PostgresTestDatabase? _database;
    private static readonly Guid User = Guid.NewGuid();

    public PostgresRoleSettingTests()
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

    [PostgresFact]
    public async Task A_role_first_given_a_value_twice_at_once_keeps_the_first_and_refuses_the_other()
    {
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => RaceAsync(first: StartingScreens.FirstList, rival: StartingScreens.Search));

        Assert.Equal([StartingScreens.Search], await StoredAsync());
    }

    [PostgresFact]
    public async Task A_roles_value_changed_twice_at_once_keeps_the_first_and_refuses_the_other()
    {
        await GiveAsync(StartingScreens.Home);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => RaceAsync(first: StartingScreens.FirstList, rival: StartingScreens.Search));

        Assert.Equal([StartingScreens.Search], await StoredAsync());
    }

    /// <summary>The whole chain in PostgreSQL: the role's value, one taken away and given again, and the agency's lock over it.</summary>
    [PostgresFact]
    public async Task The_people_of_a_role_have_its_value_until_the_agency_locks_its_own()
    {
        await GiveAsync(StartingScreens.Home);
        await using (var context = Database.CreateAppContext())
            await new ResetRoleSettingHandler(context, Tenant, new DefaultRoles()).Handle(new ResetRoleSettingCommand(RoleNames.Records, Screen), CancellationToken.None);
        Assert.Empty(await StoredAsync());
        Assert.Equal(SettingSource.Default, (await MineAsync()).Source);
        await GiveAsync(StartingScreens.Search);
        Assert.Equal((StartingScreens.Search, SettingSource.Role), ((await MineAsync()).Value, (await MineAsync()).Source));

        await using (var context = Database.CreateAppContext())
        {
            context.AgencyConfigurations.Add(new AgencyConfiguration(Database.TenantId, Database.AgencyId, Screen, StartingScreens.FirstList, locked: true));
            await context.SaveChangesAsync();
        }
        Assert.Equal((StartingScreens.FirstList, SettingSource.Agency, SettingSource.Agency),
            ((await MineAsync()).Value, (await MineAsync()).Source, (await MineAsync()).LockedBy));
    }

    /// <summary>Several merges can deploy together and a deploy can roll back: an image from before the lock still saves a setting.</summary>
    [PostgresFact]
    public async Task A_setting_saved_by_the_image_before_the_lock_is_not_locked()
    {
        await using var context = Database.CreateAppContext();
        context.AgencyConfigurations.Add(new AgencyConfiguration(Database.TenantId, Database.AgencyId, Screen, StartingScreens.Search, locked: true));
        await context.SaveChangesAsync();
        // The row as that image writes it: every column it knows, which is all but the lock.
        var columns = context.Model.FindEntityType(typeof(AgencyConfiguration))!.GetProperties()
            .Select(p => p.GetColumnName()).Where(c => c != nameof(AgencyConfiguration.Locked)).ToList();
        string Copied(string column) => column switch
        {
            nameof(AgencyConfiguration.Id) => "gen_random_uuid()",
            nameof(AgencyConfiguration.AgencyId) => $"'{Guid.NewGuid()}'::uuid",
            _ => $"\"{column}\"",
        };
        var sql = $"INSERT INTO \"AgencyConfigurations\" ({string.Join(", ", columns.Select(c => $"\"{c}\""))}) SELECT {string.Join(", ", columns.Select(Copied))} FROM \"AgencyConfigurations\"";
        Assert.Equal(1, await context.Database.ExecuteSqlRawAsync(sql));

        Assert.Equal([false, true], await context.AgencyConfigurations.IgnoreQueryFilters().AsNoTracking().OrderBy(c => c.Locked).Select(c => c.Locked).ToListAsync());
    }

    private UserTenant Tenant => new(Database.TenantId, Database.AgencyId, User);

    private static SetRoleSettingCommand Value(string value) => new(RoleNames.Records, Screen, value, Locked: false);

    private async Task GiveAsync(string value)
    {
        await using var context = Database.CreateAppContext();
        await new SetRoleSettingHandler(context, Tenant, new DefaultRoles()).Handle(Value(value), CancellationToken.None);
    }

    /// <summary>Gives the role <paramref name="first"/>, with <paramref name="rival"/> given on another connection in the middle of it.</summary>
    private async Task RaceAsync(string first, string rival)
    {
        var interceptor = new RivalBeforeSave(() => GiveAsync(rival));
        await using var context = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).AddInterceptors(interceptor).Options,
            new TestTenantProvider(Database.TenantId, Database.AgencyId), new TestDomainEventDispatcher());
        try
        {
            await new SetRoleSettingHandler(context, Tenant, new DefaultRoles()).Handle(Value(first), CancellationToken.None);
        }
        finally
        {
            Assert.True(interceptor.Ran);
        }
    }

    private async Task<List<string>> StoredAsync()
    {
        await using var context = Database.CreateAppContext();
        return await context.AgencyRoleSettings.Select(s => s.Value).ToListAsync();
    }

    private async Task<MySettingDto> MineAsync()
    {
        await using var context = Database.CreateAppContext();
        var mine = await new GetMySettingsHandler(context, Tenant, new RecordsClerk(), new DefaultRoles()).Handle(new GetMySettingsQuery(), CancellationToken.None);
        return mine.Settings.Single(s => s.Key == Screen);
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

    private sealed class RecordsClerk : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => roleName == RoleNames.Records;
        public bool IsDemoUser => false;
    }

    private sealed class DefaultRoles : IAgencyRolePermissions
    {
        public IReadOnlySet<string> For(Guid agencyId, string role) => RolePermissions.For(role);
        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) => RolePermissions.IsGranted(permission, isInRole);
        public void Invalidate(Guid agencyId) { }
    }
}
