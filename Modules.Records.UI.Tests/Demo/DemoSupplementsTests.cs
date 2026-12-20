using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Demo;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// The demo's backup officer's supplement (post-MVP item 3, PR 2, <see cref="DemoSupplements"/>) through the real host: a fresh
/// database's closed taproom report holds Ofc. Ramirez's statement, written by him as its assisting officer and waiting for
/// review, which a visitor finds among the supplements awaiting their review; a later start writes no second one.
/// </summary>
public sealed class DemoSupplementsTests(DemoDatasetSeedTests.SeededHost host) : IClassFixture<DemoDatasetSeedTests.SeededHost>
{
    [Fact]
    public async Task The_closed_taproom_report_holds_the_backup_officers_supplement_waiting_for_review()
    {
        var (jurisdictionId, agencyId) = await DemoAgencyAsync();
        var ramirez = await InScopeAsync(async sp =>
            Guid.Parse((await sp.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(DemoOfficers.Ramirez.Email))!.Id));

        var seeded = await SeededAsync(agencyId);
        var link = Assert.Single(seeded);
        Assert.Equal((ramirez, ReviewStatuses.Pending), (link.LinkedByUserId, link.ReviewStatus));
        Assert.Equal("Closed", link.Status);

        using var visitor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agencyId, jurisdictionId: jurisdictionId));
        var awaiting = (await JsonAsync(await visitor.GetAsync("/api/v1/incidents/reviews/supplements/awaiting")))
            .GetProperty("items").EnumerateArray().ToList();
        var item = Assert.Single(awaiting, i => i.GetProperty("narrativeId").GetGuid() == link.NarrativeId);
        Assert.Equal((DemoSupplements.ReportNumber, DemoSupplements.Title),
            (item.GetProperty("incidentNum").GetString(), item.GetProperty("title").GetString()));

        // A later start (a deploy that keeps the data) writes no second one.
        await DemoSeeder.SeedAsync(host.Services, host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoSupplementsTests)));
        Assert.Single(await SeededAsync(agencyId));
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("supplement", StringComparison.OrdinalIgnoreCase));
    }

    private Task<List<(Guid NarrativeId, Guid LinkedByUserId, string ReviewStatus, string Status)>> SeededAsync(Guid agencyId) =>
        InScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var report = await db.Incidents.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(i => i.AgencyId == agencyId && i.IncidentNum == DemoSupplements.ReportNumber);
            var rows = await db.NarrativeLinks.IgnoreQueryFilters().AsNoTracking()
                .Where(l => l.OwnerId == report.Id && l.IsSupplement)
                .Join(db.Narratives.IgnoreQueryFilters().AsNoTracking().Where(n => n.Title == DemoSupplements.Title),
                    l => l.NarrativeId, n => n.Id, (l, n) => new { l.NarrativeId, l.LinkedByUserId, l.ReviewStatus })
                .ToListAsync();
            return rows.Select(r => (r.NarrativeId, r.LinkedByUserId, r.ReviewStatus, report.Status.ToString())).ToList();
        });

    private async Task<(Guid JurisdictionId, Guid AgencyId)> DemoAgencyAsync()
    {
        using var scope = host.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var jurisdiction = await auth.Jurisdictions.IgnoreQueryFilters().SingleAsync(j => j.Code == DemoUserDefaults.JurisdictionCode);
        var agency = await auth.Agencies.IgnoreQueryFilters()
            .SingleAsync(a => a.JurisdictionId == jurisdiction.Id && a.Code == DemoUserDefaults.AgencyCode);
        return (jurisdiction.Id, agency.Id);
    }

    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        using var scope = host.Services.CreateScope();
        return await work(scope.ServiceProvider);
    }
}
