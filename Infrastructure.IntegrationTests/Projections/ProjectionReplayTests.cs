using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.DomainEvents;
using Shared.Infrastructure.Maintenance;
using Shared.Infrastructure.Outbox;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Projections;

/// <summary>
/// The outbox processor delivers every event again after its save, the ones the immediate dispatch already projected
/// included, in <c>OccurredOnUtc</c> order and some time later. A projection must therefore be safe to run late and out
/// of order: delivering an older event after a newer one has been projected must not put older content back into the
/// read model. If it did, a read in between shows old content beside the record's current version, and a save made
/// from that read overwrites the newer save (seen in the Names track's trace, 2026-11-27). Each record type's
/// projection writes the record as it stands and uses the event only to find it.
/// </summary>
public sealed class ProjectionReplayTests : IDisposable
{
    private static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(30);
    private static readonly DateTime ArrestedAt = new(2026, 11, 1, 14, 30, 0, DateTimeKind.Unspecified);
    private static readonly DateTime IssuedAt = new(2026, 11, 1, 15, 0, 0, DateTimeKind.Unspecified);

    private readonly SqliteConnection _connection;
    private readonly BeforeReadModelWrite _beforeReadModelWrite = new();
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();

    public ProjectionReplayTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        // Transient, as in production, and with the audit interceptor AddInfrastructure registers, so the records'
        // CreatedAt and ModifiedAt are stamped as in production: the projections copy them.
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(
            (sp, o) => o.UseSqlite(_connection).AddInterceptors(
                new AuditInterceptor(sp.GetRequiredService<IModificationContext>()), _beforeReadModelWrite),
            ServiceLifetime.Transient);
        services.AddTransient<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<ITenantProvider>(_ => new FixedTenant(_jurisdictionId, _agencyId, _userId));
        services.AddScoped<IModificationContext>(_ => new UserModificationContext(_userId));
        services.AddScoped<ICurrentUserContext, TestCurrentUser>();
        services.AddScoped<IDomainEventDispatcher, MediatRDomainEventDispatcher>();
        services.AddSingleton<IUserLookupService>(new TestUserNames(new Dictionary<Guid, string>()));
        services.AddApplication();
        services.AddSingleton(new DomainEventTypeRegistry(typeof(IDomainEvent).Assembly));
        services.AddSingleton<IApplicationActivityTracker, ApplicationActivityTracker>();
        services.AddSingleton(Options.Create(new ApplicationMaintenanceOptions()));
        services.AddScoped<DeadLetterQueueWriter>();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    private UserModificationContext Context => new(_userId);

    // ── A details event delivered again after two newer saves, one test per record type ─────────────────────────

