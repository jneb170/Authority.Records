using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.UI.Demo;
using Shared.Infrastructure.Persistence;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// The demo agency's own role (roadmap 1.3R PR 3a, <see cref="DemoRoles"/>) through the real host: a fresh database gets one
/// "Reserve officer", a copy of Officer without <c>case.work</c>, based on Officer, held by nobody and listed for the demo
/// administrator; its making is audited; and a later start adds no second one.
/// </summary>
public sealed class DemoRolesTests(DemoDatasetSeedTests.SeededHost host) : IClassFixture<DemoDatasetSeedTests.SeededHost>
{
    [Fact]
    public async Task A_fresh_database_gets_one_reserve_officer_role_copied_from_officer_without_case_work_held_by_nobody()
    {
        var (jurisdictionId, agencyId) = await DemoAgencyAsync();
        var row = Assert.Single(await ReserveRowsAsync(agencyId));
        Assert.True(AgencyRoleNames.IsCustomKey(row.RoleName), row.RoleName);
        Assert.Equal((AgencyRoleKind.Custom, RoleNames.Officer, false), (row.Kind, row.BasedOn, row.IsRetired));

        var officer = RoleGrants.StoredDefaults(RoleNames.Officer);
        var held = RoleGrants.Stored(RoleGrants.Held(row.RoleName, row));
        Assert.True(held.SetEquals(officer.Where(g => AgencyRole.PermissionOf(g) != Permissions.CaseWork)));
        Assert.Contains(officer, g => AgencyRole.PermissionOf(g) == Permissions.CaseWork);
        Assert.Contains($"{Permissions.IncidentWrite}@own", held);
        Assert.Null(PermissionCatalog.MissingRequirements(held.Select(AgencyRole.PermissionOf)));

        // The demo administrator sees it; a role nobody holds until somebody gives it to them (1.3R PR 5b).
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agencyId, jurisdictionId: jurisdictionId));
        var listed = (await JsonAsync(await admin.GetAsync("/api/v1/roles"))).GetProperty("roles").EnumerateArray()
            .Single(r => r.GetProperty("name").GetString() == row.RoleName);
        Assert.Equal(("Custom", DemoRoles.ReserveOfficerName), (listed.GetProperty("kind").GetString(), listed.GetProperty("displayName").GetString()));
        Assert.Equal(1, await InScopeAsync(db => db.AuditLogReadModels.IgnoreQueryFilters()
            .CountAsync(a => a.RecordType == "Role" && a.ActionType == "Created" && a.Message.StartsWith("Role " + row.RoleName))));

        // A later start adds none.
        await DemoSeeder.SeedAsync(host.Services, host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoRolesTests)));
        Assert.Equal(row.RoleName, Assert.Single(await ReserveRowsAsync(agencyId)).RoleName);
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("reserve officer", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Roadmap 3.11 PR 11: the dispatchers start on Search, the visitors' role has nothing, and a value taken away since stays away.
    /// The records clerks have none: their home page holds their queues (Documents/specs/web-home.md).
    /// </summary>
    [Fact]
    public async Task The_dispatchers_are_given_a_starting_screen_once()
    {
        var (jurisdictionId, agencyId) = await DemoAgencyAsync();
        Task<List<AgencyRoleSetting>> RowsAsync() => InScopeAsync(db => db.AgencyRoleSettings.IgnoreQueryFilters().AsNoTracking().Where(s => s.AgencyId == agencyId).ToListAsync());
        var given = Assert.Single(await RowsAsync());
        Assert.Equal((RoleNames.Dispatcher, ConfigurationKeys.StartingScreen, StartingScreens.Search, false, false),
            (given.RoleName, given.Key, given.Value, given.Locked, given.IsDeleted));

        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agencyId, jurisdictionId: jurisdictionId));
        Assert.Equal(System.Net.HttpStatusCode.NoContent,
            (await admin.DeleteAsync($"/api/v1/roles/{RoleNames.Dispatcher}/settings/{ConfigurationKeys.StartingScreen}")).StatusCode);
        await DemoSeeder.SeedAsync(host.Services, host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoRolesTests)));
        Assert.True(Assert.Single(await RowsAsync()).IsDeleted);
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("starting screen", StringComparison.OrdinalIgnoreCase));
    }

    private Task<List<AgencyRole>> ReserveRowsAsync(Guid agencyId) => InScopeAsync(db => db.AgencyRoles.IgnoreQueryFilters().AsNoTracking()
        .Where(r => r.AgencyId == agencyId && r.Kind == AgencyRoleKind.Custom && r.DisplayName == DemoRoles.ReserveOfficerName)
        .ToListAsync());

    private async Task<(Guid JurisdictionId, Guid AgencyId)> DemoAgencyAsync()
    {
        using var scope = host.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var jurisdiction = await auth.Jurisdictions.IgnoreQueryFilters().SingleAsync(j => j.Code == DemoUserDefaults.JurisdictionCode);
        var agency = await auth.Agencies.IgnoreQueryFilters()
            .SingleAsync(a => a.JurisdictionId == jurisdiction.Id && a.Code == DemoUserDefaults.AgencyCode);
        return (jurisdiction.Id, agency.Id);
    }

    private async Task<T> InScopeAsync<T>(Func<AppDbContext, Task<T>> work)
    {
        using var scope = host.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
}
