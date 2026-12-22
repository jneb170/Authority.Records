using Microsoft.Extensions.DependencyInjection;
using Modules.Records.UI.Endpoints;
using Shared.Infrastructure.CourtOrderRegister;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 1.20, D29, through the real host: the check for records a restored backup brought back has run by the time the host
/// answers its first request, and readiness says what it found.
/// </summary>
public sealed class CourtOrderRestoreStartupTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task The_host_has_looked_for_records_a_restored_backup_brought_back_before_it_serves()
    {
        var response = await host.CreateClient().GetAsync(HealthEndpoints.ReadyPath);

        var status = host.Services.GetRequiredService<CourtOrderRestoreStatus>();
        Assert.False(status.Failed);
        Assert.Equal(new CourtOrderRestoreReport(0, 0, 0, 0, 0), status.Last);
        Assert.Contains($"\"{HealthEndpoints.RestoreCheck}\":\"Healthy\"", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
