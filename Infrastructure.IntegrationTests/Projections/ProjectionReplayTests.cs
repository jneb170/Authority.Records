using System.Data.Common;
using System.Linq.Expressions;
using System.Text.Json;
using System.Text.RegularExpressions;
using Infrastructure.IntegrationTests.Postgres;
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
using Modules.Records.Application.Picklists.Commands.ConvertLegacyDescriptorCodes;
using Modules.Records.Application.Picklists.Commands.CreatePicklistItem;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.FieldContacts;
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
public sealed partial class ProjectionReplayTests : IDisposable
{
    private static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(30);
    private static readonly DateTime ArrestedAt = new(2026, 11, 1, 14, 30, 0, DateTimeKind.Unspecified);
    private static readonly DateTime IssuedAt = new(2026, 11, 1, 15, 0, 0, DateTimeKind.Unspecified);

    private readonly BeforeReadModelWrite _beforeReadModelWrite = new();
    private readonly BeforeReadModelRead _beforeReadModelRead = new();
    private readonly BeforeEachCommand _beforeEachCommand = new();
    private SqliteConnection? _connection;
    private PostgresTestDatabase? _postgres;
    private ServiceProvider _provider = null!;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    /// <summary>Another jurisdiction for new scopes to act in, for a test that needs one; the test's own when null.</summary>
    private Guid? _actingIn;
    /// <summary>Another agency of the jurisdiction for new scopes to act for, for a test that needs one; the test's own when null.</summary>
    private Guid? _actingFor;

    private const string Sqlite = "SQLite";
    private const string Postgres = "PostgreSQL";

    /// <summary>
    /// Every test runs on in-memory SQLite, and again on PostgreSQL, the database the application runs on (roadmap
    /// 1.6D), where a server is configured (<see cref="PostgresTestServer"/>; CI always has one). The two differ in
    /// what these paths lean on: how a key conflict and an update that matched no row are reported, how a save is
    /// batched, and how a time is stored.
    /// </summary>
    public static TheoryData<string> Databases()
    {
        var databases = new TheoryData<string> { Sqlite };
        if (PostgresTestServer.IsConfigured)
            databases.Add(Postgres);
        return databases;
    }

    private bool OnPostgres => _postgres is not null;

