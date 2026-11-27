using Microsoft.Extensions.DependencyInjection;
using Modules.Records.UI.Services;
using Modules.Records.UI.Services.Audit;

namespace Modules.Records.UI.Tests.Api;

/// <summary>Roadmap 1.4, D15: the host hands out the three administration services behind their recording proxies.</summary>
public sealed class AdminServiceRegistrationTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public void Each_administration_service_resolves_behind_its_recording_proxy()
    {
        using var scope = host.Services.CreateScope();

        Assert.IsAssignableFrom<AdminServiceAuditProxy<IUserManagementService>>(scope.ServiceProvider.GetRequiredService<IUserManagementService>());
        Assert.IsAssignableFrom<AdminServiceAuditProxy<IAgencyManagementService>>(scope.ServiceProvider.GetRequiredService<IAgencyManagementService>());
        Assert.IsAssignableFrom<AdminServiceAuditProxy<IJurisdictionManagementService>>(scope.ServiceProvider.GetRequiredService<IJurisdictionManagementService>());
    }
}
