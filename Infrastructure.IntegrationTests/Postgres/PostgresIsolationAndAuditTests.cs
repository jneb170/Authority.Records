using Infrastructure.IntegrationTests.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Who sees which rows, and what is written beside a save, on PostgreSQL (roadmap 1.6D). The rules
/// live in <see cref="AppDbContext"/> and are provider-neutral; these tests exist so that losing one
/// on PostgreSQL fails the build. The same rules are tested in depth on SQLite
/// (<c>AgencyIsolationTests</c>, <c>SoftDeleteTests</c>, the audit tests).
/// </summary>
public sealed class PostgresIsolationAndAuditTests : IDisposable
{
    private static readonly Guid JurisdictionOne = Guid.NewGuid();
    private static readonly Guid JurisdictionTwo = Guid.NewGuid();
    private static readonly Guid AgencyOne = Guid.NewGuid();
    private static readonly Guid AgencyTwo = Guid.NewGuid();
    private static readonly Guid Officer = Guid.NewGuid();

    private readonly PostgresTestDatabase? _database;

    public PostgresIsolationAndAuditTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;

        _database = new PostgresTestDatabase();
        try
        {
            using var app = ContextFor(JurisdictionOne, AgencyOne, Officer);
            app.Database.EnsureCreated();
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    public void Dispose() => _database?.Dispose();

    /// <summary>A context for a signed-in user (agency-scoped), or for background work when there is no user.</summary>
    private AppDbContext ContextFor(Guid jurisdictionId, Guid agencyId, Guid? userId) =>
        new(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_database!.ConnectionString).Options,
            new SignedInTenantProvider(jurisdictionId, agencyId, userId),
            new TestDomainEventDispatcher());

    private static Citation NewCitation(Guid jurisdictionId, Guid agencyId, string description, string number) =>
        new(jurisdictionId, agencyId, description, new DateTime(2026, 1, 1), number);

    private async Task<Guid> SeedAsync()
    {
        // Written by background work in each jurisdiction, so the agency filter does not apply to the
        // writes. Two live and one deleted citation for agency one, one for agency two, one elsewhere.
        var deleted = NewCitation(JurisdictionOne, AgencyOne, "Agency one, deleted", "CT-2");

        await using (var one = ContextFor(JurisdictionOne, AgencyOne, userId: null))
        {
            one.Citations.AddRange(
                NewCitation(JurisdictionOne, AgencyOne, "Agency one, live", "CT-1"),
                deleted,
                NewCitation(JurisdictionOne, AgencyTwo, "Agency two", "CT-3"));
            await one.SaveChangesAsync();

            deleted.SoftDelete(Officer);
            await one.SaveChangesAsync();
        }

        await using (var two = ContextFor(JurisdictionTwo, Guid.NewGuid(), userId: null))
        {
            two.Citations.Add(NewCitation(JurisdictionTwo, Guid.NewGuid(), "Another jurisdiction", "CT-4"));
            await two.SaveChangesAsync();
        }

        return deleted.Id;
    }

    [PostgresFact]
    public async Task ASignedInUser_SeesOnlyTheirAgencysLiveRecords()
    {
        await SeedAsync();

        await using var officer = ContextFor(JurisdictionOne, AgencyOne, Officer);
        var visible = await officer.Citations.AsNoTracking().Select(c => c.Description).ToListAsync();

        Assert.Equal(new[] { "Agency one, live" }, visible);
    }

    [PostgresFact]
    public async Task BackgroundWork_SeesItsWholeJurisdiction_AndNoOther()
    {
        await SeedAsync();

        await using var background = ContextFor(JurisdictionOne, AgencyOne, userId: null);
        var visible = await background.Citations.AsNoTracking()
            .OrderBy(c => c.CitationNum)
            .Select(c => c.Description)
            .ToListAsync();

        Assert.Equal(new[] { "Agency one, live", "Agency two" }, visible);
    }

    [PostgresFact]
    public async Task ASoftDeletedRecord_IsStillThere_ForAQueryThatAsksForIt()
    {
        var deletedId = await SeedAsync();

        await using var officer = ContextFor(JurisdictionOne, AgencyOne, Officer);

        Assert.False(await officer.Citations.AnyAsync(c => c.Id == deletedId));
        Assert.True(await officer.Citations.IgnoreQueryFilters().AnyAsync(c => c.Id == deletedId && c.IsDeleted));
        Assert.Equal(4, await officer.Citations.IgnoreQueryFilters().CountAsync());
    }

