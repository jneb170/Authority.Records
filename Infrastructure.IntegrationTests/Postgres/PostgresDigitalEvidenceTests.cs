using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Modules.Records.Application.Evidence.DigitalEvidence;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Digital evidence references (roadmap 1.11 PR 8, D22) on a PostgreSQL built by the migrations: the same recording named on an
/// incident twice at once is refused the second time as an ordinary repeat is, not as a database error; the unique index leaves
/// withdrawn references, other systems and ids that differ in case alone; and an incident with a reference is not deleted under it.
/// </summary>
public sealed class PostgresDigitalEvidenceTests : IDisposable
{
    private static readonly DateTime Captured = new(2026, 11, 20, 3, 15, 0, DateTimeKind.Utc);
    private static readonly Guid User = Guid.NewGuid();
    private readonly PostgresTestDatabase? _database;

    public PostgresDigitalEvidenceTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;
        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.Migrate();
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    public void Dispose() => _database?.Dispose();

    private PostgresTestDatabase Database => _database!;

    private UserTenant Tenant => new(Database.TenantId, Database.AgencyId, User);

    private async Task<Guid> IncidentAsync()
    {
        await using var setup = Database.CreateAppContext();
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Database.TenantId,
            AgencyId = Database.AgencyId,
            Details = new IncidentDetails { IncidentNum = "26-DIGITAL01", LocalNum = "", Description = "Test", CFSNum = "" },
        });
        setup.AddRange(incident,
            new PicklistItem(Database.TenantId, Database.AgencyId, PicklistTypes.DigitalEvidenceSystem, "BodyWornCamera", "Body-worn camera", 1),
            new PicklistItem(Database.TenantId, Database.AgencyId, PicklistTypes.DigitalEvidenceSystem, "InCarVideo", "In-car video", 2),
            new PicklistItem(Database.TenantId, Database.AgencyId, PicklistTypes.DigitalEvidenceCategory, "Arrest", "Arrest", 1));
        await setup.SaveChangesAsync();
        return incident.Id;
    }

    private async Task<Guid> AddAsync(Guid incidentId, string externalId, string system = "BodyWornCamera", IInterceptor? interceptor = null)
    {
        await using var db = interceptor is null ? Database.CreateAppContext() : new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).AddInterceptors(interceptor).Options,
            new TestTenantProvider(Database.TenantId, Database.AgencyId), new TestDomainEventDispatcher());
        return await new AddDigitalEvidenceReferenceHandler(db, Tenant)
            .Handle(new AddDigitalEvidenceReferenceCommand(incidentId, system, externalId, "Arrest", Captured, null), CancellationToken.None);
    }

    [PostgresFact]
    public async Task A_recording_named_between_the_check_and_the_save_is_answered_as_a_repeat()
    {
        var incident = await IncidentAsync();
        var rival = new RivalBeforeSave(() => AddAsync(incident, "AX-1"));

        var refused = await Assert.ThrowsAsync<DomainException>(() => AddAsync(incident, "AX-1", interceptor: rival));

        Assert.Equal("digital-evidence.duplicate", refused.Code);
        Assert.True(rival.Ran);
        await using var check = Database.CreateAppContext();
        Assert.Equal(1, await check.DigitalEvidenceReferences.CountAsync());
    }

    [PostgresFact]
    public async Task One_reference_in_force_for_each_system_and_id_and_the_incident_stays_under_it()
    {
        var incident = await IncidentAsync();
        var first = await AddAsync(incident, "AX-1");
        await AddAsync(incident, "ax-1");
        await AddAsync(incident, "AX-1", "InCarVideo");
        Assert.Equal("digital-evidence.duplicate", (await Assert.ThrowsAsync<DomainException>(() => AddAsync(incident, "AX-1"))).Code);

        await using (var db = Database.CreateAppContext())
            await new WithdrawDigitalEvidenceReferenceHandler(db, Tenant)
                .Handle(new WithdrawDigitalEvidenceReferenceCommand(incident, first, "Wrong recording."), CancellationToken.None);
        await AddAsync(incident, "AX-1");

        await using var check = Database.CreateAppContext();
        Assert.Equal((4, 1), (await check.DigitalEvidenceReferences.CountAsync(), await check.DigitalEvidenceReferences.CountAsync(r => r.WithdrawnAtUtc != null)));
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => check.Incidents.Where(i => i.Id == incident).ExecuteDeleteAsync());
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
}
