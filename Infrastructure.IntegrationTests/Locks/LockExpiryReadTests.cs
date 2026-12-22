using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Citations.Queries.GetCitationsPage;
using Modules.Records.Application.Locations.Commands.AcquireLocationLock;
using Modules.Records.Application.Locations.Queries.GetLocationsPage;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Citations.Commands.AcquireCitationLock;
using Modules.Records.Application.Citations.Queries.GetCitationsByJurisdiction;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.RenewIncidentLock;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Queries.GetIncidentsByJurisdiction;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Locks;

/// <summary>
/// Issue #127, through the real MediatR pipeline against in-memory SQLite: record queries report
/// a lock past its timeout as free before the cleanup sweep has run (the read model still has its
/// lock flag set), and another user can then take the lock.
/// </summary>
public sealed class LockExpiryReadTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _visitorA = Guid.NewGuid();
    private readonly Guid _visitorB = Guid.NewGuid();
    private Guid _currentUser;

    public LockExpiryReadTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection));
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<ITenantProvider>(_ => new SwitchableTenant(_jurisdictionId, _agencyId, () => _currentUser));
        services.AddScoped<IModificationContext>(_ => new UserModificationContext(_currentUser));
        services.AddScoped<ICurrentUserContext, TestCurrentUser>();
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddApplication();

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task ExpiredIncidentLock_ShowsAsFree_BeforeTheSweep_AndAnotherUserCanTakeIt()
    {
        var incidentId = await SeedIncidentAsync();

        As(_visitorA);
        await Send(new AcquireIncidentLockCommand(incidentId));

        // A closes the browser. 11 minutes later (default timeout 10) the sweep has not run.
        await BackdateLockAsync<Incident>(incidentId, TimeSpan.FromMinutes(11));
        await AssertReadModelStillSaysLocked(incidentId);

        As(_visitorB);
        var byId = await Send(new GetIncidentByIdQuery(incidentId));
        Assert.NotNull(byId);
        Assert.False(byId!.IsLocked);
        Assert.Null(byId.LockedByUserId);

        var listed = Assert.Single(await Send(new GetIncidentsByJurisdictionQuery(_jurisdictionId)));
        Assert.False(listed.IsLocked);
        Assert.Null(listed.LockedByUserId);

        // Visitor B gets the Modify button, and pressing it works.
        await Send(new AcquireIncidentLockCommand(incidentId));

        var after = await Send(new GetIncidentByIdQuery(incidentId));
        Assert.True(after!.IsLocked);
        Assert.Equal(_visitorB, after.LockedByUserId);
    }

    [Fact]
    public async Task LiveIncidentLock_StillShowsAsHeld_AndCannotBeTaken()
    {
        var incidentId = await SeedIncidentAsync();

        As(_visitorA);
        await Send(new AcquireIncidentLockCommand(incidentId));
        await BackdateLockAsync<Incident>(incidentId, TimeSpan.FromMinutes(9));

        As(_visitorB);
        var dto = await Send(new GetIncidentByIdQuery(incidentId));
        Assert.True(dto!.IsLocked);
        Assert.Equal(_visitorA, dto.LockedByUserId);

        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new AcquireIncidentLockCommand(incidentId)));
        Assert.Equal("record.locked", ex.Code);
    }

    [Fact]
    public async Task RenewedLock_StillShowsAsHeld_ThoughTheReadModelNeverSawTheRenewal()
    {
        var incidentId = await SeedIncidentAsync();

        As(_visitorA);
        await Send(new AcquireIncidentLockCommand(incidentId));
        // Taken 11 minutes ago, but A is still editing and the page renews the lock. Renewal
        // raises no event, so only the record itself knows the lock is fresh again.
        await BackdateLockAsync<Incident>(incidentId, TimeSpan.FromMinutes(11));
        await Send(new RenewIncidentLockCommand(incidentId));

        As(_visitorB);
        var dto = await Send(new GetIncidentByIdQuery(incidentId));
        Assert.True(dto!.IsLocked);
        Assert.Equal(_visitorA, dto.LockedByUserId);
    }

    [Fact]
    public async Task CitationList_UsesTheAgencysConfiguredTimeout()
    {
        Guid citationId;
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.AgencyConfigurations.Add(new AgencyConfiguration(
                _jurisdictionId, _agencyId, ConfigurationKeys.LockTimeoutSeconds, "20"));
            var citation = new Citation(_jurisdictionId, _agencyId, "Speeding", DateTime.UtcNow.AddDays(-1), "CT-1");
            db.Citations.Add(citation);
            await db.SaveChangesAsync();
            citationId = citation.Id;
        }

        As(_visitorA);
        await Send(new AcquireCitationLockCommand(citationId));
        // 60 seconds is inside the 10-minute default but past this agency's 20-second setting.
        await BackdateLockAsync<Citation>(citationId, TimeSpan.FromSeconds(60));

        As(_visitorB);
        var listed = Assert.Single(await Send(new GetCitationsByJurisdictionQuery()));
        Assert.False(listed.IsLocked);
        Assert.Null(listed.LockedByUserId);

        await Send(new AcquireCitationLockCommand(citationId));
        listed = Assert.Single(await Send(new GetCitationsByJurisdictionQuery()));
        Assert.True(listed.IsLocked);
        Assert.Equal(_visitorB, listed.LockedByUserId);
    }

    public static TheoryData<string> PagedLists => ["arrests", "citations", "names", "locations"];

    /// <summary>
    /// The paged list queries (issue #130) return a <c>PagedResult</c>, not a plain list, so they
    /// need their own handling: an expired lock shows as free on the page, a live one as held.
    /// </summary>
    [Theory]
    [MemberData(nameof(PagedLists))]
    public async Task PagedList_ReportsAnExpiredLockAsFree_AndALiveOneAsHeld(string list)
    {
        var expiredId = await SeedAsync(list, "1");
        var liveId = await SeedAsync(list, "2");

        As(_visitorA);
        await AcquireAsync(list, expiredId);
        await AcquireAsync(list, liveId);
        await BackdateAsync(list, expiredId, TimeSpan.FromMinutes(11));
        await BackdateAsync(list, liveId, TimeSpan.FromMinutes(9));

        As(_visitorB);
        var rows = await PageAsync(list);
        Assert.Equal(2, rows.Count);

        var expired = rows.Single(r => r.Id == expiredId);
        Assert.False(expired.IsLocked);
        Assert.Null(expired.LockedByUserId);

        var live = rows.Single(r => r.Id == liveId);
        Assert.True(live.IsLocked);
        Assert.Equal(_visitorA, live.LockedByUserId);
    }

    private async Task<Guid> SeedAsync(string list, string suffix)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Guid id;
        switch (list)
        {
            case "arrests":
                var arrest = new Arrest(_jurisdictionId, _agencyId, null, DateTime.UtcNow.AddDays(-1), "AR-" + suffix, null);
                db.Arrests.Add(arrest);
                id = arrest.Id;
                break;
            case "citations":
                var citation = new Citation(_jurisdictionId, _agencyId, "Speeding", DateTime.UtcNow.AddDays(-1), "CT-" + suffix);
                db.Citations.Add(citation);
                id = citation.Id;
                break;
            case "names":
                var name = new Name(_jurisdictionId, _agencyId, NameTypes.Person, "DOYLE" + suffix, "MARTY", null, null, null,
                    new DateTime(1990, 4, 2), null, null, null, null, null, null, null, null, null, null, null, true, null);
                db.Names.Add(name);
                id = name.Id;
                break;
            case "locations":
                var location = new LocationFactory().Create(_jurisdictionId, "Main St", "Austin", streetNumber: "10" + suffix);
                db.Locations.Add(location);
                id = location.Id;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(list), list, null);
        }

        await db.SaveChangesAsync();
        return id;
    }

    private Task AcquireAsync(string list, Guid id) => list switch
    {
        "arrests" => Send(new AcquireArrestLockCommand(id)),
        "citations" => Send(new AcquireCitationLockCommand(id)),
        "names" => Send(new AcquireNameLockCommand(id)),
        "locations" => Send(new AcquireLocationLockCommand(id)),
        _ => throw new ArgumentOutOfRangeException(nameof(list), list, null),
    };

    private Task BackdateAsync(string list, Guid id, TimeSpan age) => list switch
    {
        "arrests" => BackdateLockAsync<Arrest>(id, age),
        "citations" => BackdateLockAsync<Citation>(id, age),
        "names" => BackdateLockAsync<Name>(id, age),
        "locations" => BackdateLockAsync<Location>(id, age),
        _ => throw new ArgumentOutOfRangeException(nameof(list), list, null),
    };

    private async Task<IReadOnlyList<(Guid Id, bool IsLocked, Guid? LockedByUserId)>> PageAsync(string list) => list switch
    {
        "arrests" => (await Send(new GetArrestsPageQuery())).Items.Select(d => (d.Id, d.IsLocked, d.LockedByUserId)).ToList(),
        "citations" => (await Send(new GetCitationsPageQuery())).Items.Select(d => (d.Id, d.IsLocked, d.LockedByUserId)).ToList(),
        "names" => (await Send(new GetNamesPageQuery())).Items.Select(d => (d.Id, d.IsLocked, d.LockedByUserId)).ToList(),
        "locations" => (await Send(new GetLocationsPageQuery())).Items.Select(d => (d.Id, d.IsLocked, d.LockedByUserId)).ToList(),
        _ => throw new ArgumentOutOfRangeException(nameof(list), list, null),
    };

    // ---------------------------------------------------------------------------------------

    private void As(Guid userId) => _currentUser = userId;

    private async Task<T> Send<T>(IRequest<T> request)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    private async Task Send(IRequest request)
    {
        using var scope = _provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    private async Task<Guid> SeedIncidentAsync()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = _jurisdictionId,
            AgencyId = _agencyId,
            Details = new IncidentDetails { IncidentNum = "26-000001", LocalNum = "", Description = "Theft" }
        });
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        return incident.Id;
    }

    /// <summary>Moves the lock's acquired time back, as if it had been taken <paramref name="age"/> ago.</summary>
    private async Task BackdateLockAsync<T>(Guid id, TimeSpan age)
        where T : Modules.Records.Domain.Common.Primitives.LockableAggregateRoot<T>
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var lockedAt = DateTime.UtcNow - age;
        await db.Set<T>().IgnoreQueryFilters()
            .Where(r => r.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.LockedAtUtc, lockedAt));
    }

    private async Task AssertReadModelStillSaysLocked(Guid incidentId)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var rm = await db.IncidentReadModels.IgnoreQueryFilters().SingleAsync(r => r.Id == incidentId);
        Assert.True(rm.IsLocked);
        Assert.Equal(_visitorA, rm.LockedByUserId);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    private sealed class SwitchableTenant(Guid jurisdiction, Guid agency, Func<Guid> user) : ITenantProvider
    {
        public Guid GetAgencyId() => agency;
        public Guid GetJurisdictionId() => jurisdiction;
        public Guid GetUserId() => user();
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }
}
