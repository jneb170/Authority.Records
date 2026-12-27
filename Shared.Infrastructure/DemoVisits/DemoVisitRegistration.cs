using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.DemoVisits;

namespace Shared.Infrastructure.DemoVisits;

/// <summary>Who has tried the public demo (roadmap 0.1): the list, and what keeps it.</summary>
public static class DemoVisitRegistration
{
    /// <summary>The list itself, for any host.</summary>
    public static IServiceCollection AddDemoVisitLog(this IServiceCollection services) =>
        services.AddSingleton<DemoVisitLog>().AddSingleton<IDemoVisitLog>(sp => sp.GetRequiredService<DemoVisitLog>());

    /// <summary>
    /// What is done to it every minute, in the one deployed host, and the file of places that needs. With the demo off it only ends the
    /// visits kept from before.
    /// </summary>
    public static IServiceCollection AddDemoVisitUpkeep(this IServiceCollection services)
    {
        services.AddOptions<DemoVisitOptions>().BindConfiguration(DemoVisitOptions.SectionName);
        services.AddHttpClient(IpPlaceDatabase.ClientName, client => client.Timeout = TimeSpan.FromMinutes(10));
        services.AddSingleton<IIpPlaces, IpPlaceDatabase>();
        return services.AddHostedService<DemoVisitUpkeep>();
    }
}
