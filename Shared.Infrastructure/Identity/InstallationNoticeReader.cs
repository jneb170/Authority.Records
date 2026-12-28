using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.InstallationNotices;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// Reads the installation's notice without a host (roadmap 1.6, D32), for the <c>check-notice</c> command: the accounts database the
/// configuration names and nothing else, so no migration, start-up step or background service runs beside the question.
/// </summary>
public static class InstallationNoticeReader
{
    public static async Task<InstallationNoticeDto?> ReadAsync(IConfiguration configuration, CancellationToken cancellationToken = default)
    {
        var provider = DatabaseProviderResolver.Resolve(configuration);
        await using var services = new ServiceCollection()
            .AddDbContext<AuthDbContext>(options => DependencyInjection.ConfigureProvider(options, provider, isAuth: true, configuration))
            .BuildServiceProvider();
        return await new InstallationNoticeStore(services.GetRequiredService<IServiceScopeFactory>()).FindAsync(cancellationToken);
    }
}
