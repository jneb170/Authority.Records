using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Npgsql;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The check of a chain of custody against the audit trail (roadmap 1.11 PR 7b-1, D21) on a PostgreSQL built by the migrations, where triggers
/// refuse changing or deleting a custody event: with them switched off, as whoever owns the database can, an altered event and one that is gone
/// are each found, and so is an altered audit entry. A chain nobody touched is verified after the round trip through PostgreSQL's types, and
/// what cannot be checked is never called altered. What the paper says of each is <c>EvidenceCustodyFlowTests</c>'.
/// </summary>
public sealed class PostgresEvidenceChainVerificationTests : IDisposable
{
    private static readonly DateTime Now = new DateTime(2026, 12, 20, 15, 0, 0, DateTimeKind.Utc).AddTicks(1_234_567);
    private static readonly EvidencePerson Officer = new(Guid.NewGuid(), "Officer Ortiz", "214");
    private static readonly EvidencePerson Tech = new(Guid.NewGuid(), "Tech Cole", null);
    private readonly PostgresTestDatabase? _database;
    private readonly TestCustodyKeys _keys = new();

    public PostgresEvidenceChainVerificationTests()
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

    public void Dispose()
    {
        _database?.Dispose();
        _keys.Dispose();
    }

    private Guid Jurisdiction => _database!.TenantId;
    private Guid Agency => _database!.AgencyId;

