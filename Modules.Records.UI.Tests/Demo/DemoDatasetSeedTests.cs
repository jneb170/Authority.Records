using Modules.Records.Application.Abstractions;
using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.UI.Tests.Api;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// The demo dataset on a fresh database, through the real host (roadmap 1.1). Each seeding step only logs its
/// failure, so a rule that refuses a step (as report review would refuse opening a report directly) leaves the
/// demo quietly broken. Here a failed step fails the build, and the seeded reports are where review put them.
/// </summary>
public sealed class DemoDatasetSeedTests : IClassFixture<DemoDatasetSeedTests.SeededHost>
{
    private readonly SeededHost _host;

    public DemoDatasetSeedTests(SeededHost host) => _host = host;

    [Fact]
    public void Every_seeding_step_succeeds()
    {
        var failures = _host.Logs.Warnings
            .Where(m => m.StartsWith("Demo dataset", StringComparison.Ordinal) || m.StartsWith("Demo seeding", StringComparison.Ordinal))
            .ToList();
        Assert.True(failures.Count == 0, "Demo seeding logged: " + string.Join(" | ", failures));
    }

    [Fact]
    public async Task Seeded_reports_were_approved_and_two_wait_for_review()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var incidents = await db.Incidents.IgnoreQueryFilters().AsNoTracking().ToListAsync();

        Assert.NotEmpty(incidents);
        var opened = incidents.Where(i => i.Status is RecordStatus.Open or RecordStatus.Closed).ToList();
        Assert.NotEmpty(opened);
        Assert.All(opened, i => Assert.Equal(ReviewStatuses.Approved, i.ReviewStatus));
        Assert.All(opened, i => Assert.True(i.ApprovalWasSelf));

        var pending = incidents.Where(i => i.ReviewStatus == ReviewStatuses.Pending).ToList();
        Assert.Equal(2, pending.Count);
        Assert.All(pending, i => Assert.Equal(RecordStatus.Draft, i.Status));

