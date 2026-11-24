using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Common;

/// <summary>
/// #196: the arrest and citation close policies set up in <c>AddInfrastructure()</c> need the agency time
/// zone. <c>AddApplication()</c> registers it, and <c>AddInfrastructure()</c> now does as well, so the
/// policies no longer depend on the order or presence of <c>AddApplication()</c> for it.
/// </summary>
public sealed class InfrastructureOnlyRegistrationTests
{
    [Fact]
    public void AddInfrastructureAlone_RegistersTheAgencyTimeZoneTheClosePoliciesNeed()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseProviderResolver.ProviderConfigKey] = "Sqlite",
                [$"ConnectionStrings:{DatabaseProviderResolver.SqliteAppConnectionStringName}"] = "Data Source=:memory:",
                [$"ConnectionStrings:{DatabaseProviderResolver.SqliteAuthConnectionStringName}"] = "Data Source=:memory:",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddInfrastructure(configuration);

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.Contains(services, d => d.ServiceType == typeof(IClosePolicy<Arrest>));
        Assert.Contains(services, d => d.ServiceType == typeof(IClosePolicy<Citation>));
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IAgencyTimeZoneProvider>());
    }
}