    private AppDbContext Context() => new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_database!.ConnectionString)
            .AddInterceptors(new AuditRowMacInterceptor(_keys.AuditRing, new AuditSealSignal())).Options,
        new TestTenantProvider(Jurisdiction, Agency), new TestDomainEventDispatcher(), custodyKeys: _keys.Ring);

    /// <summary>An item taken in, accepted and moved: an entry each, and one save each as the application makes.</summary>
    private async Task<Guid> ItemAsync(string tag)
    {
        await using var db = Context();
        var property = new PropertyItem(Jurisdiction, Agency, new PropertyItemDetails
        {
            PropertyDescriptionCode = "25", SerialNumberState = PropertySerialStates.None, Description = "Duffel bag",
        });
        // The report the item comes from, whose row the save that takes it in locks.
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Jurisdiction,
            AgencyId = Agency,
            Details = new IncidentDetails { IncidentNum = $"26-CHAIN{tag[^1]}", LocalNum = "", Description = "Test", CFSNum = "" },
        });
        var locker = EvidenceStorageLocation.Create(Jurisdiction, Agency, $"DROP-{tag[^1]}", "Drop locker", EvidenceLocationKind.Locker, true, null, 0, null);
        var shelf = EvidenceStorageLocation.Create(Jurisdiction, Agency, $"SHELF-{tag[^1]}", "Shelf", EvidenceLocationKind.Shelf, false, null, 0, null);
        var vault = EvidenceStorageLocation.Create(Jurisdiction, Agency, $"VAULT-{tag[^1]}", "Vault", EvidenceLocationKind.Vault, false, null, 0, null);
        db.AddRange(incident, property, locker, shelf, vault);
        await db.SaveChangesAsync();

        var (item, submitted) = EvidenceItem.TakeIn(new EvidenceIntake(Jurisdiction, Agency, tag, property.Id, InvolvementOwnerTypes.Incident, incident.Id, 1,
                ReportPropertySnapshot.Of(property, Officer.UserId),
                new EvidenceClassification(EvidenceCustodyReason.Evidence, EvidenceCategories.Drugs, EvidenceRetentionClasses.Drugs, null, null),
                new EvidenceStateRules([], false, false), new EvidencePackage(1, "TaggedLooseItem", "S-1", null, 12.345m, "g"), null),
            EvidenceDropOff.IntoLocation(new EvidencePlace(locker.Id, "DROP Drop locker", true, true)), null, new EvidenceAct(Officer, Now));
        db.EvidenceItems.Add(item);
        db.EvidenceCustodyEvents.Add(submitted);
        await db.SaveChangesAsync();
        db.EvidenceCustodyEvents.Add(item.Accept(new EvidencePlace(shelf.Id, "SHELF Shelf", false, true), item.Package, sealIntact: true, new EvidenceAct(Tech, Now.AddMinutes(5))));
        await db.SaveChangesAsync();
        db.EvidenceCustodyEvents.Add(item.Move(new EvidencePlace(vault.Id, "VAULT Vault", false, true), new EvidenceAct(Tech, Now.AddMinutes(9))));
        await db.SaveChangesAsync();
        return item.Id;
    }

    private async Task<EvidenceChainCheck> CheckAsync(Guid itemId)
    {
        await using var db = Context();
        var item = await db.EvidenceItems.AsNoTracking().SingleAsync(i => i.Id == itemId);
        var chain = await db.EvidenceCustodyEvents.AsNoTracking().Where(e => e.EvidenceItemId == itemId).OrderBy(e => e.Sequence).ToListAsync();
        var check = await new EvidenceChainVerifier(_keys.AuditRing, _keys.Ring).CheckAsync(db, item, chain, CancellationToken.None);
        Assert.Equal(chain.Select(e => e.Id).Order(), check.Events.Keys.Order());
        // In the chain's order.
        return check with { Events = chain.ToDictionary(e => e.Id, e => check.Events[e.Id]) };
    }

    /// <summary>What the check says of each entry, in sequence, with nothing in the trail that has no entry.</summary>
    private async Task AssertAsync(Guid itemId, params EvidenceEventCheck[] expected)
    {
        var check = await CheckAsync(itemId);
        Assert.Equal(expected, check.Events.Values);
        Assert.Empty(check.EntriesWithoutEvent);
    }

    /// <summary>A change of a custody event that its triggers refuse, made by whoever owns the database and can switch them off.</summary>
    private void WithoutTriggers(string sql, Guid item)
    {
        Assert.Contains("is refused", Assert.Throws<PostgresException>(() => Run(sql, item, "origin")).MessageText, StringComparison.Ordinal);
        Run(sql, item, "replica");
    }

    /// <summary>One statement that changes one row of <paramref name="item"/>, in a connection with that <c>session_replication_role</c>.</summary>
    private void Run(string sql, Guid item, string role)
    {
        using var connection = new NpgsqlConnection(_database!.ConnectionString);
        connection.Open();
        using (var set = new NpgsqlCommand($"SET session_replication_role = {role}", connection))
            set.ExecuteNonQuery();
        using var command = new NpgsqlCommand(sql, connection) { Parameters = { new("item", item) } };
        Assert.Equal(1, command.ExecuteNonQuery());
    }

    private const EvidenceEventCheck Verified = EvidenceEventCheck.Verified;

    [PostgresFact]
    public async Task An_altered_event_one_that_is_gone_and_an_altered_audit_entry_each_fail_with_the_triggers_switched_off()
    {
        var (untouched, altered, gone, covered) = (await ItemAsync("EV-2026-000001"), await ItemAsync("EV-2026-000002"), await ItemAsync("EV-2026-000003"), await ItemAsync("EV-2026-000004"));
        foreach (var item in new[] { untouched, altered, gone, covered })
            await AssertAsync(item, Verified, Verified, Verified);

        WithoutTriggers("UPDATE \"EvidenceCustodyEvents\" SET \"NewGrossWeight\" = 11.345 WHERE \"EvidenceItemId\" = @item AND \"Sequence\" = 2", altered);
        await AssertAsync(altered, Verified, EvidenceEventCheck.Differs, Verified);

        WithoutTriggers("DELETE FROM \"EvidenceCustodyEvents\" WHERE \"EvidenceItemId\" = @item AND \"Sequence\" = 3", gone);
        var check = await CheckAsync(gone);
        Assert.Equal([Verified, Verified], check.Events.Values);
        var missing = Assert.Single(check.EntriesWithoutEvent);
        Assert.Equal((false, 3, nameof(EvidenceCustodyKind.Moved)), (missing.EntryAltered, missing.Sequence, missing.Kind));

        Run("UPDATE \"AuditTrailEntries\" SET \"UserDisplayName\" = 'Someone else' WHERE \"AggregateId\" = @item AND \"Payload\" LIKE '%\"Sequence\":2,%'", covered, "origin");
        await AssertAsync(covered, Verified, EvidenceEventCheck.EntryAltered, Verified);

        // None of it told of the other items.
        await AssertAsync(untouched, Verified, Verified, Verified);
    }

    /// <summary>With the keys of this installation lost, nothing is verified and nothing is called altered.</summary>
    [PostgresFact]
    public async Task What_a_lost_key_covers_could_not_be_checked()
    {
        var item = await ItemAsync("EV-2026-000001");
        _keys.LoseDataProtectionKeys();
        await AssertAsync(item, EvidenceEventCheck.NotChecked, EvidenceEventCheck.NotChecked, EvidenceEventCheck.NotChecked);
    }
}
