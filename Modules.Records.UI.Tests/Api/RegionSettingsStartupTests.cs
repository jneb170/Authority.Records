using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 3.11 PRs 4a, 5 and 9a through the real host: <c>Program</c> copies each region's settings to their own table before it
/// serves anyone, takes away the agency rows that no agency could have set, and copies people's own shortcuts to their settings. Every reader has moved to that table, so a start without the step would switch a region's shortcuts, name
/// linking and close rules back to the defaults. What the steps do is <c>RegionSettingsCopyTests</c>',
/// <c>StrayRegionSettingRowsTests</c>' and <c>OwnShortcutsCopyTests</c>' to show.
/// </summary>
public sealed class RegionSettingsStartupTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task The_host_has_copied_the_regions_settings_when_it_starts()
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var done = await db.Set<CompletedDataStep>().AsNoTracking().Select(s => s.Key).ToListAsync();
        Assert.Contains(RegionSettingsCopy.StepKey, done);
        Assert.Contains(StrayRegionSettingRows.StepKey, done);
        Assert.Contains(OwnShortcutsCopy.StepKey, done);
    }
}
