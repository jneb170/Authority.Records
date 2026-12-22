using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;
using Npgsql;
using Shared.Infrastructure.Persistence;
using Shared.Infrastructure.Persistence.Migrations;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Requests to dispose of evidence (roadmap 1.11 PR 5a, D14 and D15) on a PostgreSQL built by the migrations: the triggers refuse deleting
/// or truncating a request, and changing its terms, sign-offs and decisions; an item asked for twice at once is on one open request; two
/// acts on one request at once do not both stand; and the queries of an item's facts and its case officer run there.
/// </summary>
public sealed partial class PostgresEvidenceHoldTests
{
    private static readonly EvidencePerson Custodian = new(Guid.NewGuid(), "Tech Cole", null);
    private static readonly EvidencePerson Approver = new(Guid.NewGuid(), "Lt. Price", null);
    private static readonly DateOnly Today = new(2026, 12, 20);
    private static readonly EvidenceDispositionTerms Shred = new("The case is over.", DestructionMethodCode: "Shredding");
    private static readonly EvidenceItemPeople Nobody = new(new HashSet<Guid>(), new HashSet<Guid>(), new HashSet<Guid>());
    private static readonly EvidenceDispositionVerdict Free = new([], new HashSet<EvidenceSignOffKind>());

    private async Task<EvidenceDispositionRequest> AskAsync(Guid itemId)
    {
        await using var db = Context();
        var request = EvidenceDispositionRequest.Open(Jurisdiction, Agency, EvidenceDispositionKind.Destroy, [itemId], Shred, Custodian, Now, Today);
        db.EvidenceDispositionRequests.Add(request);
        await db.SaveChangesAsync();
        return request;
    }

    private static Task<EvidenceDispositionRequest> ReadAsync(AppDbContext db, Guid id) => db.EvidenceDispositionRequests
        .Include(r => r.TermsVersions).Include(r => r.Items).Include(r => r.SignOffs).Include(r => r.Decisions).AsSplitQuery().SingleAsync(r => r.Id == id);

    private static void Decide(EvidenceDispositionRequest request, Guid itemId, bool approve) =>
        request.Decide(1, approve, new Dictionary<Guid, (EvidenceDispositionVerdict, EvidenceItemPeople)> { [itemId] = (Free, Nobody) }, "Not yet, he said.", Approver, Now);