    [Fact]
    public async Task An_incident_details_event_delivered_again_after_a_newer_save_leaves_the_newer_content()
    {
        var incident = NewIncident("First");
        await SaveAsync(db => db.Incidents.Add(incident));
        await SaveAsync(async db => (await db.Incidents.SingleAsync(i => i.Id == incident.Id))
            .UpdateDetails(Details("Second"), null, Context));
        await SaveAsync(async db => (await db.Incidents.SingleAsync(i => i.Id == incident.Id))
            .UpdateDetails(Details("Third"), null, Context));
        Assert.Equal("Third", await IncidentReadModelDescriptionAsync(incident.Id));

        // The outbox's routine pass reaches the first update after the second was projected.
        await RedeliverAsync<IncidentDetailsUpdatedDomainEvent>(incident.Id, nth: 0);

        Assert.Equal("Third", await IncidentReadModelDescriptionAsync(incident.Id));
        var (row, record) = await ReadAsync(async db => (
            await db.IncidentReadModels.AsNoTracking().SingleAsync(r => r.Id == incident.Id),
            await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident.Id)));
        Assert.Equal((record.RecordNumber, _agencyId, record.ModifiedBy), (row.RecordNumber, row.AgencyId, row.ModifiedBy));
    }

    [Fact]
    public async Task A_name_details_event_delivered_again_after_a_newer_save_leaves_the_newer_content()
    {
        var name = NewName("First");
        await SaveAsync(db => db.Names.Add(name));
        await SaveAsync(async db => Rename(await db.Names.SingleAsync(n => n.Id == name.Id), "Second"));
        await SaveAsync(async db => Rename(await db.Names.SingleAsync(n => n.Id == name.Id), "Third"));

        await RedeliverAsync<NameDetailsUpdatedDomainEvent>(name.Id, nth: 0);

        var (row, record) = await ReadAsync(async db => (
            await db.NameReadModels.AsNoTracking().SingleAsync(r => r.Id == name.Id),
            await db.Names.AsNoTracking().SingleAsync(n => n.Id == name.Id)));
        Assert.Equal("Third", record.LastOrBusinessName);
        Assert.Equal("Third", row.LastOrBusinessName);
        Assert.Equal((record.RecordNumber, _agencyId, _jurisdictionId), (row.RecordNumber, row.AgencyId, row.JurisdictionId));
    }

    [Fact]
    public async Task An_arrest_details_event_delivered_again_after_a_newer_save_leaves_the_newer_content()
    {
        var arrest = new ArrestFactory().Create(_jurisdictionId, _agencyId, null, ArrestedAt, "AR-First");
        await SaveAsync(db => db.Arrests.Add(arrest));
        await SaveAsync(async db => (await db.Arrests.SingleAsync(a => a.Id == arrest.Id))
            .UpdateDetails(null, ArrestedAt, null, "AR-Second", null, Context));
        await SaveAsync(async db => (await db.Arrests.SingleAsync(a => a.Id == arrest.Id))
            .UpdateDetails(null, ArrestedAt, null, "AR-Third", null, Context));

        await RedeliverAsync<ArrestDetailsUpdatedDomainEvent>(arrest.Id, nth: 0);

        var (row, record) = await ReadAsync(async db => (
            await db.ArrestReadModels.AsNoTracking().SingleAsync(r => r.Id == arrest.Id),
            await db.Arrests.AsNoTracking().SingleAsync(a => a.Id == arrest.Id)));
        Assert.Equal("AR-Third", row.ArrestNum);
        Assert.Equal((record.RecordNumber, _agencyId), (row.RecordNumber, row.AgencyId));
    }

    [Fact]
    public async Task A_citation_details_event_delivered_again_after_a_newer_save_leaves_the_newer_content()
    {
        var citation = new Citation(_jurisdictionId, _agencyId, "First", IssuedAt, "CT-REPLAY");
        await SaveAsync(db => db.Citations.Add(citation));
        await SaveAsync(async db => (await db.Citations.SingleAsync(c => c.Id == citation.Id))
            .UpdateDetails("Second", IssuedAt, null, "CT-REPLAY", null, Context));
        await SaveAsync(async db => (await db.Citations.SingleAsync(c => c.Id == citation.Id))
            .UpdateDetails("Third", IssuedAt, null, "CT-REPLAY", null, Context));

        await RedeliverAsync<CitationDetailsUpdatedDomainEvent>(citation.Id, nth: 0);

        var (row, record) = await ReadAsync(async db => (
            await db.CitationReadModels.AsNoTracking().SingleAsync(r => r.Id == citation.Id),
            await db.Citations.AsNoTracking().SingleAsync(c => c.Id == citation.Id)));
        Assert.Equal("Third", row.Description);
        Assert.Equal((record.RecordNumber, _agencyId), (row.RecordNumber, row.AgencyId));
    }

    [Fact]
    public async Task A_location_details_event_delivered_again_after_a_newer_save_leaves_the_newer_content()
    {
        var location = new Location(_jurisdictionId, "First St", "Austin");
        await SaveAsync(db => db.Locations.Add(location));
        await SaveAsync(async db => Readdress(await db.Locations.SingleAsync(l => l.Id == location.Id), "Second St"));
        await SaveAsync(async db => Readdress(await db.Locations.SingleAsync(l => l.Id == location.Id), "Third St"));

        await RedeliverAsync<LocationDetailsUpdatedDomainEvent>(location.Id, nth: 0);

        var (row, record) = await ReadAsync(async db => (
            await db.LocationReadModels.AsNoTracking().SingleAsync(r => r.Id == location.Id),
            await db.Locations.AsNoTracking().SingleAsync(l => l.Id == location.Id)));
        Assert.Equal("Third St", row.StreetAddress);
        Assert.Equal((record.RecordNumber, _jurisdictionId), (row.RecordNumber, row.JurisdictionId));
    }

    [Fact]
    public async Task A_narrative_content_event_delivered_again_after_a_newer_save_leaves_the_newer_content()
    {
        var narrative = new Narrative(_jurisdictionId, "First", "The first account.");
        await SaveAsync(db => db.Narratives.Add(narrative));
        await SaveAsync(async db => (await db.Narratives.SingleAsync(n => n.Id == narrative.Id))
            .UpdateContent("Second", "The second account.", Context));
        await SaveAsync(async db => (await db.Narratives.SingleAsync(n => n.Id == narrative.Id))
            .UpdateContent("Third", "The third account.", Context));

        await RedeliverAsync<NarrativeContentUpdatedDomainEvent>(narrative.Id, nth: 0);

        var (row, record) = await ReadAsync(async db => (
            await db.NarrativeReadModels.AsNoTracking().SingleAsync(r => r.Id == narrative.Id),
            await db.Narratives.AsNoTracking().SingleAsync(n => n.Id == narrative.Id)));
        Assert.Equal(("Third", "The third account."), (row.Title, row.Content));
        Assert.Equal((record.RecordNumber, _jurisdictionId), (row.RecordNumber, row.JurisdictionId));
    }

    // ── Out of order: a delete delivered after the restore, a lock taken delivered after the release ────────────

    [Fact]
    public async Task A_name_delete_delivered_again_after_the_restore_leaves_the_name_listed()
    {
        var name = NewName("Restored");
        await SaveAsync(db => db.Names.Add(name));
        await SaveAsync(async db => (await db.Names.SingleAsync(n => n.Id == name.Id)).SoftDelete(_userId));
        Assert.False(await ReadAsync(db => db.NameReadModels.AnyAsync(r => r.Id == name.Id)));
        await SaveAsync(async db => (await db.Names.IgnoreQueryFilters().SingleAsync(n => n.Id == name.Id)).Restore(_userId));
        Assert.True(await ReadAsync(db => db.NameReadModels.AnyAsync(r => r.Id == name.Id)));

        await RedeliverAsync<NameSoftDeletedDomainEvent>(name.Id, nth: 0);

        var row = await ReadAsync(db => db.NameReadModels.AsNoTracking().SingleOrDefaultAsync(r => r.Id == name.Id));
        Assert.NotNull(row);
        Assert.Equal("Restored", row.LastOrBusinessName);
    }

    [Fact]
    public async Task An_incident_delete_delivered_again_after_the_restore_leaves_the_incident_not_deleted()
    {
        var incident = NewIncident("Restored");
        await SaveAsync(db => db.Incidents.Add(incident));
        await SaveAsync(async db => (await db.Incidents.SingleAsync(i => i.Id == incident.Id)).SoftDelete(_userId));
        Assert.True(await ReadAsync(db => db.IncidentReadModels.Where(r => r.Id == incident.Id).Select(r => r.IsDeleted).SingleAsync()));
        await SaveAsync(async db => (await db.Incidents.IgnoreQueryFilters().SingleAsync(i => i.Id == incident.Id)).Restore(_userId));

        await RedeliverAsync<IncidentSoftDeletedDomainEvent>(incident.Id, nth: 0);

        Assert.False(await ReadAsync(db => db.IncidentReadModels.Where(r => r.Id == incident.Id).Select(r => r.IsDeleted).SingleAsync()));
    }

    [Fact]
    public async Task A_lock_taken_delivered_again_after_its_release_leaves_the_incident_unlocked()
    {
        var incident = NewIncident("Locked once");
        await SaveAsync(db => db.Incidents.Add(incident));
        await SaveAsync(async db => (await db.Incidents.SingleAsync(i => i.Id == incident.Id)).AcquireLock(Context, LockTimeout));
        await SaveAsync(async db => (await db.Incidents.SingleAsync(i => i.Id == incident.Id)).ReleaseLock(Context));

        await RedeliverAsync<LockAcquiredDomainEvent<Incident>>(incident.Id, nth: 0);

        var row = await ReadAsync(db => db.IncidentReadModels.AsNoTracking().SingleAsync(r => r.Id == incident.Id));
        Assert.Equal((false, (Guid?)null), (row.IsLocked, row.LockedByUserId));
    }

    [Fact]
    public async Task A_lock_taken_delivered_again_after_its_release_leaves_the_name_unlocked()
    {
        var name = NewName("Locked once");
        await SaveAsync(db => db.Names.Add(name));
        await SaveAsync(async db => (await db.Names.SingleAsync(n => n.Id == name.Id)).AcquireLock(Context, LockTimeout));
        await SaveAsync(async db => (await db.Names.SingleAsync(n => n.Id == name.Id)).ReleaseLock(Context));

        await RedeliverAsync<LockAcquiredDomainEvent<Name>>(name.Id, nth: 0);

        var row = await ReadAsync(db => db.NameReadModels.AsNoTracking().SingleAsync(r => r.Id == name.Id));
        Assert.Equal((false, (Guid?)null), (row.IsLocked, row.LockedByUserId));
    }

    // ── The incident's arrest count follows its links ────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_arrest_link_delivered_again_leaves_the_incident_counting_one_arrest()
    {
        var incident = NewIncident("One arrest");
        var arrest = new ArrestFactory().Create(_jurisdictionId, _agencyId, null, ArrestedAt, "AR-LINK");
        await SaveAsync(db => { db.Incidents.Add(incident); db.Arrests.Add(arrest); });
        var link = new IncidentArrestLink(_jurisdictionId, incident.Id, arrest.Id, _userId);
        await SaveAsync(db => db.IncidentArrestLinks.Add(link));
        Assert.Equal(1, await ArrestCountAsync(incident.Id));

        await RedeliverAsync<ArrestLinkedToIncidentDomainEvent>(link.Id, nth: 0);

        Assert.Equal(1, await ArrestCountAsync(incident.Id));
    }

    [Fact]
    public async Task An_arrest_link_delivered_again_after_an_unlink_and_a_relink_leaves_the_incident_counting_one_arrest()
    {
        var incident = NewIncident("Relinked");
        var arrest = new ArrestFactory().Create(_jurisdictionId, _agencyId, null, ArrestedAt, "AR-RELINK");
        await SaveAsync(db => { db.Incidents.Add(incident); db.Arrests.Add(arrest); });
        var first = new IncidentArrestLink(_jurisdictionId, incident.Id, arrest.Id, _userId);
        await SaveAsync(db => db.IncidentArrestLinks.Add(first));
        await SaveAsync(async db =>
        {
            var link = await db.IncidentArrestLinks.SingleAsync(l => l.Id == first.Id);
            link.Unlink(_userId);
            db.IncidentArrestLinks.Remove(link);
        });
        Assert.Equal(0, await ArrestCountAsync(incident.Id));
        await SaveAsync(db => db.IncidentArrestLinks.Add(new IncidentArrestLink(_jurisdictionId, incident.Id, arrest.Id, _userId)));
        Assert.Equal(1, await ArrestCountAsync(incident.Id));

        // The first link's event, delivered again after the link it describes is gone.
        await RedeliverAsync<ArrestLinkedToIncidentDomainEvent>(first.Id, nth: 0);

        Assert.Equal(1, await ArrestCountAsync(incident.Id));
    }

    // ── The rebuild writes rows with the projections' mapping ────────────────────────────────────────────────────

    [Fact]
    public async Task The_rebuild_writes_the_same_rows_as_the_projections()
    {
        var incident = NewIncident("Rebuilt");
        var name = NewName("Rebuilt");
        var arrest = new ArrestFactory().Create(_jurisdictionId, _agencyId, name.Id, ArrestedAt, "AR-REBUILT");
        var citation = new Citation(_jurisdictionId, _agencyId, "Rebuilt", IssuedAt, "CT-REBUILT");
        await SaveAsync(db => { db.Incidents.Add(incident); db.Names.Add(name); db.Arrests.Add(arrest); db.Citations.Add(citation); });
        await SaveAsync(db => db.IncidentArrestLinks.Add(new IncidentArrestLink(_jurisdictionId, incident.Id, arrest.Id, _userId)));
        await SaveAsync(async db => (await db.Incidents.SingleAsync(i => i.Id == incident.Id)).UpdateDetails(Details("Rebuilt, then saved"), null, Context));
        await SaveAsync(async db => (await db.Names.SingleAsync(n => n.Id == name.Id)).AcquireLock(Context, LockTimeout));
        await SaveAsync(async db => (await db.Citations.SingleAsync(c => c.Id == citation.Id)).AcquireLock(Context, LockTimeout));

        var projected = await RowsAsync();
        using (var scope = _provider.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ISender>().Send(new RebuildReadModelsCommand());
        var rebuilt = await RowsAsync();

        Assert.Equivalent(projected, rebuilt, strict: true);
        Assert.Equal(1, rebuilt.Incident.ArrestCount);
        Assert.True(rebuilt.Name.IsLocked);
        Assert.True(rebuilt.Citation.IsLocked);

        Task<(IncidentReadModel Incident, NameReadModel Name, ArrestReadModel Arrest, CitationReadModel Citation)> RowsAsync() =>
            ReadAsync(async db => (
                await db.IncidentReadModels.AsNoTracking().SingleAsync(r => r.Id == incident.Id),
                await db.NameReadModels.AsNoTracking().SingleAsync(r => r.Id == name.Id),
                await db.ArrestReadModels.AsNoTracking().SingleAsync(r => r.Id == arrest.Id),
                await db.CitationReadModels.AsNoTracking().SingleAsync(r => r.Id == citation.Id)));
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────────────────────

    private Incident NewIncident(string description) => new IncidentFactory().Create(new CreateIncidentRequest
    {
        JurisdictionId = _jurisdictionId,
        AgencyId = _agencyId,
        Details = Details(description),
    });

    [Fact]
    public async Task A_sync_that_read_the_record_before_a_newer_save_writes_the_newer_state_in_the_end()
    {
        var incident = NewIncident("First");
        await SaveAsync(db => db.Incidents.Add(incident));

        // The save of "Older" projects; just before its sync writes the row, a save of "Newer" commits and its own sync
        // writes first. The slower sync then writes the "Older" it read, and nothing delivers either event again.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<IncidentReadModel>().Any(e => e.State == EntityState.Modified),
            () => SaveAsync(async db => (await db.Incidents.SingleAsync(i => i.Id == incident.Id))
                .UpdateDetails(Details("Newer"), null, Context)));
        await SaveAsync(async db => (await db.Incidents.SingleAsync(i => i.Id == incident.Id))
            .UpdateDetails(Details("Older"), null, Context));

        Assert.True(_beforeReadModelWrite.Fired, "the newer save ran while the older one's sync was writing");
        Assert.Equal("Newer", await IncidentReadModelDescriptionAsync(incident.Id));
    }

    [Fact]
    public async Task Two_first_deliveries_of_one_record_at_once_leave_one_row_and_the_rest_of_the_save_projected()
    {
        var first = NewIncident("First of the save");
        var second = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = _jurisdictionId,
            AgencyId = _agencyId,
            Details = new IncidentDetails { IncidentNum = "INC-REPLAY-2", LocalNum = "", Description = "Second of the save" },
        });

        // The first incident's row is about to be added when another delivery of its creation adds it first.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<IncidentReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.Id == first.Id),
            async () =>
            {
                using var scope = _provider.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IPublisher>()
                    .Publish(new IncidentCreatedDomainEvent(first.Id, _userId));
            });
        await SaveAsync(db =>
        {
            db.Incidents.Add(first);
            db.Incidents.Add(second);
        });

        Assert.True(_beforeReadModelWrite.Fired, "the other delivery added the row first");
        Assert.Equal("First of the save", await IncidentReadModelDescriptionAsync(first.Id));
        // The losing insert did not fail the dispatch, so the event after it was projected too.
        Assert.Equal("Second of the save", await IncidentReadModelDescriptionAsync(second.Id));
    }

    private static IncidentDetails Details(string description) =>
        new() { IncidentNum = "INC-REPLAY", LocalNum = "", Description = description };

    private Name NewName(string lastName) => new(
        _jurisdictionId, _agencyId, NameTypes.Person, lastName, "Avery", middleName: null,
        sexId: null, raceId: null, dateOfBirth: null, driversLicenseNumber: null, driversLicenseStateId: null,
        heightInches: null, weightLbs: null, hairColorId: null, eyeColorId: null, suffixId: null, placeOfBirth: null,
        fbiNumber: null, localNumber: null, socialSecurityNumber: null, isCitizen: false, deceasedDate: null);

    private void Rename(Name name, string lastName) => name.UpdateDetails(
        name.NameType, lastName, name.FirstName, middleName: null,
        sexId: null, raceId: null, dateOfBirth: null, driversLicenseNumber: null, driversLicenseStateId: null,
        heightInches: null, weightLbs: null, hairColorId: null, eyeColorId: null, suffixId: null, placeOfBirth: null,
        fbiNumber: null, localNumber: null, socialSecurityNumber: null, isCitizen: false, deceasedDate: null, Context);

    private void Readdress(Location location, string streetAddress) => location.UpdateDetails(
        streetAddress, location.City, streetNumber: null, preDirectionId: null, streetTypeId: null, postDirectionId: null,
        stateId: null, countryId: null, zip: null, aptSuite: null, coordinates: null, commonPlaceName: null, comments: null,
        address: null, Context);

    private async Task<string?> IncidentReadModelDescriptionAsync(Guid id)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().IncidentReadModels
            .Where(i => i.Id == id).Select(i => i.Description).SingleAsync();
    }

    private Task<int> ArrestCountAsync(Guid incidentId) =>
        ReadAsync(db => db.IncidentReadModels.Where(r => r.Id == incidentId).Select(r => r.ArrestCount).SingleAsync());

    private async Task<T> ReadAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        using var scope = _provider.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private async Task SaveAsync(Action<AppDbContext> change) => await SaveAsync(db => { change(db); return Task.CompletedTask; });

    private async Task SaveAsync(Func<AppDbContext, Task> change)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await change(db);
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Has the outbox processor deliver one stored event again (the <paramref name="nth"/> event of its type for the
    /// aggregate, oldest first) after newer saves were projected: what a process that stopped between a commit and
    /// marking its events delivered leaves, and what the processor did for every event before it skipped delivered ones.
    /// </summary>
    private async Task RedeliverAsync<TEvent>(Guid aggregateId, int nth)
    {
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var type = typeof(TEvent).Name;
            var messages = await db.OutboxMessages.OrderBy(m => m.OccurredOnUtc).ToListAsync();
            var target = messages.Where(m => m.AggregateId == aggregateId && m.Type.Contains(type)).ElementAt(nth);
            // Only the target is left to deliver: every other event has been delivered already, so the processor's
            // pass reaches this one after newer saves were projected, out of order.
            foreach (var message in messages)
            {
                if (message.Id == target.Id)
                    db.Entry(message).Property(m => m.ProcessedOnUtc).CurrentValue = null;
                else if (message.ProcessedOnUtc is null)
                    message.MarkProcessed();
            }
            await db.SaveChangesAsync();
        }

        await new OutboxProcessor(
            _provider,
            _provider.GetRequiredService<DomainEventTypeRegistry>(),
            _provider.GetRequiredService<IApplicationActivityTracker>(),
            _provider.GetRequiredService<IOptions<ApplicationMaintenanceOptions>>(),
            NullLogger<OutboxProcessor>.Instance).ProcessOutboxMessages(CancellationToken.None);
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }

    /// <summary>
    /// Runs another save once, just before the first projection save that <c>when</c> picks, as a concurrent request
    /// would commit in the window between a sync's read and its write.
    /// </summary>
    private sealed class BeforeReadModelWrite : SaveChangesInterceptor
    {
        private Func<DbContext, bool>? _when;
        private Func<Task>? _then;

        public bool Fired { get; private set; }

        public void Arm(Func<DbContext, bool> when, Func<Task> then) => (_when, _then) = (when, then);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (_when is { } when && _then is { } then && eventData.Context is { } context && when(context))
            {
                (_when, _then) = (null, null);
                Fired = true;
                await then();
            }
            return await base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class FixedTenant(Guid jurisdiction, Guid agency, Guid user) : ITenantProvider
    {
        public Guid GetAgencyId() => agency;
        public Guid GetJurisdictionId() => jurisdiction;
        public Guid GetUserId() => user;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }
}
