using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// A name record that only a closed record hid stays hidden once an order destroys that record (roadmap 1.20 PR 7b-4, item 7): otherwise carrying the order out
/// would show everybody whom it was about.
/// </summary>
public sealed class CourtOrderNameStaysClosedTests : CourtOrderEndingHarness
{
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);

    /// <summary>Whether the name index gives the signed-in reader the name record, opened by its id and searched for by its surname.</summary>
    private async Task<bool> FindsAsync(Guid nameId, string last)
    {
        var byId = await Send(new GetNameByIdQuery(nameId)) is not null;
        Assert.Equal(byId, (await Send(new SearchNamesQuery(NameContains: last))).Any(n => n.Id == nameId));
        return byId;
    }

    private async Task<(bool Clerk, bool Custodian)> FindAsync(Guid nameId, string last)
    {
        AsClerk();
        var clerk = await FindsAsync(nameId, last);
        AsCustodian();
        return (clerk, await FindsAsync(nameId, last));
    }

    private async Task NewArrestAsync(Guid nameId, string number) =>
        await Send(new CreateArrestCommand(nameId, DateTime.UtcNow.Date.AddDays(-2).AddHours(10), [], number));

    [Fact]
    public async Task The_name_of_a_record_kept_closed_is_a_custodians_before_and_after_a_later_order_destroys_the_record()
    {
        var (removed, kept) = await TwoArrestsAsync();
        Assert.Equal((true, true), await FindAsync(kept.NameId, "Harrowgate"));
        var order = await ConfirmedRetainingAsync(removed, kept);
        await CarryOutAsync(order.OrderId);
        Assert.Equal((false, true), await FindAsync(kept.NameId, "Harrowgate"));
        BackUp();

        await DestroyedAsync(kept.ArrestId);

        Assert.Equal((false, true), await FindAsync(kept.NameId, "Harrowgate"));
        Assert.Equal(Sealed, await MarksOfAsync(kept.NameId));
        // The custodian of one agency is not another's.
        ActAs(Guid.NewGuid(), AgencyB);
        Assert.False(await FindsAsync(kept.NameId, "Harrowgate"));
        AsCustodian();
        // The first order's own arrest was open to everybody, and so is whom it was of.
        Assert.Equal((true, true), await FindAsync(removed.NameId, "Quillfeather"));
        Assert.Equal(None, await MarksOfAsync(removed.NameId));

        // A backup from between the two orders: the removal is repeated, and the name stays closed again.
        await RestoreAsync();
        Assert.Equal(None, await MarksOfAsync(kept.NameId));
        await CheckAsync();
        Assert.Equal((false, true), await FindAsync(kept.NameId, "Harrowgate"));

        // A new record of the person that is open to everybody says who they are.
        await NewArrestAsync(kept.NameId, "AR-26-NEW");
        Assert.Equal((true, true), await FindAsync(kept.NameId, "Harrowgate"));
    }

    [Fact]
    public async Task The_name_stays_closed_when_the_backup_is_from_before_the_record_was_sealed()
    {
        var (removed, kept) = await TwoArrestsAsync();
        BackUp();
        var order = await ConfirmedRetainingAsync(removed, kept);
        await CarryOutAsync(order.OrderId);
        await DestroyedAsync(kept.ArrestId);

        await RestoreAsync();
        await CheckAsync();

        await using (var db = CreateDb())
            Assert.False(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == kept.ArrestId || a.Id == removed.ArrestId));
        Assert.Equal((false, true), await FindAsync(kept.NameId, "Harrowgate"));
        Assert.Equal((true, true), await FindAsync(removed.NameId, "Quillfeather"));
    }

    /// <summary>A merge made of the records can be undone: then the name the destroyed record was written with is the one that stays closed.</summary>
    [Fact]
    public async Task Undoing_a_merge_leaves_closed_the_name_that_the_destroyed_record_was_written_with()
    {
        var order = await RetainedAsync();
        // The survivor is on nothing but the record the merge brings: it is closed only by that.
        var survivor = await CreateNameAsync("Harrowgate", "Lionel", new DateTime(1988, 7, 3));
        await MergeAsync(survivor, order.Kept.NameId);
        Assert.Equal((false, true), await FindAsync(survivor, "Harrowgate"));

        await DestroyedAsync(order.Kept.ArrestId);

        Assert.Equal((false, true), await FindAsync(survivor, "Harrowgate"));
        Assert.Equal((None, Sealed), (await MarksOfAsync(survivor), await MarksOfAsync(order.Kept.NameId)));
        Guid mergeId;
        await using (var db = CreateDb())
            mergeId = await db.NameMerges.Where(m => m.RetiredNameId == order.Kept.NameId).Select(m => m.Id).SingleAsync();
        await Send(new UnmergeNameCommand(mergeId, "Two people."));
        AsClerk();
        Assert.Equal((false, true), (await Send(new GetNameByIdQuery(order.Kept.NameId)) is not null, await Send(new GetNameByIdQuery(survivor)) is not null));
        AsCustodian();
        Assert.NotNull(await Send(new GetNameByIdQuery(order.Kept.NameId)));
    }

    [Fact]
    public async Task A_juveniles_name_stays_closed_once_an_ordinary_order_destroys_their_only_arrest()
    {
        AsCustodian();
        var child = await ArrestAsync("AR-26-JV1", "Fennimore", "Tobias", DateTime.UtcNow.Date.AddYears(-14).AddDays(-10));
        var adult = await ArrestAsync("AR-26-AD1", "Harrowgate", "Linus");
        await WithoutTextAsync(child.IncidentId);
        await WithoutTextAsync(adult.IncidentId);
        async Task<(bool Child, bool Adult)> OfficerFindsAsync()
        {
            ActAs(UserB, AgencyA);
            ActWith(Officer);
            var found = (await FindsAsync(child.NameId, "Fennimore"), await FindsAsync(adult.NameId, "Harrowgate"));
            AsCustodian();
            return found;
        }
        Assert.Equal((false, true), await OfficerFindsAsync());

        await DestroyedAsync(child.ArrestId, adult.ArrestId);

        Assert.Equal((false, true), await OfficerFindsAsync());
        Assert.Equal((RecordRestrictions.Juvenile, None), (await MarksOfAsync(child.NameId), await MarksOfAsync(adult.NameId)));
        Assert.True(await FindsAsync(child.NameId, "Fennimore"));
    }

    [Fact]
    public async Task Nothing_is_left_of_a_name_record_that_is_on_the_order_too()
    {
        var order = await RetainedAsync();
        var second = await ConfirmedAsync((CourtOrders.ArrestRecord, order.Kept.ArrestId), (CourtOrders.NameRecord, order.Kept.NameId));

        await CarryOutAsync(second);

        await using var db = CreateDb();
        Assert.False(await db.Names.IgnoreQueryFilters().AnyAsync(n => n.Id == order.Kept.NameId));
        Assert.Equal(None, await MarksOfAsync(order.Kept.NameId));
        Assert.False(await db.JuvenileOnlyNameRecords.AnyAsync(j => j.NameId == order.Kept.NameId));
    }
}
