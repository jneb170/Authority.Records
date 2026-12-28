using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Shared.Infrastructure;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// The user-role writer of roadmap 1.3 PR 7b (<see cref="UserRoleStore"/>) on the real Identity tables: an account as the
/// role rules read it, an agency's accounts for the last-administrator rule, and a role write (removals first, the security
/// stamp rotated).
/// </summary>
public sealed class UserRoleStoreTests : IDisposable
{
    private static readonly Guid Jurisdiction = Guid.Parse("60000000-0000-0000-0000-000000000001");
    private static readonly Guid OtherJurisdiction = Guid.Parse("60000000-0000-0000-0000-000000000002");
    private static readonly Guid North = Guid.Parse("70000000-0000-0000-0000-000000000001");
    private static readonly Guid South = Guid.Parse("70000000-0000-0000-0000-000000000002");

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;

    public UserRoleStoreTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddHttpContextAccessor();
        services.AddDbContext<AuthDbContext>(o => o.UseSqlite(_connection));
        services.AddRecordsIdentity();
        services.AddScoped<IUserRoleStore, UserRoleStore>();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        db.Database.EnsureCreated();
        db.Agencies.Add(Agency.CreateWithId(North, Jurisdiction, "North", "NOR"));
        db.Agencies.Add(Agency.CreateWithId(South, Jurisdiction, "South", "SOU"));
        db.SaveChanges();
    }

    [Fact]
    public async Task An_account_is_read_with_its_stored_roles_in_a_fixed_order_and_every_agency_it_belongs_to()
    {
        var id = await CreateUserAsync("pat@example.com", North, [RoleNames.Records, RoleNames.Admin], memberOf: [South]);

        var account = await Store().FindAsync(id);

        Assert.NotNull(account);
        Assert.Equal((Jurisdiction, North, true), (account.JurisdictionId!.Value, account.HomeAgencyId, account.IsActive));
        Assert.Equal([RoleNames.Admin, RoleNames.Records], account.Roles);
        Assert.Equal(new[] { North, South }.Order(), account.Agencies);
        Assert.Null(await Store().FindAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Several_accounts_are_read_together_each_as_one_is_read_alone()
    {
        var pat = await CreateUserAsync("pat@example.com", North, [RoleNames.Records, RoleNames.Admin], memberOf: [South]);
        var ja = await CreateUserAsync("ja@example.com", Guid.Empty, [RoleNames.Admin], memberOf: [North], jurisdiction: OtherJurisdiction);
        var left = await CreateUserAsync("left@example.com", South, [], active: false);
        await CreateUserAsync("other@example.com", North, [RoleNames.Admin]);

        var accounts = (await Store().FindManyAsync([pat, ja, left, pat, Guid.NewGuid(), Guid.Empty])).ToDictionary(a => a.UserId);

        Assert.Equal(new[] { pat, ja, left }.Order(), accounts.Keys.Order());
        foreach (var (id, together) in accounts)
            Assert.Equivalent(await Store().FindAsync(id), together, strict: true);
        Assert.Empty(await Store().FindManyAsync([]));
    }

    [Fact]
    public async Task An_agencys_accounts_are_its_home_users_and_members_of_its_jurisdiction_with_the_shared_demo_account_but_no_visitor()
    {
        var home = await CreateUserAsync("home@example.com", North, [RoleNames.Admin]);
        var member = await CreateUserAsync("member@example.com", South, [RoleNames.Admin], memberOf: [North]);
        var jurisdictionAdmin = await CreateUserAsync("ja@example.com", Guid.Empty, [RoleNames.Admin], memberOf: [North]);
        var inactive = await CreateUserAsync("inactive@example.com", North, [RoleNames.Admin], active: false);
        var shared = await CreateUserAsync(DemoUserMatching.DefaultDemoEmail, North, [RoleNames.Admin]);
        var visitor = await CreateUserAsync("visitor@example.com", North, [RoleNames.Admin], visitor: true);
        var foreign = await CreateUserAsync("foreign@example.com", North, [RoleNames.Admin], jurisdiction: OtherJurisdiction);
        await CreateUserAsync("south@example.com", South, [RoleNames.Admin]);

        var accounts = await Store().GetAgencyAccountsAsync(North);

        Assert.Equal(new[] { home, member, jurisdictionAdmin, inactive, shared }.Order(), accounts.Select(a => a.UserId).Order());
        Assert.DoesNotContain(accounts, a => a.UserId == visitor || a.UserId == foreign);
        Assert.Equal(Guid.Empty, accounts.Single(a => a.UserId == jurisdictionAdmin).HomeAgencyId);
        Assert.False(accounts.Single(a => a.UserId == inactive).IsActive);
        Assert.Empty(await Store().GetAgencyAccountsAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task A_role_write_takes_roles_away_then_gives_them_and_ends_the_users_sessions()
    {
        var id = await CreateUserAsync("lee@example.com", North, [RoleNames.Officer, RoleNames.Records]);
        var before = await StampOfAsync(id);

        Assert.Empty(await Store().SetRolesAsync(id, [RoleNames.Records], [RoleNames.Supervisor]));

        Assert.Equal([RoleNames.Supervisor, RoleNames.Officer], (await Store().FindAsync(id))!.Roles);
        Assert.NotEqual(before, await StampOfAsync(id));
        Assert.Equal("UserNotFound", Assert.Single(await Store().SetRolesAsync(Guid.NewGuid(), [], [RoleNames.Officer])).Code);
    }

    private static readonly DateOnly Today = new(2026, 12, 14);

    private IUserRoleStore Store() => _provider.GetRequiredService<IUserRoleStore>();

    [Fact]
    public async Task A_roles_holders_are_every_account_of_the_agency_holding_it_visitors_and_inactive_ones_included_named_never_by_email()
    {
        // Roadmap 1.3R PR 3a (R5): retiring a role is refused while anyone holds it.
        var home = await CreateUserAsync("home@example.com", North, [RoleNames.Records]);
        var member = await CreateUserAsync("member@example.com", South, [RoleNames.Records], memberOf: [North]);
        var inactive = await CreateUserAsync("inactive@example.com", North, [RoleNames.Records], active: false);
        var visitor = await CreateUserAsync("visitor@example.com", North, [RoleNames.Records], visitor: true);
        await CreateUserAsync("officer@example.com", North, [RoleNames.Officer]);
        await CreateUserAsync("south@example.com", South, [RoleNames.Records]);
        await CreateUserAsync("foreign@example.com", North, [RoleNames.Records], jurisdiction: OtherJurisdiction);

        var holders = await Store().GetRoleHoldersAsync(North, RoleNames.Records, Today);

        Assert.Equal(new[] { home, member, inactive, visitor }.Order(), holders.Select(h => h.UserId).Order());
        Assert.All(holders, h => Assert.Equal("First Last", h.Name));
        Assert.Empty(await Store().GetRoleHoldersAsync(North, RoleNames.Dispatcher, Today));
        Assert.Empty(await Store().GetRoleHoldersAsync(Guid.NewGuid(), RoleNames.Records, Today));
    }

    [Fact]
    public async Task The_accounts_without_a_home_agency_are_read_in_every_jurisdiction_with_their_memberships_and_nobody_with_one()
    {
        // Roadmap 3.11 PR 13c: only a Super user manages these (1.3, D37).
        var region = Shared.Infrastructure.Identity.Jurisdiction.Create("Travis County", "TX", "TRV");
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            db.Jurisdictions.Add(region);
            await db.SaveChangesAsync();
        }
        var administrator = await CreateUserAsync("ja@example.com", Guid.Empty, [RoleNames.Admin], memberOf: [North], jurisdiction: region.Id);
        var former = await CreateUserAsync("former@example.com", Guid.Empty, [], active: false, jurisdiction: OtherJurisdiction);
        await CreateUserAsync("officer@example.com", North, [RoleNames.Officer], memberOf: [South]);

        var accounts = (await Store().GetAccountsWithoutHomeAgencyAsync()).ToDictionary(a => a.Account.UserId);

        Assert.Equal(new[] { administrator, former }.Order(), accounts.Keys.Order());
        var (theirs, name, email, jurisdiction) = accounts[administrator];
        Assert.Equal(("First Last", "ja@example.com", "Travis County"), (name, email, jurisdiction));
        Assert.Equal((region.Id, Guid.Empty, true), (theirs.JurisdictionId!.Value, theirs.HomeAgencyId, theirs.IsActive));
        Assert.Equal([RoleNames.Admin], theirs.Roles);
        Assert.Equal([North], theirs.Agencies);
        Assert.Null(accounts[former].Jurisdiction); // its jurisdiction is not there
        Assert.False(accounts[former].Account.IsActive);
        Assert.Empty(accounts[former].Account.Roles);
    }

    private async Task<string?> StampOfAsync(Guid id)
    {
        using var scope = _provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return await users.GetSecurityStampAsync((await users.FindByIdAsync(id.ToString()))!);
    }

    private async Task<Guid> CreateUserAsync(
        string email, Guid homeAgency, string[] roles, Guid[]? memberOf = null, bool active = true, bool visitor = false,
        Guid? jurisdiction = null)
    {
        using var scope = _provider.CreateScope();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        foreach (var role in RoleNames.All)
            if (!await roleManager.RoleExistsAsync(role))
                await roleManager.CreateAsync(new IdentityRole(role));

        var user = new ApplicationUser
        {
            UserName = email, Email = email, FirstName = "First", LastName = "Last", IsActive = active, AgencyId = homeAgency,
            JurisdictionId = jurisdiction ?? Jurisdiction,
        };
        var created = await users.CreateAsync(user);
        Assert.True(created.Succeeded, string.Join("; ", created.Errors.Select(e => e.Description)));
        await users.AddToRolesAsync(user, roles);
        if (visitor)
            await users.AddClaimAsync(user, new Claim(DemoUserMatching.DemoVisitorClaimType, "true"));
        if (memberOf is { Length: > 0 })
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            db.UserAgencies.AddRange(memberOf.Select(a => ApplicationUserAgency.Create(user.Id, a)));
            await db.SaveChangesAsync();
        }
        return Guid.Parse(user.Id);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }
}
