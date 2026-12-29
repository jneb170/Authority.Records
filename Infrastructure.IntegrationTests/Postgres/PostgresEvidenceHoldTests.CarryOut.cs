using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;
using Modules.Records.Domain.Factories;
using Npgsql;
using Shared.Infrastructure.Persistence;
using Shared.Infrastructure.Persistence.Migrations;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Dispositions carried out (roadmap 1.11 PR 5a, D14 to D16) on a PostgreSQL built by the migrations, by the handlers themselves: the outcome
/// and the act that carried it out are kept by the triggers; a hold placed, a report or a case reopened while one is being saved stops it, and
/// so a destruction's witness; and of two at once one is told to read again.
/// </summary>
public sealed partial class PostgresEvidenceHoldTests
{
    private static readonly EvidencePerson Prosecutors = new(Guid.NewGuid(), "Tech Diaz", null);
    private static readonly EvidencePerson Witness = new(Guid.NewGuid(), "Officer Wade", null);

    /// <summary>Runs once, just before the first save of the context it is on.</summary>
    private sealed class BeforeSaving(Func<Task> work) : SaveChangesInterceptor
    {
        private bool _ran;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!_ran)
            {
                _ran = true;
                await work();
            }
            return result;
        }
    }

    /// <summary>The agency's directory: the witness, an officer.</summary>
    private sealed class OneOfficer : IUserDirectory
    {
        public Task<IReadOnlyList<AgencyUserDto>> GetAgencyUsersAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AgencyUserDto>>([new AgencyUserDto(Witness.UserId, Witness.Name, null, true, [RoleNames.Officer])]);

        public Task<bool> BelongsToAgencyAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult(userId == Witness.UserId);
    }

    /// <summary>Every role as it is by default.</summary>
    private sealed class DefaultRoles : IAgencyRolePermissions
    {
        public IReadOnlySet<string> For(Guid agencyId, string role) => RolePermissions.For(role);
        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) => RoleNames.Agency.Any(r => isInRole(r) && For(agencyId, r).Contains(permission));
        public void Invalidate(Guid agencyId) { }
    }

    /// <summary>The context of an act by <paramref name="user"/>, with something that happens just before it saves.</summary>
    private AppDbContext ActingAs(EvidencePerson user, Func<Task>? beforeSaving = null)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_database!.ConnectionString);
        if (beforeSaving is not null)
            options.AddInterceptors(new BeforeSaving(beforeSaving));
        return new AppDbContext(options.Options, As(user), new TestDomainEventDispatcher(), custodyKeys: _keys.Ring);
    }

    private Acting As(EvidencePerson user) => new(Jurisdiction, Agency, user.UserId);

    private sealed class Acting(Guid jurisdictionId, Guid agencyId, Guid userId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => jurisdictionId;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => userId;
        public void SetJurisdictionId(Guid jurisdictionId) => throw new NotSupportedException();
    }

    private static TestUserNames Names => new(new[] { Commander, Custodian, Approver, Prosecutors, Witness }.ToDictionary(p => p.UserId, p => p.Name));

    /// <summary>An item in storage of an agency with no evidence rules of its state's, from a report closed long enough ago, on a request signed off and approved.</summary>
    private async Task<(Guid Incident, Guid Item, Guid Request)> ApprovedAsync()
    {
        var (incident, itemId) = await TakenInAsync();
        var closed = new DateTime(2025, 6, 1, 17, 0, 0, DateTimeKind.Utc);
        await using (var db = Context())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(Jurisdiction, Agency, ConfigurationKeys.AgencyState, "OK"));
            await db.SaveChangesAsync();
            await db.EvidenceItems.ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, EvidenceStatus.InStorage));
            await db.Incidents.ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, RecordStatus.Closed).SetProperty(i => i.ClosedAtUtc, closed));
        }
        var asked = await AskAsync(itemId);
        await using (var db = Context())
        {
            var request = await ReadAsync(db, asked.Id);
            request.SignOffAsCaseOfficer(1, new Dictionary<Guid, bool> { [itemId] = false }, Commander, Now);
            request.RecordProsecutorSignOff(1, [itemId], new EvidenceProsecutorSignOff("A. Reyes", "County Attorney", Today, "Letter 26-114"), Prosecutors, Now, DateOnly.FromDateTime);
            Decide(request, itemId, approve: true);
            await db.SaveChangesAsync();
        }
        return (incident, itemId, asked.Id);
    }

    private async Task<EvidenceDispositionActed> CarryOutAsync(Guid request, Guid itemId, Func<Task>? beforeSaving = null)
    {
        await using var db = ActingAs(Custodian, beforeSaving);
        // Nothing here is restricted, so what the witness may see is not asked.
        var handler = new CarryOutEvidenceDispositionHandler(db, As(Custodian), new TestCurrentUser(), Names, new OneOfficer(), new DefaultRoles(), null!, new Utc());
        return await handler.Handle(new CarryOutEvidenceDispositionCommand(request, 1, [itemId], Witness.UserId), CancellationToken.None);
    }

    private async Task ConfirmAsync(Guid itemId, Func<Task>? beforeSaving = null)
    {
        await using var db = ActingAs(Witness, beforeSaving);
        var waiting = await db.EvidenceItems.Where(i => i.Id == itemId).Select(i => i.PendingWitnessEventId!.Value).SingleAsync();
        await new ConfirmEvidenceActHandler(db, As(Witness), new TestCurrentUser(), Names, new Utc()).Handle(new ConfirmEvidenceActCommand(itemId, waiting), CancellationToken.None);
    }

    [PostgresFact]
    public async Task The_triggers_keep_what_was_carried_out_and_the_act_that_did()
    {
        var (_, itemId, asked) = await ApprovedAsync();
        await CarryOutAsync(asked, itemId);
        Assert.Empty(_database!.Query("SELECT \"Id\"::text FROM \"EvidenceDispositionOutcomes\""));
        await ConfirmAsync(itemId);
        Assert.Equal(["Disposed"], _database.Query("SELECT \"Status\" FROM \"EvidenceItems\""));
        Assert.Equal(["Completed"], _database.Query("SELECT \"Status\" FROM \"EvidenceDispositionRequests\""));
        foreach (var (sql, table) in new[]
                 {
                     ("UPDATE \"EvidenceDispositionOutcomes\" SET \"CarriedOutByName\" = 'Somebody else'", "EvidenceDispositionOutcomes"),
                     ("DELETE FROM \"EvidenceDispositionOutcomes\"", "EvidenceDispositionOutcomes"),
                     ("TRUNCATE \"EvidenceDispositionOutcomes\"", "EvidenceDispositionOutcomes"),
                     ("UPDATE \"EvidenceCustodyEvents\" SET \"DestructionMethodCode\" = 'Shredding' WHERE \"Kind\" = 'Destroyed'", "EvidenceCustodyEvents"),
                 })
        {
            await using var db = Context();
            var refusal = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(sql));
            Assert.Equal(EvidenceAppendOnlyTriggers.RefusedSqlState, refusal.SqlState);
            Assert.Contains(table, refusal.MessageText, StringComparison.Ordinal);
        }
        Assert.Equal(["Tech Cole Officer Wade"], _database.Query("SELECT \"CarriedOutByName\" || ' ' || \"WitnessName\" FROM \"EvidenceDispositionOutcomes\""));
    }

    [PostgresFact]
    public Task A_hold_placed_while_a_disposal_or_its_witnesss_confirmation_is_saved_stops_it() =>
        StopsItAsync((_, itemId) => PlaceAsync(itemId));

    [PostgresFact]
    public Task A_report_reopened_while_a_disposal_or_its_witnesss_confirmation_is_saved_stops_it() =>
        StopsItAsync(async (incident, _) =>
        {
            await using var db = Context();
            db.Entry(await db.Incidents.SingleAsync(i => i.Id == incident)).Property(i => i.Status).CurrentValue = RecordStatus.Open;
            await db.SaveChangesAsync();
        });

    [PostgresFact]
    public Task A_case_reopened_while_a_disposal_or_its_witnesss_confirmation_is_saved_stops_it() =>
        StopsItAsync(async (incident, _) =>
        {
            await using var db = Context();
            db.Entry(await db.Cases.SingleAsync(c => c.IncidentId == incident)).Property(c => c.Status).CurrentValue = CaseStatus.Active;
            await db.SaveChangesAsync();
        });

    /// <summary>What starts a hold lands between an act's reads and its save, which then fails; and again for the witness of one that did not meet it.</summary>
    private async Task StopsItAsync(Func<Guid, Guid, Task> start)
    {
        var (incident, itemId, asked) = await ApprovedAsync();
        var closed = new DateTime(2025, 6, 2, 17, 0, 0, DateTimeKind.Utc);
        await using (var db = Context())
        {
            db.Cases.Add(CaseFactory.Open(await db.Incidents.SingleAsync(i => i.Id == incident), Commander.UserId, Now));
            await db.SaveChangesAsync();
            // Long closed, and the item as it was approved.
            await db.Cases.ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, CaseStatus.Closed).SetProperty(c => c.ClosedAtUtc, closed));
            await db.EvidenceDispositionItems.ExecuteUpdateAsync(s => s.SetProperty(i => i.SetAsideAtUtc, (DateTime?)null));
        }
        var starts = false;
        // The act is refused as it saves, and what it wrote is not there.
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => CarryOutAsync(asked, itemId, async () => { starts = true; await start(incident, itemId); }));
        Assert.True(starts);
        Assert.Equal(["InStorage"], _database!.Query("SELECT \"Status\" || COALESCE(\"DisposedKind\", '') FROM \"EvidenceItems\""));

        // As if it had not begun: a destruction recorded, and the same while its witness confirms it.
        await using (var db = Context())
        {
            await db.Incidents.ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, RecordStatus.Closed));
            await db.Cases.ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, CaseStatus.Closed));
            await db.EvidenceDispositionItems.ExecuteUpdateAsync(s => s.SetProperty(i => i.SetAsideAtUtc, (DateTime?)null));
            foreach (var hold in await db.EvidenceHolds.ToListAsync())
                db.EvidenceHoldReleases.Add(Lift(hold, "Placed by mistake."));
            await db.SaveChangesAsync();
        }
        await CarryOutAsync(asked, itemId);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => ConfirmAsync(itemId, () => start(incident, itemId)));
        Assert.Equal(["InStorageDestroyed"], _database.Query("SELECT \"Status\" || COALESCE(\"DisposedKind\", '') FROM \"EvidenceItems\""));
        Assert.Empty(_database.Query("SELECT \"Id\"::text FROM \"EvidenceDispositionOutcomes\""));
    }

    [PostgresFact]
    public async Task Of_two_who_carry_an_item_out_at_once_the_second_is_told_to_read_again()
    {
        var (_, itemId, asked) = await ApprovedAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => CarryOutAsync(asked, itemId, () => CarryOutAsync(asked, itemId)));
        Assert.Equal(["1"], _database!.Query("SELECT COUNT(*)::text FROM \"EvidenceCustodyEvents\" WHERE \"Kind\" = 'Destroyed'"));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => ConfirmAsync(itemId, () => ConfirmAsync(itemId)));
        Assert.Equal(["1"], _database.Query("SELECT COUNT(*)::text FROM \"EvidenceDispositionOutcomes\""));
    }
}
