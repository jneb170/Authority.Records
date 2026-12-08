using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Demo;
using Shared.Infrastructure.Persistence;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// The demo's public outputs (roadmap 1.21 PR 10, <see cref="DemoPublicOutputs"/>) through the real host: a visitor (a
/// Supervisor) holds reports.public and the restricted permissions agency-wide, and the agency names Supervisor among its
/// preparers, so one visitor prepares a media blotter and, under the default separation, another issues it and downloads
/// its file; a later start leaves an administrator's change to the setting alone. Its own seeded host, as the test issues.
/// </summary>
public sealed class DemoPublicOutputsTests(DemoDatasetSeedTests.SeededHost host) : IClassFixture<DemoDatasetSeedTests.SeededHost>
{
    [Fact]
    public async Task A_visitor_prepares_a_blotter_and_another_issues_it()
    {
        var (jurisdictionId, agencyId) = await DemoAgencyAsync();
        using var preparer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agencyId, jurisdictionId: jurisdictionId));
        using var issuer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agencyId, jurisdictionId: jurisdictionId));

        var permissions = (await JsonAsync(await preparer.GetAsync("/api/v1/auth/me"))).GetProperty("permissions")
            .EnumerateArray().Select(p => p.GetString()).ToList();
        Assert.Contains(Permissions.ReportsPublic, permissions);
        // Agency-wide, as preparing and issuing need (D37); the rest of the role's grants keep their scopes.
        var grants = await SupervisorGrantsAsync(agencyId);
        Assert.Contains(Permissions.RestrictedJuvenile, grants);
        Assert.Contains(Permissions.RestrictedSensitive, grants);
        Assert.Contains(Permissions.ReportsPublic, grants);
        Assert.Contains($"{Permissions.IncidentWrite}@unit", grants, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("Command,Supervisor", await SettingAsync(agencyId));

        await host.BuildReportFactsAsync(jurisdictionId);
        // A day long before the demo's records: nothing on it, so nothing is held and the issue is certain.
        var prepared = await JsonAsync(await preparer.PostAsync("/api/v1/reports/public-outputs/prepared/blotter", new { date = "2020-01-06" }));
        var id = prepared.GetProperty("id").GetGuid();
        Assert.False(prepared.GetProperty("mayIssue").GetBoolean());
        var read = await JsonAsync(await issuer.GetAsync($"/api/v1/reports/public-outputs/prepared/{id}"));
        Assert.True(read.GetProperty("blotter").GetProperty("mayIssue").GetBoolean());

        var refused = await preparer.PostAsync($"/api/v1/reports/public-outputs/prepared/{id}/issue",
            new { expectedVersion = prepared.GetProperty("version").GetString() });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        var issued = await JsonAsync(await issuer.PostAsync($"/api/v1/reports/public-outputs/prepared/{id}/issue",
            new { expectedVersion = prepared.GetProperty("version").GetString() }));
        var file = await issuer.GetAsync($"/api/v1/reports/issued/{issued.GetProperty("id").GetGuid()}/file");
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);

        // A later start leaves an administrator's change to the setting, and to the role, alone.
        await InScopeAsync(db => db.AgencyConfigurations.IgnoreQueryFilters()
            .Where(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.PublicOutputPreparerRoles)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.Value, "Command")));
        var withoutPublic = string.Join(Modules.Records.Domain.Entities.AgencyRole.Separator,
            grants.Where(g => g != Permissions.ReportsPublic).Order(StringComparer.Ordinal));
        await InScopeAsync(db => db.AgencyRoles.IgnoreQueryFilters()
            .Where(r => r.AgencyId == agencyId && r.RoleName == RoleNames.Supervisor)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.Permissions, withoutPublic)));
        await DemoSeeder.SeedAsync(host.Services, host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoPublicOutputsTests)));
        Assert.Equal("Command", await SettingAsync(agencyId));
        Assert.DoesNotContain(Permissions.ReportsPublic, await SupervisorGrantsAsync(agencyId));
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("media blotter", StringComparison.OrdinalIgnoreCase));
    }

    private Task<string?> SettingAsync(Guid agencyId) => InScopeAsync(db => db.AgencyConfigurations.IgnoreQueryFilters().AsNoTracking()
        .Where(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.PublicOutputPreparerRoles)
        .Select(c => (string?)c.Value).SingleOrDefaultAsync());

    private Task<IReadOnlySet<string>> SupervisorGrantsAsync(Guid agencyId) => InScopeAsync(async db =>
        (await db.AgencyRoles.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.AgencyId == agencyId && r.RoleName == RoleNames.Supervisor))
        .EffectiveGrants(Modules.Records.Application.Roles.RoleGrants.StoredDefaults(RoleNames.Supervisor).ToArray()));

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
