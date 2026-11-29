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
/// vehicle as it was read) must send one UPDATE of the row guarded by its original RowVersion. It does on SQLite and
/// PostgreSQL, where <c>AppDbContext.UseApplicationRowVersions</c> makes RowVersion an application-filled token; the
/// SQL Server provider, which is being retired (roadmap 1.6D), is not claimed. The touch also writes the event counter,
/// an ordinary column, so the row is never dropped from the save. No server is needed: the commands a save would send
/// are built and inspected.
/// </summary>
public sealed class ConcurrencyTouchTests
{
    [Fact]
    public void ATouch_SendsOneUpdateOfTheRow_GuardedByItsRowVersion()
    {
        using var app = Context();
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

    [Fact]
    public void AnUntouchedRow_SendsNothing()
    {
        using var app = Context();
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

    private static AppDbContext Context()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        DependencyInjection.ConfigureProvider(options, DatabaseProvider.Sqlite, isAuth: false, new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                // Never opened.
                [$"ConnectionStrings:{DatabaseProviderResolver.SqliteAppConnectionStringName}"] = "Data Source=:memory:",
            })
            .Build());
        return new AppDbContext(options.Options, new TestTenantProvider(Guid.NewGuid(), Guid.NewGuid()), new TestDomainEventDispatcher());
    }
}
