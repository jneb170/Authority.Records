using Infrastructure.IntegrationTests.Organization;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Queries.GetMyRecentWork;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Queries.GetNameByRecordNumber;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Home;

/// <summary>
/// The per-user store of recent changes (<see cref="UserRecordChange"/>, roadmap 2.2) as every save keeps it, over a
/// real <see cref="Shared.Infrastructure.Persistence.AppDbContext"/> on in-memory SQLite: one row per user, agency and
/// record, moved forward in place; nothing for a creation or a save with no signed-in user; and a user's rows in an agency
/// pruned to the newest <see cref="UserRecordChange.KeptPerUser"/>, leaving other users and agencies alone.
/// </summary>
public sealed class UserRecordChangeTests : OrganizationHarness
{
    [Fact]
    public async Task An_edit_is_noted_once_per_user_agency_and_record_and_moved_forward_in_place()
    {
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var name = await CreateNameAsync();
        // Creating it is not a change: the record names its creator for good.
        Assert.Empty(await RowsAsync(OfficerA));

        await EditNameAsync(name, "Jon");
        var first = Assert.Single(await RowsAsync(OfficerA));
        Assert.Equal((JurisdictionId, AgencyA, UserRecordChangeTypes.Name, name), (first.JurisdictionId, first.AgencyId, first.RecordType, first.RecordId));

        await EditNameAsync(name, "John");
        var second = Assert.Single(await RowsAsync(OfficerA));
        Assert.Equal(first.Id, second.Id);
        Assert.True(second.LastChangedAtUtc >= first.LastChangedAtUtc);

        // A colleague's change is theirs, and leaves the officer's row as it was.
        ActAs(OfficerA2, AgencyA, RoleNames.Officer);
        await EditNameAsync(name, "Johnny");
        Assert.Equal(name, Assert.Single(await RowsAsync(OfficerA2)).RecordId);
        Assert.Equal(second.LastChangedAtUtc, Assert.Single(await RowsAsync(OfficerA)).LastChangedAtUtc);
    }

    [Fact]
    public async Task A_change_to_another_agencys_record_is_not_noted_for_the_agency_the_user_works_in()
    {
        // A name merge relinks the person's records in every agency of the jurisdiction: agency B's report is never on
        // agency A's home page, so it takes none of the officer's room there.
        ActAs(OfficerB, AgencyB, RoleNames.Officer);
        var theirs = (await CreateIncidentAsync()).Id;
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var mine = (await CreateIncidentAsync()).Id;

        await using (var db = CreateDb())
        {
            foreach (var incident in await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == theirs || i.Id == mine).ToListAsync())
                db.Entry(incident).Property(i => i.Status).CurrentValue = RecordStatus.Open;
            await db.SaveChangesAsync();
        }

        var row = Assert.Single(await RowsAsync(OfficerA));
        Assert.Equal((mine, AgencyA, UserRecordChangeTypes.Incident), (row.RecordId, row.AgencyId, row.RecordType));
    }

    [Fact]
    public async Task A_change_made_in_one_agency_is_on_that_agencys_home_page_only()
    {
        // A user who works in two agencies changes a name of the jurisdiction's index while working in agency B.
        ActAs(OfficerB, AgencyB, RoleNames.Officer);
        var name = await CreateNameAsync();
        ActAs(OfficerA, AgencyB, RoleNames.Officer);
        await EditNameAsync(name, "Changed in B");

        Assert.Contains(name, (await Send(new GetMyRecentWorkQuery())).Recent.Select(i => i.RecordId));
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        Assert.DoesNotContain(name, (await Send(new GetMyRecentWorkQuery())).Recent.Select(i => i.RecordId));
    }

    [Fact]
    public async Task A_save_with_no_signed_in_user_notes_nothing()
    {
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var name = await CreateNameAsync();

        ActAs(Guid.Empty, AgencyA);
        await EditNameAsync(name, "Background");

        await using var db = CreateDb();
        Assert.False(await db.Set<UserRecordChange>().IgnoreQueryFilters().AnyAsync());
    }

    [Fact]
    public async Task A_save_that_adds_a_row_keeps_only_the_users_newest_rows_in_the_agency()
    {
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var name = await CreateNameAsync();

        // The officer is at the limit already in agency A; the officer in agency B and a colleague have rows of their own.
        var now = DateTime.UtcNow;
        var seeded = Enumerable.Range(1, UserRecordChange.KeptPerUser)
            .Select(i => new UserRecordChange(JurisdictionId, AgencyA, OfficerA, UserRecordChangeTypes.Incident, Guid.NewGuid(), now.AddMinutes(-i)))
            .ToList();
        var others = Enumerable.Range(1, 3)
            .Select(i => new UserRecordChange(JurisdictionId, AgencyB, OfficerA, UserRecordChangeTypes.Arrest, Guid.NewGuid(), now.AddDays(-30 - i)))
            .Concat(Enumerable.Range(1, 3)
                .Select(i => new UserRecordChange(JurisdictionId, AgencyA, OfficerA2, UserRecordChangeTypes.Arrest, Guid.NewGuid(), now.AddDays(-30 - i))))
            .ToList();
        await using (var db = CreateDb())
        {
            db.Set<UserRecordChange>().AddRange(seeded.Concat(others));
            await db.SaveChangesAsync();
        }

        await EditNameAsync(name, "Jon");

        var mine = (await RowsAsync(OfficerA)).Where(r => r.AgencyId == AgencyA).ToList();
        Assert.Equal(UserRecordChange.KeptPerUser, mine.Count);
        Assert.Contains(mine, r => r.RecordId == name);
        // Only the oldest went.
        Assert.Equal(seeded.SkipLast(1).Select(r => r.Id).Append(mine.Single(r => r.RecordId == name).Id).Order(),
            mine.Select(r => r.Id).Order());
        await using (var db = CreateDb())
        {
            var kept = await db.Set<UserRecordChange>().IgnoreQueryFilters()
                .Where(r => !(r.UserId == OfficerA && r.AgencyId == AgencyA)).Select(r => r.Id).ToListAsync();
            Assert.Equal(others.Select(r => r.Id).Order(), kept.Order());
        }

        // A change to a record already noted moves its row and removes nothing.
        await EditNameAsync(name, "John");
        Assert.Equal(mine.Select(r => r.Id).Order(), (await RowsAsync(OfficerA)).Where(r => r.AgencyId == AgencyA).Select(r => r.Id).Order());
    }

    private async Task<Guid> CreateNameAsync()
    {
        var record = (await Send(new CreateNameCommand(
            "Person", "Smith", "John", null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, null, false, null))).RecordNumber;
        return (await Send(new GetNameByRecordNumberQuery(record)))!.Id;
    }

    /// <summary>Saves a change to the name as the current actor, through the context every command saves with.</summary>
    private async Task EditNameAsync(Guid nameId, string firstName)
    {
        await using var db = CreateDb();
        var name = await db.Names.IgnoreQueryFilters().SingleAsync(n => n.Id == nameId);
        db.Entry(name).Property(n => n.FirstName).CurrentValue = firstName;
        await db.SaveChangesAsync();
    }

    private async Task<List<UserRecordChange>> RowsAsync(Guid userId)
    {
        await using var db = CreateDb();
        return await db.Set<UserRecordChange>().IgnoreQueryFilters().AsNoTracking().Where(r => r.UserId == userId).ToListAsync();
    }
}
