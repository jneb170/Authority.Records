using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.UI.Services;
using Modules.Records.UI.Services.Audit;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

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

    [Fact]
    public void The_accounts_database_is_saved_through_the_account_audit_and_users_through_the_auditing_manager()
    {
        // Roadmap 1.4, D14: an account change is an Account row whichever service saves it.
        using var scope = host.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<AuthDbContext>().GetService<IDbContextOptions>();
        var interceptors = options.FindExtension<CoreOptionsExtension>()?.Interceptors ?? [];

        Assert.Contains(interceptors, i => i is AccountAuditInterceptor);
        Assert.IsType<AuditingUserManager>(scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>());

        // Roadmap 1.3R, R15: what was read of an account is dropped first, so a role taken away never waits for the audit row.
        Assert.Equal([typeof(UserAgencyRoleCacheInterceptor), typeof(AccountAuditInterceptor)],
            interceptors.Select(i => i.GetType()).Where(t => t == typeof(UserAgencyRoleCacheInterceptor) || t == typeof(AccountAuditInterceptor)));
    }
}