    private void Start(string database)
    {
        if (database == Postgres)
            _postgres = new PostgresTestDatabase();
        else
        {
            _connection = new SqliteConnection("DataSource=:memory:");
            _connection.Open();
        }

        var services = new ServiceCollection();
        services.AddLogging();
        // Transient, as in production, and with the audit interceptor AddInfrastructure registers, so the records'
        // CreatedAt and ModifiedAt are stamped as in production: the projections copy them.
        if (_postgres is { } postgres)
            services.AddDbContext<AppDbContext>(
                (sp, o) => o.UseNpgsql(postgres.ConnectionString).AddInterceptors(
                    new AuditInterceptor(sp.GetRequiredService<IModificationContext>()), _beforeReadModelWrite, _beforeReadModelRead, _beforeEachCommand),
                ServiceLifetime.Transient);
        else
            services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(
                (sp, o) => o.UseSqlite(_connection!).AddInterceptors(
                    new AuditInterceptor(sp.GetRequiredService<IModificationContext>()), _beforeReadModelWrite, _beforeReadModelRead, _beforeEachCommand),
                ServiceLifetime.Transient);
        services.AddTransient<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddTransient<IRecordRestrictionMaintenance, RecordRestrictionMaintenance>();
        services.AddScoped<ITenantProvider>(_ => new FixedTenant(_actingIn ?? _jurisdictionId, _actingFor ?? _agencyId, _userId));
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

    [Theory, MemberData(nameof(Databases))]
    public async Task An_incident_details_event_delivered_again_after_a_newer_save_leaves_the_newer_content(string database)
    {
        Start(database);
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

    [Theory, MemberData(nameof(Databases))]
    public async Task A_name_details_event_delivered_again_after_a_newer_save_leaves_the_newer_content(string database)
    {
        Start(database);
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

    [Theory, MemberData(nameof(Databases))]
    public async Task An_arrest_details_event_delivered_again_after_a_newer_save_leaves_the_newer_content(string database)
    {
        Start(database);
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

    [Theory, MemberData(nameof(Databases))]
    public async Task A_citation_details_event_delivered_again_after_a_newer_save_leaves_the_newer_content(string database)
    {
        Start(database);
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

    [Theory, MemberData(nameof(Databases))]
    public async Task A_location_details_event_delivered_again_after_a_newer_save_leaves_the_newer_content(string database)
    {
        Start(database);
        var location = new LocationFactory().Create(_jurisdictionId, "First St", "Austin");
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

    [Theory, MemberData(nameof(Databases))]
    public async Task A_narrative_content_event_delivered_again_after_a_newer_save_leaves_the_newer_content(string database)
    {
        Start(database);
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

    [Theory, MemberData(nameof(Databases))]
    public async Task A_name_delete_delivered_again_after_the_restore_leaves_the_name_listed(string database)
    {
        Start(database);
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

    [Theory, MemberData(nameof(Databases))]
    public async Task An_incident_delete_delivered_again_after_the_restore_leaves_the_incident_not_deleted(string database)
    {
        Start(database);
        var incident = NewIncident("Restored");
        await SaveAsync(db => db.Incidents.Add(incident));
        await SaveAsync(async db => (await db.Incidents.SingleAsync(i => i.Id == incident.Id)).SoftDelete(_userId));
        Assert.True(await ReadAsync(db => db.IncidentReadModels.Where(r => r.Id == incident.Id).Select(r => r.IsDeleted).SingleAsync()));
        await SaveAsync(async db => (await db.Incidents.IgnoreQueryFilters().SingleAsync(i => i.Id == incident.Id)).Restore(_userId));

        await RedeliverAsync<IncidentSoftDeletedDomainEvent>(incident.Id, nth: 0);

        Assert.False(await ReadAsync(db => db.IncidentReadModels.Where(r => r.Id == incident.Id).Select(r => r.IsDeleted).SingleAsync()));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_lock_taken_delivered_again_after_its_release_leaves_the_incident_unlocked(string database)
    {
        Start(database);
        var incident = NewIncident("Locked once");
        await SaveAsync(db => db.Incidents.Add(incident));
        await SaveAsync(async db => (await db.Incidents.SingleAsync(i => i.Id == incident.Id)).AcquireLock(Context, LockTimeout));
        await SaveAsync(async db => (await db.Incidents.SingleAsync(i => i.Id == incident.Id)).ReleaseLock(Context));

        await RedeliverAsync<LockAcquiredDomainEvent<Incident>>(incident.Id, nth: 0);

        var row = await ReadAsync(db => db.IncidentReadModels.AsNoTracking().SingleAsync(r => r.Id == incident.Id));
        Assert.Equal((false, (Guid?)null), (row.IsLocked, row.LockedByUserId));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_lock_taken_delivered_again_after_its_release_leaves_the_name_unlocked(string database)
    {
        Start(database);
        var name = NewName("Locked once");
        await SaveAsync(db => db.Names.Add(name));
        await SaveAsync(async db => (await db.Names.SingleAsync(n => n.Id == name.Id)).AcquireLock(Context, LockTimeout));
        await SaveAsync(async db => (await db.Names.SingleAsync(n => n.Id == name.Id)).ReleaseLock(Context));

        await RedeliverAsync<LockAcquiredDomainEvent<Name>>(name.Id, nth: 0);

        var row = await ReadAsync(db => db.NameReadModels.AsNoTracking().SingleAsync(r => r.Id == name.Id));
        Assert.Equal((false, (Guid?)null), (row.IsLocked, row.LockedByUserId));
    }

    // ── The incident's arrest count follows its links ────────────────────────────────────────────────────────────

    [Theory, MemberData(nameof(Databases))]
    public async Task An_arrest_link_delivered_again_leaves_the_incident_counting_one_arrest(string database)
    {
        Start(database);
        var incident = NewIncident("One arrest");
        var arrest = new ArrestFactory().Create(_jurisdictionId, _agencyId, null, ArrestedAt, "AR-LINK");
        await SaveAsync(db => { db.Incidents.Add(incident); db.Arrests.Add(arrest); });
        var link = new IncidentArrestLink(_jurisdictionId, incident.Id, arrest.Id, _userId);
        await SaveAsync(db => db.IncidentArrestLinks.Add(link));
        Assert.Equal(1, await ArrestCountAsync(incident.Id));

        await RedeliverAsync<ArrestLinkedToIncidentDomainEvent>(link.Id, nth: 0);

        Assert.Equal(1, await ArrestCountAsync(incident.Id));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task An_arrest_link_delivered_again_after_an_unlink_and_a_relink_leaves_the_incident_counting_one_arrest(string database)
    {
        Start(database);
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

    [Theory, MemberData(nameof(Databases))]
    public async Task Every_record_keeps_its_row_while_the_rebuild_runs(string database)
    {
        Start(database);
        await NewRecordOfEveryTypeAsync();
        var before = await AllRowsAsync();

        // The rebuild used to empty every table first and fill them one by one, so a request that came meanwhile found
        // no record at all ("not found"). Before each of its statements, another connection's request reads the rows.
        var statements = 0;
        var missing = new SortedSet<string>();
        _beforeEachCommand.Run = async command =>
        {
            statements++;
            // The SQLite database has one connection, which no other command may use while a save's transaction is open.
            if (database != Postgres && command.Transaction is not null)
                return;
            foreach (var (type, rows) in await AllRowsAsync())
                if (rows.Count < before[type].Count)
                    missing.Add(type);
        };
        await RebuildAsync();
        _beforeEachCommand.Run = null;

        Assert.True(statements > RebuiltRows.Length, "the rebuild was watched");
        Assert.Empty(missing);
        Assert.Equivalent(before, await AllRowsAsync(), strict: true);
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task The_rebuild_writes_no_row_that_is_right_already(string database)
    {
        Start(database);
        await NewRecordOfEveryTypeAsync();

        var writes = new List<string>();
        _beforeEachCommand.Run = command =>
        {
            if (WritesReadModels().IsMatch(command.CommandText))
                writes.Add(command.CommandText);
            return Task.CompletedTask;
        };
        await RebuildAsync();
        Assert.Empty(writes);

        // And it does see a write where there is one.
        await SaveAsync(db => db.IncidentReadModels.ExecuteDeleteAsync());
        await RebuildAsync();
        _beforeEachCommand.Run = null;
        Assert.NotEmpty(writes);
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task The_rebuild_puts_right_every_types_wrong_missing_and_left_over_rows(string database)
    {
        Start(database);
        await NewRecordOfEveryTypeAsync();
        var right = await AllRowsAsync();

        await using (var db = NewContext())
            foreach (var rows in RebuiltRows)
                await rows.SpoilAsync(db);
        Assert.All(await AllRowsAsync(), rows => Assert.NotEqual(Json(right[rows.Key]), Json(rows.Value)));
        await RebuildAsync();
        await AssertRightAsync();

        // Each record's row is missing, and a row whose record is not there is left over.
        await using (var db = NewContext())
            foreach (var rows in RebuiltRows)
                await rows.OrphanAsync(db);
        Assert.All(await AllRowsAsync(), rows => Assert.NotEqual(Json(right[rows.Key]), Json(rows.Value)));
        await RebuildAsync();
        await AssertRightAsync();

        async Task AssertRightAsync() =>
            Assert.All(await AllRowsAsync(), rows => Assert.Equal(Json(right[rows.Key]), Json(rows.Value)));

        // A set of match keys is replaced whole, so its rows' own ids are new ones.
        static IEnumerable<string> Json(List<object> rows) => rows
            .Select(r => JsonSerializer.Serialize(r is NameMatchKeyReadModel key
                ? new { key.NameId, key.KeySource, key.LastNameKey, key.FirstNameKey }
                : r))
            .Order(StringComparer.Ordinal);
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task The_rebuild_removes_the_row_of_every_record_that_is_no_longer_there(string database)
    {
        Start(database);
        await NewRecordOfEveryTypeAsync();
        await using (var db = NewContext())
        {
            // Deleted, unlinked and disposed of without any event, so only the rebuild can take the rows away.
            await db.Names.ExecuteUpdateAsync(set => set.SetProperty(r => r.IsDeleted, true));
            await db.Arrests.ExecuteUpdateAsync(set => set.SetProperty(r => r.IsDeleted, true));
            await db.Citations.ExecuteUpdateAsync(set => set.SetProperty(r => r.IsDeleted, true));
            await db.Cases.ExecuteUpdateAsync(set => set.SetProperty(r => r.IsDeleted, true));
            await db.Mugshots.ExecuteUpdateAsync(set => set.SetProperty(r => r.IsDeleted, true));
            await db.NameInvolvements.ExecuteUpdateAsync(set => set.SetProperty(r => r.IsDeleted, true));
            await db.PropertyItems.ExecuteUpdateAsync(set => set.SetProperty(r => r.IsDeleted, true));
            await db.Vehicles.ExecuteUpdateAsync(set => set.SetProperty(r => r.IsDeleted, true));
            await db.IncidentArrestLinks.ExecuteDeleteAsync();
            await db.IncidentCitationLinks.ExecuteDeleteAsync();
            await db.MugshotLinks.ExecuteDeleteAsync();
            await db.FieldContacts.ExecuteUpdateAsync(set => set.SetProperty(r => r.DisposedAtUtc, DateTime.UtcNow));
            await db.Incidents.ExecuteUpdateAsync(set => set.SetProperty(r => r.IsDeleted, true));
        }
        await RebuildAsync();

        // A deleted incident keeps its row, flagged, for those who may see deleted reports.
        var left = (await AllRowsAsync()).Where(rows => rows.Value.Count > 0).ToList();
        Assert.Equal([nameof(IncidentReadModel)], left.Select(rows => rows.Key));
        var incident = Assert.IsType<IncidentReadModel>(Assert.Single(left[0].Value));
        Assert.Equal((true, 0, 0), (incident.IsDeleted, incident.ArrestCount, incident.CitationCount));
    }

    /// <summary>One jurisdiction holds several agencies, and whoever's request starts the rebuild, it is of all of them.</summary>
    [Theory, MemberData(nameof(Databases))]
    public async Task A_rebuild_started_in_another_agency_keeps_and_adds_this_ones_rows(string database)
    {
        Start(database);
        await NewRecordOfEveryTypeAsync();
        var before = (await AllRowsAsync()).ToDictionary(rows => rows.Key, rows => rows.Value.Count);

        _actingFor = Guid.NewGuid();
        await RebuildAsync();
        Assert.Equal(before, (await AllRowsAsync()).ToDictionary(rows => rows.Key, rows => rows.Value.Count));

        await RebuildMissingRowsAsync();
        Assert.Equal(before, (await AllRowsAsync()).ToDictionary(rows => rows.Key, rows => rows.Value.Count));
    }

    /// <summary>
    /// The rebuild reads the rows before the records. The other way round, a record created between the two would have a row and
    /// no record to the rebuild, which would take the row away, and the record would be "not found" until its next look.
    /// </summary>
    [Theory, MemberData(nameof(Databases))]
    public async Task A_record_created_between_the_rebuilds_two_reads_never_loses_its_row(string database)
    {
        Start(database);
        await SaveAsync(db => db.Names.Add(NewName("There before")));

        // Before the second of the two reads, whichever it is.
        string? firstRead = null;
        var created = false;
        var removed = new List<string>();
        _beforeEachCommand.Run = async command =>
        {
            if (command.CommandText.StartsWith("DELETE FROM \"NameReadModels\"", StringComparison.Ordinal))
                removed.Add(command.CommandText);
            var read = command.CommandText.Contains("FROM \"NameReadModels\"") ? "rows"
                : command.CommandText.Contains("FROM \"Names\"") && command.CommandText.Contains("\"LastOrBusinessName\"") ? "records"
                : null;
            if (created || read is null)
                return;
            firstRead ??= read;
            if (read == firstRead)
                return;
            created = true;
            await SaveAsync(db => db.Names.Add(NewName("Created meanwhile")));
        };
        await RebuildAsync();
        _beforeEachCommand.Run = null;

        Assert.True(created, "a name was created between the two reads");
        Assert.Empty(removed);
        Assert.Equal((2, 2), await ReadAsync(async db => (await db.Names.CountAsync(), await db.NameReadModels.CountAsync())));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_record_saved_at_every_look_of_the_rebuild_does_not_cost_the_later_types_their_turn(string database)
    {
        Start(database);
        var (incident, _) = await NewRecordOfEveryTypeAsync();
        var vehicles = await ReadAsync(db => db.VehicleReadModels.CountAsync());
        await SaveAsync(db => db.VehicleReadModels.ExecuteDeleteAsync());
        // A restriction its record does not call for: the citation has no juvenile on it.
        await SaveAsync(async db => db.Add(new RestrictedRecord(
            await db.Citations.Select(c => c.Id).SingleAsync(), _jurisdictionId, _agencyId, RestrictableRecordTypes.Citation,
            RecordRestrictions.Juvenile, DateTime.UtcNow)));

        // Each time the rebuild has read the incidents' rows and is about to read the incidents, this one is saved, and its own
        // projection writes its row: the row as the rebuild read it is always behind. (Not while the restrictions are
        // recomputed: that runs in a transaction, which SQLite's one connection could not save beside.)
        var saved = 0;
        _beforeEachCommand.Run = async command =>
        {
            if (command.Transaction is null
                && command.CommandText.Contains("FROM \"Incidents\"") && command.CommandText.Contains("\"Description\""))
                await SaveAsync(db => DescribeOpenIncidentAsync(db, incident.Id, $"Edit {++saved}"));
        };
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(RebuildAsync);
        _beforeEachCommand.Run = null;

        Assert.Contains(nameof(IncidentReadModel), failure.Message);
        Assert.True(saved > 3, "the incident was saved at every look");
        Assert.Equal($"Edit {saved}", await IncidentReadModelDescriptionAsync(incident.Id));
        Assert.Equal(vehicles, await ReadAsync(db => db.VehicleReadModels.CountAsync()));
        Assert.False(
            await ReadAsync(db => db.Set<RestrictedRecord>().IgnoreQueryFilters().AnyAsync(r => r.RecordType == RestrictableRecordTypes.Citation)),
            "the restrictions were recomputed before the rebuild failed");
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_record_saved_while_the_rebuild_puts_its_wrong_row_right_ends_with_the_newer_row(string database)
    {
        Start(database);
        var (incident, involvement) = await NewRecordOfEveryTypeAsync();
        await using (var db = NewContext())
            await db.IncidentReadModels.ExecuteUpdateAsync(set => set.SetProperty(r => r.Description, "?"));

        // The rebuild has read the incident and is about to write its row when a newer save commits and projects.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<IncidentReadModel>().Any(e => e.State == EntityState.Modified),
            () => SaveAsync(db => DescribeOpenIncidentAsync(db, incident.Id, "Newer")));
        await RebuildAsync();
        Assert.True(_beforeReadModelWrite.Fired, "the incident was saved while the rebuild wrote its row");
        Assert.Equal("Newer", await IncidentReadModelDescriptionAsync(incident.Id));

        // An involvement's row carries no revision that would refuse the older write: the rebuild writes the date it read
        // over the newer one, and has to look again.
        var older = new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Unspecified);
        var newer = new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Unspecified);
        await SaveAsync(async db => (await db.NameInvolvements.SingleAsync(i => i.Id == involvement.Id)).ChangeInvolvedOn(older, _userId));
        await SaveAsync(db => db.InvolvementReadModels.ExecuteUpdateAsync(set => set.SetProperty(r => r.InvolvedOn, (DateTime?)null)));
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<InvolvementReadModel>().Any(e => e.State == EntityState.Modified),
            () => SaveAsync(async db => (await db.NameInvolvements.SingleAsync(i => i.Id == involvement.Id)).ChangeInvolvedOn(newer, _userId)));
        await RebuildAsync();
        Assert.True(_beforeReadModelWrite.Fired, "the involvement was saved while the rebuild wrote its row");
        Assert.Equal(newer, await ReadAsync(db => db.InvolvementReadModels.Where(r => r.Id == involvement.Id).Select(r => r.InvolvedOn).SingleAsync()));
    }

    /// <summary>
    /// After an upgrade that changed what a row says every row is wrong, and officers go on saving: a save of the rebuild that
    /// one of them stops is written again without holding up the other records' rows, or the types after them.
    /// </summary>
    [Theory, MemberData(nameof(Databases))]
    public async Task Records_edited_during_each_save_of_the_rebuild_do_not_end_it(string database)
    {
        Start(database);
        var names = Enumerable.Range(0, 6).Select(i => NewName($"Before {(char)('A' + i)}")).ToList();
        var vehicle = new Vehicle(_jurisdictionId, _agencyId, new VehicleDetails { MakeCode = "HOND" });
        await SaveAsync(db => { db.Names.AddRange(names); db.Vehicles.Add(vehicle); });
        await using (var db = NewContext())
        {
            await db.NameReadModels.ExecuteUpdateAsync(set => set.SetProperty(r => r.LastOrBusinessName, "?"));
            await db.VehicleReadModels.ExecuteDeleteAsync();
        }

        // Each time the rebuild is about to write name rows, one of those names is renamed: its own projection writes its row first.
        var renamed = new List<Guid>();
        var next = Guid.Empty;
        ArmNextRename();
        await RebuildAsync();

        Assert.Equal(3, renamed.Distinct().Count());
        var (records, rows) = await ReadAsync(async db => (
            await db.Names.OrderBy(n => n.Id).Select(n => n.LastOrBusinessName).ToListAsync(),
            await db.NameReadModels.OrderBy(r => r.Id).Select(r => r.LastOrBusinessName).ToListAsync()));
        Assert.Equal(3, records.Count(n => n.StartsWith("After", StringComparison.Ordinal)));
        Assert.Equal(records, rows);
        Assert.True(await ReadAsync(db => db.VehicleReadModels.AnyAsync(r => r.Id == vehicle.Id)));

        void ArmNextRename() => _beforeReadModelWrite.Arm(
            context =>
            {
                next = context.ChangeTracker.Entries<NameReadModel>()
                    .Where(e => e.State == EntityState.Modified && !renamed.Contains(e.Entity.Id)).Select(e => e.Entity.Id).LastOrDefault();
                return next != Guid.Empty;
            },
            async () =>
            {
                var id = next;
                renamed.Add(id);
                await SaveAsync(async db => Rename(await db.Names.SingleAsync(n => n.Id == id), $"After {(char)('A' + renamed.Count)}"));
                if (renamed.Count < 3)
                    ArmNextRename();
            });
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task The_rebuild_writes_the_same_rows_as_the_projections(string database)
    {
        Start(database);
        var incident = NewIncident("Rebuilt");
        var name = NewName("Rebuilt");
        var arrest = new ArrestFactory().Create(_jurisdictionId, _agencyId, name.Id, ArrestedAt, "AR-REBUILT");
        var citation = new Citation(_jurisdictionId, _agencyId, "Rebuilt", IssuedAt, "CT-REBUILT");
        await SaveAsync(db => { db.Incidents.Add(incident); db.Names.Add(name); db.Arrests.Add(arrest); db.Citations.Add(citation); });
        await SaveAsync(db => db.IncidentArrestLinks.Add(new IncidentArrestLink(_jurisdictionId, incident.Id, arrest.Id, _userId)));
        // With a span and a report time (post-MVP item 2), so their columns and offsets are compared too.
        var chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        var from = new DateTime(2025, 1, 15, 8, 47, 0, DateTimeKind.Utc);
        await SaveAsync(async db => (await db.Incidents.SingleAsync(i => i.Id == incident.Id)).UpdateDetails(
            Details("Rebuilt, then saved"), from, Context, chicago, new IncidentWhen(from.AddMinutes(11), from.AddHours(4))));
        await SaveAsync(async db => (await db.Names.SingleAsync(n => n.Id == name.Id)).AcquireLock(Context, LockTimeout));
        await SaveAsync(async db => (await db.Citations.SingleAsync(c => c.Id == citation.Id)).AcquireLock(Context, LockTimeout));

        var projected = await RowsAsync();
        using (var scope = _provider.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ISender>().Send(new RebuildReadModelsCommand());
        var rebuilt = await RowsAsync();

        Assert.Equivalent(projected, rebuilt, strict: true);
        Assert.Equal(1, rebuilt.Incident.ArrestCount);
        Assert.Equal((from.AddMinutes(11), (short?)-360), (rebuilt.Incident.OccurredToUtc, rebuilt.Incident.OccurredToOffsetMinutes));
        Assert.Equal((from.AddHours(4), (short?)-360), (rebuilt.Incident.ReportedOnUtc, rebuilt.Incident.ReportedOnOffsetMinutes));
        Assert.True(rebuilt.Name.IsLocked);
        Assert.True(rebuilt.Citation.IsLocked);

        Task<(IncidentReadModel Incident, NameReadModel Name, ArrestReadModel Arrest, CitationReadModel Citation)> RowsAsync() =>
            ReadAsync(async db => (
                await db.IncidentReadModels.AsNoTracking().SingleAsync(r => r.Id == incident.Id),
                await db.NameReadModels.AsNoTracking().SingleAsync(r => r.Id == name.Id),
                await db.ArrestReadModels.AsNoTracking().SingleAsync(r => r.Id == arrest.Id),
                await db.CitationReadModels.AsNoTracking().SingleAsync(r => r.Id == citation.Id)));
    }

    /// <summary>
    /// Field contacts (roadmap 1.17 PR 2): the rebuild writes the row the projection wrote, a deleted contact's (flagged,
    /// for those who may see deleted contacts) and one under another agency included.
    /// </summary>
    [Theory, MemberData(nameof(Databases))]
    public async Task The_rebuild_writes_the_same_field_contact_rows_as_the_projection(string database)
    {
        Start(database);
        var place = new LocationFactory().Create(_jurisdictionId, "100 Main", "Austin");
        var kept = NewFieldContact(place.Id, FieldContactKind.Consensual);
        var deleted = NewFieldContact(place.Id, FieldContactKind.Detention);
        var another = NewFieldContact(place.Id, FieldContactKind.MotorVehicleStop, Guid.NewGuid());
        await SaveAsync(db => { db.Locations.Add(place); db.FieldContacts.AddRange(kept, deleted, another); });
        await SaveAsync(async db => (await db.FieldContacts.SingleAsync(c => c.Id == deleted.Id)).SoftDelete(_userId, "Entered twice"));
        await SaveAsync(async db =>
        {
            var contact = await db.FieldContacts.SingleAsync(c => c.Id == kept.Id);
            contact.ChangeOwningUnit(Guid.NewGuid(), "Patrol", Context, LockTimeout);
            contact.AcquireLock(Context, LockTimeout);
        });

        var projected = await RowsAsync();
        // One row is gone and one is wrong, so rows the rebuild left alone would not pass for rows it wrote.
        await using (var db = NewContext())
        {
            await db.FieldContactReadModels.IgnoreQueryFilters().Where(r => r.Id == another.Id).ExecuteDeleteAsync();
            await db.FieldContactReadModels.IgnoreQueryFilters().Where(r => r.Id == kept.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.Kind, "Stale").SetProperty(r => r.IsLocked, false));
        }
        await RebuildAsync();
        var rebuilt = await RowsAsync();

        Assert.Equivalent(projected, rebuilt, strict: true);
        Assert.Equal(3, rebuilt.Count);
        var row = rebuilt.Single(r => r.Id == kept.Id);
        Assert.True(row.IsLocked);
        Assert.NotNull(row.OwningUnitId);
        Assert.Equal(("Consensual", "Draft", (Guid?)place.Id, false), (row.Kind, row.ContactStatus, row.LocationId, row.IsDeleted));
        Assert.True(rebuilt.Single(r => r.Id == deleted.Id).IsDeleted);

        Task<List<FieldContactReadModel>> RowsAsync() => ReadAsync(db =>
            db.FieldContactReadModels.IgnoreQueryFilters().AsNoTracking().OrderBy(r => r.RecordNumber).ToListAsync());
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_field_contacts_older_events_delivered_again_leave_its_row_as_the_contact_stands(string database)
    {
        Start(database);
        var place = new LocationFactory().Create(_jurisdictionId, "100 Main", "Austin");
        var contact = NewFieldContact(place.Id, FieldContactKind.Consensual);
        await SaveAsync(db => { db.Locations.Add(place); db.FieldContacts.Add(contact); });
        await SaveAsync(async db => (await db.FieldContacts.SingleAsync(c => c.Id == contact.Id)).SoftDelete(_userId, "Entered twice"));
        await SaveAsync(async db => (await db.FieldContacts.IgnoreQueryFilters().SingleAsync(c => c.Id == contact.Id)).Restore(_userId));
        await SaveAsync(async db => (await db.FieldContacts.SingleAsync(c => c.Id == contact.Id)).AcquireLock(Context, LockTimeout));
        await SaveAsync(async db => (await db.FieldContacts.SingleAsync(c => c.Id == contact.Id)).ReleaseLock(Context));

        await RedeliverAsync<FieldContactSoftDeletedDomainEvent>(contact.Id, nth: 0);
        await RedeliverAsync<LockAcquiredDomainEvent<FieldContact>>(contact.Id, nth: 0);
        await RedeliverAsync<FieldContactCreatedDomainEvent>(contact.Id, nth: 0);

        var row = await ReadAsync(db => db.FieldContactReadModels.AsNoTracking().SingleAsync(r => r.Id == contact.Id));
        Assert.Equal((false, false, (Guid?)null), (row.IsDeleted, row.IsLocked, row.LockedByUserId));
        Assert.Equal(
            await ReadAsync(db => db.FieldContacts.Where(c => c.Id == contact.Id).Select(c => c.ContentVersion).SingleAsync()),
            row.ContentVersion);
    }

    // ── The version travels with its content ─────────────────────────────────────────────────────────────────────

    [Theory, MemberData(nameof(Databases))]
    public async Task A_row_carries_the_version_of_the_record_it_was_copied_from(string database)
    {
        Start(database);
        var incident = NewIncident("Versioned");
        var name = NewName("Versioned");
        var arrest = new ArrestFactory().Create(_jurisdictionId, _agencyId, null, ArrestedAt, "AR-VERSION");
        var citation = new Citation(_jurisdictionId, _agencyId, "Versioned", IssuedAt, "CT-VERSION");
        var location = new LocationFactory().Create(_jurisdictionId, "First St", "Austin");
        var narrative = new Narrative(_jurisdictionId, "Statement", "First text");
        await SaveAsync(db =>
        {
            db.Incidents.Add(incident); db.Names.Add(name); db.Arrests.Add(arrest); db.Citations.Add(citation);
            db.Locations.Add(location); db.Narratives.Add(narrative);
        });
        var created = await RecordVersionsAsync();
        Assert.DoesNotContain(Guid.Empty, created);
        Assert.Equal(created, await RowVersionsAsync());

        // A save of each moves the record's version, and the row's with it.
        await SaveAsync(async db =>
        {
            (await db.Incidents.SingleAsync(i => i.Id == incident.Id)).UpdateDetails(Details("Edited"), null, Context);
            Rename(await db.Names.SingleAsync(n => n.Id == name.Id), "Edited");
            Readdress(await db.Locations.SingleAsync(l => l.Id == location.Id), "Second St");
        });
        var edited = await RecordVersionsAsync();
        Assert.NotEqual(created[0], edited[0]);
        Assert.NotEqual(created[1], edited[1]);
        Assert.NotEqual(created[4], edited[4]);
        Assert.Equal(edited, await RowVersionsAsync());

        // A lock is not content: neither version moves.
        await SaveAsync(async db => (await db.Incidents.SingleAsync(i => i.Id == incident.Id)).AcquireLock(Context, LockTimeout));
        Assert.Equal(edited, await RecordVersionsAsync());
        Assert.Equal(edited, await RowVersionsAsync());

        // The rebuild copies the version with the content (it rebuilds the first four types).
        await RebuildAsync();
        Assert.Equal(edited, await RowVersionsAsync());

        Task<List<Guid>> RecordVersionsAsync() => ReadAsync(async db => new List<Guid>
        {
            await db.Incidents.Where(r => r.Id == incident.Id).Select(r => r.ContentVersion).SingleAsync(),
            await db.Names.Where(r => r.Id == name.Id).Select(r => r.ContentVersion).SingleAsync(),
            await db.Arrests.Where(r => r.Id == arrest.Id).Select(r => r.ContentVersion).SingleAsync(),
            await db.Citations.Where(r => r.Id == citation.Id).Select(r => r.ContentVersion).SingleAsync(),
            await db.Locations.Where(r => r.Id == location.Id).Select(r => r.ContentVersion).SingleAsync(),
            await db.Narratives.Where(r => r.Id == narrative.Id).Select(r => r.ContentVersion).SingleAsync(),
        });
        Task<List<Guid>> RowVersionsAsync() => ReadAsync(async db => new List<Guid>
        {
            await db.IncidentReadModels.Where(r => r.Id == incident.Id).Select(r => r.ContentVersion).SingleAsync(),
            await db.NameReadModels.Where(r => r.Id == name.Id).Select(r => r.ContentVersion).SingleAsync(),
            await db.ArrestReadModels.Where(r => r.Id == arrest.Id).Select(r => r.ContentVersion).SingleAsync(),
            await db.CitationReadModels.Where(r => r.Id == citation.Id).Select(r => r.ContentVersion).SingleAsync(),
            await db.LocationReadModels.Where(r => r.Id == location.Id).Select(r => r.ContentVersion).SingleAsync(),
            await db.NarrativeReadModels.Where(r => r.Id == narrative.Id).Select(r => r.ContentVersion).SingleAsync(),
        });
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_save_that_moves_only_the_version_still_reaches_the_row_and_writes_no_audit_row(string database)
    {
        Start(database);
        var incident = NewIncident("Charges only");
        await SaveAsync(db => db.Incidents.Add(incident));
        var auditRows = await ReadAsync(db => db.AuditLogReadModels.IgnoreQueryFilters().CountAsync());
        var before = await ReadAsync(db => db.IncidentReadModels.Where(r => r.Id == incident.Id).Select(r => r.ContentVersion).SingleAsync());

        // What a save handler does when it changes something the incident keeps in another table (its charges, its
        // segments): the incident raises no event of its own that its projection hears, only its version moves.
        await SaveAsync(async db => (await db.Incidents.SingleAsync(i => i.Id == incident.Id)).MarkContentChanged());

        var record = await ReadAsync(db => db.Incidents.Where(r => r.Id == incident.Id).Select(r => r.ContentVersion).SingleAsync());
        Assert.NotEqual(before, record);
        // The row follows, so a read after this save hands out the version the next save is checked against.
        Assert.Equal(record, await ReadAsync(db => db.IncidentReadModels.Where(r => r.Id == incident.Id).Select(r => r.ContentVersion).SingleAsync()));
        // Nobody did anything the record's own events do not say: the notice is in the outbox, and not in the audit trail.
        Assert.Equal(2, await ReadAsync(db => db.OutboxMessages.CountAsync(m =>
            m.AggregateId == incident.Id && m.Type.Contains(nameof(RecordContentChangedDomainEvent<Incident>)))));
        Assert.Equal(auditRows, await ReadAsync(db => db.AuditLogReadModels.IgnoreQueryFilters().CountAsync()));

        // The outbox delivers the notice by itself too. The row is first left behind its record, as when a save's
        // own dispatch failed: a newer description and version are written straight to the incident's table, with no
        // event and no projection. Only the notice's delivery can then bring the row up to date.
        var newer = Guid.NewGuid();
        await SaveAsync(db => db.Incidents.Where(i => i.Id == incident.Id).ExecuteUpdateAsync(set => set
            .SetProperty(i => i.Description, "Newer")
            .SetProperty(i => i.ContentVersion, newer)));
        Assert.Equal("Charges only", await IncidentReadModelDescriptionAsync(incident.Id));
        await RedeliverAsync<RecordContentChangedDomainEvent<Incident>>(incident.Id, nth: 1);
        Assert.Equal("Newer", await IncidentReadModelDescriptionAsync(incident.Id));
        Assert.Equal(newer, await ReadAsync(db => db.IncidentReadModels.Where(r => r.Id == incident.Id).Select(r => r.ContentVersion).SingleAsync()));
        // The processor read the notice back from its stored form and delivered it: processed, not failed.
        var notices = await ReadAsync(db => db.OutboxMessages
            .Where(m => m.AggregateId == incident.Id && m.Type.Contains(nameof(RecordContentChangedDomainEvent<Incident>)))
            .OrderBy(m => m.OccurredOnUtc).ToListAsync());
        Assert.NotNull(notices[1].ProcessedOnUtc);
        Assert.Null(notices[1].Error);
        Assert.False(notices[1].IsFailedPermanently);
    }

    // A save marks the outbox rows of the events it delivered, in one statement, and the outbox processor delivers
    // only what is left. On both databases, because the statement and its race with the processor's claim are theirs.

    [Theory, MemberData(nameof(Databases))]
    public async Task An_event_the_save_delivered_is_marked_processed_and_the_processor_does_not_deliver_it_again(string database)
    {
        Start(database);
        var incident = NewIncident("Delivered once");
        await SaveAsync(db => db.Incidents.Add(incident));

        // Its created event and the notice of its first content version.
        var messages = await OutboxOfAsync(incident.Id);
        Assert.Equal(2, messages.Count);
        Assert.All(messages, m =>
        {
            Assert.NotNull(m.ProcessedOnUtc);
            Assert.Null(m.ProcessingStartedOnUtc);
            Assert.Null(m.Error);
        });

        // The row is then left behind its record: the description changes in the incident's table with no event and
        // no projection. A second delivery of either event would bring the row up to date; the processor has none.
        await SaveAsync(db => db.Incidents.Where(i => i.Id == incident.Id).ExecuteUpdateAsync(set => set
            .SetProperty(i => i.Description, "Changed with no event")));
        await ProcessOutboxAsync();

        Assert.Equal("Delivered once", await IncidentReadModelDescriptionAsync(incident.Id));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_notice_delivered_in_another_jurisdictions_scope_is_left_to_the_processor(string database)
    {
        Start(database);
        var incident = NewIncident("Saved from another scope");
        await SaveAsync(db => db.Incidents.Add(incident));

        // A save from a scope whose tenant is not the incident's jurisdiction (work that reaches across tenants with
        // the filters off) gives the incident a new version. The notice's outbox row names the incident's own
        // jurisdiction; its delivery in the saving scope cannot see the incident, and leaves the row without failing.
        _actingIn = Guid.NewGuid();
        await SaveAsync(async db => (await db.Incidents.IgnoreQueryFilters().SingleAsync(i => i.Id == incident.Id)).MarkContentChanged());
        _actingIn = null;

        var version = await ReadAsync(db => db.Incidents.Where(i => i.Id == incident.Id).Select(i => i.ContentVersion).SingleAsync());
        Assert.NotEqual(version, await RowVersionAsync());
        // So the notice is not marked delivered,
        var notice = (await OutboxOfAsync(incident.Id))
            .Where(m => m.Type.Contains(nameof(RecordContentChangedDomainEvent<Incident>)))
            .OrderBy(m => m.OccurredOnUtc).Last();
        Assert.Equal(_jurisdictionId, notice.JurisdictionId);
        Assert.Null(notice.ProcessedOnUtc);

        // and the processor, which delivers each row in the row's own jurisdiction, brings the row up to date.
        await ProcessOutboxAsync();
        Assert.Equal(version, await RowVersionAsync());

        Task<Guid> RowVersionAsync() => ReadAsync(db => db.IncidentReadModels
            .Where(r => r.Id == incident.Id).Select(r => r.ContentVersion).SingleAsync());
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task An_outbox_row_the_processor_claimed_while_the_save_delivered_its_event_is_left_to_the_processor(string database)
    {
        Start(database);
        var incident = NewIncident("Claimed meanwhile");
        // The save is delivering the created event (its projection is about to write the row) when the processor's
        // pass reaches that event's outbox row and claims it.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<IncidentReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.Id == incident.Id),
            () => SaveAsync(async db => (await db.OutboxMessages
                .SingleAsync(m => m.AggregateId == incident.Id && m.Type.Contains(nameof(IncidentCreatedDomainEvent)))).MarkProcessing()));
        await SaveAsync(db => db.Incidents.Add(incident));

        Assert.True(_beforeReadModelWrite.Fired, "the row was claimed during the save's delivery");
        var messages = await OutboxOfAsync(incident.Id);
        var created = messages.Single(m => m.Type.Contains(nameof(IncidentCreatedDomainEvent)));
        var notice = messages.Single(m => m.Type.Contains(nameof(RecordContentChangedDomainEvent<Incident>)));
        // The claimed row is the processor's to finish: not marked, its claim as it was. The other row is marked.
        Assert.Null(created.ProcessedOnUtc);
        Assert.NotNull(created.ProcessingStartedOnUtc);
        Assert.NotNull(notice.ProcessedOnUtc);
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_claim_made_with_an_outbox_row_as_it_was_before_the_save_marked_it_is_refused(string database)
    {
        Start(database);
        var incident = NewIncident("Marked meanwhile");
        // The processor's pass reads the event's outbox row while the save is still delivering the event, and tries
        // to claim it only after the save has marked it.
        await using var processor = NewContext();
        OutboxMessage? read = null;
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<IncidentReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.Id == incident.Id),
            async () => read = await processor.OutboxMessages
                .SingleAsync(m => m.AggregateId == incident.Id && m.Type.Contains(nameof(IncidentCreatedDomainEvent))));
        await SaveAsync(db => db.Incidents.Add(incident));

        Assert.NotNull(read);
        Assert.Null(read.ProcessedOnUtc);
        read.MarkProcessing();
        // The mark gave the row a new RowVersion, so the claim matches no row, and the processor goes on to the next
        // message instead of delivering this one again.
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => processor.SaveChangesAsync());
        var stored = (await OutboxOfAsync(incident.Id)).Single(m => m.Id == read.Id);
        Assert.NotNull(stored.ProcessedOnUtc);
        Assert.Null(stored.ProcessingStartedOnUtc);
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_sync_that_read_the_record_before_a_save_of_its_version_alone_writes_the_newer_version_in_the_end(string database)
    {
        Start(database);
        var incident = NewIncident("Version only");
        await SaveAsync(db => db.Incidents.Add(incident));

        // A sync as IncidentReadModelSync stages it, with one thing in between: after it has read the incident and
        // before it reads the row, a save that moves only the content version commits (charges only: no event, so the
        // event counter stays where it was), and that save's own notice writes the row with the newer version.
        await using var db = NewContext();
        var stages = 0;
        await RecordReadModelSync.RunAsync<RecordRevision>(
            db,
            async ct =>
            {
                stages++;
                var read = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident.Id, ct);
                if (stages == 1)
                    await SaveAsync(async other => (await other.Incidents.SingleAsync(i => i.Id == incident.Id)).MarkContentChanged());
                var row = await db.IncidentReadModels.SingleAsync(r => r.Id == incident.Id, ct);
                row.Refresh(read, 0, 0);
                return (new RecordRevision(read.Version, read.ContentVersion), row);
            },
            ct => db.Incidents.AsNoTracking().Where(i => i.Id == incident.Id)
                .Select(i => (RecordRevision?)new RecordRevision(i.Version, i.ContentVersion)).FirstOrDefaultAsync(ct),
            CancellationToken.None);

        // The slower sync wrote the version it had read over the newer one, saw that the record had moved although
        // its event counter had not, and wrote again: the row is not left with a version its record no longer has,
        // which would refuse the user's next save.
        Assert.Equal(2, stages);
        Assert.Equal(
            await ReadAsync(r => r.Incidents.Where(i => i.Id == incident.Id).Select(i => i.ContentVersion).SingleAsync()),
            await ReadAsync(r => r.IncidentReadModels.Where(m => m.Id == incident.Id).Select(m => m.ContentVersion).SingleAsync()));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_sync_never_writes_its_changes_onto_a_row_another_sync_wrote_since_it_read_the_row(string database)
    {
        Start(database);
        var incident = NewIncident("First");
        await SaveAsync(db => db.Incidents.Add(incident));

        // The description is changed and then changed back, each a save of its own with a new version, and a slow
        // sync has read the incident in between, at the changed description.
        await SaveAsync(db => db.Incidents.Where(i => i.Id == incident.Id).ExecuteUpdateAsync(set => set
            .SetProperty(i => i.Description, "Changed").SetProperty(i => i.ContentVersion, Guid.NewGuid())));
        var readInBetween = await ReadAsync(db => db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident.Id));
        var latest = Guid.NewGuid();
        await SaveAsync(db => db.Incidents.Where(i => i.Id == incident.Id).ExecuteUpdateAsync(set => set
            .SetProperty(i => i.Description, "First").SetProperty(i => i.ContentVersion, latest)));

        // A sync as IncidentReadModelSync stages it reads the incident as it stands and the row, which still says
        // "First", as this sync's incident does. Before it saves, the slow sync writes what it read.
        await using var db = NewContext();
        var stages = 0;
        await RecordReadModelSync.RunAsync<RecordRevision>(
            db,
            async ct =>
            {
                stages++;
                var read = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident.Id, ct);
                var row = await db.IncidentReadModels.SingleAsync(r => r.Id == incident.Id, ct);
                if (stages == 1)
                    await SaveAsync(async other => (await other.IncidentReadModels.SingleAsync(r => r.Id == incident.Id)).Refresh(readInBetween, 0, 0));
                row.Refresh(read, 0, 0);
                return (new RecordRevision(read.Version, read.ContentVersion), row);
            },
            ct => db.Incidents.AsNoTracking().Where(i => i.Id == incident.Id)
                .Select(i => (RecordRevision?)new RecordRevision(i.Version, i.ContentVersion)).FirstOrDefaultAsync(ct),
            CancellationToken.None);

        // A save writes the columns that differ from the row as the sync read it, and the description did not: written
        // onto the slow sync's row, that would be the latest version beside the older description, a row a user could
        // save from and so put the older description back. The save applies only to the row as it was read, so this
        // one failed and the sync ran again, on the row as the slow sync left it.
        Assert.Equal(latest, await ReadAsync(r => r.IncidentReadModels.Where(m => m.Id == incident.Id).Select(m => m.ContentVersion).SingleAsync()));
        Assert.Equal("First", await IncidentReadModelDescriptionAsync(incident.Id));
        Assert.Equal(2, stages);
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task The_descriptor_conversion_gives_the_names_new_version_only_to_rows_that_are_current(string database)
    {
        Start(database);
        // The bulk conversion of legacy descriptor codes writes names and their rows with set-based updates, so no
        // projection runs for it: it has to keep each row's version in step itself, on the database the application
        // runs on too.
        Guid legacyBrown;
        using (var scope = _provider.CreateScope())
            legacyBrown = await scope.ServiceProvider.GetRequiredService<ISender>()
                .Send(new CreatePicklistItemCommand(PicklistTypes.HairColor, "BRN", "Brown", 1));
        var current = NewName("Current");
        var behind = NewName("Behind");
        var unversioned = NewName("Unversioned");
        await SaveAsync(db => { db.Names.Add(current); db.Names.Add(behind); db.Names.Add(unversioned); });
        await SaveAsync(async db =>
        {
            // All three have the legacy hair code, on the name and on its row.
            var ids = new[] { current.Id, behind.Id, unversioned.Id };
            await db.Names.Where(n => ids.Contains(n.Id)).ExecuteUpdateAsync(set => set.SetProperty(n => n.HairColorId, legacyBrown));
            await db.NameReadModels.Where(n => ids.Contains(n.Id)).ExecuteUpdateAsync(set => set.SetProperty(n => n.HairColorId, legacyBrown));
            // A save whose projection has not run: the name has a newer weight and version, its row the older ones.
            await db.Names.Where(n => n.Id == behind.Id).ExecuteUpdateAsync(set => set
                .SetProperty(n => n.WeightLbs, 200).SetProperty(n => n.ContentVersion, Guid.NewGuid()));
            // A row written before rows stored a version.
            await db.NameReadModels.Where(n => n.Id == unversioned.Id).ExecuteUpdateAsync(set => set.SetProperty(n => n.ContentVersion, Guid.Empty));
        });
        var before = await ReadAsync(db => db.Names.Where(n => n.Id == current.Id).Select(n => n.ContentVersion).SingleAsync());

        using (var scope = _provider.CreateScope())
            Assert.Equal(3, await scope.ServiceProvider.GetRequiredService<ISender>().Send(new ConvertLegacyDescriptorCodesCommand()));

        var brown = await ReadAsync(db => db.PicklistItems
            .Where(i => i.PicklistType == PicklistTypes.HairColor && i.Value == "BRO").Select(i => i.Id).SingleAsync());
        var names = await ReadAsync(db => db.Names.AsNoTracking().ToDictionaryAsync(n => n.Id));
        var rows = await ReadAsync(db => db.NameReadModels.AsNoTracking().ToDictionaryAsync(n => n.Id));
        Assert.All(names.Values, n => Assert.Equal(brown, n.HairColorId));

        // A current row takes the change and its name's new version.
        Assert.NotEqual(before, names[current.Id].ContentVersion);
        Assert.Equal((brown, names[current.Id].ContentVersion), (rows[current.Id].HairColorId, rows[current.Id].ContentVersion));
        // A row that was behind keeps its older content and version: with the name's new one it would go out as
        // current, and a save made from it would write its older weight over the newer save.
        Assert.Equal(200, names[behind.Id].WeightLbs);
        Assert.NotEqual(200, rows[behind.Id].WeightLbs);
        Assert.NotEqual(names[behind.Id].ContentVersion, rows[behind.Id].ContentVersion);
        Assert.NotEqual(Guid.Empty, rows[behind.Id].ContentVersion);
        // A row with no version takes the change alone.
        Assert.Equal((brown, Guid.Empty), (rows[unversioned.Id].HairColorId, rows[unversioned.Id].ContentVersion));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_record_nobody_has_edited_names_no_editor_on_its_row_until_someone_edits_it(string database)
    {
        Start(database);
        // The screens show "Updated … by" only when the row names an editor. A new record's own ModifiedBy is its
        // creator, and a lock step is not an edit.
        var location = new LocationFactory().Create(_jurisdictionId, "First St", "Austin");
        var incident = NewIncident("Unedited");
        await SaveAsync(db => { db.Locations.Add(location); db.Incidents.Add(incident); });
        await SaveAsync(async db => (await db.Locations.SingleAsync(l => l.Id == location.Id)).AcquireLock(Context, LockTimeout));
        Assert.Equal((null, null), await EditorsAsync());
        // The rebuild rewrites the incident's row (it does not rebuild locations).
        await RebuildAsync();
        Assert.Equal((null, null), await EditorsAsync());

        await SaveAsync(async db =>
        {
            Readdress(await db.Locations.SingleAsync(l => l.Id == location.Id), "Second St");
            (await db.Incidents.SingleAsync(i => i.Id == incident.Id)).UpdateDetails(Details("Edited"), null, Context);
        });
        Assert.Equal((_userId, _userId), await EditorsAsync());
        await RebuildAsync();
        Assert.Equal((_userId, _userId), await EditorsAsync());

        Task<(Guid?, Guid?)> EditorsAsync() => ReadAsync(async db => (
            await db.LocationReadModels.Where(r => r.Id == location.Id).Select(r => r.ModifiedBy).SingleAsync(),
            await db.IncidentReadModels.Where(r => r.Id == incident.Id).Select(r => r.ModifiedBy).SingleAsync()));
    }

    // ── The sync's re-check and retry ────────────────────────────────────────────────────────────────────────────

    [Theory, MemberData(nameof(Databases))]
    public async Task A_sync_that_read_the_record_before_a_newer_save_writes_the_newer_state_in_the_end(string database)
    {
        Start(database);
        var incident = NewIncident("First");
        await SaveAsync(db => db.Incidents.Add(incident));

        // The save of "Older" projects; just before its sync writes the row, a save of "Newer" commits and its own sync
        // writes first. The slower sync then writes the "Older" it read, and the outbox's later delivery has not run.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<IncidentReadModel>().Any(e => e.State == EntityState.Modified),
            () => SaveAsync(async db => (await db.Incidents.SingleAsync(i => i.Id == incident.Id))
                .UpdateDetails(Details("Newer"), null, Context)));
        await SaveAsync(async db => (await db.Incidents.SingleAsync(i => i.Id == incident.Id))
            .UpdateDetails(Details("Older"), null, Context));

        Assert.True(_beforeReadModelWrite.Fired, "the newer save ran while the older one's sync was writing");
        Assert.Equal("Newer", await IncidentReadModelDescriptionAsync(incident.Id));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task Two_first_deliveries_of_one_record_at_once_leave_one_row_and_the_rest_of_the_save_projected(string database)
    {
        Start(database);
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

    [Theory, MemberData(nameof(Databases))]
    public async Task A_sync_whose_record_moves_during_every_attempt_fails_so_the_outbox_delivers_its_event_later(string database)
    {
        Start(database);
        await using var db = NewContext();
        var stages = 0;

        // The record's revision is never the one the sync read: another save commits during each attempt.
        var content = Guid.NewGuid();
        await Assert.ThrowsAsync<InvalidOperationException>(() => RecordReadModelSync.RunAsync<RecordRevision>(
            db,
            _ => { stages++; return Task.FromResult<(RecordRevision?, object?)>((new RecordRevision(stages, content), null)); },
            _ => Task.FromResult<RecordRevision?>(new RecordRevision(stages + 1, content)),
            CancellationToken.None));

        Assert.Equal(RecordReadModelSync.MaxAttempts, stages);
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_failure_of_a_row_the_caller_staged_is_thrown_to_the_caller(string database)
    {
        Start(database);
        var incident = NewIncident("Synced");
        var other = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = _jurisdictionId,
            AgencyId = _agencyId,
            Details = new IncidentDetails { IncidentNum = "INC-REPLAY-2", LocalNum = "", Description = "Already there" },
        });
        await SaveAsync(db => { db.Incidents.Add(incident); db.Incidents.Add(other); });

        // The sync updates its own row, and the change is a real one (a count), so the save carries two commands on
        // every database. PostgreSQL sends them as one batch, and the batch's failure names both rows, the sync's own
        // included: the sync must not take that for its own row's conflict and run again over the same failure.
        Assert.Equal(1, await StagesUntilThrownAsync());

        // The same when the sync adds its row, as on a record's first delivery: the caller's failure is not taken for
        // another sync having added this row first, since the row is not there.
        await SaveAsync(db => db.IncidentReadModels.Where(r => r.Id == incident.Id).ExecuteDeleteAsync());
        Assert.Equal(1, await StagesUntilThrownAsync());
        Assert.False(await ReadAsync(db => db.IncidentReadModels.AnyAsync(r => r.Id == incident.Id)), "a failed save writes nothing");

        async Task<int> StagesUntilThrownAsync()
        {
            await using var db = NewContext();
            // What the caller staged before the sync cannot be saved: a second row for a record that has one.
            db.IncidentReadModels.Add(IncidentReadModel.From(other, 0, 0));
            var stages = 0;

            await Assert.ThrowsAsync<DbUpdateException>(() => RecordReadModelSync.RunAsync<RecordRevision>(
                db,
                async ct =>
                {
                    stages++;
                    var row = await db.IncidentReadModels.SingleOrDefaultAsync(r => r.Id == incident.Id, ct);
                    if (row is null)
                    {
                        row = IncidentReadModel.From(incident, 1, 0);
                        db.IncidentReadModels.Add(row);
                    }
                    else
                    {
                        row.Refresh(incident, 1, 0);
                    }
                    return (new RecordRevision(incident.Version, incident.ContentVersion), row);
                },
                _ => Task.FromResult<RecordRevision?>(new RecordRevision(incident.Version, incident.ContentVersion)),
                CancellationToken.None));

            // Thrown at once, for the caller (the dispatch) to handle.
            return stages;
        }
    }

    // ── The rebuild, with the projections running ────────────────────────────────────────────────────────────────

    [Theory, MemberData(nameof(Databases))]
    public async Task A_save_committed_while_the_rebuild_runs_keeps_its_newer_row_and_the_rebuild_completes(string database)
    {
        Start(database);
        var name = NewName("Rebuilt");
        var incident = NewIncident("Rebuilt after the names");
        await SaveAsync(db => { db.Names.Add(name); db.Incidents.Add(incident); });
        var oldKeys = await LastNameKeysAsync();
        Assert.NotEmpty(oldKeys);

        // The rebuild has read the names, whose rows are missing, and is about to add them, when a rename commits: its sync
        // finds no row and adds the renamed one first, and its match-key projection writes the new name's keys.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<NameReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.Id == name.Id),
            () => SaveAsync(async db => Rename(await db.Names.SingleAsync(n => n.Id == name.Id), "Okafor")));
        await RebuildMissingRowsAsync();

        Assert.True(_beforeReadModelWrite.Fired, "the rename committed during the rebuild");
        // The rebuild kept the newer row rather than put back the name it had read, and the renamed name's keys rather
        // than add the old name's beside them.
        Assert.Equal("Okafor",
            await ReadAsync(db => db.NameReadModels.Where(r => r.Id == name.Id).Select(r => r.LastOrBusinessName).SingleAsync()));
        var keys = await LastNameKeysAsync();
        Assert.NotEmpty(keys);
        Assert.Empty(keys.Intersect(oldKeys));
        // The types after the names were rebuilt too.
        Assert.Equal("Rebuilt after the names", await IncidentReadModelDescriptionAsync(incident.Id));

        Task<List<string>> LastNameKeysAsync() => ReadAsync(db => db.NameMatchKeyReadModels
            .Where(k => k.NameId == name.Id).Select(k => k.LastNameKey).Distinct().ToListAsync());
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_rename_whose_keys_are_written_while_the_rebuild_adds_its_own_leaves_only_the_new_names_keys(string database)
    {
        Start(database);
        var name = NewName("Rebuilt");
        await SaveAsync(db => db.Names.Add(name));
        var oldKeys = await LastNameKeysAsync();
        Assert.NotEmpty(oldKeys);

        // The rebuild has seen that the name has no keys and is about to add those of the name it read, when a rename
        // commits and its sync writes the new name's keys. The two sets share no surname form, so neither save fails
        // on the other's: the rebuild's keys land beside the newer ones, and the rename's sync, which finds the name
        // unmoved, has already stopped. Only the rebuild can tell, from the name read again.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<NameMatchKeyReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.NameId == name.Id),
            () => SaveAsync(async db => Rename(await db.Names.SingleAsync(n => n.Id == name.Id), "Okafor")));
        await RebuildMissingRowsAsync();

        Assert.True(_beforeReadModelWrite.Fired, "the rename committed while the rebuild added the keys");
        var keys = await LastNameKeysAsync();
        Assert.NotEmpty(keys);
        Assert.Empty(keys.Intersect(oldKeys));

        Task<List<string>> LastNameKeysAsync() => ReadAsync(db => db.NameMatchKeyReadModels
            .Where(k => k.NameId == name.Id).Select(k => k.LastNameKey).Distinct().ToListAsync());
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_record_deleted_while_the_rebuild_adds_its_type_has_no_row_afterwards(string database)
    {
        Start(database);
        var name = NewName("Deleted");
        var kept = NewName("Kept");
        var arrest = new ArrestFactory().Create(_jurisdictionId, _agencyId, null, ArrestedAt, "AR-DELETED");
        var citation = new Citation(_jurisdictionId, _agencyId, "Deleted meanwhile", IssuedAt, "CT-DELETED");
        await SaveAsync(db => { db.Names.Add(name); db.Names.Add(kept); db.Arrests.Add(arrest); db.Citations.Add(citation); });
        Assert.NotEmpty(await KeysAsync(name.Id));

        // The rebuild has read the names, whose rows are missing, and is about to add them, when the name is deleted. Its
        // delete finds no row and no keys to remove, and neither does the outbox's second delivery of it; the rebuild
        // then adds the row and the keys it read before the delete.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<NameReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.Id == name.Id),
            async () =>
            {
                await SaveAsync(async db => (await db.Names.SingleAsync(n => n.Id == name.Id)).SoftDelete(_userId));
                await RedeliverAsync<NameSoftDeletedDomainEvent>(name.Id, nth: 0);
            });
        await RebuildMissingRowsAsync();

        Assert.True(_beforeReadModelWrite.Fired, "the name was deleted during the rebuild");
        Assert.False(await ReadAsync(db => db.NameReadModels.AnyAsync(r => r.Id == name.Id)));
        Assert.Empty(await KeysAsync(name.Id));
        // Only the deleted name's: the other keeps its row and its keys.
        Assert.True(await ReadAsync(db => db.NameReadModels.AnyAsync(r => r.Id == kept.Id)));
        Assert.NotEmpty(await KeysAsync(kept.Id));

        // The same for an arrest and for a citation, whose deleted records have no row either.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<ArrestReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.Id == arrest.Id),
            async () =>
            {
                await SaveAsync(async db => (await db.Arrests.SingleAsync(a => a.Id == arrest.Id)).SoftDelete(_userId));
                await RedeliverAsync<ArrestSoftDeletedDomainEvent>(arrest.Id, nth: 0);
            });
        await RebuildMissingRowsAsync();
        Assert.True(_beforeReadModelWrite.Fired, "the arrest was deleted during the rebuild");
        Assert.False(await ReadAsync(db => db.ArrestReadModels.AnyAsync(r => r.Id == arrest.Id)));

        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<CitationReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.Id == citation.Id),
            async () =>
            {
                await SaveAsync(async db => (await db.Citations.SingleAsync(c => c.Id == citation.Id)).SoftDelete(_userId));
                await RedeliverAsync<CitationSoftDeletedDomainEvent>(citation.Id, nth: 0);
            });
        await RebuildMissingRowsAsync();
        Assert.True(_beforeReadModelWrite.Fired, "the citation was deleted during the rebuild");
        Assert.False(await ReadAsync(db => db.CitationReadModels.AnyAsync(r => r.Id == citation.Id)));
        Assert.True(await ReadAsync(db => db.NameReadModels.AnyAsync(r => r.Id == kept.Id)));

        Task<List<string>> KeysAsync(Guid nameId) => ReadAsync(db => db.NameMatchKeyReadModels
            .Where(k => k.NameId == nameId).Select(k => k.LastNameKey).Distinct().ToListAsync());
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_photo_moved_while_the_rebuild_runs_stays_with_its_new_owner(string database)
    {
        Start(database);
        var retired = NewName("Retired");
        var survivor = NewName("Survivor");
        var photo = NewMugshot("front");
        await SaveAsync(db => { db.Names.Add(retired); db.Names.Add(survivor); db.Mugshots.Add(photo); });
        var link = new MugshotLink(_jurisdictionId, photo.Id, MugshotOwnerTypes.Name, retired.Id, _userId, isPrimary: true, displayOrder: 0);
        await SaveAsync(db => db.MugshotLinks.Add(link));

        // The rebuild has read the photo links and is adding the photos when a merge moves the photo to the survivor:
        // the move's projection adds its link row, under the survivor, before the rebuild adds the one it read.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<MugshotReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.Id == photo.Id),
            () => SaveAsync(async db => (await db.MugshotLinks.SingleAsync(l => l.Id == link.Id))
                .MoveToOwner(survivor.Id, isPrimary: true, displayOrder: 0, _userId)));
        await RebuildMissingRowsAsync();

        Assert.True(_beforeReadModelWrite.Fired, "the photo moved during the rebuild");
        Assert.Equal(survivor.Id,
            await ReadAsync(db => db.MugshotLinkReadModels.Where(r => r.Id == link.Id).Select(r => r.OwnerId).SingleAsync()));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_photo_unlinked_while_the_rebuild_runs_is_not_written_back(string database)
    {
        Start(database);
        var name = NewName("Unlinked");
        var photo = NewMugshot("front");
        await SaveAsync(db => { db.Names.Add(name); db.Mugshots.Add(photo); });
        var link = new MugshotLink(_jurisdictionId, photo.Id, MugshotOwnerTypes.Name, name.Id, _userId, isPrimary: true, displayOrder: 0);
        await SaveAsync(db => db.MugshotLinks.Add(link));

        // The rebuild has read the photo links (for the names' photos) and is adding the names when the photo is
        // unlinked: its projection finds no link row to remove.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<NameReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.Id == name.Id),
            () => SaveAsync(async db =>
            {
                var unlinked = await db.MugshotLinks.SingleAsync(l => l.Id == link.Id);
                unlinked.Unlink(_userId);
                db.MugshotLinks.Remove(unlinked);
            }));
        await RebuildMissingRowsAsync();

        Assert.True(_beforeReadModelWrite.Fired, "the photo was unlinked during the rebuild");
        Assert.False(await ReadAsync(db => db.MugshotLinkReadModels.AnyAsync(r => r.Id == link.Id)));
        Assert.Null(await ReadAsync(db => db.NameReadModels.Where(r => r.Id == name.Id).Select(r => r.PrimaryMugshotUrl).SingleAsync()));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_name_deleted_while_the_rebuild_adds_its_match_keys_has_none_afterwards(string database)
    {
        Start(database);
        var name = NewName("Deleted meanwhile");
        await SaveAsync(db => db.Names.Add(name));

        // The rebuild has read the name and is about to add its keys, which are missing, when the name is deleted: the
        // delete's own projection finds no key to remove.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<NameMatchKeyReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.NameId == name.Id),
            () => SaveAsync(async db => (await db.Names.SingleAsync(n => n.Id == name.Id)).SoftDelete(_userId)));
        await RebuildMissingRowsAsync();

        Assert.True(_beforeReadModelWrite.Fired, "the name was deleted while the rebuild added its keys");
        Assert.False(await ReadAsync(db => db.NameMatchKeyReadModels.AnyAsync(k => k.NameId == name.Id)));
    }

    /// <summary>A save that fails is tried again for the rows it was to write alone, so saves of other records meanwhile do not end the rebuild.</summary>
    [Theory, MemberData(nameof(Databases))]
    public async Task Records_created_during_every_look_of_the_rebuild_do_not_end_it(string database)
    {
        Start(database);
        await SaveAsync(db => db.Names.Add(NewName("There before")));
        await ClearRowsAsync();

        // Each time the rebuild has read the rows or the match keys of the names and is about to read the names, another
        // one is created: a name without a row or a key to the rebuild, whose own projection has written both by then.
        var created = 0;
        _beforeEachCommand.Run = async command =>
        {
            if (created < 20 && command.CommandText.Contains("FROM \"Names\"") && command.CommandText.Contains("\"LastOrBusinessName\""))
                await SaveAsync(db => db.Names.Add(NewName($"Created meanwhile {(char)('A' + created++)}")));
        };
        await RebuildAsync();
        _beforeEachCommand.Run = null;

        Assert.True(created > 4, "names were created during each look at the rows and at the keys");
        var (names, rows, keyed) = await ReadAsync(async db => (
            await db.Names.CountAsync(), await db.NameReadModels.CountAsync(), await db.NameMatchKeyReadModels.Select(k => k.NameId).Distinct().CountAsync()));
        Assert.Equal((created + 1, created + 1, created + 1), (names, rows, keyed));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_name_event_delivered_while_the_rebuild_adds_the_match_keys_leaves_one_set_and_the_rebuild_complete(string database)
    {
        Start(database);
        var name = NewName("Keyed");
        var incident = NewIncident("Rebuilt after the keys");
        await SaveAsync(db => { db.Names.Add(name); db.Incidents.Add(incident); });
        await SaveAsync(async db => Rename(await db.Names.SingleAsync(n => n.Id == name.Id), "Keyed again"));
        var keys = await MatchKeyCountAsync();
        Assert.True(keys > 0, "the name has match keys");

        // The rebuild is about to add the match keys when the outbox delivers the name's details event again: its
        // projection writes the name's keys first, and they collide with the rebuild's on their unique index.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<NameMatchKeyReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.NameId == name.Id),
            () => RedeliverAsync<NameDetailsUpdatedDomainEvent>(name.Id, nth: 0));
        await RebuildMissingRowsAsync();

        Assert.True(_beforeReadModelWrite.Fired, "the details event was delivered during the rebuild");
        Assert.Equal(keys, await MatchKeyCountAsync());
        Assert.Equal("Rebuilt after the keys", await IncidentReadModelDescriptionAsync(incident.Id));

        Task<int> MatchKeyCountAsync() => ReadAsync(db => db.NameMatchKeyReadModels.CountAsync(k => k.NameId == name.Id));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_link_event_delivered_while_the_incident_rows_are_missing_writes_a_link_row_that_names_its_incident(string database)
    {
        Start(database);
        var incident = NewIncident("Linked");
        var name = NewName("Linked");
        var arrest = new ArrestFactory().Create(_jurisdictionId, _agencyId, name.Id, ArrestedAt, "AR-LINKED");
        await SaveAsync(db => { db.Incidents.Add(incident); db.Names.Add(name); db.Arrests.Add(arrest); });
        var link = new IncidentArrestLink(_jurisdictionId, incident.Id, arrest.Id, _userId);
        await SaveAsync(db => db.IncidentArrestLinks.Add(link));
        var recordNumber = await ReadAsync(db => db.Incidents.Where(i => i.Id == incident.Id).Select(i => i.RecordNumber).SingleAsync());

        // While the rebuild adds the arrests, the incident rows are still missing: the link event delivered again then
        // adds the link's row (with the incident's number, read from the incident itself) and the incident's row
        // before the rebuild does. The rebuild keeps both.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<ArrestReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.Id == arrest.Id),
            () => RedeliverAsync<ArrestLinkedToIncidentDomainEvent>(link.Id, nth: 0));
        await RebuildMissingRowsAsync();

        Assert.True(_beforeReadModelWrite.Fired, "the link event was delivered during the rebuild");
        var row = await ReadAsync(db => db.IncidentArrestLinkReadModels.AsNoTracking().SingleAsync(r => r.Id == link.Id));
        Assert.Equal(("INC-REPLAY", recordNumber), (row.IncidentNum, row.IncidentRecordNumber));
        Assert.Equal(1, await ArrestCountAsync(incident.Id));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_name_saved_during_every_attempt_to_write_its_keys_is_settled_before_the_rebuild_ends(string database)
    {
        Start(database);
        var incident = NewIncident("Rebuilt after the names");
        var name = NewName("First");
        await SaveAsync(db => { db.Incidents.Add(incident); db.Names.Add(name); });

        // The name is renamed while the rebuild adds its keys, so the rebuild writes them again at the end.
        // There, a rename commits between each attempt's read of the name and of its keys: the sync writes keys older
        // than the name three times and gives up. Nothing else would correct them (the last rename's own projection
        // ran before the sync's last write), so the rebuild runs the sync again, and that one finds the name still.
        string[] surnames = ["Alder", "Birch", "Cedar"];
        var renames = 0;
        Func<Task> renameDuringTheKeySync = null!;
        renameDuringTheKeySync = async () =>
        {
            var surname = surnames[renames++];
            await SaveAsync(async db => Rename(await db.Names.SingleAsync(n => n.Id == name.Id), surname));
            if (renames < RecordReadModelSync.MaxAttempts)
                _beforeReadModelRead.Arm(IsReadOfTheNamesKeys, renameDuringTheKeySync);
        };
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<NameMatchKeyReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.NameId == name.Id),
            async () =>
            {
                await SaveAsync(async db => Rename(await db.Names.SingleAsync(n => n.Id == name.Id), "Renamed"));
                _beforeReadModelRead.Arm(IsReadOfTheNamesKeys, renameDuringTheKeySync);
            });
        await RebuildMissingRowsAsync();

        Assert.Equal(RecordReadModelSync.MaxAttempts, renames);
        var keys = await ReadAsync(db => db.NameMatchKeyReadModels.Where(k => k.NameId == name.Id).Select(k => k.LastNameKey).Distinct().ToListAsync());
        Assert.Equal(["CEDAR"], keys.Select(k => k.ToUpperInvariant()));
        // And the types rebuilt after the names have their rows.
        Assert.True(await ReadAsync(db => db.IncidentReadModels.AnyAsync(r => r.Id == incident.Id)));

        // A sync's read of one name's keys (the rebuild's own reads of the keys table name no single name).
        static bool IsReadOfTheNamesKeys(string command) =>
            command.Contains("FROM \"NameMatchKeyReadModels\"") && command.Contains("\"NameId\" = ");
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_name_that_cannot_be_settled_fails_the_rebuild_only_after_the_other_names_are_settled(string database)
    {
        Start(database);
        // The rebuild settles names in the order of their ids: the first of these two is saved during every attempt
        // to write its keys, the second is the one whose keys only the rebuild can put right.
        var two = new[] { NewName("Rebuilt"), NewName("Rebuilt") }.OrderBy(n => n.Id.ToString(), StringComparer.Ordinal).ToArray();
        var (busy, renamed) = (two[0], two[1]);
        await SaveAsync(db => db.Names.AddRange(busy, renamed));
        var oldKeys = await LastNameKeysAsync(renamed.Id);
        Assert.NotEmpty(oldKeys);

        string[] surnames = ["Alder", "Birch", "Cedar", "Dogwood", "Elm", "Fir", "Gum", "Hazel", "Ivy"];
        var renames = 0;
        Func<Task> renameDuringTheKeySync = null!;
        renameDuringTheKeySync = async () =>
        {
            var surname = surnames[renames++];
            await SaveAsync(async db => Rename(await db.Names.SingleAsync(n => n.Id == busy.Id), surname));
            if (renames < surnames.Length)
                _beforeReadModelRead.Arm(IsReadOfANamesKeys, renameDuringTheKeySync);
        };
        // The second name is renamed between the rebuild's check of which names have keys and its save of them, so
        // it is left with the rebuild's older set beside the rename's (the test above). The first is saved too, so
        // that the rebuild settles it, first; from then on it is saved again during each of that sync's attempts.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<NameMatchKeyReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.NameId == renamed.Id),
            async () =>
            {
                await SaveAsync(async db => Rename(await db.Names.SingleAsync(n => n.Id == renamed.Id), "Okafor"));
                await SaveAsync(async db => Rename(await db.Names.SingleAsync(n => n.Id == busy.Id), "Unsettled"));
                _beforeReadModelRead.Arm(IsReadOfANamesKeys, renameDuringTheKeySync);
            });

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(RebuildMissingRowsAsync);

        Assert.Contains("could not be settled", failure.Message);
        // Every attempt of every round the rebuild gives a name was used on the first one.
        Assert.Equal(surnames.Length, renames);
        // And the second, after it in the rebuild's order, has the keys of its name as it stands, and only those.
        var keys = await LastNameKeysAsync(renamed.Id);
        Assert.NotEmpty(keys);
        Assert.Empty(keys.Intersect(oldKeys));

        Task<List<string>> LastNameKeysAsync(Guid nameId) => ReadAsync(db => db.NameMatchKeyReadModels
            .Where(k => k.NameId == nameId).Select(k => k.LastNameKey).Distinct().ToListAsync());

        static bool IsReadOfANamesKeys(string command) =>
            command.Contains("FROM \"NameMatchKeyReadModels\"") && command.Contains("\"NameId\" = ");
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_failure_that_is_not_a_name_being_saved_ends_the_rebuilds_last_step_at_once(string database)
    {
        Start(database);
        // Two names, in the order the rebuild settles them (by id). Both are renamed while the rebuild adds the
        // keys, so the rebuild looks at the keys of both again at the end.
        var two = new[] { NewName("Rebuilt"), NewName("Rebuilt") }.OrderBy(n => n.Id.ToString(), StringComparer.Ordinal).ToArray();
        await SaveAsync(db => db.Names.AddRange(two));

        // The read of the first name's keys fails as it does when the database is out of reach. This is not a name
        // that keeps moving: the rebuild does not run the sync again, nor go on to the second name, and reports the
        // failure as it is.
        var readsAfterTheFailure = 0;
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<NameMatchKeyReadModel>().Any(e => e.State == EntityState.Added),
            async () =>
            {
                foreach (var name in two)
                    await SaveAsync(async db => Rename(await db.Names.SingleAsync(n => n.Id == name.Id), "Okafor"));
                _beforeReadModelRead.Arm(IsReadOfANamesKeys, () =>
                {
                    _beforeReadModelRead.Arm(IsReadOfANamesKeys, () => { readsAfterTheFailure++; return Task.CompletedTask; });
                    throw new InvalidOperationException("The database is out of reach.");
                });
            });

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(RebuildMissingRowsAsync);

        Assert.Equal("The database is out of reach.", failure.Message);
        Assert.Equal(0, readsAfterTheFailure);

        static bool IsReadOfANamesKeys(string command) =>
            command.Contains("FROM \"NameMatchKeyReadModels\"") && command.Contains("\"NameId\" = ");
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_duplicate_scan_that_finished_before_the_rebuild_settled_a_names_keys_is_asked_for_again(string database)
    {
        Start(database);
        var name = NewName("Rebuilt");
        var scanned = NameDuplicateScanState.For(_jurisdictionId);
        scanned.Completed(DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddHours(-1), namesScanned: 1, pairsFound: 0, pairsClosed: 0);
        await SaveAsync(db => { db.Names.Add(name); db.NameDuplicateScanStates.Add(scanned); });

        // The rebuild asks for a full scan once the keys are rebuilt. A name was renamed while it added them, so it
        // writes that name's keys again as its last step. In between, a scan runs and finishes: it read the keys the
        // rebuild is about to replace, and its end wrote over the rebuild's request.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<NameMatchKeyReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.NameId == name.Id),
            async () =>
            {
                await SaveAsync(async db => Rename(await db.Names.SingleAsync(n => n.Id == name.Id), "Okafor"));
                _beforeReadModelRead.Arm(
                    command => command.Contains("FROM \"NameMatchKeyReadModels\"") && command.Contains("\"NameId\" = "),
                    () => SaveAsync(async db =>
                    {
                        var state = await db.NameDuplicateScanStates.SingleAsync(s => s.JurisdictionId == _jurisdictionId);
                        Assert.Null(state.LastScanStartedAtUtc);
                        state.Completed(DateTime.UtcNow, DateTime.UtcNow, namesScanned: 1, pairsFound: 0, pairsClosed: 0);
                    }));
            });
        await RebuildMissingRowsAsync();

        Assert.True(_beforeReadModelRead.Fired, "a scan finished between the rebuild's request and its last step");
        // The next scan looks at every name again, with the keys as the rebuild left them.
        Assert.Null(await ReadAsync(db => db.NameDuplicateScanStates
            .Where(s => s.JurisdictionId == _jurisdictionId).Select(s => s.LastScanStartedAtUtc).SingleAsync()));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_name_only_locked_while_the_rebuild_ran_does_not_ask_for_a_second_full_scan(string database)
    {
        Start(database);
        var name = NewName("Rebuilt");
        var scanned = NameDuplicateScanState.For(_jurisdictionId);
        scanned.Completed(DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddHours(-1), namesScanned: 1, pairsFound: 0, pairsClosed: 0);
        await SaveAsync(db => { db.Names.Add(name); db.NameDuplicateScanStates.Add(scanned); });

        // As above, but the name is only locked while the rebuild adds its keys: the lock moves the name's version,
        // so the rebuild looks at its keys again at the end, finds them right and writes nothing. The scan that
        // finished in between read the keys as they still are, and is not made to run over every name again.
        var scanStartedAtUtc = DateTime.UtcNow;
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<NameMatchKeyReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.NameId == name.Id),
            async () =>
            {
                await SaveAsync(async db => (await db.Names.SingleAsync(n => n.Id == name.Id)).AcquireLock(Context, LockTimeout));
                _beforeReadModelRead.Arm(
                    command => command.Contains("FROM \"NameMatchKeyReadModels\"") && command.Contains("\"NameId\" = "),
                    () => SaveAsync(async db =>
                    {
                        var state = await db.NameDuplicateScanStates.SingleAsync(s => s.JurisdictionId == _jurisdictionId);
                        Assert.Null(state.LastScanStartedAtUtc);
                        state.Completed(scanStartedAtUtc, DateTime.UtcNow, namesScanned: 1, pairsFound: 0, pairsClosed: 0);
                    }));
            });
        await RebuildMissingRowsAsync();

        Assert.True(_beforeReadModelRead.Fired, "the rebuild looked at the locked name's keys again, after a scan had finished");
        Assert.NotNull(await ReadAsync(db => db.NameDuplicateScanStates
            .Where(s => s.JurisdictionId == _jurisdictionId).Select(s => s.LastScanStartedAtUtc).SingleAsync()));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task An_involvement_item_or_vehicle_removed_while_the_rebuild_adds_its_row_has_no_row_afterwards(string database)
    {
        Start(database);
        var (incident, name, involvement) = await NewInvolvementAsync("Unlinked while added");
        var item = new PropertyItem(_jurisdictionId, _agencyId, new PropertyItemDetails
        {
            PropertyDescriptionCode = "07", SerialNumberState = PropertySerialStates.Known, SerialNumber = "REBUILT01",
        });
        var vehicle = new Vehicle(_jurisdictionId, _agencyId, new VehicleDetails { MakeCode = "HOND" });
        await SaveAsync(db => { db.PropertyItems.Add(item); db.Vehicles.Add(vehicle); });

        // The rebuild has read the involvements, whose rows are missing, and is about to add them, when this one is
        // unlinked. The unlink finds no row to remove, and neither does the outbox's delivery of it; the rebuild then
        // adds the row of the involvement it read before the unlink, and no later event of it would remove the row.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<InvolvementReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.Id == involvement.Id),
            async () =>
            {
                await SaveAsync(async db => (await db.NameInvolvements.SingleAsync(i => i.Id == involvement.Id)).Unlink(_userId));
                await RedeliverAsync<InvolvementUnlinkedDomainEvent>(involvement.Id, nth: 0);
            });
        await RebuildMissingRowsAsync();
        Assert.True(_beforeReadModelWrite.Fired, "the involvement was unlinked while the rebuild added its row");
        Assert.False(await ReadAsync(db => db.InvolvementReadModels.AnyAsync(r => r.Id == involvement.Id)));
        Assert.True(await ReadAsync(db => db.PropertyItemReadModels.AnyAsync(r => r.Id == item.Id)));

        // The same for a property item and a vehicle deleted while their rows are added.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<PropertyItemReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.Id == item.Id),
            async () =>
            {
                await SaveAsync(async db => (await db.PropertyItems.SingleAsync(p => p.Id == item.Id)).SoftDelete(_userId));
                await RedeliverAsync<PropertyItemSoftDeletedDomainEvent>(item.Id, nth: 0);
            });
        await RebuildMissingRowsAsync();
        Assert.True(_beforeReadModelWrite.Fired, "the item was deleted while the rebuild added its row");
        Assert.False(await ReadAsync(db => db.PropertyItemReadModels.AnyAsync(r => r.Id == item.Id)));
        Assert.True(await ReadAsync(db => db.VehicleReadModels.AnyAsync(r => r.Id == vehicle.Id)));

        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<VehicleReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.Id == vehicle.Id),
            async () =>
            {
                await SaveAsync(async db => (await db.Vehicles.Include(v => v.Plates).SingleAsync(v => v.Id == vehicle.Id)).SoftDelete(_userId));
                await RedeliverAsync<VehicleSoftDeletedDomainEvent>(vehicle.Id, nth: 0);
            });
        await RebuildMissingRowsAsync();
        Assert.True(_beforeReadModelWrite.Fired, "the vehicle was deleted while the rebuild added its row");
        Assert.False(await ReadAsync(db => db.VehicleReadModels.AnyAsync(r => r.Id == vehicle.Id)));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_link_or_photo_removed_while_the_rebuild_adds_its_row_has_no_row_afterwards(string database)
    {
        Start(database);
        var incident = NewIncident("Unlinked while added");
        var name = NewName("Unlinked while added");
        var arrest = new ArrestFactory().Create(_jurisdictionId, _agencyId, name.Id, ArrestedAt, "AR-ADDED");
        var citation = new Citation(_jurisdictionId, _agencyId, "Unlinked while added", IssuedAt, "CT-ADDED");
        var photo = NewMugshot("front");
        await SaveAsync(db => { db.Incidents.Add(incident); db.Names.Add(name); db.Arrests.Add(arrest); db.Citations.Add(citation); db.Mugshots.Add(photo); });
        var arrestLink = new IncidentArrestLink(_jurisdictionId, incident.Id, arrest.Id, _userId);
        var citationLink = new IncidentCitationLink(_jurisdictionId, incident.Id, citation.Id, _userId);
        var photoLink = new MugshotLink(_jurisdictionId, photo.Id, MugshotOwnerTypes.Name, name.Id, _userId, isPrimary: true, displayOrder: 0);
        await SaveAsync(db => { db.IncidentArrestLinks.Add(arrestLink); db.IncidentCitationLinks.Add(citationLink); db.MugshotLinks.Add(photoLink); });

        // The rebuild has read the links, whose rows are missing, and is about to add them, when the arrest is unlinked.
        // The unlink finds no row to remove, and neither does the outbox's second delivery of it; the rebuild then
        // adds the row of the link it read before the unlink, and no later event of that link would remove it.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<IncidentArrestLinkReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.Id == arrestLink.Id),
            async () =>
            {
                await SaveAsync(async db =>
                {
                    var removed = await db.IncidentArrestLinks.SingleAsync(l => l.Id == arrestLink.Id);
                    removed.Unlink(_userId);
                    db.IncidentArrestLinks.Remove(removed);
                });
                await RedeliverAsync<ArrestUnlinkedFromIncidentDomainEvent>(arrestLink.Id, nth: 0);
            });
        await RebuildMissingRowsAsync();
        Assert.True(_beforeReadModelWrite.Fired, "the arrest was unlinked while the rebuild added its link row");
        Assert.False(await ReadAsync(db => db.IncidentArrestLinkReadModels.AnyAsync(r => r.Id == arrestLink.Id)));
        Assert.Equal(0, await ArrestCountAsync(incident.Id));
        // Only the removed link's: the citation's link keeps its row.
        Assert.True(await ReadAsync(db => db.IncidentCitationLinkReadModels.AnyAsync(r => r.Id == citationLink.Id)));

        // The same for a citation's link, a photo's link and a photo.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<IncidentCitationLinkReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.Id == citationLink.Id),
            async () =>
            {
                await SaveAsync(async db =>
                {
                    var removed = await db.IncidentCitationLinks.SingleAsync(l => l.Id == citationLink.Id);
                    removed.Unlink(_userId);
                    db.IncidentCitationLinks.Remove(removed);
                });
                await RedeliverAsync<CitationUnlinkedFromIncidentDomainEvent>(citationLink.Id, nth: 0);
            });
        await RebuildMissingRowsAsync();
        Assert.True(_beforeReadModelWrite.Fired, "the citation was unlinked while the rebuild added its link row");
        Assert.False(await ReadAsync(db => db.IncidentCitationLinkReadModels.AnyAsync(r => r.Id == citationLink.Id)));

        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<MugshotLinkReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.Id == photoLink.Id),
            async () =>
            {
                await SaveAsync(async db =>
                {
                    var removed = await db.MugshotLinks.SingleAsync(l => l.Id == photoLink.Id);
                    removed.Unlink(_userId);
                    db.MugshotLinks.Remove(removed);
                });
                await RedeliverAsync<MugshotUnlinkedFromOwnerDomainEvent>(photoLink.Id, nth: 0);
            });
        await RebuildMissingRowsAsync();
        Assert.True(_beforeReadModelWrite.Fired, "the photo was unlinked while the rebuild added its link row");
        Assert.False(await ReadAsync(db => db.MugshotLinkReadModels.AnyAsync(r => r.Id == photoLink.Id)));
        Assert.True(await ReadAsync(db => db.MugshotReadModels.AnyAsync(r => r.Id == photo.Id)));

        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<MugshotReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.Id == photo.Id),
            async () =>
            {
                await SaveAsync(async db => (await db.Mugshots.SingleAsync(m => m.Id == photo.Id)).SoftDelete(_userId));
                await RedeliverAsync<MugshotSoftDeletedDomainEvent>(photo.Id, nth: 0);
            });
        await RebuildMissingRowsAsync();
        Assert.True(_beforeReadModelWrite.Fired, "the photo was deleted while the rebuild added its row");
        Assert.False(await ReadAsync(db => db.MugshotReadModels.AnyAsync(r => r.Id == photo.Id)));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task Two_photo_changes_at_once_leave_the_owner_showing_the_primary_photo(string database)
    {
        Start(database);
        var name = NewName("Two photos at once");
        var arrest = new ArrestFactory().Create(_jurisdictionId, _agencyId, name.Id, ArrestedAt, "AR-TWO-PHOTOS");
        var front = NewMugshot("front");
        var side = NewMugshot("side");
        await SaveAsync(db => { db.Names.Add(name); db.Arrests.Add(arrest); db.Mugshots.Add(front); db.Mugshots.Add(side); });

        // The front photo's projection has read the name's photo (the front one) and is about to write the name's
        // row when the side photo is added as the primary, and its own projection writes the side photo there. The
        // slower one then writes the front photo over it. A photo link moves neither of the name's versions, so only
        // the name's photo, read again, tells it that it is behind.
        var frontOnName = new MugshotLink(_jurisdictionId, front.Id, MugshotOwnerTypes.Name, name.Id, _userId, isPrimary: true, displayOrder: 0);
        var sideOnName = new MugshotLink(_jurisdictionId, side.Id, MugshotOwnerTypes.Name, name.Id, _userId, isPrimary: true, displayOrder: 1);
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<NameReadModel>()
                .Any(e => e.State == EntityState.Modified && e.Entity.Id == name.Id),
            () => SaveAsync(async db =>
            {
                (await db.MugshotLinks.SingleAsync(l => l.Id == frontOnName.Id)).SetPrimary(false);
                db.MugshotLinks.Add(sideOnName);
            }));
        await SaveAsync(db => db.MugshotLinks.Add(frontOnName));

        Assert.True(_beforeReadModelWrite.Fired, "the side photo became the primary while the front one was being written to the name's row");
        Assert.Equal(side.PublicUrl,
            await ReadAsync(db => db.NameReadModels.Where(r => r.Id == name.Id).Select(r => r.PrimaryMugshotUrl).SingleAsync()));

        // The same for an arrest's row.
        var frontOnArrest = new MugshotLink(_jurisdictionId, front.Id, MugshotOwnerTypes.Arrest, arrest.Id, _userId, isPrimary: true, displayOrder: 0);
        var sideOnArrest = new MugshotLink(_jurisdictionId, side.Id, MugshotOwnerTypes.Arrest, arrest.Id, _userId, isPrimary: true, displayOrder: 1);
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<ArrestReadModel>()
                .Any(e => e.State == EntityState.Modified && e.Entity.Id == arrest.Id),
            () => SaveAsync(async db =>
            {
                (await db.MugshotLinks.SingleAsync(l => l.Id == frontOnArrest.Id)).SetPrimary(false);
                db.MugshotLinks.Add(sideOnArrest);
            }));
        await SaveAsync(db => db.MugshotLinks.Add(frontOnArrest));

        Assert.True(_beforeReadModelWrite.Fired, "the side photo became the primary while the front one was being written to the arrest's row");
        Assert.Equal(side.PublicUrl,
            await ReadAsync(db => db.ArrestReadModels.Where(r => r.Id == arrest.Id).Select(r => r.PrimaryMugshotUrl).SingleAsync()));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task Two_arrests_linked_at_once_leave_the_incident_counting_both(string database)
    {
        Start(database);
        var incident = NewIncident("Two links at once");
        var first = new ArrestFactory().Create(_jurisdictionId, _agencyId, null, ArrestedAt, "AR-ONE");
        var second = new ArrestFactory().Create(_jurisdictionId, _agencyId, null, ArrestedAt, "AR-TWO");
        await SaveAsync(db => { db.Incidents.Add(incident); db.Arrests.Add(first); db.Arrests.Add(second); });
        var firstLink = new IncidentArrestLink(_jurisdictionId, incident.Id, first.Id, _userId);
        var secondLink = new IncidentArrestLink(_jurisdictionId, incident.Id, second.Id, _userId);

        // The first link's projection has counted one link and is about to write the incident's row when the second
        // link commits, and its own projection writes a count of two. The slower one then writes its one over it. A
        // link moves neither of the incident's versions, so only the links, counted again, tell it that it is behind.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<IncidentReadModel>()
                .Any(e => e.State == EntityState.Modified && e.Entity.Id == incident.Id),
            () => SaveAsync(db => db.IncidentArrestLinks.Add(secondLink)));
        await SaveAsync(db => db.IncidentArrestLinks.Add(firstLink));

        Assert.True(_beforeReadModelWrite.Fired, "the second link committed while the first one's count was being written");
        Assert.Equal(2, await ArrestCountAsync(incident.Id));
    }

    // ── A name's and an arrest's photo ───────────────────────────────────────────────────────────────────────────

    [Theory, MemberData(nameof(Databases))]
    public async Task A_name_and_an_arrest_show_their_primary_photo_and_the_rebuild_picks_the_same(string database)
    {
        Start(database);
        var name = NewName("Photographed");
        var arrest = new ArrestFactory().Create(_jurisdictionId, _agencyId, name.Id, ArrestedAt, "AR-PHOTO");
        var front = NewMugshot("front");
        var side = NewMugshot("side");
        await SaveAsync(db => { db.Names.Add(name); db.Arrests.Add(arrest); db.Mugshots.Add(front); db.Mugshots.Add(side); });

        // On the name, the side photo is first in the order, but the front one is the primary. The arrest has only the side.
        var sideOnName = new MugshotLink(_jurisdictionId, side.Id, MugshotOwnerTypes.Name, name.Id, _userId, isPrimary: false, displayOrder: 0);
        var frontOnName = new MugshotLink(_jurisdictionId, front.Id, MugshotOwnerTypes.Name, name.Id, _userId, isPrimary: true, displayOrder: 1);
        var sideOnArrest = new MugshotLink(_jurisdictionId, side.Id, MugshotOwnerTypes.Arrest, arrest.Id, _userId, isPrimary: false, displayOrder: 0);
        await SaveAsync(db => db.MugshotLinks.AddRange(sideOnName, frontOnName, sideOnArrest));

        Assert.Equal((front.PublicUrl, side.PublicUrl), await PhotosAsync());

        // The primary moves to the side photo.
        await SaveAsync(async db =>
        {
            (await db.MugshotLinks.SingleAsync(l => l.Id == frontOnName.Id)).SetPrimary(false);
            (await db.MugshotLinks.SingleAsync(l => l.Id == sideOnName.Id)).SetPrimary(true);
        });
        Assert.Equal((side.PublicUrl, side.PublicUrl), await PhotosAsync());

        using (var scope = _provider.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ISender>().Send(new RebuildReadModelsCommand());
        Assert.Equal((side.PublicUrl, side.PublicUrl), await PhotosAsync());

        Task<(string?, string?)> PhotosAsync() => ReadAsync(async db => (
            await db.NameReadModels.Where(r => r.Id == name.Id).Select(r => r.PrimaryMugshotUrl).SingleAsync(),
            await db.ArrestReadModels.Where(r => r.Id == arrest.Id).Select(r => r.PrimaryMugshotUrl).SingleAsync()));
    }

    // ── Link rows and photo rows follow the link and the photo, not the event ────────────────────────────────────

    [Theory, MemberData(nameof(Databases))]
    public async Task An_arrest_link_delivered_again_after_its_unlink_leaves_no_link_row(string database)
    {
        Start(database);
        var incident = NewIncident("Arrest unlinked");
        var arrest = new ArrestFactory().Create(_jurisdictionId, _agencyId, null, ArrestedAt, "AR-UNLINK");
        await SaveAsync(db => { db.Incidents.Add(incident); db.Arrests.Add(arrest); });
        var link = new IncidentArrestLink(_jurisdictionId, incident.Id, arrest.Id, _userId);
        await SaveAsync(db => db.IncidentArrestLinks.Add(link));
        Assert.True(await HasRowAsync());
        await SaveAsync(async db =>
        {
            var unlinked = await db.IncidentArrestLinks.SingleAsync(l => l.Id == link.Id);
            unlinked.Unlink(_userId);
            db.IncidentArrestLinks.Remove(unlinked);
        });
        Assert.False(await HasRowAsync());

        // The link's event, delivered again after the link it describes is gone.
        await RedeliverAsync<ArrestLinkedToIncidentDomainEvent>(link.Id, nth: 0);

        Assert.False(await HasRowAsync());
        Assert.Equal(0, await ArrestCountAsync(incident.Id));

        Task<bool> HasRowAsync() => ReadAsync(db => db.IncidentArrestLinkReadModels.AnyAsync(r => r.Id == link.Id));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_citation_link_delivered_again_after_its_unlink_leaves_no_link_row(string database)
    {
        Start(database);
        var incident = NewIncident("Citation unlinked");
        var citation = new Citation(_jurisdictionId, _agencyId, "Unlinked", IssuedAt, "CT-UNLINK");
        await SaveAsync(db => { db.Incidents.Add(incident); db.Citations.Add(citation); });
        var link = new IncidentCitationLink(_jurisdictionId, incident.Id, citation.Id, _userId);
        await SaveAsync(db => db.IncidentCitationLinks.Add(link));
        Assert.True(await HasRowAsync());
        await SaveAsync(async db =>
        {
            var unlinked = await db.IncidentCitationLinks.SingleAsync(l => l.Id == link.Id);
            unlinked.Unlink(_userId);
            db.IncidentCitationLinks.Remove(unlinked);
        });
        Assert.False(await HasRowAsync());

        await RedeliverAsync<CitationLinkedToIncidentDomainEvent>(link.Id, nth: 0);

        Assert.False(await HasRowAsync());
        Assert.Equal(0, await ReadAsync(db => db.IncidentReadModels.Where(r => r.Id == incident.Id).Select(r => r.CitationCount).SingleAsync()));

        Task<bool> HasRowAsync() => ReadAsync(db => db.IncidentCitationLinkReadModels.AnyAsync(r => r.Id == link.Id));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_link_sync_that_read_the_link_before_its_unlink_removes_the_row_in_the_end(string database)
    {
        Start(database);
        var incident = NewIncident("Linked and unlinked at once");
        var arrest = new ArrestFactory().Create(_jurisdictionId, _agencyId, null, ArrestedAt, "AR-RACE");
        await SaveAsync(db => { db.Incidents.Add(incident); db.Arrests.Add(arrest); });
        var link = new IncidentArrestLink(_jurisdictionId, incident.Id, arrest.Id, _userId);

        // The link's projection has read the link and is about to add its row when the unlink commits. The unlink's
        // own projection finds no row to remove. The slower one then adds the row of a link that is gone, and no
        // later event of that link will ever remove it.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<IncidentArrestLinkReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.Id == link.Id),
            () => SaveAsync(async db =>
            {
                var unlinked = await db.IncidentArrestLinks.SingleAsync(l => l.Id == link.Id);
                unlinked.Unlink(_userId);
                db.IncidentArrestLinks.Remove(unlinked);
            }));
        await SaveAsync(db => db.IncidentArrestLinks.Add(link));

        Assert.True(_beforeReadModelWrite.Fired, "the unlink committed while the link's row was being added");
        Assert.False(await ReadAsync(db => db.IncidentArrestLinkReadModels.AnyAsync(r => r.Id == link.Id)));
        Assert.Equal(0, await ArrestCountAsync(incident.Id));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_photo_link_delivered_again_after_its_unlink_leaves_no_link_row(string database)
    {
        Start(database);
        var name = NewName("Photo unlinked");
        var photo = NewMugshot("front");
        await SaveAsync(db => { db.Names.Add(name); db.Mugshots.Add(photo); });
        var link = new MugshotLink(_jurisdictionId, photo.Id, MugshotOwnerTypes.Name, name.Id, _userId, isPrimary: true, displayOrder: 0);
        await SaveAsync(db => db.MugshotLinks.Add(link));
        Assert.True(await HasRowAsync());
        await SaveAsync(async db =>
        {
            var unlinked = await db.MugshotLinks.SingleAsync(l => l.Id == link.Id);
            unlinked.Unlink(_userId);
            db.MugshotLinks.Remove(unlinked);
        });
        Assert.False(await HasRowAsync());

        await RedeliverAsync<MugshotLinkedToOwnerDomainEvent>(link.Id, nth: 0);

        Assert.False(await HasRowAsync());
        Assert.Null(await ReadAsync(db => db.NameReadModels.Where(r => r.Id == name.Id).Select(r => r.PrimaryMugshotUrl).SingleAsync()));

        Task<bool> HasRowAsync() => ReadAsync(db => db.MugshotLinkReadModels.AnyAsync(r => r.Id == link.Id));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_primary_photo_change_delivered_again_after_a_newer_one_leaves_the_newer_primary(string database)
    {
        Start(database);
        var name = NewName("Two photos");
        var front = NewMugshot("front");
        var side = NewMugshot("side");
        await SaveAsync(db => { db.Names.Add(name); db.Mugshots.Add(front); db.Mugshots.Add(side); });
        var frontLink = new MugshotLink(_jurisdictionId, front.Id, MugshotOwnerTypes.Name, name.Id, _userId, isPrimary: true, displayOrder: 0);
        var sideLink = new MugshotLink(_jurisdictionId, side.Id, MugshotOwnerTypes.Name, name.Id, _userId, isPrimary: false, displayOrder: 1);
        await SaveAsync(db => db.MugshotLinks.AddRange(frontLink, sideLink));

        // The primary moves to the side photo, and then back to the front one.
        await SetPrimaryAsync(frontIsPrimary: false);
        await SetPrimaryAsync(frontIsPrimary: true);
        Assert.Equal((true, false), await PrimariesAsync());

        // The front photo's first change (no longer the primary), delivered again after it became the primary again.
        await RedeliverAsync<MugshotOwnerPrimaryChangedDomainEvent>(frontLink.Id, nth: 0);

        Assert.Equal((true, false), await PrimariesAsync());
        Assert.Equal(front.PublicUrl,
            await ReadAsync(db => db.NameReadModels.Where(r => r.Id == name.Id).Select(r => r.PrimaryMugshotUrl).SingleAsync()));

        Task SetPrimaryAsync(bool frontIsPrimary) => SaveAsync(async db =>
        {
            (await db.MugshotLinks.SingleAsync(l => l.Id == frontLink.Id)).SetPrimary(frontIsPrimary);
            (await db.MugshotLinks.SingleAsync(l => l.Id == sideLink.Id)).SetPrimary(!frontIsPrimary);
        });
        Task<(bool, bool)> PrimariesAsync() => ReadAsync(async db => (
            await db.MugshotLinkReadModels.Where(r => r.Id == frontLink.Id).Select(r => r.IsPrimary).SingleAsync(),
            await db.MugshotLinkReadModels.Where(r => r.Id == sideLink.Id).Select(r => r.IsPrimary).SingleAsync()));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_primary_photo_change_whose_link_row_is_missing_writes_the_row_and_the_owners_photo(string database)
    {
        Start(database);
        var name = NewName("Row missing");
        var front = NewMugshot("front");
        var side = NewMugshot("side");
        await SaveAsync(db => { db.Names.Add(name); db.Mugshots.Add(front); db.Mugshots.Add(side); });
        var frontLink = new MugshotLink(_jurisdictionId, front.Id, MugshotOwnerTypes.Name, name.Id, _userId, isPrimary: true, displayOrder: 0);
        var sideLink = new MugshotLink(_jurisdictionId, side.Id, MugshotOwnerTypes.Name, name.Id, _userId, isPrimary: false, displayOrder: 1);
        await SaveAsync(db => db.MugshotLinks.AddRange(frontLink, sideLink));
        await SaveAsync(async db =>
        {
            (await db.MugshotLinks.SingleAsync(l => l.Id == frontLink.Id)).SetPrimary(false);
            (await db.MugshotLinks.SingleAsync(l => l.Id == sideLink.Id)).SetPrimary(true);
        });

        // The side photo's link row is lost (its link event's projection failed), and the name still shows no photo.
        await SaveAsync(async db =>
        {
            await db.MugshotLinkReadModels.Where(r => r.Id == sideLink.Id).ExecuteDeleteAsync();
            await db.NameReadModels.Where(r => r.Id == name.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.PrimaryMugshotUrl, (string?)null));
        });

        // The outbox delivers the side photo's change to primary: it writes the row it did not find, and the name's photo.
        await RedeliverAsync<MugshotOwnerPrimaryChangedDomainEvent>(sideLink.Id, nth: 0);

        Assert.True(await ReadAsync(db => db.MugshotLinkReadModels.Where(r => r.Id == sideLink.Id).Select(r => r.IsPrimary).SingleAsync()));
        Assert.Equal(side.PublicUrl,
            await ReadAsync(db => db.NameReadModels.Where(r => r.Id == name.Id).Select(r => r.PrimaryMugshotUrl).SingleAsync()));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_photo_moved_to_another_name_stays_there_when_its_unlink_from_the_first_is_delivered_again(string database)
    {
        Start(database);
        var retired = NewName("Retired");
        var survivor = NewName("Survivor");
        var photo = NewMugshot("front");
        await SaveAsync(db => { db.Names.Add(retired); db.Names.Add(survivor); db.Mugshots.Add(photo); });
        var link = new MugshotLink(_jurisdictionId, photo.Id, MugshotOwnerTypes.Name, retired.Id, _userId, isPrimary: true, displayOrder: 0);
        await SaveAsync(db => db.MugshotLinks.Add(link));
        // A merge moves the photo: to the read side, an unlink from the retired name and a link to the survivor, both
        // events of the one link.
        await SaveAsync(async db => (await db.MugshotLinks.SingleAsync(l => l.Id == link.Id))
            .MoveToOwner(survivor.Id, isPrimary: true, displayOrder: 0, _userId));
        Assert.Equal(survivor.Id, await OwnerAsync());

        // The unlink, delivered again after the link to the survivor was projected.
        await RedeliverAsync<MugshotUnlinkedFromOwnerDomainEvent>(link.Id, nth: 0);

        Assert.Equal(survivor.Id, await OwnerAsync());
        Assert.Equal((null, photo.PublicUrl), await ReadAsync(async db => (
            await db.NameReadModels.Where(r => r.Id == retired.Id).Select(r => r.PrimaryMugshotUrl).SingleAsync(),
            await db.NameReadModels.Where(r => r.Id == survivor.Id).Select(r => r.PrimaryMugshotUrl).SingleAsync())));

        Task<Guid?> OwnerAsync() => ReadAsync(db => db.MugshotLinkReadModels
            .Where(r => r.Id == link.Id).Select(r => (Guid?)r.OwnerId).SingleOrDefaultAsync());
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_photo_delete_delivered_again_after_its_restore_leaves_the_photos_row(string database)
    {
        Start(database);
        var photo = NewMugshot("front");
        await SaveAsync(db => db.Mugshots.Add(photo));
        Assert.True(await HasRowAsync());

        await SaveAsync(async db => (await db.Mugshots.SingleAsync(m => m.Id == photo.Id)).SoftDelete(_userId));
        Assert.False(await HasRowAsync());
        // Its creation, delivered again after the delete, does not bring the row back.
        await RedeliverAsync<MugshotCreatedDomainEvent>(photo.Id, nth: 0);
        Assert.False(await HasRowAsync());

        await SaveAsync(async db => (await db.Mugshots.IgnoreQueryFilters().SingleAsync(m => m.Id == photo.Id)).Restore(_userId));
        Assert.True(await HasRowAsync());
        // Nor does its delete, delivered again after the restore, remove it.
        await RedeliverAsync<MugshotSoftDeletedDomainEvent>(photo.Id, nth: 0);
        Assert.True(await HasRowAsync());

        Task<bool> HasRowAsync() => ReadAsync(db => db.MugshotReadModels.AnyAsync(r => r.Id == photo.Id));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_narrative_link_delivered_again_after_the_narrative_was_deleted_leaves_no_link_row(string database)
    {
        Start(database);
        var incident = NewIncident("With a narrative");
        var narrative = new Narrative(_jurisdictionId, "Statement", "What the witness said.");
        await SaveAsync(db => { db.Incidents.Add(incident); db.Narratives.Add(narrative); });
        var link = new NarrativeLink(_jurisdictionId, narrative.Id, NarrativeOwnerTypes.Incident, incident.Id, _userId, displayOrder: 0);
        await SaveAsync(db => db.NarrativeLinks.Add(link));
        Assert.True(await HasRowAsync());

        await SaveAsync(async db => (await db.Narratives.SingleAsync(n => n.Id == narrative.Id)).SoftDelete(_userId));
        Assert.False(await HasRowAsync());
        // The link's event, delivered again while its narrative is deleted: the incident's list must not get it back.
        await RedeliverAsync<NarrativeLinkedToOwnerDomainEvent>(link.Id, nth: 0);
        Assert.False(await HasRowAsync());

        await SaveAsync(async db => (await db.Narratives.IgnoreQueryFilters().SingleAsync(n => n.Id == narrative.Id)).Restore(_userId));
        Assert.True(await HasRowAsync());
        // And the delete, delivered again after the restore, leaves the link listed.
        await RedeliverAsync<NarrativeSoftDeletedDomainEvent>(narrative.Id, nth: 0);
        Assert.True(await HasRowAsync());

        Task<bool> HasRowAsync() => ReadAsync(db => db.NarrativeLinkReadModels.AnyAsync(r => r.Id == link.Id));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_narrative_link_sync_that_read_the_narrative_before_its_delete_removes_the_row_in_the_end(string database)
    {
        Start(database);
        var incident = NewIncident("Narrative deleted at once");
        var narrative = new Narrative(_jurisdictionId, "Statement", "What the witness said.");
        await SaveAsync(db => { db.Incidents.Add(incident); db.Narratives.Add(narrative); });
        var link = new NarrativeLink(_jurisdictionId, narrative.Id, NarrativeOwnerTypes.Incident, incident.Id, _userId, displayOrder: 0);

        // The link's projection has read the link and its narrative and is about to add the row when the narrative is
        // deleted. The delete's own projection finds no link row to remove. The slower one then lists a deleted
        // narrative on its incident, and the link itself never changes again.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<NarrativeLinkReadModel>()
                .Any(e => e.State == EntityState.Added && e.Entity.Id == link.Id),
            () => SaveAsync(async db => (await db.Narratives.SingleAsync(n => n.Id == narrative.Id)).SoftDelete(_userId)));
        await SaveAsync(db => db.NarrativeLinks.Add(link));

        Assert.True(_beforeReadModelWrite.Fired, "the narrative was deleted while its link's row was being added");
        Assert.False(await ReadAsync(db => db.NarrativeLinkReadModels.AnyAsync(r => r.Id == link.Id)));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_photo_link_sync_that_read_the_link_before_a_newer_change_writes_the_newer_one_in_the_end(string database)
    {
        Start(database);
        var name = NewName("Primary twice");
        var photo = NewMugshot("front");
        await SaveAsync(db => { db.Names.Add(name); db.Mugshots.Add(photo); });
        var link = new MugshotLink(_jurisdictionId, photo.Id, MugshotOwnerTypes.Name, name.Id, _userId, isPrimary: true, displayOrder: 0);
        await SaveAsync(db => db.MugshotLinks.Add(link));

        // The photo stops being the primary; just before that save's projection writes the link's row, another save
        // makes it the primary again, and its own projection finds the row saying so already.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<MugshotLinkReadModel>()
                .Any(e => e.State == EntityState.Modified && e.Entity.Id == link.Id),
            () => SaveAsync(async db => (await db.MugshotLinks.SingleAsync(l => l.Id == link.Id)).SetPrimary(true)));
        await SaveAsync(async db => (await db.MugshotLinks.SingleAsync(l => l.Id == link.Id)).SetPrimary(false));

        Assert.True(_beforeReadModelWrite.Fired, "the newer change committed while the older one's row was being written");
        Assert.True(await ReadAsync(db => db.MugshotLinkReadModels.Where(r => r.Id == link.Id).Select(r => r.IsPrimary).SingleAsync()));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_link_or_photo_this_context_cannot_see_keeps_its_row(string database)
    {
        Start(database);
        var incident = NewIncident("Another jurisdiction's");
        var name = NewName("Another jurisdiction's");
        var arrest = new ArrestFactory().Create(_jurisdictionId, _agencyId, name.Id, ArrestedAt, "AR-OTHER");
        var citation = new Citation(_jurisdictionId, _agencyId, "Another jurisdiction's", IssuedAt, "CT-OTHER");
        var narrative = new Narrative(_jurisdictionId, "Statement", "What the witness said.");
        var photo = NewMugshot("front");
        await SaveAsync(db =>
        {
            db.Incidents.Add(incident); db.Names.Add(name); db.Arrests.Add(arrest); db.Citations.Add(citation);
            db.Narratives.Add(narrative); db.Mugshots.Add(photo);
        });
        var arrestLink = new IncidentArrestLink(_jurisdictionId, incident.Id, arrest.Id, _userId);
        var citationLink = new IncidentCitationLink(_jurisdictionId, incident.Id, citation.Id, _userId);
        var narrativeLink = new NarrativeLink(_jurisdictionId, narrative.Id, NarrativeOwnerTypes.Incident, incident.Id, _userId, displayOrder: 0);
        var photoLink = new MugshotLink(_jurisdictionId, photo.Id, MugshotOwnerTypes.Name, name.Id, _userId, isPrimary: true, displayOrder: 0);
        await SaveAsync(db =>
        {
            db.IncidentArrestLinks.Add(arrestLink); db.IncidentCitationLinks.Add(citationLink);
            db.NarrativeLinks.Add(narrativeLink); db.MugshotLinks.Add(photoLink);
        });
        Assert.Equal((true, true, true, true, true), await RowsAsync());

        // The links, the photo and their rows belong to another jurisdiction from here on. This test's contexts stay in
        // the first one, so they see none of the links or the photo, and all of the rows (read models are not filtered).
        var other = Guid.NewGuid();
        await SaveAsync(async db =>
        {
            await db.IncidentArrestLinks.Where(l => l.Id == arrestLink.Id).ExecuteUpdateAsync(set => set.SetProperty(l => l.JurisdictionId, other));
            await db.IncidentCitationLinks.Where(l => l.Id == citationLink.Id).ExecuteUpdateAsync(set => set.SetProperty(l => l.JurisdictionId, other));
            await db.NarrativeLinks.Where(l => l.Id == narrativeLink.Id).ExecuteUpdateAsync(set => set.SetProperty(l => l.JurisdictionId, other));
            await db.MugshotLinks.Where(l => l.Id == photoLink.Id).ExecuteUpdateAsync(set => set.SetProperty(l => l.JurisdictionId, other));
            await db.Mugshots.Where(m => m.Id == photo.Id).ExecuteUpdateAsync(set => set.SetProperty(m => m.JurisdictionId, other));
            await db.IncidentArrestLinkReadModels.Where(r => r.Id == arrestLink.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.JurisdictionId, other));
            await db.IncidentCitationLinkReadModels.Where(r => r.Id == citationLink.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.JurisdictionId, other));
            await db.NarrativeLinkReadModels.Where(r => r.Id == narrativeLink.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.JurisdictionId, other));
            await db.MugshotLinkReadModels.Where(r => r.Id == photoLink.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.JurisdictionId, other));
            await db.MugshotReadModels.Where(r => r.Id == photo.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.JurisdictionId, other));
        });
        Assert.False(await ReadAsync(db => db.IncidentArrestLinks.AnyAsync(l => l.Id == arrestLink.Id)), "the link is out of this context's sight");

        // An event of each, delivered to a context that cannot see what it names: not seeing a link is no evidence
        // that it was removed, and its row is left alone.
        await RedeliverAsync<ArrestLinkedToIncidentDomainEvent>(arrestLink.Id, nth: 0);
        await RedeliverAsync<CitationLinkedToIncidentDomainEvent>(citationLink.Id, nth: 0);
        await RedeliverAsync<NarrativeLinkedToOwnerDomainEvent>(narrativeLink.Id, nth: 0);
        await RedeliverAsync<MugshotLinkedToOwnerDomainEvent>(photoLink.Id, nth: 0);
        await RedeliverAsync<MugshotCreatedDomainEvent>(photo.Id, nth: 0);
        Assert.Equal((true, true, true, true, true), await RowsAsync());

        // Nor does this jurisdiction's rebuild touch them: it removes the rows of links gone in its own alone.
        await RebuildAsync();
        Assert.Equal((true, true, true, true, true), await RowsAsync());

        Task<(bool, bool, bool, bool, bool)> RowsAsync() => ReadAsync(async db => (
            await db.IncidentArrestLinkReadModels.AnyAsync(r => r.Id == arrestLink.Id),
            await db.IncidentCitationLinkReadModels.AnyAsync(r => r.Id == citationLink.Id),
            await db.NarrativeLinkReadModels.AnyAsync(r => r.Id == narrativeLink.Id),
            await db.MugshotLinkReadModels.AnyAsync(r => r.Id == photoLink.Id),
            await db.MugshotReadModels.AnyAsync(r => r.Id == photo.Id)));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task The_rebuild_writes_the_same_link_and_photo_rows_as_the_projections(string database)
    {
        Start(database);
        var incident = NewIncident("Linked");
        var name = NewName("Linked");
        var arrest = new ArrestFactory().Create(_jurisdictionId, _agencyId, name.Id, ArrestedAt, "AR-LINKED");
        var citation = new Citation(_jurisdictionId, _agencyId, "Linked", IssuedAt, "CT-LINKED");
        var photo = NewMugshot("front");
        await SaveAsync(db => { db.Incidents.Add(incident); db.Names.Add(name); db.Arrests.Add(arrest); db.Citations.Add(citation); db.Mugshots.Add(photo); });
        var arrestLink = new IncidentArrestLink(_jurisdictionId, incident.Id, arrest.Id, _userId);
        var citationLink = new IncidentCitationLink(_jurisdictionId, incident.Id, citation.Id, _userId);
        var photoLink = new MugshotLink(_jurisdictionId, photo.Id, MugshotOwnerTypes.Name, name.Id, _userId, isPrimary: true, displayOrder: 0);
        await SaveAsync(db => { db.IncidentArrestLinks.Add(arrestLink); db.IncidentCitationLinks.Add(citationLink); db.MugshotLinks.Add(photoLink); });

        var projected = await RowsAsync();
        await RebuildAsync();
        var rebuilt = await RowsAsync();

        Assert.Equivalent(projected, rebuilt, strict: true);
        // A link row names its incident as the incident stands.
        Assert.Equal(("INC-REPLAY", "INC-REPLAY"), (projected.ArrestLink.IncidentNum, projected.CitationLink.IncidentNum));

        Task<(IncidentArrestLinkReadModel ArrestLink, IncidentCitationLinkReadModel CitationLink, MugshotReadModel Photo, MugshotLinkReadModel PhotoLink)> RowsAsync() =>
            ReadAsync(async db => (
                await db.IncidentArrestLinkReadModels.AsNoTracking().SingleAsync(r => r.Id == arrestLink.Id),
                await db.IncidentCitationLinkReadModels.AsNoTracking().SingleAsync(r => r.Id == citationLink.Id),
                await db.MugshotReadModels.AsNoTracking().SingleAsync(r => r.Id == photo.Id),
                await db.MugshotLinkReadModels.AsNoTracking().SingleAsync(r => r.Id == photoLink.Id)));
    }

    // ── The second look, for the other rows written from current state ───────────────────────────────────────────
    // Property items, vehicles, involvements, cases and a name's match keys were already written from what stands,
    // but with no second look: of two saves at once, the slower sync could write the older state last and stop.

    [Theory, MemberData(nameof(Databases))]
    public async Task A_property_item_sync_that_read_the_item_before_a_newer_save_writes_the_newer_state_in_the_end(string database)
    {
        Start(database);
        var item = new PropertyItem(_jurisdictionId, _agencyId, ItemDetails("FIRST001"));
        await SaveAsync(db => db.PropertyItems.Add(item));

        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<PropertyItemReadModel>()
                .Any(e => e.State == EntityState.Modified && e.Entity.Id == item.Id),
            () => SaveAsync(async db => (await db.PropertyItems.SingleAsync(p => p.Id == item.Id)).UpdateDetails(ItemDetails("NEWER003"), Context)));
        await SaveAsync(async db => (await db.PropertyItems.SingleAsync(p => p.Id == item.Id)).UpdateDetails(ItemDetails("OLDER002"), Context));

        Assert.True(_beforeReadModelWrite.Fired, "the newer save ran while the older one's sync was writing");
        Assert.Equal("NEWER003", await ReadAsync(db => db.PropertyItemReadModels.Where(r => r.Id == item.Id).Select(r => r.SerialNumber).SingleAsync()));

        static PropertyItemDetails ItemDetails(string serialNumber) => new()
        {
            PropertyDescriptionCode = "07", SerialNumberState = PropertySerialStates.Known, SerialNumber = serialNumber,
        };
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_vehicle_sync_that_read_the_vehicle_before_a_newer_save_writes_the_newer_state_in_the_end(string database)
    {
        Start(database);
        var vehicle = new Vehicle(_jurisdictionId, _agencyId, new VehicleDetails { MakeCode = "HOND" });
        await SaveAsync(db => db.Vehicles.Add(vehicle));

        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<VehicleReadModel>()
                .Any(e => e.State == EntityState.Modified && e.Entity.Id == vehicle.Id),
            () => SaveAsync(async db => (await db.Vehicles.Include(v => v.Plates).SingleAsync(v => v.Id == vehicle.Id))
                .UpdateDetails(new VehicleDetails { MakeCode = "TOYT" }, Context)));
        await SaveAsync(async db => (await db.Vehicles.Include(v => v.Plates).SingleAsync(v => v.Id == vehicle.Id))
            .UpdateDetails(new VehicleDetails { MakeCode = "FORD" }, Context));

        Assert.True(_beforeReadModelWrite.Fired, "the newer save ran while the older one's sync was writing");
        Assert.Equal("TOYT", await ReadAsync(db => db.VehicleReadModels.Where(r => r.Id == vehicle.Id).Select(r => r.MakeCode).SingleAsync()));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task An_involvement_sync_that_read_the_involvement_before_a_newer_save_writes_the_newer_state_in_the_end(string database)
    {
        Start(database);
        var (incident, name, involvement) = await NewInvolvementAsync("Involved twice");
        var older = new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Unspecified);
        var newer = new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Unspecified);

        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<InvolvementReadModel>()
                .Any(e => e.State == EntityState.Modified && e.Entity.Id == involvement.Id),
            () => SaveAsync(async db => (await db.NameInvolvements.SingleAsync(i => i.Id == involvement.Id)).ChangeInvolvedOn(newer, _userId)));
        await SaveAsync(async db => (await db.NameInvolvements.SingleAsync(i => i.Id == involvement.Id)).ChangeInvolvedOn(older, _userId));

        Assert.True(_beforeReadModelWrite.Fired, "the newer save ran while the older one's sync was writing");
        Assert.Equal(newer, await ReadAsync(db => db.InvolvementReadModels.Where(r => r.Id == involvement.Id).Select(r => r.InvolvedOn).SingleAsync()));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task An_involvement_moved_to_another_name_gets_its_row_even_when_the_row_was_missing(string database)
    {
        Start(database);
        var (incident, name, involvement) = await NewInvolvementAsync("Moved");
        var survivor = NewName("Survivor");
        await SaveAsync(db => db.Names.Add(survivor));
        // The involvement's row is lost (its link event's projection failed).
        await SaveAsync(db => db.InvolvementReadModels.Where(r => r.Id == involvement.Id).ExecuteDeleteAsync());

        // A merge moves the involvement to the surviving name. The move's projection used to change the row it found
        // and do nothing when there was none; it writes the row from the involvement as it stands.
        await SaveAsync(async db => (await db.NameInvolvements.SingleAsync(i => i.Id == involvement.Id))
            .MoveToName(name.Id, survivor.Id, mergeId: null, reason: "Same person", _userId));

        Assert.Equal(survivor.Id, await ReadAsync(db => db.InvolvementReadModels
            .Where(r => r.Id == involvement.Id).Select(r => (Guid?)r.IndexEntryId).SingleOrDefaultAsync()));

        // And an unlinked involvement has no row, whichever of its events is delivered afterwards.
        await SaveAsync(async db => (await db.NameInvolvements.SingleAsync(i => i.Id == involvement.Id)).Unlink(_userId));
        await RedeliverAsync<NameLinkMovedDomainEvent>(involvement.Id, nth: 0);
        await RedeliverAsync<InvolvementLinkedDomainEvent>(involvement.Id, nth: 0);
        Assert.False(await ReadAsync(db => db.InvolvementReadModels.AnyAsync(r => r.Id == involvement.Id)));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task An_involvement_of_another_agency_is_projected_from_this_agencys_scope(string database)
    {
        Start(database);
        // A report of another agency of the jurisdiction, and a person of the shared name index involved in it. This
        // test's contexts are scoped to the first agency, as a signed-in user's are, and do not see the involvement
        // through the agency filter.
        var otherAgency = Guid.NewGuid();
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = _jurisdictionId,
            AgencyId = otherAgency,
            Details = Details("Another agency's"),
        });
        var retired = NewName("Retired");
        var survivor = NewName("Survivor");
        await SaveAsync(db => { db.Incidents.Add(incident); db.Names.Add(retired); db.Names.Add(survivor); });
        var involvement = new NameInvolvement(
            _jurisdictionId, otherAgency, InvolvementOwnerTypes.Incident, incident.Id, retired.Id, await NewRoleAsync(),
            involvedOn: null, sequenceNumber: 1, _userId);
        await SaveAsync(db => db.NameInvolvements.Add(involvement));
        Assert.False(await ReadAsync(db => db.NameInvolvements.AnyAsync(i => i.Id == involvement.Id)), "the involvement is out of this agency's sight");

        // Its row is written all the same, in the scope of the save that raised its event.
        Assert.Equal(retired.Id, await IndexEntryAsync());

        // A merge made in this agency moves it to the surviving name: the row follows.
        await SaveAsync(async db => (await db.NameInvolvements.IgnoreQueryFilters([QueryFilterNames.Agency]).SingleAsync(i => i.Id == involvement.Id))
            .MoveToName(retired.Id, survivor.Id, mergeId: null, reason: "Same person", _userId));
        Assert.Equal(survivor.Id, await IndexEntryAsync());

        Task<Guid?> IndexEntryAsync() => ReadAsync(db => db.InvolvementReadModels
            .Where(r => r.Id == involvement.Id).Select(r => (Guid?)r.IndexEntryId).SingleOrDefaultAsync());
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task An_involvement_or_a_name_this_context_cannot_see_keeps_its_row_and_its_keys(string database)
    {
        Start(database);
        var (incident, name, involvement) = await NewInvolvementAsync("Unseen");
        Assert.True(await ReadAsync(db => db.NameMatchKeyReadModels.AnyAsync(k => k.NameId == name.Id)));

        // The involvement and the name belong to another jurisdiction from here on; this test's contexts stay in the
        // first one, so they see neither, and both the row and the keys (read models are not filtered).
        var other = Guid.NewGuid();
        await SaveAsync(async db =>
        {
            await db.NameInvolvements.Where(i => i.Id == involvement.Id).ExecuteUpdateAsync(set => set.SetProperty(i => i.JurisdictionId, other));
            await db.Names.Where(n => n.Id == name.Id).ExecuteUpdateAsync(set => set.SetProperty(n => n.JurisdictionId, other));
        });
        Assert.False(await ReadAsync(db => db.Names.AnyAsync(n => n.Id == name.Id)), "the name is out of this context's sight");

        // An event of each, delivered to a context that cannot see what it names: not seeing an involvement or a name
        // is no evidence that it was unlinked or deleted, and its row and its keys are left alone.
        await RedeliverAsync<InvolvementLinkedDomainEvent>(involvement.Id, nth: 0);
        await RedeliverAsync<NameCreatedDomainEvent>(name.Id, nth: 0);

        Assert.True(await ReadAsync(db => db.InvolvementReadModels.AnyAsync(r => r.Id == involvement.Id)));
        Assert.True(await ReadAsync(db => db.NameMatchKeyReadModels.AnyAsync(k => k.NameId == name.Id)));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_case_sync_that_read_the_case_before_a_newer_save_writes_the_newer_state_in_the_end(string database)
    {
        Start(database);
        var incident = NewIncident("With a case");
        await SaveAsync(db => db.Incidents.Add(incident));
        var opened = await OpenCaseAsync(incident.Id);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        // Assigned already, so that each reassignment below raises one event and so runs one sync (a first assignment
        // also changes the status, whose event's sync would write the row again).
        await SaveAsync(async db => (await db.Cases.SingleAsync(c => c.Id == opened)).Assign(Guid.NewGuid(), null, null, _userId, DateTime.UtcNow));

        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<CaseReadModel>()
                .Any(e => e.State == EntityState.Modified && e.Entity.Id == opened),
            () => SaveAsync(async db => (await db.Cases.SingleAsync(c => c.Id == opened)).Assign(second, null, "Reassigned again", _userId, DateTime.UtcNow)));
        await SaveAsync(async db => (await db.Cases.SingleAsync(c => c.Id == opened)).Assign(first, null, "Reassigned", _userId, DateTime.UtcNow));

        Assert.True(_beforeReadModelWrite.Fired, "the second reassignment ran while the first one's sync was writing");
        Assert.Equal(second, await ReadAsync(db => db.CaseReadModels.Where(r => r.Id == opened).Select(r => r.PrimaryInvestigatorUserId).SingleAsync()));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_case_sync_that_read_the_incident_before_a_newer_save_of_it_writes_the_newer_summary_in_the_end(string database)
    {
        Start(database);
        var incident = NewIncident("With a case");
        await SaveAsync(db => db.Incidents.Add(incident));
        var opened = await OpenCaseAsync(incident.Id);

        // The case's row carries its incident's summary. A save of the incident moves nothing of the case itself, so
        // only what the row was made from, read again, tells the slower sync that it is behind.
        _beforeReadModelWrite.Arm(
            context => context.ChangeTracker.Entries<CaseReadModel>()
                .Any(e => e.State == EntityState.Modified && e.Entity.Id == opened),
            () => SaveAsync(db => DescribeOpenIncidentAsync(db, incident.Id, "Newer")));
        await SaveAsync(db => DescribeOpenIncidentAsync(db, incident.Id, "Older"));

        Assert.True(_beforeReadModelWrite.Fired, "the newer save of the incident ran while the older one's case sync was writing");
        Assert.Equal("Newer", await ReadAsync(db => db.CaseReadModels.Where(r => r.Id == opened).Select(r => r.IncidentSummary).SingleAsync()));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_case_of_another_agency_follows_an_event_raised_in_this_agencys_scope(string database)
    {
        Start(database);
        // An incident and its case of another agency of the jurisdiction. This test's contexts are scoped to the first
        // agency, as a signed-in user's are: they do not see either through the agency filter.
        var otherAgency = Guid.NewGuid();
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = _jurisdictionId,
            AgencyId = otherAgency,
            Details = Details("Another agency's"),
        });
        await SaveAsync(db => db.Incidents.Add(incident));
        var opened = await OpenCaseAsync(incident.Id);
        Assert.False(await ReadAsync(db => db.Cases.AnyAsync(c => c.Id == opened)), "the case is out of this agency's sight");

        // A save made in this agency's scope that changes what the case's row shows (here its incident, as a merge or
        // a cross-agency link would): the event is dispatched in that scope, and the row follows all the same.
        await SaveAsync(db => DescribeOpenIncidentAsync(db, incident.Id, "Renamed from another agency"));

        Assert.Equal("Renamed from another agency",
            await ReadAsync(db => db.CaseReadModels.Where(r => r.Id == opened).Select(r => r.IncidentSummary).SingleAsync()));
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_case_follows_a_name_link_moved_on_an_arrest_or_a_filing_of_its_incident(string database)
    {
        Start(database);
        var incident = NewIncident("With a filing");
        var arrested = NewName("Arrested");
        var defendant = NewName("Defendant");
        await SaveAsync(db => { db.Incidents.Add(incident); db.Names.Add(arrested); db.Names.Add(defendant); });
        var opened = await OpenCaseAsync(incident.Id);
        var arrest = new ArrestFactory().Create(_jurisdictionId, _agencyId, arrested.Id, ArrestedAt, "AR-MERGED");
        await SaveAsync(db => db.Arrests.Add(arrest));
        await SaveAsync(db => db.IncidentArrestLinks.Add(new IncidentArrestLink(_jurisdictionId, incident.Id, arrest.Id, _userId)));

        // A filing for another index entry of the same person, with no arrest named: the arrest is still unfiled.
        var filingId = Guid.Empty;
        await SaveAsync(async db =>
        {
            var c = await db.Cases.SingleAsync(c => c.Id == opened);
            c.Assign(_userId, null, null, _userId, DateTime.UtcNow);
            var filing = c.StartFiling(
                1,
                new CaseFilingDetails(defendant.Id, null, Guid.NewGuid(), CaseFilings.InCustody,
                    [new CaseFilingChargeDetails(Guid.NewGuid(), 1, "BURGLARY OF HABITATION", "PC 30.02(c)(2)", "F2", "22990001")]),
                _userId,
                DateTime.UtcNow);
            db.CaseFilings.Add(filing);
            filingId = filing.Id;
        });
        Assert.NotNull(await UnfiledArrestAsync());

        // A merge moves the arrest onto the filing's defendant. Only the name link's own event says so, and the
        // filing now covers the arrest: the case leaves "To file" for want of a filing.
        await SaveAsync(async db => (await db.Arrests.SingleAsync(a => a.Id == arrest.Id))
            .MoveNameLink(arrested.Id, defendant.Id, mergeId: null, reason: "Same person", _userId, LockTimeout));
        Assert.Null(await UnfiledArrestAsync());

        // The unmerge moves the filing's defendant away again, and the arrest is unfiled once more.
        await SaveAsync(async db => (await db.CaseFilings.SingleAsync(f => f.Id == filingId))
            .MoveDefendantLink(defendant.Id, arrested.Id, mergeId: null, reason: "Not the same person", _userId));
        Assert.NotNull(await UnfiledArrestAsync());

        Task<DateTime?> UnfiledArrestAsync() => ReadAsync(db => db.CaseReadModels
            .Where(r => r.Id == opened).Select(r => r.UnfiledArrestAtUtc).SingleAsync());
    }

    [Theory, MemberData(nameof(Databases))]
    public async Task A_match_key_sync_that_read_the_name_before_a_newer_save_writes_the_newer_keys_in_the_end(string database)
    {
        Start(database);
        var name = NewName("First");
        await SaveAsync(db => db.Names.Add(name));

        // The rename to "Older" projects. Its key sync has read the name and is about to read the name's keys when a
        // rename to "Newer" commits and its own sync replaces the keys. The slower sync then finds the "Newer" keys,
        // takes them for stale, and puts the "Older" ones in their place: nothing fails, so only the name, read
        // again, tells it that it is behind.
        _beforeReadModelRead.Arm(
            command => command.Contains("FROM \"NameMatchKeyReadModels\""),
            () => SaveAsync(async db => Rename(await db.Names.SingleAsync(n => n.Id == name.Id), "Newer")));
        await SaveAsync(async db => Rename(await db.Names.SingleAsync(n => n.Id == name.Id), "Older"));

        Assert.True(_beforeReadModelRead.Fired, "the newer rename ran between the older sync's read of the name and of its keys");
        var keys = await ReadAsync(db => db.NameMatchKeyReadModels.Where(k => k.NameId == name.Id).Select(k => k.LastNameKey).Distinct().ToListAsync());
        Assert.Equal(["NEWER"], keys.Select(k => k.ToUpperInvariant()));
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>An incident, a name and the name's involvement in the incident, saved and projected.</summary>
    private async Task<(Incident Incident, Name Name, NameInvolvement Involvement)> NewInvolvementAsync(string lastName)
    {
        var incident = NewIncident("With an involvement");
        var name = NewName(lastName);
        await SaveAsync(db => { db.Incidents.Add(incident); db.Names.Add(name); });
        var involvement = new NameInvolvement(
            _jurisdictionId, _agencyId, InvolvementOwnerTypes.Incident, incident.Id, name.Id, await NewRoleAsync(), involvedOn: null, sequenceNumber: 1, _userId);
        await SaveAsync(db => db.NameInvolvements.Add(involvement));
        Assert.True(await ReadAsync(db => db.InvolvementReadModels.AnyAsync(r => r.Id == involvement.Id)));
        return (incident, name, involvement);
    }

    /// <summary>A role a name can have in a report.</summary>
    private async Task<Guid> NewRoleAsync()
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>()
            .Send(new CreatePicklistItemCommand(PicklistTypes.NameInvolvementRole, "VIC", "Victim", 1));
    }

    /// <summary>Opens the incident (a case cannot be opened on a draft) and a case on it. Returns the case's id.</summary>
    private async Task<Guid> OpenCaseAsync(Guid incidentId)
    {
        await SaveAsync(db => db.Incidents.IgnoreQueryFilters([QueryFilterNames.Agency]).Where(i => i.Id == incidentId)
            .ExecuteUpdateAsync(set => set.SetProperty(i => i.Status, RecordStatus.Open)));
        var caseId = Guid.Empty;
        await SaveAsync(async db =>
        {
            var incident = await db.Incidents.IgnoreQueryFilters([QueryFilterNames.Agency]).SingleAsync(i => i.Id == incidentId);
            var opened = CaseFactory.Open(incident, _userId, DateTime.UtcNow);
            db.Cases.Add(opened);
            caseId = opened.Id;
        });
        Assert.True(await ReadAsync(db => db.CaseReadModels.AnyAsync(r => r.Id == caseId)));
        return caseId;
    }

    /// <summary>Changes an opened incident's description (an opened report is locked to be changed), whichever agency's it is.</summary>
    private async Task DescribeOpenIncidentAsync(AppDbContext db, Guid incidentId, string description)
    {
        var incident = await db.Incidents.IgnoreQueryFilters([QueryFilterNames.Agency]).SingleAsync(i => i.Id == incidentId);
        incident.AcquireLock(Context, LockTimeout);
        incident.UpdateDetails(Details(description), null, Context);
    }

    private Incident NewIncident(string description) => new IncidentFactory().Create(new CreateIncidentRequest
    {
        JurisdictionId = _jurisdictionId,
        AgencyId = _agencyId,
        Details = Details(description),
    });

    private FieldContact NewFieldContact(Guid locationId, FieldContactKind kind, Guid? agencyId = null) => new FieldContactFactory().Create(
        _jurisdictionId, agencyId ?? _agencyId, new FieldContactDetails
        {
            Kind = kind,
            ReasonId = Guid.NewGuid(),
            ContactedAt = AgencyLocalTime.FromLocal(ArrestedAt, TimeZoneInfo.FindSystemTimeZoneById("America/Chicago")),
            LocationId = locationId,
            Persons = [new() { Role = FieldContactPersonRole.Contacted, DescriptionAtTime = "Tall, green jacket" }],
        }, _userId);

    private async Task RebuildAsync()
    {
        using var scope = _provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ISender>().Send(new RebuildReadModelsCommand());
    }

    /// <summary>A rebuild that finds no rows, as on a database whose read models were lost: it has every row to add.</summary>
    private async Task RebuildMissingRowsAsync()
    {
        await ClearRowsAsync();
        await RebuildAsync();
    }

    /// <summary>Removes every row the rebuild writes.</summary>
    private async Task ClearRowsAsync()
    {
        await using var db = NewContext();
        foreach (var rows in RebuiltRows)
            await rows.DeleteAsync(db);
    }

    /// <summary>Every row the rebuild writes, by type.</summary>
    private async Task<Dictionary<string, List<object>>> AllRowsAsync()
    {
        var all = new Dictionary<string, List<object>>();
        await using var db = NewContext();
        foreach (var rows in RebuiltRows)
            all.Add(rows.Type, await rows.ReadAsync(db));
        return all;
    }

    /// <summary>One record of every type the rebuild writes rows for, linked to each other, each with its row.</summary>
    private async Task<(Incident Incident, NameInvolvement Involvement)> NewRecordOfEveryTypeAsync()
    {
        var (incident, name, involvement) = await NewInvolvementAsync("Of every type");
        var arrest = new ArrestFactory().Create(_jurisdictionId, _agencyId, name.Id, ArrestedAt, "AR-EVERY");
        var citation = new Citation(_jurisdictionId, _agencyId, "Of every type", IssuedAt, "CT-EVERY");
        var photo = NewMugshot("front");
        var item = new PropertyItem(_jurisdictionId, _agencyId, new PropertyItemDetails
        {
            PropertyDescriptionCode = "07", SerialNumberState = PropertySerialStates.Known, SerialNumber = "EVERY01",
        });
        var vehicle = new Vehicle(_jurisdictionId, _agencyId, new VehicleDetails { MakeCode = "HOND" });
        var place = new LocationFactory().Create(_jurisdictionId, "100 Main", "Austin");
        await SaveAsync(db =>
        {
            db.Arrests.Add(arrest);
            db.Citations.Add(citation);
            db.Mugshots.Add(photo);
            db.PropertyItems.Add(item);
            db.Vehicles.Add(vehicle);
            db.Locations.Add(place);
        });
        await SaveAsync(db =>
        {
            db.IncidentArrestLinks.Add(new IncidentArrestLink(_jurisdictionId, incident.Id, arrest.Id, _userId));
            db.IncidentCitationLinks.Add(new IncidentCitationLink(_jurisdictionId, incident.Id, citation.Id, _userId));
            db.MugshotLinks.Add(new MugshotLink(_jurisdictionId, photo.Id, MugshotOwnerTypes.Name, name.Id, _userId, isPrimary: true, displayOrder: 0));
            db.FieldContacts.Add(NewFieldContact(place.Id, FieldContactKind.Consensual));
        });
        await OpenCaseAsync(incident.Id);
        // The helper opens the report behind its projection's back; a save brings the row level again.
        await SaveAsync(db => DescribeOpenIncidentAsync(db, incident.Id, "Of every type"));
        Assert.All(await AllRowsAsync(), rows => Assert.True(rows.Value.Count > 0, $"{rows.Key} has a row"));
        return (incident, involvement);
    }

    /// <summary>The rows the rebuild writes, one entry per type, each with a text column a test can put a wrong value in.</summary>
    private static readonly IRowsOfOneType[] RebuiltRows =
    [
        new RowsOf<NameReadModel>(r => r.Id, r => r.LastOrBusinessName),
        new RowsOf<NameMatchKeyReadModel>(r => r.NameId, r => r.FirstNameKey!),
        new RowsOf<ArrestReadModel>(r => r.Id, r => r.ArrestNum),
        new RowsOf<CitationReadModel>(r => r.Id, r => r.CitationNum),
        new RowsOf<IncidentReadModel>(r => r.Id, r => r.Description),
        new RowsOf<CaseReadModel>(r => r.Id, r => r.IncidentSummary),
        new RowsOf<IncidentArrestLinkReadModel>(r => r.Id, r => r.IncidentNum),
        new RowsOf<IncidentCitationLinkReadModel>(r => r.Id, r => r.IncidentNum),
        new RowsOf<MugshotReadModel>(r => r.Id, r => r.FileName),
        new RowsOf<MugshotLinkReadModel>(r => r.Id, r => r.OwnerType),
        new RowsOf<InvolvementReadModel>(r => r.Id, r => r.OwnerType),
        new RowsOf<PropertyItemReadModel>(r => r.Id, r => r.PropertyDescriptionCode),
        new RowsOf<VehicleReadModel>(r => r.Id, r => r.VinState),
        new RowsOf<FieldContactReadModel>(r => r.Id, r => r.Kind),
    ];

    private interface IRowsOfOneType
    {
        string Type { get; }
        Task<List<object>> ReadAsync(AppDbContext db);
        Task DeleteAsync(AppDbContext db);

        /// <summary>Puts a value no record has in a column of every row.</summary>
        Task SpoilAsync(AppDbContext db);

        /// <summary>Gives every row an id no record has: each record's row is missing, and a row without a record is there.</summary>
        Task OrphanAsync(AppDbContext db);
    }

    /// <param name="recordId">The id that ties a row to its record.</param>
    /// <param name="text">A text column.</param>
    private sealed class RowsOf<TRow>(Expression<Func<TRow, Guid>> recordId, Expression<Func<TRow, string>> text) : IRowsOfOneType
        where TRow : class
    {
        public string Type => typeof(TRow).Name;

        public async Task<List<object>> ReadAsync(AppDbContext db) =>
            [.. await All(db).AsNoTracking().OrderBy(r => EF.Property<Guid>(r, "Id")).ToListAsync()];

        public async Task DeleteAsync(AppDbContext db) => await All(db).ExecuteDeleteAsync();

        public async Task SpoilAsync(AppDbContext db) => await All(db).ExecuteUpdateAsync(set => set.SetProperty(text, "?"));

        public async Task OrphanAsync(AppDbContext db)
        {
            var orphan = Guid.NewGuid();
            await All(db).ExecuteUpdateAsync(set => set.SetProperty(recordId, orphan));
        }

        private static IQueryable<TRow> All(AppDbContext db) => db.Set<TRow>().IgnoreQueryFilters();
    }

    private AppDbContext NewContext() => _provider.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>();

    private Mugshot NewMugshot(string view)
    {
        var id = Guid.NewGuid();
        return new Mugshot(id, _jurisdictionId, _agencyId, $"{view}.jpg", "image/jpeg", 1024, $"mugshots/{id}.jpg",
            $"/mugshots/{id}.jpg", new DateTime(2026, 11, 1, 15, 0, 0, DateTimeKind.Utc));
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
    /// aggregate, oldest first) after newer saves were projected: what an outbox retry leaves, or a process stopped
    /// between a commit and marking its events delivered, or an event a handler left to the outbox. (A save marks the
    /// events it delivered, so the helper takes the mark off the one it wants delivered.)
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

        await ProcessOutboxAsync();
    }

    /// <summary>The outbox processor's next pass, as the host runs it.</summary>
    private Task ProcessOutboxAsync() => new OutboxProcessor(
        _provider,
        _provider.GetRequiredService<DomainEventTypeRegistry>(),
        _provider.GetRequiredService<IApplicationActivityTracker>(),
        _provider.GetRequiredService<IOptions<ApplicationMaintenanceOptions>>(),
        NullLogger<OutboxProcessor>.Instance).ProcessOutboxMessages(CancellationToken.None);

    private Task<List<OutboxMessage>> OutboxOfAsync(Guid aggregateId) => ReadAsync(db => db.OutboxMessages.AsNoTracking()
        .Where(m => m.AggregateId == aggregateId)
        .ToListAsync());

    public void Dispose()
    {
        _provider?.Dispose();
        _connection?.Dispose();
        _postgres?.Dispose();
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

        public void Arm(Func<DbContext, bool> when, Func<Task> then) => (_when, _then, Fired) = (when, then, false);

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

    /// <summary>
    /// Runs another save once, just before the first query whose text <c>when</c> picks, as a concurrent request would
    /// commit in the window between two reads of one sync.
    /// </summary>
    private sealed class BeforeReadModelRead : DbCommandInterceptor
    {
        private Func<string, bool>? _when;
        private Func<Task>? _then;

        public bool Fired { get; private set; }

        public void Arm(Func<string, bool> when, Func<Task> then) => (_when, _then, Fired) = (when, then, false);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (_when is { } when && _then is { } then && command.CommandText.StartsWith("SELECT", StringComparison.Ordinal) && when(command.CommandText))
            {
                (_when, _then) = (null, null);
                Fired = true;
                await then();
            }
            return await base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    /// <summary>Runs something before each command while <see cref="Run"/> is set, but not before that something's own commands.</summary>
    private sealed class BeforeEachCommand : DbCommandInterceptor
    {
        private bool _running;

        public Func<DbCommand, Task>? Run { get; set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await BeforeAsync(command);
            return await base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await BeforeAsync(command);
            return await base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        private async Task BeforeAsync(DbCommand command)
        {
            if (Run is not { } run || _running)
                return;
            _running = true;
            try
            {
                await run(command);
            }
            finally
            {
                _running = false;
            }
        }
    }

    [GeneratedRegex("(INSERT INTO|UPDATE) \"\\w+ReadModels\"")]
    private static partial Regex WritesReadModels();

    private sealed class FixedTenant(Guid jurisdiction, Guid agency, Guid user) : ITenantProvider
    {
        public Guid GetAgencyId() => agency;
        public Guid GetJurisdictionId() => jurisdiction;
        public Guid GetUserId() => user;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }
}
