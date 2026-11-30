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

/// <summary>Who can hold a case, read from the real Identity tables.</summary>
public sealed class CaseAssigneeDirectoryTests : IDisposable
{
    private static readonly Guid AgencyA = Guid.NewGuid();
    private static readonly Guid AgencyB = Guid.NewGuid();

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly OfficersWithoutCaseWork _roles = new();

    public CaseAssigneeDirectoryTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddHttpContextAccessor();
        services.AddDbContext<AuthDbContext>(o => o.UseSqlite(_connection));
        services.AddRecordsIdentity();
        services.AddSingleton<IAgencyRolePermissions>(_roles);
        services.AddScoped<ICaseAssigneeDirectory, CaseAssigneeDirectory>();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task Lists_active_case_holders_of_the_agency_investigators_first()
    {
        var detective = await CreateUserAsync("Dana", "Whitfield", AgencyA, RoleNames.Investigator);
        var officer   = await CreateUserAsync("Alex", "Moreno", AgencyA, RoleNames.Officer);
        var sergeant  = await CreateUserAsync("Pat", "Lee", AgencyA, RoleNames.Supervisor);
        await CreateUserAsync("Dee", "Dispatch", AgencyA, RoleNames.Dispatcher);
        await CreateUserAsync("Ann", "Admin", AgencyA, RoleNames.Admin);
        await CreateUserAsync("Ina", "Active", AgencyA, RoleNames.Investigator, isActive: false);
        await CreateUserAsync("Bob", "Other", AgencyB, RoleNames.Investigator);

        using var scope = _provider.CreateScope();
        var directory = scope.ServiceProvider.GetRequiredService<ICaseAssigneeDirectory>();

        var list = await directory.GetAssigneesAsync(AgencyA);

        Assert.Equal([detective, officer, sergeant], list.Select(a => a.UserId));
        Assert.Equal("Dana Whitfield", list[0].DisplayName);
        Assert.Equal(RoleNames.Investigator, list[0].Role);
    }

    [Fact]
    public async Task Membership_through_another_agency_counts()
    {
        var detective = await CreateUserAsync("Dana", "Whitfield", AgencyB, RoleNames.Investigator);
        using (var scope = _provider.CreateScope())
        {
            var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            auth.UserAgencies.Add(ApplicationUserAgency.Create(detective.ToString(), AgencyA));
            await auth.SaveChangesAsync();
        }

        using var s = _provider.CreateScope();
        var directory = s.ServiceProvider.GetRequiredService<ICaseAssigneeDirectory>();
        Assert.True(await directory.CanHoldCasesAsync(detective, AgencyA));
        Assert.Contains(await directory.GetAssigneesAsync(AgencyA), a => a.UserId == detective);
    }

    [Fact]
    public async Task Inactive_wrong_role_or_other_agency_cannot_hold_cases()
    {
        var inactive   = await CreateUserAsync("Ina", "Active", AgencyA, RoleNames.Investigator, isActive: false);
        var dispatcher = await CreateUserAsync("Dee", "Dispatch", AgencyA, RoleNames.Dispatcher);
        var other      = await CreateUserAsync("Bob", "Other", AgencyB, RoleNames.Investigator);

        using var scope = _provider.CreateScope();
        var directory = scope.ServiceProvider.GetRequiredService<ICaseAssigneeDirectory>();

        Assert.False(await directory.CanHoldCasesAsync(inactive, AgencyA));
        Assert.False(await directory.CanHoldCasesAsync(dispatcher, AgencyA));
        Assert.False(await directory.CanHoldCasesAsync(other, AgencyA));
        Assert.False(await directory.CanHoldCasesAsync(Guid.NewGuid(), AgencyA));
    }

    [Fact]
    public async Task Demo_visitors_can_hold_cases_but_are_not_listed()
    {
        var visitor = await CreateUserAsync("Demo", "Visitor 0001", AgencyA, RoleNames.Supervisor);
        using (var scope = _provider.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await users.FindByIdAsync(visitor.ToString());
            await users.AddClaimAsync(user!, new Claim(DemoUserMatching.DemoVisitorClaimType, "2026-11-22T00:00:00Z"));
        }

        using var s = _provider.CreateScope();
        var directory = s.ServiceProvider.GetRequiredService<ICaseAssigneeDirectory>();
        Assert.True(await directory.CanHoldCasesAsync(visitor, AgencyA));
        Assert.DoesNotContain(await directory.GetAssigneesAsync(AgencyA), a => a.UserId == visitor);
    }

    [Fact]
    public async Task The_shared_demo_account_can_hold_cases_but_is_not_listed_while_a_real_user_with_its_role_is()
    {
        var real = await CreateUserAsync("Pat", "Lee", AgencyA, RoleNames.Supervisor);
        var shared = await CreateUserAsync("Demo", "User", AgencyA, RoleNames.Supervisor, email: DemoUserMatching.DefaultDemoEmail);

        using var s = _provider.CreateScope();
        var directory = s.ServiceProvider.GetRequiredService<ICaseAssigneeDirectory>();
        Assert.True(await directory.CanHoldCasesAsync(shared, AgencyA));
        Assert.Equal([real], (await directory.GetAssigneesAsync(AgencyA)).Select(a => a.UserId));
    }

    [Fact]
    public async Task A_role_the_agency_took_case_work_from_is_not_offered()
    {
        var officer = await CreateUserAsync("Alex", "Moreno", AgencyA, RoleNames.Officer);
        var detective = await CreateUserAsync("Dana", "Whitfield", AgencyA, RoleNames.Investigator);
        _roles.Agency = AgencyA;

        using var scope = _provider.CreateScope();
        var directory = scope.ServiceProvider.GetRequiredService<ICaseAssigneeDirectory>();
        Assert.Equal([detective], (await directory.GetAssigneesAsync(AgencyA)).Select(a => a.UserId));
        Assert.False(await directory.CanHoldCasesAsync(officer, AgencyA));
    }

    /// <summary>Default roles, except that officers in <see cref="Agency"/> may not work cases.</summary>
    private sealed class OfficersWithoutCaseWork : IAgencyRolePermissions
    {
        public Guid Agency { get; set; }

        public IReadOnlySet<string> For(Guid agencyId, string role) =>
            agencyId == Agency && role == RoleNames.Officer
                ? RolePermissions.For(role).Where(p => p != Permissions.CaseWork).ToHashSet()
                : RolePermissions.For(role);

        public bool IsGranted(Guid agencyId, Guid userId, string permission, Func<string, bool> isInRole) => IsGranted(agencyId, permission, isInRole);


        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) =>
            RoleNames.All.Any(r => isInRole(r) && For(agencyId, r).Contains(permission));

        public void Invalidate(Guid agencyId) { }
    }

    private async Task<Guid> CreateUserAsync(string first, string last, Guid agencyId, string role, bool isActive = true, string? email = null)
    {
        using var scope = _provider.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        if (!await roles.RoleExistsAsync(role))
            await roles.CreateAsync(new IdentityRole(role));

        email ??= $"{first}.{last.Replace(" ", "")}.{Guid.NewGuid():N}@example.com".ToLowerInvariant();
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            FirstName = first,
            LastName = last,
            IsActive = isActive,
            AgencyId = agencyId,
        };
        var created = await users.CreateAsync(user);
        Assert.True(created.Succeeded, string.Join("; ", created.Errors.Select(e => e.Description)));
        await users.AddToRoleAsync(user, role);
        return Guid.Parse(user.Id);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }
}