    [PostgresFact]
    public async Task The_triggers_keep_a_disposition_request_with_everything_signed_and_decided_on_it()
    {
        var itemId = (await TakenInAsync()).Item;
        var asked = await AskAsync(itemId);
        Assert.Equal(90000, asked.RecordNumber);
        await using (var db = Context())
        {
            var request = await ReadAsync(db, asked.Id);
            request.SignOffAsCaseOfficer(1, new Dictionary<Guid, bool> { [itemId] = false }, Commander, Now);
            Decide(request, itemId, approve: false);
            await db.SaveChangesAsync();
        }

        foreach (var (sql, table) in new[]
                 {
                     ("DELETE FROM \"EvidenceDispositionRequests\"", "EvidenceDispositionRequests"),
                     ("TRUNCATE \"EvidenceDispositionRequests\" CASCADE", "Evidence"),
                     ("DELETE FROM \"EvidenceDispositionItems\"", "EvidenceDispositionItems"),
                     ("TRUNCATE \"EvidenceDispositionItems\"", "EvidenceDispositionItems"),
                     ("UPDATE \"EvidenceDispositionTerms\" SET \"Reason\" = 'Edited by hand'", "EvidenceDispositionTerms"),
                     ("DELETE FROM \"EvidenceDispositionTerms\"", "EvidenceDispositionTerms"),
                     ("UPDATE \"EvidenceSignOffs\" SET \"RecordedByName\" = 'Somebody else'", "EvidenceSignOffs"),
                     ("DELETE FROM \"EvidenceSignOffs\"", "EvidenceSignOffs"),
                     ("TRUNCATE \"EvidenceSignOffs\"", "EvidenceSignOffs"),
                     ("UPDATE \"EvidenceDispositionDecisions\" SET \"Approved\" = true", "EvidenceDispositionDecisions"),
                     ("DELETE FROM \"EvidenceDispositionDecisions\"", "EvidenceDispositionDecisions"),
                 })
        {
            await using var db = Context();
            var refusal = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(sql));
            Assert.Equal(EvidenceAppendOnlyTriggers.RefusedSqlState, refusal.SqlState);
            Assert.Contains(table, refusal.MessageText, StringComparison.Ordinal);
        }
        await using var read = Context();
        var kept = await ReadAsync(read, asked.Id);
        Assert.Equal((EvidenceDispositionStatus.Denied, EvidenceDispositionItemState.Denied, "Commander Osei", false),
            (kept.Status, kept.Items.Single().State, kept.SignOffs.Single().RecordedByName, kept.Decisions.Single().Approved));
    }

    [PostgresFact]
    public async Task An_item_asked_for_twice_at_once_is_on_one_open_request_and_can_be_asked_for_again_once_free()
    {
        var itemId = (await TakenInAsync()).Item;
        var first = await AskAsync(itemId);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => AskAsync(itemId));
        await using (var db = Context())
        {
            (await ReadAsync(db, first.Id)).Cancel("Asked too early.", Custodian, Now);
            await db.SaveChangesAsync();
        }
        Assert.NotEqual(first.Id, (await AskAsync(itemId)).Id);
        Assert.Equal(["Cancelled", "Open"], _database!.Query("SELECT \"State\" FROM \"EvidenceDispositionItems\" ORDER BY 1"));
    }

    [PostgresFact]
    public async Task Terms_changed_while_an_approval_is_saved_leave_one_of_the_two()
    {
        var itemId = (await TakenInAsync()).Item;
        var asked = await AskAsync(itemId);
        await using var approving = Context();
        Decide(await ReadAsync(approving, asked.Id), itemId, approve: true);
        await using (var changing = Context())
        {
            (await ReadAsync(changing, asked.Id)).ChangeTerms(1, Shred with { DestructionMethodCode = "Smelting" }, Custodian, Now, Today);
            await changing.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => approving.SaveChangesAsync());
        Assert.Empty(_database!.Query("SELECT \"Id\"::text FROM \"EvidenceDispositionDecisions\""));
    }

    [PostgresFact]
    public async Task Of_two_people_who_decide_one_item_at_once_the_second_is_told_to_read_again()
    {
        var itemId = (await TakenInAsync()).Item;
        var asked = await AskAsync(itemId);
        await using var second = Context();
        Decide(await ReadAsync(second, asked.Id), itemId, approve: true);
        await using (var first = Context())
        {
            Decide(await ReadAsync(first, asked.Id), itemId, approve: true);
            await first.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
        Assert.Single(_database!.Query("SELECT \"Id\"::text FROM \"EvidenceDispositionDecisions\""));
    }

    [PostgresFact]
    public async Task A_hold_that_starts_sets_the_items_sign_offs_aside_and_one_at_the_same_moment_conflicts()
    {
        var itemId = (await TakenInAsync()).Item;
        var asked = await AskAsync(itemId);
        var prosecutor = new EvidenceProsecutorSignOff("A. Reyes", "County Attorney", Today, "Letter 26-114");
        await using (var first = Context())
        {
            (await ReadAsync(first, asked.Id)).RecordProsecutorSignOff(1, [itemId], prosecutor, Approver, Now, DateOnly.FromDateTime);
            await first.SaveChangesAsync();
        }
        await using var signing = Context();
        (await ReadAsync(signing, asked.Id)).SignOffAsCaseOfficer(1, new Dictionary<Guid, bool> { [itemId] = false }, Commander, Now);
        await PlaceAsync(itemId);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => signing.SaveChangesAsync());

        await using var db = Context();
        var request = await ReadAsync(db, asked.Id);
        Assert.True(request.Items.Single() is { SetAsideAtUtc: not null, State: EvidenceDispositionItemState.Open });
        Assert.False(request.Stands(Assert.Single(request.SignOffs)));
        // Signed again on the same version of the terms: both are kept.
        var since = request.Items.Single().SetAsideAtUtc!.Value.AddHours(1);
        request.RecordProsecutorSignOff(1, [itemId], prosecutor with { SignedOn = DateOnly.FromDateTime(since) }, Approver, since, DateOnly.FromDateTime);
        await db.SaveChangesAsync();
        Assert.Equal(["2"], _database!.Query("SELECT COUNT(*)::text FROM \"EvidenceSignOffs\""));
    }

    [PostgresFact]
    public async Task An_items_facts_the_people_who_had_a_part_in_it_and_its_case_officer_are_read()
    {
        var (incident, itemId) = await TakenInAsync();
        var hold = await PlaceAsync(itemId);
        await using (var db = Context())
        {
            db.EvidenceHoldReleases.Add(Lift(hold, "The DA is done."));
            await db.Incidents.Where(i => i.Id == incident).ExecuteUpdateAsync(s => s.SetProperty(i => i.CreatedBy, Approver.UserId));
            await db.SaveChangesAsync();
        }
        var asked = await AskAsync(itemId);

        await using var reading = Context();
        var item = await reading.EvidenceItems.SingleAsync(i => i.Id == itemId);
        var settings = await Modules.Records.Application.Configurations.Settings.AgencySettings.ReadAsync(reading, Agency, CancellationToken.None);
        var checks = await EvidenceDispositionChecks.ReadAsync(reading, new Utc(), settings, Agency, [item], CancellationToken.None);
        Assert.Equal([EvidenceDispositionCodes.State, EvidenceDispositionCodes.OnHold, EvidenceDispositionCodes.NotEligible], // submitted, not accepted
            checks.Verdict(itemId, EvidenceDispositionKind.Destroy, Shred).Problems.Select(p => p.Code));
        Assert.Contains(Commander.UserId, checks.People[itemId].HandledBy);
        Assert.Equal([Commander.UserId], checks.People[itemId].ReleasedBy);
        Assert.Equal([Approver.UserId], (await EvidenceCaseOfficers.ForReportsAsync(reading, [(InvolvementOwnerTypes.Incident, incident)], CancellationToken.None))[incident]);
        Assert.Equal([itemId], (await EvidenceCaseOfficers.OpenRequestsOfAsync(reading, Agency, Approver.UserId, CancellationToken.None))[asked.Id]);
        Assert.Empty(await EvidenceCaseOfficers.OpenRequestsOfAsync(reading, Agency, Custodian.UserId, CancellationToken.None));
    }
}
