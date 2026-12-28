using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 3.11 PR 5 through the real host: before it serves anyone, <c>Program</c> takes away the agency rows that no agency could
/// have set, which would otherwise come into use with nobody having chosen them. What the step does is
/// <c>StrayRegionSettingRowsTests</c>' to show.
/// </summary>
public sealed class RegionSettingsStartupTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task The_host_has_taken_the_stray_rows_away_when_it_starts()
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var done = await db.Set<CompletedDataStep>().AsNoTracking().Select(s => s.Key).ToListAsync();
        Assert.Contains(StrayRegionSettingRows.StepKey, done);
    }
}
