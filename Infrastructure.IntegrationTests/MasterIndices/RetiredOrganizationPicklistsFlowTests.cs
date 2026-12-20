using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Picklists;
using Modules.Records.Application.Picklists.Commands.ActivatePicklistItem;
using Modules.Records.Application.Picklists.Commands.CreatePicklistItem;
using Modules.Records.Application.Picklists.Commands.DeactivatePicklistItem;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.Picklists.Commands.SetPicklistSetting;
using Modules.Records.Application.Picklists.Commands.UpdatePicklistItem;
using Modules.Records.Application.Picklists.Queries.GetPicklistItems;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The retired <c>OrganizationType</c> and <c>OrganizationInvolvementRole</c> lists (roadmap 1.13, D4, A2) through the real
/// pipeline: the Picklists page's commands that would add, change, seed or switch on an item are refused with
/// <c>picklist.retired</c>, so nothing the start-up step switches off comes back through the application; switching an item
/// off is still allowed; and listing the list seeds nothing. <c>AgencyConfigurationTransferFlowTests</c> has the export.
/// </summary>
public sealed class RetiredOrganizationPicklistsFlowTests : MasterIndexHarness
{
    public static TheoryData<string> RetiredLists() => [.. PicklistTypes.Retired.SwitchedOff];

    [Theory]
    [MemberData(nameof(RetiredLists))]
    public async Task Nothing_can_add_change_seed_or_switch_on_an_item_of_a_retired_list(string type)
    {
        var on = await AddAsync(type, "Gang", active: true);
        var off = await AddAsync(type, "Other", active: false);

        await RefusedAsync(Send(new CreatePicklistItemCommand(type, "Club", "Club", 9)));
        await RefusedAsync(Send(new UpdatePicklistItemCommand(on, "Street crew", 1)));
        await RefusedAsync(Send(new ActivatePicklistItemCommand(off)));
        await RefusedAsync(Send(new SeedDefaultPicklistItemsCommand(type)));
        await RefusedAsync(Send(new SetPicklistSettingCommand(type, true)));

        // Switching off is allowed: it is what the start-up step does.
        await Send(new DeactivatePicklistItemCommand(on));

        await using var db = CreateDb();
        var items = await db.PicklistItems.AsNoTracking().Where(i => i.PicklistType == type).OrderBy(i => i.Value).ToListAsync();
        Assert.Equal([("Gang", "Gang", false), ("Other", "Other", false)], items.Select(i => (i.Value, i.Label, i.IsActive)));
        Assert.False(await db.PicklistSettings.AnyAsync(s => s.PicklistType == type));
    }

    [Theory]
    [MemberData(nameof(RetiredLists))]
    public async Task Listing_a_retired_list_seeds_nothing(string type)
    {
        Assert.Empty(await Send(new GetPicklistItemsQuery(type, ActiveOnly: false)));
        await using var db = CreateDb();
        Assert.False(await db.PicklistItems.AnyAsync(i => i.PicklistType == type));
    }

    [Fact]
    public async Task A_list_retired_before_stays_no_such_picklist()
    {
        var error = await Assert.ThrowsAsync<FluentValidation.ValidationException>(
            () => Send(new CreatePicklistItemCommand(PicklistTypes.Retired.InvestigativeUnit, "CID", "CID", 1)));
        Assert.Contains(error.Errors, e => e.ErrorMessage == "There is no such picklist.");
    }

    private static async Task RefusedAsync(Task send)
    {
        var error = await Assert.ThrowsAsync<DomainException>(() => send);
        Assert.Equal(PicklistItemRules.RetiredCode, error.Code);
    }

    /// <summary>An item as an older release seeded it, written past the commands (which refuse it now).</summary>
    private async Task<Guid> AddAsync(string type, string value, bool active)
    {
        await using var db = CreateDb();
        var item = new PicklistItem(JurisdictionId, AgencyA, type, value, value, sortOrder: 0, isSystemDefault: true);
        if (!active)
            item.Deactivate();
        db.PicklistItems.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    }
}
