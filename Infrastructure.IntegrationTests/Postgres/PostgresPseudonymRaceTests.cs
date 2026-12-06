using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Recording a victim pseudonym (roadmap 1.19, D13), on PostgreSQL, when a second pseudonym is recorded for the same person
/// between this one's check and its save: the unique index on the pseudonym in force refuses the second insert, and the
/// handler answers it as the ordinary repeat (the same message), not as a database error.
/// </summary>
public sealed class PostgresPseudonymRaceTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;
    private static readonly Guid User = Guid.NewGuid();

    public PostgresPseudonymRaceTests()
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
    public async Task A_pseudonym_recorded_between_the_check_and_the_save_is_answered_as_a_repeat_and_only_one_stays_in_force()
    {
        Guid involvementId;
        await using (var setup = Database.CreateAppContext())
        {
            var incident = new IncidentFactory().Create(new CreateIncidentRequest
            {
                JurisdictionId = Database.TenantId,
                AgencyId = Database.AgencyId,
                Details = new IncidentDetails { IncidentNum = "26-RACE01", LocalNum = "", Description = "Test", CFSNum = "" },
            });
            var role = new PicklistItem(Database.TenantId, Database.AgencyId, PicklistTypes.NameInvolvementRole, "Victim", "Victim", 1);
            var name = new Name(Database.TenantId, Database.AgencyId, NameTypes.Person, "RACEVICTIM", "ALMA",
                null, null, null, new DateTime(1990, 4, 2), null, null, null, null, null, null, null, null, null, null, null, true, null);
            setup.AddRange(incident, role, name);
            await setup.SaveChangesAsync();
            var involvement = new NameInvolvement(Database.TenantId, Database.AgencyId, InvolvementOwnerTypes.Incident, incident.Id, name.Id, role.Id, null, 1, User);
            setup.Add(involvement);
            await setup.SaveChangesAsync();
            involvementId = involvement.Id;
        }

        var tenant = new UserTenant(Database.TenantId, Database.AgencyId, User);
        var command = new RecordVictimPseudonymCommand(involvementId, "A.B.", VictimPseudonyms.StalkingRecordingIndecentAssault, null, new DateOnly(2026, 11, 20));
        var zones = new FixedZone();
        var reader = new Reader();

        // The rival is recorded by a second context, on its own connection, in the middle of the first one's save.
        var rival = new RivalBeforeSave(async () =>
        {
            await using var other = Database.CreateAppContext();
            await new RecordVictimPseudonymHandler(other, tenant, zones, reader).Handle(command with { Pseudonym = "C.D." }, CancellationToken.None);
        });
        await using var first = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Database.ConnectionString).AddInterceptors(rival).Options,
            new TestTenantProvider(Database.TenantId, Database.AgencyId), new TestDomainEventDispatcher());

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new RecordVictimPseudonymHandler(first, tenant, zones, reader).Handle(command, CancellationToken.None));
        Assert.Equal("This person already has a pseudonym. Withdraw it first to record another.", refused.Message);
        Assert.True(rival.Ran);

        await using var check = Database.CreateAppContext();
        var inForce = await check.VictimPseudonyms.IgnoreQueryFilters().Where(p => p.InvolvementId == involvementId && p.WithdrawnAtUtc == null).ToListAsync();
        Assert.Equal("C.D.", Assert.Single(inForce).Pseudonym);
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

    private sealed class FixedZone : IAgencyTimeZoneProvider
    {
        public TimeZoneInfo GetTimeZone(Guid agencyId) => TimeZoneInfo.Utc;
    }

    private sealed class Reader : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => true;
        public bool HasPermission(string permission) => true;
        public bool IsDemoUser => false;
    }
}
