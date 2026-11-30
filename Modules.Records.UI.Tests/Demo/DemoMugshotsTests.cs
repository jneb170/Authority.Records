using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Mugshots;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Demo;
using Shared.Infrastructure.Persistence;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// The demo's placeholder photos (<see cref="DemoMugshots"/>) through the real host: the first start gives five demo
/// names their photos (Carter two, the rest one), each a PNG the image endpoint serves; every later start changes
/// nothing; a name whose photos are gone (a database seeded before the step) gets them on the next start; and a name a
/// visitor already gave a photo is left alone. Its own seeded host, as the test removes and re-adds photos.
/// </summary>
public sealed class DemoMugshotsTests(DemoDatasetSeedTests.SeededHost host) : IClassFixture<DemoDatasetSeedTests.SeededHost>
{
    private static readonly (string Last, int Photos)[] Expected =
        [("Carter", 2), ("Doyle", 1), ("Foster", 1), ("Reyes", 1), ("Simmons", 1)];

    [Fact]
    public async Task The_seed_gives_the_demo_names_photos_once_and_a_later_start_keeps_them()
    {
        var (jurisdictionId, agencyId) = await DemoAgencyAsync();
        using var clerk = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agencyId, jurisdictionId: jurisdictionId));

        Assert.Equal(Expected, await CountsAsync());
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("photos of", StringComparison.Ordinal));

        // The API lists them as the name page reads them: the first is primary, and the image is a PNG.
        var carter = await NameIdAsync("Carter");
        var photos = (await JsonAsync(await clerk.GetAsync($"/api/v1/names/{carter}/mugshots"))).EnumerateArray().ToList();
        Assert.Equal(["carter-front.png", "carter-side.png"], photos.Select(p => p.GetProperty("fileName").GetString()));
        Assert.Equal([true, false], photos.Select(p => p.GetProperty("isPrimary").GetBoolean()));
        var image = await clerk.GetAsync(photos[0].GetProperty("publicUrl").GetString()!);
        image.EnsureSuccessStatusCode();
        Assert.Equal("image/png", image.Content.Headers.ContentType?.MediaType);
        Assert.Equal("image/png", MugshotImages.DetectContentType(await image.Content.ReadAsByteArrayAsync()));

        // The next start finds them and adds nothing.
        var before = await InScopeAsync(db => db.Mugshots.IgnoreQueryFilters().Select(m => m.Id).OrderBy(i => i).ToListAsync());
        await StartAgainAsync();
        Assert.Equal(before, await InScopeAsync(db => db.Mugshots.IgnoreQueryFilters().Select(m => m.Id).OrderBy(i => i).ToListAsync()));
        Assert.Equal(Expected, await CountsAsync());

        // A database seeded before the step (a manual deploy does not reset the demo) gets them on its next start.
        await InScopeAsync(async db =>
        {
            await db.MugshotLinks.IgnoreQueryFilters().ExecuteDeleteAsync();
            return await db.Mugshots.IgnoreQueryFilters().ExecuteDeleteAsync();
        });
        Assert.Empty(await CountsAsync());
        await StartAgainAsync();
        Assert.Equal(Expected, await CountsAsync());

        // A name a visitor gave a photo (here, only one of Carter's kept) is left alone: nothing is added to it.
        var keep = await InScopeAsync(db => db.MugshotLinks.IgnoreQueryFilters().Where(l => l.OwnerId == carter).Select(l => l.MugshotId).FirstAsync());
        await InScopeAsync(async db =>
        {
            await db.MugshotLinks.IgnoreQueryFilters().Where(l => l.OwnerId == carter && l.MugshotId != keep).ExecuteDeleteAsync();
            return 0;
        });
        await StartAgainAsync();
        Assert.Equal(1, (await CountsAsync()).Single(c => c.Last == "Carter").Photos);
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("photos of", StringComparison.Ordinal));
    }

    private Task<Guid> NameIdAsync(string last) => InScopeAsync(db =>
        db.Names.IgnoreQueryFilters().Where(n => n.LastOrBusinessName == last || n.LastOrBusinessName == last.ToUpper()).OrderBy(n => n.RecordNumber).Select(n => n.Id).FirstAsync());

    /// <summary>The photos each seeded name has, for the names that have any.</summary>
    private Task<List<(string Last, int Photos)>> CountsAsync() => InScopeAsync(async db =>
    {
        var rows = await (from l in db.MugshotLinks.IgnoreQueryFilters()
                          join n in db.Names.IgnoreQueryFilters() on l.OwnerId equals n.Id
                          where l.OwnerType == MugshotOwnerTypes.Name
                          select n.LastOrBusinessName).ToListAsync();
        return rows.GroupBy(r => char.ToUpperInvariant(r[0]) + r[1..].ToLowerInvariant())
            .Select(g => (g.Key, g.Count())).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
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

    private Task StartAgainAsync() =>
        DemoSeeder.SeedAsync(host.Services, host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoMugshotsTests)));

    private async Task<T> InScopeAsync<T>(Func<AppDbContext, Task<T>> work)
    {
        using var scope = host.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
}
