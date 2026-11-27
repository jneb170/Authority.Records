using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Update;
using Microsoft.Extensions.Configuration;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure;
using Shared.Infrastructure.Persistence;

#pragma warning disable EF1001 // the state manager is EF's internal API; it is how the SQL a save would send is seen without a server

namespace Infrastructure.IntegrationTests.Persistence;

/// <summary>
/// <c>IApplicationDbContext.TouchConcurrencyToken</c> (roadmap 1.9 D24: a property item naming a vehicle holds that
/// vehicle as it was read) must make every provider send one UPDATE of the row guarded by its original RowVersion. On
/// SQL Server RowVersion is a store-generated rowversion that EF never writes, so a touch of RowVersion alone sends
/// nothing there; the touch also writes the event counter, an ordinary column. No server is needed: the commands a save
/// would send are built and inspected.
/// </summary>
public sealed class ConcurrencyTouchTests
{
    [Theory]
    [InlineData(DatabaseProvider.Sqlite)]
    [InlineData(DatabaseProvider.SqlServer)]
    public void ATouch_SendsOneUpdateOfTheRow_GuardedByItsRowVersion(DatabaseProvider provider)
    {
        using var app = Context(provider);
        var vehicle = new Vehicle(Guid.NewGuid(), Guid.NewGuid(), new VehicleDetails { VinState = VehicleVinStates.Unknown, MakeCode = "HOND" });
        vehicle.ClearDomainEvents();
        app.Vehicles.Attach(vehicle);

        app.TouchConcurrencyToken(vehicle);

        var command = Assert.Single(Commands(app));
        Assert.Equal("Vehicles", command.TableName);
        Assert.Equal(EntityState.Modified, command.EntityState);
        Assert.Contains(command.ColumnModifications, m => m.IsCondition && m.ColumnName == "RowVersion");
        var written = command.ColumnModifications.Where(m => m.IsWrite).Select(m => m.ColumnName).ToList();
        Assert.Contains("Version", written);
        // Nothing the vehicle says is written: only the concurrency columns.
        Assert.All(written, c => Assert.Contains(c, new[] { "Version", "RowVersion" }));
    }

    [Theory]
    [InlineData(DatabaseProvider.Sqlite)]
    [InlineData(DatabaseProvider.SqlServer)]
    public void AnUntouchedRow_SendsNothing(DatabaseProvider provider)
    {
        using var app = Context(provider);
        var vehicle = new Vehicle(Guid.NewGuid(), Guid.NewGuid(), new VehicleDetails { VinState = VehicleVinStates.Unknown, MakeCode = "HOND" });
        app.Vehicles.Attach(vehicle);

        Assert.Empty(Commands(app));
    }

    private static List<IReadOnlyModificationCommand> Commands(AppDbContext app)
    {
        var entries = app.GetService<Microsoft.EntityFrameworkCore.ChangeTracking.Internal.IStateManager>().GetEntriesToSave(cascadeChanges: true);
        return app.GetService<ICommandBatchPreparer>()
            .BatchCommands(entries, app.GetService<IUpdateAdapterFactory>().Create())
            .SelectMany(b => b.ModificationCommands)
            .ToList();
    }

    private static AppDbContext Context(DatabaseProvider provider)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        DependencyInjection.ConfigureProvider(options, provider, isAuth: false, new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"ConnectionStrings:{DatabaseProviderResolver.SqliteAppConnectionStringName}"] = "Data Source=:memory:",
                // Never opened.
                [$"ConnectionStrings:{DatabaseProviderResolver.SqlServerConnectionStringName}"] = "Server=unused;Database=unused;Integrated Security=true;TrustServerCertificate=true",
            })
            .Build());
        return new AppDbContext(options.Options, new TestTenantProvider(Guid.NewGuid(), Guid.NewGuid()), new TestDomainEventDispatcher());
    }
}
