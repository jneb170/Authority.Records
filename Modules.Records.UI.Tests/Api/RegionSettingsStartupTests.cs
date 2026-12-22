using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 3.11 PR 4a through the real host: <c>Program</c> copies each region's settings to their own table before it
/// serves anyone. Every reader has moved to that table, so a start without the step would switch a region's shortcuts, name
/// linking and close rules back to the defaults. What the step copies is <c>RegionSettingsCopyTests</c>' to show.
/// </summary>
public sealed class RegionSettingsStartupTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task The_host_has_copied_the_regions_settings_when_it_starts()
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        Assert.True(await db.Set<CompletedDataStep>().AsNoTracking().AnyAsync(s => s.Key == RegionSettingsCopy.StepKey));
    }
}
