using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Tests.Roles;
using Shared.Infrastructure;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>The agency's user list (unit personnel and members), read from the real Identity tables.</summary>
public sealed class UserDirectoryTests : IDisposable
{
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Jurisdiction = Guid.NewGuid();

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;

    public UserDirectoryTests() : this(null) { }

    private UserDirectoryTests(string? configuredDemoEmail)
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
            configuredDemoEmail is null ? [] : [new(DemoUserMatching.LoginEmailConfigKey, configuredDemoEmail)]).Build());
        services.AddHttpContextAccessor();
        services.AddDbContext<AuthDbContext>(o => o.UseSqlite(_connection));
        services.AddRecordsIdentity();
        services.AddSingleton<IUserOrganization>(new AgencyDays());
        services.AddSingleton<IAgencyRolePermissions, DefaultRolesAlone>();
        services.AddScoped<IUserDirectory, UserDirectory>();
        services.AddScoped<IRecordsCustodians, RecordsCustodians>();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task The_shared_demo_account_is_left_out_while_a_real_user_with_its_role_is_listed()
    {
        var real = await CreateUserAsync("Pat", "Lee", RoleNames.Supervisor, "pat.lee@example.com");
        var shared = await CreateUserAsync("Demo", "User", RoleNames.Supervisor, DemoUserMatching.DefaultDemoEmail);

        using var scope = _provider.CreateScope();
        var directory = scope.ServiceProvider.GetRequiredService<IUserDirectory>();

        var ids = (await directory.GetAgencyUsersAsync(Agency)).Select(u => u.UserId).ToList();
        Assert.Contains(real, ids);
        Assert.DoesNotContain(shared, ids);
    }

    [Fact]
    public async Task A_configured_demo_email_is_the_one_left_out()
    {
        using var configured = new UserDirectoryTests("shared@demo.example.com");
        var shared = await configured.CreateUserAsync("Demo", "User", RoleNames.Supervisor, "shared@demo.example.com");
        var other = await configured.CreateUserAsync("Pat", "Lee", RoleNames.Supervisor, DemoUserMatching.DefaultDemoEmail);

        using var scope = configured._provider.CreateScope();
        var ids = (await scope.ServiceProvider.GetRequiredService<IUserDirectory>().GetAgencyUsersAsync(Agency)).Select(u => u.UserId).ToList();
        Assert.DoesNotContain(shared, ids);
        Assert.Contains(other, ids);
    }

    [Fact]
    public async Task A_member_with_no_home_agency_is_listed_as_one()
    {
        // A jurisdiction admin (roadmap 1.26) has no home agency and is a member of each agency they set up (1.3 PR 7a).
        var home = await CreateUserAsync("Pat", "Lee", RoleNames.Admin, "pat.lee@example.com");
        var member = await CreateUserAsync("Jo", "Reyes", RoleNames.Admin, "jo.reyes@example.com", homeAgency: Guid.Empty);
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            db.UserAgencies.Add(ApplicationUserAgency.Create(member.ToString(), Agency));
            await db.SaveChangesAsync();
        }

        using var read = _provider.CreateScope();
        var users = await read.ServiceProvider.GetRequiredService<IUserDirectory>().GetAgencyUsersAsync(Agency);

        Assert.True(users.Single(u => u.UserId == home).HasHomeAgency);
        Assert.False(users.Single(u => u.UserId == member).HasHomeAgency);
        Assert.All(users, u => Assert.Equal(Jurisdiction, u.JurisdictionId));
    }

    /// <summary>3.3, B2: a custodian of records is an active account of the agency in the role; the demo's shared account is none.</summary>
    [Fact]
    public async Task The_custodians_of_records_are_the_agencys_active_accounts_in_the_role()
    {
        async Task<int> CountAsync(Guid jurisdiction, Guid agency)
        {
            using var scope = _provider.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IRecordsCustodians>().CountAsync(jurisdiction, agency);
        }
        await CreateUserAsync("Demo", "User", RoleNames.CustodianOfRecords, DemoUserMatching.DefaultDemoEmail);
        await CreateUserAsync("Pat", "Lee", RoleNames.Records, "pat.lee@example.com");
        await CreateUserAsync("Kim", "Vale", RoleNames.CustodianOfRecords, "kim.vale@example.com", homeAgency: Guid.NewGuid());
        Assert.Equal(0, await CountAsync(Jurisdiction, Agency));

        var custodian = await CreateUserAsync("Jo", "Reyes", RoleNames.CustodianOfRecords, "jo.reyes@example.com");
        Assert.Equal(1, await CountAsync(Jurisdiction, Agency));
        Assert.Equal(0, await CountAsync(Guid.NewGuid(), Agency));
        Assert.Equal(0, await CountAsync(Jurisdiction, Guid.Empty));

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            (await db.Users.SingleAsync(u => u.Id == custodian.ToString())).IsActive = false;
            await db.SaveChangesAsync();
        }
        Assert.Equal(0, await CountAsync(Jurisdiction, Agency));
    }

    private async Task<Guid> CreateUserAsync(string first, string last, string role, string email, Guid? homeAgency = null)
    {
        using var scope = _provider.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        if (!await roles.RoleExistsAsync(role))
            await roles.CreateAsync(new IdentityRole(role));

        var user = new ApplicationUser
        {
            UserName = email, Email = email, FirstName = first, LastName = last, IsActive = true, AgencyId = homeAgency ?? Agency, JurisdictionId = Jurisdiction,
        };
        var created = await users.CreateAsync(user);
        Assert.True(created.Succeeded, string.Join("; ", created.Errors.Select(e => e.Description)));
        await users.AddToRoleAsync(user, role);
        return Guid.Parse(user.Id);
    }

    [Fact]
    public async Task Each_user_is_listed_with_the_roles_they_hold_in_the_agency()
    {
        // Roadmap 1.3R, R12: as IUserAgencyRoles answers, so a retired role is not among them, for a member as for a home agency.
        var clerk = await CreateUserAsync("Rae", "Clerk", RoleNames.Records, "rae@example.com");
        var evidence = await CreateUserAsync("Eve", "Tech", DefaultRolesAlone.Retired, "eve@example.com");
        var member = await CreateUserAsync("Moe", "Member", RoleNames.Officer, "moe@example.com", homeAgency: Guid.NewGuid());
        using (var write = _provider.CreateScope())
        {
            var db = write.ServiceProvider.GetRequiredService<AuthDbContext>();
            db.UserAgencies.Add(ApplicationUserAgency.Create(member.ToString(), Agency));
            await db.SaveChangesAsync();
        }

        using var scope = _provider.CreateScope();
        var users = await scope.ServiceProvider.GetRequiredService<IUserDirectory>().GetAgencyUsersAsync(Agency);

        Assert.Equal([RoleNames.Records], users.Single(u => u.UserId == clerk).Roles);
        Assert.Empty(users.Single(u => u.UserId == evidence).Roles);
        Assert.Equal([RoleNames.Officer], users.Single(u => u.UserId == member).Roles);
    }

    /// <summary>Every agency holds the default roles, less one it retired.</summary>
    private sealed class DefaultRolesAlone : IAgencyRolePermissions
    {
        public const string Retired = RoleNames.EvidenceTechnician;

        public IReadOnlyList<string> ActiveRoles(Guid agencyId) => [.. RoleNames.Agency.Where(r => r != Retired)];

        public IReadOnlySet<string> For(Guid agencyId, string role) => RolePermissions.For(role);

        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) => RolePermissions.IsGranted(permission, isInRole);

        public void Invalidate(Guid agencyId) { }
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }
}
