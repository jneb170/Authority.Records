using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure;
using Shared.Infrastructure.Audit.Integrity;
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
        using var provider = BuildInfrastructureOnly(out var services);
        using var scope = provider.CreateScope();

        Assert.Contains(services, d => d.ServiceType == typeof(IClosePolicy<Arrest>));
        Assert.Contains(services, d => d.ServiceType == typeof(IClosePolicy<Citation>));
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IAgencyTimeZoneProvider>());
    }

    /// <summary>
    /// The close policies themselves resolve, so a host without <c>AddApplication()</c> (the worker host) can
    /// close an arrest or a citation, and the agency wall clock the arrest and citation rules use resolves too.
    /// </summary>
    [Fact]
    public void AddInfrastructureAlone_ResolvesTheArrestAndCitationClosePolicies()
    {
        using var provider = BuildInfrastructureOnly(out _);
        using var scope = provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IClosePolicy<Arrest>>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IClosePolicy<Citation>>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IAgencyWallClock>());
    }

    /// <summary>
    /// Audit integrity (roadmap 1.4 PR 5a) runs as hosted services in any host that adds the infrastructure (the sealer, the
    /// verifier, retention, and from PR 5e the alert monitor), and what they run resolves; the test hosts remove hosted
    /// services, so nothing else would notice one dropped.
    /// </summary>
    [Fact]
    public void AddInfrastructureAlone_RunsTheAuditSealerVerifierAndRetention()
    {
        using var provider = BuildInfrastructureOnly(out var services);

        var hosted = services.Where(d => d.ServiceType == typeof(IHostedService)).Select(d => d.ImplementationType).ToList();
        Assert.Contains(typeof(AuditChainSealerService), hosted);
        Assert.Contains(typeof(AuditVerificationService), hosted);
        Assert.Contains(typeof(AuditRetentionService), hosted);
        Assert.Contains(typeof(AuditAlertService), hosted);
        Assert.NotNull(provider.GetRequiredService<AuditAlertMonitor>());
        // The writer that opens an alert on a failed row, and the integrity the audit requests read (resolved with the
        // application's services, which this host leaves out).
        Assert.Equal(typeof(AlertingAuditWriter),
            services.Last(d => d.ServiceType == typeof(Modules.Records.Application.Abstractions.Audit.IAuditWriter)).ImplementationType);
        Assert.Equal(typeof(AuditIntegrityService),
            services.Last(d => d.ServiceType == typeof(Modules.Records.Application.Abstractions.Audit.IAuditIntegrity)).ImplementationType);
        Assert.NotNull(provider.GetRequiredService<AuditChainSealer>());
        Assert.NotNull(provider.GetRequiredService<AuditRetention>());
        Assert.NotNull(provider.GetRequiredService<AuditChainVerifier>());
        Assert.NotNull(provider.GetRequiredService<AuditEpochService>());
    }

    private static ServiceProvider BuildInfrastructureOnly(out ServiceCollection services)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseProviderResolver.ProviderConfigKey] = "Sqlite",
                [$"ConnectionStrings:{DatabaseProviderResolver.SqliteAppConnectionStringName}"] = "Data Source=:memory:",
                [$"ConnectionStrings:{DatabaseProviderResolver.SqliteAuthConnectionStringName}"] = "Data Source=:memory:",
            })
            .Build();

        services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        // The context's domain-event dispatcher publishes through MediatR, which a host brings itself;
        // this one registers no application handlers, so nothing from AddApplication() is present.
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblyContaining<AppDbContext>());
        services.AddInfrastructure(configuration);

        return services.BuildServiceProvider();
    }
}
