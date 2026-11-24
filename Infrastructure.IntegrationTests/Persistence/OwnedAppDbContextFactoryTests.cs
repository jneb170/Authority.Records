using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Persistence;

/// <summary>
/// The agency time-zone lookup runs on every validator and close-policy read. In a Blazor Server
/// host the DI scope is the circuit, so a transient context resolved from it per lookup was held
/// until the user left. The lookup now uses its own context and disposes it.
/// </summary>
public sealed class OwnedAppDbContextFactoryTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private int _containerContexts;

    public OwnedAppDbContextFactoryTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_connection), ServiceLifetime.Transient);
        // Count every context the container hands out (and so keeps until the scope ends).
        services.Replace(ServiceDescriptor.Transient<AppDbContext>(sp =>
        {
            Interlocked.Increment(ref _containerContexts);
            return ActivatorUtilities.CreateInstance<AppDbContext>(sp);
        }));
        services.AddTransient<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<ITenantProvider>(_ => new FixedTenant(_jurisdictionId, _agencyId));
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddApplication();
        // As Shared.Infrastructure's AddInfrastructure registers it.
        services.Replace(ServiceDescriptor.Scoped<IApplicationDbContextFactory, OwnedAppDbContextFactory>());

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Database.EnsureCreated();
        db.AgencyConfigurations.Add(new AgencyConfiguration(
            _jurisdictionId, _agencyId, ConfigurationKeys.TimeZoneId, "America/Chicago"));
        db.SaveChanges();
    }

    [Fact]
    public void Lease_DisposesTheContextItCreated()
    {
        using var scope = _provider.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<IApplicationDbContextFactory>();

        var lease = factory.Create();
        var context = Assert.IsAssignableFrom<AppDbContext>(lease.Context);
        Assert.Equal(1, context.AgencyConfigurations.Count());

        lease.Dispose();

        Assert.Throws<ObjectDisposedException>(() => context.AgencyConfigurations.Count());
    }

    [Fact]
    public void AgencyTimeZoneLookups_ReadTheSetting_WithoutTheScopeHoldingAContextPerCall()
    {
        using var scope = _provider.CreateScope();
        var zones = scope.ServiceProvider.GetRequiredService<IAgencyTimeZoneProvider>();
        var clock = scope.ServiceProvider.GetRequiredService<IAgencyWallClock>();
        var chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        var before = _containerContexts;

        for (var i = 0; i < 25; i++)
        {
            Assert.Equal(chicago.Id, zones.GetTimeZone(_agencyId).Id);
            _ = clock.Now;
        }

        Assert.Equal(before, _containerContexts);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    private sealed class FixedTenant(Guid jurisdiction, Guid agency) : ITenantProvider
    {
        public Guid GetAgencyId() => agency;
        public Guid GetJurisdictionId() => jurisdiction;
        public Guid GetUserId() => Guid.Empty;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }
}
