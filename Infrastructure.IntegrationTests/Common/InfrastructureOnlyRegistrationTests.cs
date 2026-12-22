using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.Outbox;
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

    /// <summary>The outbox cleanup deletes, and repeats: a period or an interval that would run it wrong stops the start.</summary>
    [Theory]
    [InlineData("RetentionPeriod", "7:00:00")] // seven hours, not days
    [InlineData("RetentionPeriod", "-7.00:00:00")]
    [InlineData("RetentionPeriod", "3650000.00:00:00")]
    [InlineData("ExecutionInterval", "00:00:00")]
    [InlineData("ExecutionInterval", "-00:00:00.001")]
    [InlineData("ExecutionInterval", "60.00:00:00")]
    public void An_outbox_cleanup_setting_out_of_its_range_is_refused(string setting, string value)
    {
        using var provider = BuildInfrastructureOnly(out _, new() { [$"OutboxCleanup:{setting}"] = value });

        var refused = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());
        Assert.Contains($"OutboxCleanup:{setting}", refused.Message);
    }

    [Fact]
    public void The_outbox_cleanup_keeps_delivered_messages_for_a_week_unless_the_host_says_otherwise()
    {
        using var unset = BuildInfrastructureOnly(out _);
        using var set = BuildInfrastructureOnly(out _, new()
        {
            ["OutboxCleanup:RetentionPeriod"] = "14.00:00:00",
            ["OutboxCleanup:ExecutionInterval"] = "01:00:00",
        });

        unset.GetRequiredService<IStartupValidator>().Validate();
        set.GetRequiredService<IStartupValidator>().Validate();

        var byDefault = unset.GetRequiredService<IOptions<OutboxCleanupOptions>>().Value;
        Assert.Equal((TimeSpan.FromDays(7), TimeSpan.FromHours(6)), (byDefault.RetentionPeriod, byDefault.ExecutionInterval));
        var chosen = set.GetRequiredService<IOptions<OutboxCleanupOptions>>().Value;
        Assert.Equal((TimeSpan.FromDays(14), TimeSpan.FromHours(1)), (chosen.RetentionPeriod, chosen.ExecutionInterval));
    }

    private static ServiceProvider BuildInfrastructureOnly(out ServiceCollection services, Dictionary<string, string?>? settings = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseProviderResolver.ProviderConfigKey] = "Sqlite",
                [$"ConnectionStrings:{DatabaseProviderResolver.SqliteAppConnectionStringName}"] = "Data Source=:memory:",
                [$"ConnectionStrings:{DatabaseProviderResolver.SqliteAuthConnectionStringName}"] = "Data Source=:memory:",
            })
            .AddInMemoryCollection(settings ?? [])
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
