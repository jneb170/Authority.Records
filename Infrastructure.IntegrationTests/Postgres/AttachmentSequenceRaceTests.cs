using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Attachments;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Two uploads to one record at once (roadmap 1.8, "Upload" step 2), on PostgreSQL: the second to save finds the record's
/// next sequence taken by the unique index (<c>AgencyId</c>, <c>OwnerType</c>, <c>OwnerId</c>, <c>Sequence</c>), takes the next
/// one, and keeps its file under its new key. No reference names two files.
/// </summary>
public sealed class AttachmentSequenceRaceTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;
    private static readonly Guid User = Guid.NewGuid();

    public AttachmentSequenceRaceTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;
        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.EnsureCreated();
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    public void Dispose() => _database?.Dispose();

    private PostgresTestDatabase Database => _database!;

    [PostgresFact]
    public async Task An_upload_that_loses_the_race_for_its_sequence_takes_the_next_and_moves_its_file()
    {
        Guid incidentId;
        await using (var setup = Database.CreateAppContext())
        {
            var incident = new IncidentFactory().Create(new CreateIncidentRequest
            {
                JurisdictionId = Database.TenantId,
                AgencyId = Database.AgencyId,
                Details = new IncidentDetails { IncidentNum = "26-RACE02", LocalNum = "", Description = "Test", CFSNum = "" },
            });
            setup.Add(incident);
            await setup.SaveChangesAsync();
            incidentId = incident.Id;
        }

        // The rival's row is saved by a second context, on its own connection, in the middle of the first one's save.
        Guid rivalId = Guid.Empty;
        var rival = new RivalBeforeSave(async () =>
        {
            await using var other = Database.CreateAppContext();
            var file = new AttachmentFactory().Create(Database.TenantId, Database.AgencyId, AttachmentOwnerTypes.Incident, incidentId, 1,
                new AttachmentDetails(null, "Rival", null, null),
                new AttachmentFile("rival.jpg", "image/jpeg", 2_048, new string('b', 64)), AttachmentScanStatuses.NotScanned, User);
            other.Attachments.Add(file);
            await other.SaveChangesAsync();
            rivalId = file.Id;
        });
        await using var first = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).AddInterceptors(rival).Options,
            new TestTenantProvider(Database.TenantId, Database.AgencyId), new TestDomainEventDispatcher());
        var store = new MemoryRecordFileStore();
        await using var uploads = new TestUploads();
        var handler = new AddAttachmentHandler(first, new UserTenant(Database.TenantId, Database.AgencyId, User), new Writer(),
            new UserModificationContext(User), store, new NoAttachmentScanner(), new TestUserNames(new Dictionary<Guid, string>()),
            Options.Create(new DemoRateLimitOptions()));

        var added = await handler.Handle(new AddAttachmentCommand(AttachmentOwnerTypes.Incident, incidentId,
            await uploads.BufferAsync(TestUploads.Jpeg()), null, "Front door"), CancellationToken.None);

        Assert.True(rival.Ran);
        Assert.Equal("INC-A2", added.Reference);
        await using var check = Database.CreateAppContext();
        var rows = await check.Attachments.IgnoreQueryFilters().Where(a => a.OwnerId == incidentId).OrderBy(a => a.Sequence).ToListAsync();
        Assert.Equal([(rivalId, 1), (added.Id, 2)], rows.Select(a => (a.Id, a.Sequence)));
        Assert.Equal(rows[1].StorageKey, Assert.Single(store.Files).Key);
    }

    [PostgresFact]
    public async Task A_failure_reading_the_next_sequence_after_a_lost_race_deletes_the_stored_file()
    {
        var incidentId = await IncidentAsync("26-RACE03");
        var rival = new RivalBeforeSave(() => RivalAsync(incidentId));
        // The database fails the second try's read of the next sequence, after the first try stored the file.
        var failing = new FailNextSequenceRead(() => rival.Ran);
        await using var first = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).AddInterceptors(rival, failing).Options,
            new TestTenantProvider(Database.TenantId, Database.AgencyId), new TestDomainEventDispatcher());
        var store = new MemoryRecordFileStore();
        await using var uploads = new TestUploads();
        var handler = new AddAttachmentHandler(first, new UserTenant(Database.TenantId, Database.AgencyId, User), new Writer(),
            new UserModificationContext(User), store, new NoAttachmentScanner(), new TestUserNames(new Dictionary<Guid, string>()),
            Options.Create(new DemoRateLimitOptions()));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(async () => await handler.Handle(new AddAttachmentCommand(
            AttachmentOwnerTypes.Incident, incidentId, await uploads.BufferAsync(TestUploads.Jpeg()), null, "Front door"), CancellationToken.None));

        Assert.Equal(FailNextSequenceRead.Message, refused.Message);
        Assert.True(failing.Failed);
        Assert.Empty(store.Files);
    }

    private async Task<Guid> IncidentAsync(string number)
    {
        await using var setup = Database.CreateAppContext();
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Database.TenantId,
            AgencyId = Database.AgencyId,
            Details = new IncidentDetails { IncidentNum = number, LocalNum = "", Description = "Test", CFSNum = "" },
        });
        setup.Add(incident);
        await setup.SaveChangesAsync();
        return incident.Id;
    }

    /// <summary>The rival upload's row, sequence 1, saved by a second context on its own connection.</summary>
    private async Task<Guid> RivalAsync(Guid incidentId)
    {
        await using var other = Database.CreateAppContext();
        var file = new AttachmentFactory().Create(Database.TenantId, Database.AgencyId, AttachmentOwnerTypes.Incident, incidentId, 1,
            new AttachmentDetails(null, "Rival", null, null),
            new AttachmentFile("rival.jpg", "image/jpeg", 2_048, new string('b', 64)), AttachmentScanStatuses.NotScanned, User);
        other.Attachments.Add(file);
        await other.SaveChangesAsync();
        return file.Id;
    }

    /// <summary>Fails the first read of a record's highest sequence once <c>armed</c> says so.</summary>
    private sealed class FailNextSequenceRead(Func<bool> armed) : DbCommandInterceptor
    {
        public const string Message = "The database went away.";

        public bool Failed { get; private set; }

        public override ValueTask<InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command, CommandEventData eventData, InterceptionResult<System.Data.Common.DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (!Failed && armed() && command.CommandText.Contains("max(", StringComparison.OrdinalIgnoreCase))
            {
                Failed = true;
                throw new InvalidOperationException(Message);
            }
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class RivalBeforeSave(Func<Task> rival) : SaveChangesInterceptor
    {
        public bool Ran { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!Ran)
            {
                Ran = true;
                await rival();
            }
            return result;
        }
    }

    private sealed class UserTenant(Guid jurisdictionId, Guid agencyId, Guid userId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => jurisdictionId;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => userId;
        public void SetJurisdictionId(Guid id) { }
    }

    private sealed class Writer : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => true;
        public bool HasPermission(string permission) => true;
        public bool IsDemoUser => false;
    }
}