        Assert.Contains(incidents, i => i.Status == RecordStatus.Draft && i.ReviewStatus == ReviewStatuses.NotSubmitted);
        // Every opened report has its case, opened by the approval.
        var withCase = await db.Cases.IgnoreQueryFilters().AsNoTracking().Select(c => c.IncidentId).ToListAsync();
        Assert.All(opened, i => Assert.Contains(i.Id, withCase));
    }

    [Fact]
    public void Seeded_reports_were_opened_when_they_were_written_not_at_start_up()
    {
        // The reports' approved date (roadmap 1.21, D3) is the first opening: backdated with the reports (issue #99),
        // so the demo's daily activity and blotter are spread over the dataset's weeks, not all on the seed day.
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var incidents = db.Incidents.IgnoreQueryFilters().AsNoTracking().ToList();

        var opened = incidents.Where(i => i.Status is RecordStatus.Open or RecordStatus.Closed).ToList();
        Assert.All(opened, i =>
        {
            Assert.NotNull(i.FirstOpenedAtUtc);
            Assert.True(i.FirstOpenedAtUtc >= i.CreatedAt, $"Incident {i.RecordNumber} opened before it was written.");
            Assert.True(i.ModifiedAt is null || i.FirstOpenedAtUtc <= i.ModifiedAt, $"Incident {i.RecordNumber} opened after its last edit.");
        });
        Assert.True(opened.Select(i => i.FirstOpenedAtUtc!.Value.Date).Distinct().Count() > 1,
            "Every seeded report was opened on the same day.");
        Assert.All(incidents.Where(i => i.Status == RecordStatus.Draft), i => Assert.Null(i.FirstOpenedAtUtc));
    }

    [Fact]
    public async Task Seeded_arrests_carry_their_nibrs_arrestee_fields()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var arrests = await db.Arrests.IgnoreQueryFilters().AsNoTracking()
            .Where(a => !a.IsDeleted && a.Status != RecordStatus.Voided)
            .ToListAsync();

        // DE 46 and DE 51 as seeded; the rest from each arrest's own suggestions (roadmap 1.2 PR 8).
        Assert.NotEmpty(arrests);
        Assert.All(arrests, a =>
        {
            Assert.Equal([new NibrsWeapon("01")], a.NibrsArrestee.ArmedWith);
            Assert.Equal("R", a.NibrsArrestee.ResidentStatus);
            Assert.False(a.IsLocked);
        });
        // The rest came from the arrests' own suggestions: the type of arrest, the person's descriptors, and an arrest
        // offense where the charges give one.
        Assert.All(arrests, a => Assert.NotNull(a.NibrsArrestee.Age));
        Assert.Contains(arrests, a => a.NibrsArrestee.TypeOfArrest is not null && a.NibrsArrestee.ArrestOffenseCode is not null);
    }

    [Fact]
    public async Task The_stolen_pickup_names_its_vehicle_record_which_holds_its_VIN()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var truck = await db.PropertyItems.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.PropertyDescriptionCode == "37");

        // Roadmap 1.9 D24: the VIN, make and model are the vehicle's, recorded once.
        Assert.NotNull(truck.VehicleId);
        Assert.Null(truck.SerialNumber);
        Assert.Null(truck.Make);
        var vehicle = await db.Vehicles.IgnoreQueryFilters().AsNoTracking().Include(v => v.Plates).SingleAsync(v => v.Id == truck.VehicleId);
        Assert.Equal("1FTEW1E56KFA12345", vehicle.Vin);
        Assert.Null(vehicle.VinWarnings);
        Assert.Equal((2019, "FORD", "F-150", "PK", "WHI"),
            (vehicle.ModelYear!.Value, vehicle.MakeCode, vehicle.Model, vehicle.StyleCode, vehicle.PrimaryColorCode));

        // Only its description: the vehicle index's own demo seed finds it by VIN and adds its plate and owner.
        Assert.Empty(vehicle.Plates);
        Assert.Null(vehicle.OwnerAppliedNumber);
        Assert.Null(vehicle.CreatedFromOwnerId);
        Assert.Single(await db.Vehicles.IgnoreQueryFilters().AsNoTracking().Where(v => v.Vin == vehicle.Vin).ToListAsync());
    }

    [Fact]
    public async Task Six_protection_orders_are_seeded_one_of_each_kind_a_reader_meets()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var orders = await db.ProtectionOrders.IgnoreQueryFilters().AsNoTracking().ToListAsync();

        Assert.Equal(6, orders.Count);
        Assert.Single(orders, o => o.StandingTermination() is not null);
        Assert.Single(orders, o => o.LatestCustodyNotice() is not null);
        Assert.Single(orders, o => o.ExpiryKind == Modules.Records.Domain.ProtectionOrders.ProtectionOrderExpiryKind.NotStated);
        Assert.Contains(orders, o => o.ServiceState() == Modules.Records.Domain.ProtectionOrders.ProtectionOrderServiceState.NotServed);
        Assert.All(orders, o => Assert.False(o.HasConfidentialDetails()));
    }

    [Fact]
    public async Task Nine_warrants_are_seeded_one_of_each_case_a_reader_meets()
    {
        using var scope = _host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var warrants = await db.Warrants.IgnoreQueryFilters().AsNoTracking().ToListAsync();

        Assert.Equal(9, warrants.Count);
        Assert.Single(warrants, w => w.IsSealed);
        Assert.Single(warrants, w => w.StandingLocate() is not null);
        Assert.Single(warrants, w => w.WarrantStatus == Modules.Records.Domain.Warrants.WarrantStatus.Recalled);
        Assert.Single(warrants, w => w.StateClearPending());
        Assert.Single(warrants, w => w.StateFileOwner == Modules.Records.Domain.Warrants.WarrantStateFileOwner.OtherAgency);
        Assert.Equal(2, warrants.Count(w => w.WarrantStatus == Modules.Records.Domain.Warrants.WarrantStatus.Served));
        Assert.DoesNotContain(_host.Logs.Warnings, w => w.Contains("warrant", StringComparison.OrdinalIgnoreCase));

        // Switched on for the demo agency since its React screens (PR 5; DemoModules.WithoutScreens no longer lists it). A
        // module never switched off may have no row: no row is on.
        var module = await db.AgencyModules.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(m => m.AgencyId == warrants[0].AgencyId && m.ModuleKey == ModuleCatalog.Warrants);
        Assert.True(module?.IsEnabled ?? true);
    }

    /// <summary>The real host with the demo seeder on, capturing warnings.</summary>
    public sealed class SeededHost : ApiTestHost
    {
        public CapturingLoggerProvider Logs { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Demo:Enabled", "true");
            builder.ConfigureLogging(logging => logging.AddProvider(Logs));
        }
    }

    public sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _warnings = new();

        public IReadOnlyCollection<string> Warnings => _warnings.ToArray();

        public ILogger CreateLogger(string categoryName) => new Logger(_warnings);

        public void Dispose() { }

        private sealed class Logger(ConcurrentQueue<string> warnings) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (logLevel >= LogLevel.Warning)
                    warnings.Enqueue(formatter(state, exception) + (exception is null ? string.Empty : $" ({exception.GetType().Name}: {exception.Message})"));
            }
        }
    }
}