    [PostgresFact]
    public async Task TheSequenceCounter_IsLimitedToItsJurisdiction()
    {
        // Not an aggregate, so its tenant filter is added by hand in AppDbContext.
        await using (var one = ContextFor(JurisdictionOne, AgencyOne, Officer))
        {
            one.AgencySequenceCounters.Add(new AgencySequenceCounter(JurisdictionOne, AgencyOne, "Incident", 2026));
            await one.SaveChangesAsync();
        }

        await using var sameJurisdiction = ContextFor(JurisdictionOne, AgencyOne, Officer);
        await using var otherJurisdiction = ContextFor(JurisdictionTwo, AgencyOne, Officer);

        Assert.Equal(1, await sameJurisdiction.AgencySequenceCounters.CountAsync());
        Assert.Equal(0, await otherJurisdiction.AgencySequenceCounters.CountAsync());
    }

    [PostgresFact]
    public async Task ASave_WritesAnOutboxRowAndAnAuditRow_ForEachDomainEvent_NamingTheActor()
    {
        var citation = NewCitation(JurisdictionOne, AgencyOne, "Audited", "CT-A");
        var events = citation.DomainEvents.Count;
        Assert.True(events > 0, "A new citation is expected to raise a domain event.");

        await using (var officer = ContextFor(JurisdictionOne, AgencyOne, Officer))
        {
            officer.Citations.Add(citation);
            await officer.SaveChangesAsync();
        }

        await using var read = ContextFor(JurisdictionOne, AgencyOne, Officer);
        var outbox = await read.OutboxMessages.AsNoTracking().ToListAsync();
        var audit = await read.AuditLogReadModels.AsNoTracking().ToListAsync();

        // The save also gave the citation its first content version: its notice to the read model is one more outbox
        // row, and no audit row, since nobody did anything the citation's own events do not say.
        var notices = outbox.Count(message => message.Type.Contains(nameof(RecordContentChangedDomainEvent<Citation>)));
        Assert.Equal(1, notices);
        Assert.Equal(events, outbox.Count - notices);
        // Each access grant the save writes has a row of its own (roadmap 1.3, PR 4c): the officer's part in what they created.
        var grants = audit.Count(row => row.EventType == "RecordAccessGranted");
        Assert.True(grants > 0, "Creating a record grants its author sight of it, and that grant is audited.");
        Assert.Equal(events, audit.Count - grants);
        Assert.All(audit, row =>
        {
            Assert.Equal(JurisdictionOne, row.JurisdictionId);
            Assert.Equal(AgencyOne, row.AgencyId);
            Assert.Equal(Officer, row.UserId);
            Assert.Equal(citation.Id, row.AggregateId);
            Assert.Equal(DateTimeKind.Utc, row.OccurredOnUtc.Kind);
        });
    }

    /// <summary>
    /// A change row is saved with the change it describes, and its message quotes a setting's value. PostgreSQL enforces
    /// the message column's length, which SQLite never did: uncut, the row would refuse the setting's save (22001).
    /// </summary>
    [PostgresFact]
    public async Task ASave_WhoseAuditMessageIsLongerThanItsColumn_IsSaved_WithTheMessageCut()
    {
        var setting = new AgencyConfiguration(JurisdictionOne, AgencyOne, "ReleaseRedactionNotice", new string('x', 500));

        await using (var officer = ContextFor(JurisdictionOne, AgencyOne, Officer))
        {
            officer.AgencyConfigurations.Add(setting);
            await officer.SaveChangesAsync();
        }

        await using var read = ContextFor(JurisdictionOne, AgencyOne, Officer);
        Assert.Equal(500, (await read.AgencyConfigurations.AsNoTracking().SingleAsync(c => c.Id == setting.Id)).Value.Length);
        var row = Assert.Single(await read.AuditLogReadModels.AsNoTracking().Where(a => a.AggregateId == setting.Id).ToListAsync());
        Assert.Equal(512, row.Message.Length);
        Assert.EndsWith("…", row.Message);
    }

    private sealed class SignedInTenantProvider(Guid jurisdictionId, Guid agencyId, Guid? userId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => jurisdictionId;

        public Guid GetAgencyId() => agencyId;

        // Background work has no user; the real providers throw or return Guid.Empty, and the context
        // treats both as "not agency-scoped".
        public Guid GetUserId() => userId ?? throw new InvalidOperationException("No signed-in user.");

        public void SetJurisdictionId(Guid jurisdictionId) { }
    }
}
