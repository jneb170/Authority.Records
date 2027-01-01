using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Tests.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.Locks;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Locks;

/// <summary>
/// Exercises the real <see cref="LockCleanupService"/> against an in-memory SQLite database to
/// confirm that an expired record lock is actually released, and that the expiry is governed by
/// the owning agency's configured <see cref="ConfigurationKeys.LockTimeoutSeconds"/> (falling
/// back to the system default when unset).
/// </summary>
public sealed class LockCleanupTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();

    public LockCleanupTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection));
        services.AddScoped<ITenantProvider>(_ => new TestTenantProvider(_jurisdictionId));
        services.AddScoped<IDomainEventDispatcher, TestDomainEventDispatcher>();
        services.AddSingleton<IOptions<LockCleanupOptions>>(Options.Create(new LockCleanupOptions()));
        services.AddSingleton<LockCleanupService>();

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task ReleaseExpiredLocks_HonoursPerAgencyTimeout()
    {
        var agencyConfigured = Guid.NewGuid();   // LockTimeoutSeconds = 20
        var agencyDefault = Guid.NewGuid();       // no setting -> default (600s)
        var userId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        Guid configuredId, defaultId;

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            db.AgencyConfigurations.Add(new AgencyConfiguration(
                _jurisdictionId, agencyConfigured, ConfigurationKeys.LockTimeoutSeconds, "20"));

            var configured = new Citation(_jurisdictionId, agencyConfigured, "Configured agency", now, "CT-CFG");
            var @default = new Citation(_jurisdictionId, agencyDefault, "Default agency", now, "CT-DEF");
            db.Citations.Add(configured);
            db.Citations.Add(@default);

            db.CitationReadModels.Add(LockedReadModel(configured.Id, agencyConfigured, userId, now, 5001));
            db.CitationReadModels.Add(LockedReadModel(@default.Id, agencyDefault, userId, now, 5002));

            await db.SaveChangesAsync();
            configuredId = configured.Id;
            defaultId = @default.Id;

            // Both locks were taken 60 seconds ago. That is past the configured agency's 20s
            // timeout, but well within the default agency's 600s timeout.
            await BackdateLockAsync(db, userId, now.AddSeconds(-60), configuredId, defaultId);
        }

        await _provider.GetRequiredService<LockCleanupService>()
            .ReleaseExpiredLocksAsync(CancellationToken.None);

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var configured = await db.Citations.IgnoreQueryFilters().SingleAsync(c => c.Id == configuredId);
            var @default = await db.Citations.IgnoreQueryFilters().SingleAsync(c => c.Id == defaultId);

            // 60s old > 20s configured timeout -> released.
            Assert.False(configured.IsLocked);
            Assert.Null(configured.LockedByUserId);
            Assert.Null(configured.LockedAtUtc);

            // 60s old < 600s default timeout -> still held.
            Assert.True(@default.IsLocked);
            Assert.Equal(userId, @default.LockedByUserId);

            // Read-model lock flag follows the entity for the released record.
            var configuredRm = await db.CitationReadModels.IgnoreQueryFilters().SingleAsync(r => r.Id == configuredId);
            var defaultRm = await db.CitationReadModels.IgnoreQueryFilters().SingleAsync(r => r.Id == defaultId);
            Assert.False(configuredRm.IsLocked);
            Assert.Null(configuredRm.LockedByUserId);
            Assert.True(defaultRm.IsLocked);
        }
    }

    [Fact]
    public async Task ReleaseExpiredLocks_LeavesLockHeldWithinConfiguredTimeout()
    {
        var agencyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        Guid citationId;

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            db.AgencyConfigurations.Add(new AgencyConfiguration(
                _jurisdictionId, agencyId, ConfigurationKeys.LockTimeoutSeconds, "20"));

            var citation = new Citation(_jurisdictionId, agencyId, "Fresh lock", now, "CT-FRESH");
            db.Citations.Add(citation);
            await db.SaveChangesAsync();
            citationId = citation.Id;

            // Locked only 5 seconds ago — within the 20s timeout.
            await BackdateLockAsync(db, userId, now.AddSeconds(-5), citationId);
        }

        await _provider.GetRequiredService<LockCleanupService>()
            .ReleaseExpiredLocksAsync(CancellationToken.None);

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var citation = await db.Citations.IgnoreQueryFilters().SingleAsync(c => c.Id == citationId);

            Assert.True(citation.IsLocked);
            Assert.Equal(userId, citation.LockedByUserId);
        }
    }

    [Fact]
    public async Task RenewLock_RefreshesExpiry_SoCleanupRetainsAnAlreadyStaleLock()
    {
        var agencyId = Guid.NewGuid();   // LockTimeoutSeconds = 20
        var userId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        Guid citationId;
        DateTime beforeRenew;

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            db.AgencyConfigurations.Add(new AgencyConfiguration(
                _jurisdictionId, agencyId, ConfigurationKeys.LockTimeoutSeconds, "20"));

            var citation = new Citation(_jurisdictionId, agencyId, "Renewed lock", now, "CT-RENEW");
            db.Citations.Add(citation);
            await db.SaveChangesAsync();
            citationId = citation.Id;

            // Locked 60s ago — already past the agency's 20s timeout. Without a renewal the
            // cleanup sweep below would release it (proven by ReleaseExpiredLocks_HonoursPerAgencyTimeout).
            await BackdateLockAsync(db, userId, now.AddSeconds(-60), citationId);
        }

        // The lock owner renews (as the UI does on edit activity) before cleanup runs.
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var citation = await db.Citations.IgnoreQueryFilters().SingleAsync(c => c.Id == citationId);
            beforeRenew = citation.LockedAtUtc!.Value;

            citation.RenewLock(new UserModificationContext(userId));
            await db.SaveChangesAsync();
        }

        await _provider.GetRequiredService<LockCleanupService>()
            .ReleaseExpiredLocksAsync(CancellationToken.None);

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var citation = await db.Citations.IgnoreQueryFilters().SingleAsync(c => c.Id == citationId);

            // Renewal advanced LockedAtUtc, so the once-stale lock is fresh and survives cleanup.
            Assert.True(citation.LockedAtUtc > beforeRenew);
            Assert.True(citation.IsLocked);
            Assert.Equal(userId, citation.LockedByUserId);
        }
    }

    [Fact]
    public async Task ReleaseExpiredLocks_HonoursPerAgencyTimeoutForLocations()
    {
        // Location is the shared Master Location Index — it has no permanent AgencyId, so the
        // agency whose timeout governs an outstanding lock is captured on the lock itself
        // (LockedByAgencyId). Cleanup must read that to pick the right per-agency timeout.
        var agencyConfigured = Guid.NewGuid();   // LockTimeoutSeconds = 20
        var agencyDefault = Guid.NewGuid();        // no setting -> default (600s)
        var userId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        Guid configuredId, defaultId;

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            db.AgencyConfigurations.Add(new AgencyConfiguration(
                _jurisdictionId, agencyConfigured, ConfigurationKeys.LockTimeoutSeconds, "20"));

            var configured = new LocationFactory().Create(_jurisdictionId, "100 Main", "Plano");
            var @default = new LocationFactory().Create(_jurisdictionId, "200 Elm", "Plano");
            db.Locations.Add(configured);
            db.Locations.Add(@default);

            db.LocationReadModels.Add(LockedLocationReadModel(configured.Id, userId, now, 30001));
            db.LocationReadModels.Add(LockedLocationReadModel(@default.Id, userId, now, 30002));

            await db.SaveChangesAsync();
            configuredId = configured.Id;
            defaultId = @default.Id;

            // Both locked 60s ago under different agencies — past the configured agency's 20s
            // timeout, but well within the default agency's 600s timeout.
            await BackdateLocationLockAsync(db, userId, now.AddSeconds(-60),
                (configuredId, agencyConfigured), (defaultId, agencyDefault));
        }

        await _provider.GetRequiredService<LockCleanupService>()
            .ReleaseExpiredLocksAsync(CancellationToken.None);

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var configured = await db.Locations.IgnoreQueryFilters().SingleAsync(l => l.Id == configuredId);
            var @default = await db.Locations.IgnoreQueryFilters().SingleAsync(l => l.Id == defaultId);

            // 60s old > 20s configured timeout -> released, including the transient locking agency.
            Assert.False(configured.IsLocked);
            Assert.Null(configured.LockedByUserId);
            Assert.Null(configured.LockedAtUtc);
            Assert.Null(configured.LockedByAgencyId);

            // 60s old < 600s default timeout -> still held.
            Assert.True(@default.IsLocked);
            Assert.Equal(userId, @default.LockedByUserId);
            Assert.Equal(agencyDefault, @default.LockedByAgencyId);

            // Read-model lock flag follows the entity for the released record.
            var configuredRm = await db.LocationReadModels.IgnoreQueryFilters().SingleAsync(r => r.Id == configuredId);
            var defaultRm = await db.LocationReadModels.IgnoreQueryFilters().SingleAsync(r => r.Id == defaultId);
            Assert.False(configuredRm.IsLocked);
            Assert.Null(configuredRm.LockedByUserId);
            Assert.True(defaultRm.IsLocked);
        }
    }

    [Fact]
    public async Task ReleaseExpiredLocks_HonoursNarrativeTimeout()
    {
        // Narratives use their own long timeout (NarrativeLockTimeoutSeconds, default 4h).
        var agencyConfigured = Guid.NewGuid();   // NarrativeLockTimeoutSeconds = 20
        var agencyDefault = Guid.NewGuid();        // no setting -> 4h default
        var userId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        Guid configuredId, defaultId;

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            db.AgencyConfigurations.Add(new AgencyConfiguration(
                _jurisdictionId, agencyConfigured, ConfigurationKeys.NarrativeLockTimeoutSeconds, "20"));

            var configured = new Narrative(_jurisdictionId, "Configured", "body");
            var @default = new Narrative(_jurisdictionId, "Default", "body");
            db.Narratives.Add(configured);
            db.Narratives.Add(@default);
            await db.SaveChangesAsync();
            configuredId = configured.Id;
            defaultId = @default.Id;

            // Both locked 60s ago — past the 20s configured narrative timeout, but far within the 4h default.
            await BackdateNarrativeLockAsync(db, userId, now.AddSeconds(-60),
                (configuredId, agencyConfigured), (defaultId, agencyDefault));
        }

        await _provider.GetRequiredService<LockCleanupService>()
            .ReleaseExpiredLocksAsync(CancellationToken.None);

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var configured = await db.Narratives.IgnoreQueryFilters().SingleAsync(n => n.Id == configuredId);
            var @default = await db.Narratives.IgnoreQueryFilters().SingleAsync(n => n.Id == defaultId);

            Assert.False(configured.IsLocked);
            Assert.Null(configured.LockedByUserId);
            Assert.Null(configured.LockedByAgencyId);

            Assert.True(@default.IsLocked); // 60s << 4h default
            Assert.Equal(userId, @default.LockedByUserId);
            Assert.Equal(agencyDefault, @default.LockedByAgencyId);
        }
    }

    [Fact]
    public async Task ReleaseExpiredLocks_PropertyItems_AuditANonIdentifiableItemInItsAgencysTrail()
    {
        // A shared property item's expiry is the jurisdiction's history; an item that cannot be told
        // apart is its agency's only (roadmap 1.10, D6), so the expiry row must not reach other agencies.
        var agency = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var lockedAt = DateTime.UtcNow.AddHours(-2); // past the 600s default
        Guid sharedId, hiddenId;

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var shared = new PropertyItem(_jurisdictionId, agency, new PropertyItemDetails
            {
                PropertyDescriptionCode = "07", SerialNumberState = PropertySerialStates.Known, SerialNumber = "LOCK1234"
            });
            var hidden = new PropertyItem(_jurisdictionId, agency, new PropertyItemDetails
            {
                PropertyDescriptionCode = "20", IsIdentifiable = false, SerialNumberState = PropertySerialStates.None
            });
            db.PropertyItems.AddRange(shared, hidden);
            await db.SaveChangesAsync();
            sharedId = shared.Id;
            hiddenId = hidden.Id;

            // The read model as a lock event would have left it.
            db.PropertyItemReadModels.AddRange(PropertyItemReadModel.From(shared), PropertyItemReadModel.From(hidden));
            await db.SaveChangesAsync();
            await db.PropertyItemReadModels.IgnoreQueryFilters()
                .Where(r => r.Id == sharedId || r.Id == hiddenId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.IsLocked, true)
                    .SetProperty(r => r.LockedByUserId, (Guid?)userId));

            await db.PropertyItems.IgnoreQueryFilters()
                .Where(p => p.Id == sharedId || p.Id == hiddenId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(p => p.LockedByUserId, userId)
                    .SetProperty(p => p.LockedAtUtc, lockedAt)
                    .SetProperty(p => p.LockedByAgencyId, agency));
        }

        await _provider.GetRequiredService<LockCleanupService>()
            .ReleaseExpiredLocksAsync(CancellationToken.None);

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var id in new[] { sharedId, hiddenId })
            {
                var item = await db.PropertyItems.IgnoreQueryFilters().SingleAsync(p => p.Id == id);
                Assert.Null(item.LockedByUserId);
                Assert.Null(item.LockedByAgencyId);
                var row = await db.PropertyItemReadModels.IgnoreQueryFilters().SingleAsync(r => r.Id == id);
                Assert.False(row.IsLocked);
                Assert.Null(row.LockedByUserId);
            }

            var rows = await db.AuditLogReadModels.IgnoreQueryFilters()
                .Where(a => a.RecordType == "PropertyItem" && a.EventType == "SystemLockExpired")
                .ToListAsync();
            Assert.Null(rows.Single(a => a.AggregateId == sharedId).AgencyId);
            Assert.Equal(agency, rows.Single(a => a.AggregateId == hiddenId).AgencyId);
        }
    }

    [Fact]
    public async Task ReleaseExpiredLocks_Vehicles_AuditAnUnidentifiedVehicleInItsAgencysTrail()
    {
        // A shared vehicle's expiry is the jurisdiction's history; an unidentified vehicle is its agency's only
        // (roadmap 1.9, D1), so the expiry row must not reach other agencies.
        var agency = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var lockedAt = DateTime.UtcNow.AddHours(-2); // past the 600s default
        Guid sharedId, hiddenId;

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var shared = new Vehicle(_jurisdictionId, agency, new VehicleDetails
            {
                VinState = VehicleVinStates.Known, Vin = "1HGCM82633A004352"
            }, DateTime.UtcNow.Date);
            var hidden = new Vehicle(_jurisdictionId, agency, new VehicleDetails { PrimaryColorCode = "RED" }, DateTime.UtcNow.Date);
            db.Vehicles.AddRange(shared, hidden);
            await db.SaveChangesAsync();
            sharedId = shared.Id;
            hiddenId = hidden.Id;

            // The read model as a lock event would have left it.
            db.VehicleReadModels.AddRange(VehicleReadModel.From(shared, _ => TimeZoneInfo.Utc), VehicleReadModel.From(hidden, _ => TimeZoneInfo.Utc));
            await db.SaveChangesAsync();
            await db.VehicleReadModels.IgnoreQueryFilters()
                .Where(r => r.Id == sharedId || r.Id == hiddenId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.IsLocked, true)
                    .SetProperty(r => r.LockedByUserId, (Guid?)userId));

            await db.Vehicles.IgnoreQueryFilters()
                .Where(v => v.Id == sharedId || v.Id == hiddenId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(v => v.LockedByUserId, userId)
                    .SetProperty(v => v.LockedAtUtc, lockedAt)
                    .SetProperty(v => v.LockedByAgencyId, agency));
        }

        await _provider.GetRequiredService<LockCleanupService>()
            .ReleaseExpiredLocksAsync(CancellationToken.None);

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var id in new[] { sharedId, hiddenId })
            {
                var vehicle = await db.Vehicles.IgnoreQueryFilters().SingleAsync(v => v.Id == id);
                Assert.Null(vehicle.LockedByUserId);
                Assert.Null(vehicle.LockedByAgencyId);
                var row = await db.VehicleReadModels.IgnoreQueryFilters().SingleAsync(r => r.Id == id);
                Assert.False(row.IsLocked);
                Assert.Null(row.LockedByUserId);
            }

            var rows = await db.AuditLogReadModels.IgnoreQueryFilters()
                .Where(a => a.RecordType == "Vehicle" && a.EventType == "SystemLockExpired")
                .ToListAsync();
            Assert.Null(rows.Single(a => a.AggregateId == sharedId).AgencyId);
            Assert.Equal(agency, rows.Single(a => a.AggregateId == hiddenId).AgencyId);
        }
    }

    [Fact]
    public async Task ReleaseExpiredLocks_Warrants_AuditInTheirAgencysTrailOnly()
    {
        // A warrant is its agency's record (roadmap 1.16, D1): its lock's expiry row must not reach another agency.
        var agency = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        Guid warrantId;

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var warrant = new Modules.Records.Domain.Factories.WarrantFactory().Create(_jurisdictionId, agency, new WarrantDetails
            {
                TypeId = Guid.NewGuid(),
                WarrantNumber = "W-LOCK-1",
                IssuingCourtName = "Demo County Court at Law No. 1",
                IssuedOn = today.AddDays(-3),
                ReceivedOn = today.AddDays(-2),
                SubjectNameId = Guid.NewGuid(),
                SubjectNameAsOnWarrant = "SAMPLE, LOCK",
                Level = Modules.Records.Domain.Warrants.WarrantLevel.Misdemeanor,
                Charges = [new(null, "Theft")],
                Extradition = Modules.Records.Domain.Warrants.ExtraditionLimit.Full,
            }, today, userId);
            db.Warrants.Add(warrant);
            await db.SaveChangesAsync();
            warrantId = warrant.Id;
            await db.Warrants.IgnoreQueryFilters()
                .Where(w => w.Id == warrantId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(w => w.LockedByUserId, userId)
                    .SetProperty(w => w.LockedAtUtc, DateTime.UtcNow.AddHours(-2)));
        }

        await _provider.GetRequiredService<LockCleanupService>()
            .ReleaseExpiredLocksAsync(CancellationToken.None);

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Null((await db.Warrants.IgnoreQueryFilters().SingleAsync(w => w.Id == warrantId)).LockedByUserId);
            var row = await db.AuditLogReadModels.IgnoreQueryFilters()
                .SingleAsync(a => a.AggregateId == warrantId && a.EventType == "SystemLockExpired");
            Assert.Equal(agency, row.AgencyId);
        }
    }

    [Fact]
    public async Task ReleaseExpiredLocks_FieldContacts_AuditInTheirAgencysTrailOnly()
    {
        // As a warrant's: a field contact is its agency's record alone (roadmap 1.17, D2).
        var agency = Guid.NewGuid();
        var userId = Guid.NewGuid();
        Guid expiredId, liveId;

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var place = new LocationFactory().Create(_jurisdictionId, "Main St", "Austin", streetNumber: "100");
            db.Locations.Add(place);
            var expired = TestFieldContacts.New(_jurisdictionId, agency, place.Id, userId, TestFieldContacts.Unidentified(30, 40));
            var live = TestFieldContacts.New(_jurisdictionId, agency, place.Id, userId, TestFieldContacts.Unidentified(30, 40));
            db.FieldContacts.AddRange(expired, live);
            await db.SaveChangesAsync();
            (expiredId, liveId) = (expired.Id, live.Id);
            foreach (var (id, lockedAt) in new[] { (expiredId, DateTime.UtcNow.AddHours(-2)), (liveId, DateTime.UtcNow) })
                await db.FieldContacts.IgnoreQueryFilters().Where(c => c.Id == id)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.LockedByUserId, userId).SetProperty(c => c.LockedAtUtc, lockedAt));
        }

        await _provider.GetRequiredService<LockCleanupService>()
            .ReleaseExpiredLocksAsync(CancellationToken.None);

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var holders = await db.FieldContacts.IgnoreQueryFilters().ToDictionaryAsync(c => c.Id, c => c.LockedByUserId);
            Assert.Null(holders[expiredId]);
            Assert.Equal(userId, holders[liveId]);
            var row = await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.EventType == "SystemLockExpired");
            Assert.Equal((expiredId, agency, "FieldContact"), (row.AggregateId, row.AgencyId!.Value, row.RecordType));
        }
    }

    private static async Task BackdateNarrativeLockAsync(
        AppDbContext db, Guid userId, DateTime lockedAtUtc, params (Guid Id, Guid AgencyId)[] locks)
    {
        foreach (var (id, agencyId) in locks)
            await db.Narratives.IgnoreQueryFilters()
                .Where(n => n.Id == id)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(n => n.LockedByUserId, userId)
                    .SetProperty(n => n.LockedAtUtc, lockedAtUtc)
                    .SetProperty(n => n.LockedByAgencyId, agencyId));
    }

    private static async Task BackdateLocationLockAsync(
        AppDbContext db, Guid userId, DateTime lockedAtUtc, params (Guid Id, Guid AgencyId)[] locks)
    {
        // Each Location is locked under a different agency, so the update is per-record.
        foreach (var (id, agencyId) in locks)
            await db.Locations.IgnoreQueryFilters()
                .Where(l => l.Id == id)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(l => l.LockedByUserId, userId)
                    .SetProperty(l => l.LockedAtUtc, lockedAtUtc)
                    .SetProperty(l => l.LockedByAgencyId, agencyId));
    }

    private LocationReadModel LockedLocationReadModel(Guid id, Guid userId, DateTime now, long recordNumber)
    {
        var rm = ReadModelRows.Location(
            id, recordNumber, _jurisdictionId,
            streetNumber: null, preDirectionId: null, streetAddress: "100 Main",
            streetTypeId: null, postDirectionId: null, city: "Plano",
            stateId: null, countryId: null, zip: null, aptSuite: null,
            commonPlaceName: null, comments: null, address: null,
            createdAtUtc: now, createdBy: userId);
        rm.ApplyLockAcquired(userId);
        return rm;
    }

    private static Task BackdateLockAsync(AppDbContext db, Guid userId, DateTime lockedAtUtc, params Guid[] ids) =>
        db.Citations.IgnoreQueryFilters()
            .Where(c => ids.Contains(c.Id))
            .ExecuteUpdateAsync(s => s
                .SetProperty(c => c.LockedByUserId, userId)
                .SetProperty(c => c.LockedAtUtc, lockedAtUtc));

    private CitationReadModel LockedReadModel(Guid id, Guid agencyId, Guid userId, DateTime now, long recordNumber)
    {
        var rm = ReadModelRows.Citation(id, recordNumber, _jurisdictionId, agencyId, "desc", now, now, userId);
        rm.ApplyLockAcquired(userId);
        return rm;
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }
}
