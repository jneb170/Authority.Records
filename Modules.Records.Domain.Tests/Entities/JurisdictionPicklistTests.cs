using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>Roadmap 3.11 PR 12, D31: the list a region publishes to its agencies.</summary>
public sealed class JurisdictionPicklistTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid User = Guid.NewGuid();
    private readonly JurisdictionPicklist _list = new(Guid.NewGuid(), PicklistTypes.BookingFacility);

    private static RegionPicklistEntry Item(string value, string label, bool isActive = true) => new(value, label, isActive);

    [Fact]
    public void Each_publish_that_changes_something_is_an_edition_and_the_same_list_again_is_none()
    {
        Assert.True(_list.Publish([Item("County", "County jail"), Item("City", "City holding")], false, User, Now));
        Assert.False(_list.Publish([Item("County", "County jail"), Item("City", "City holding")], false, User, Now.AddDays(1)));
        Assert.Equal((1, Now), (_list.Edition, _list.PublishedAtUtc));

        Assert.True(_list.Publish([Item("City", "City holding"), Item("County", "County jail")], false, User, Now.AddDays(1))); // the order alone
        Assert.True(_list.Publish([Item("City", "City holding"), Item("County", "County jail")], true, User, Now.AddDays(2))); // the lock alone
        Assert.Equal((3, true), (_list.Edition, _list.Locked));
        Assert.Equal(["City", "County"], _list.Items.OrderBy(i => i.SortOrder).Select(i => i.Value));
    }

    [Fact]
    public void An_item_once_published_can_be_switched_off_but_not_left_out_and_keeps_its_code()
    {
        _list.Publish([Item("County", "County jail"), Item("City", "City holding")], false, User, Now);

        var leftOut = Assert.Throws<DomainException>(() => _list.Publish([Item("City", "City holding")], false, User, Now));
        Assert.Equal(JurisdictionPicklist.ItemLeftOutCode, leftOut.Code);
        Assert.True(_list.Publish([Item("COUNTY", "Central jail", isActive: false), Item("City", "City holding")], false, User, Now));
        Assert.Equal(("County", "Central jail", false), _list.Items.Where(i => i.SortOrder == 0).Select(i => (i.Value, i.Label, i.IsActive)).Single());
    }

    [Fact]
    public void Stopping_lifts_the_lock_keeps_the_items_and_the_list_can_be_published_again()
    {
        _list.Publish([Item("County", "County jail")], true, User, Now);
        _list.SoftDelete(User);
        _list.SoftDelete(User);
        Assert.Equal((true, false, 2), (_list.IsDeleted, _list.Locked, _list.Edition));

        Assert.True(_list.Publish([Item("County", "County jail")], false, User, Now));
        Assert.Equal((false, 3), (_list.IsDeleted, _list.Edition));
        Assert.Single(_list.Items);
    }

    /// <summary>The rules read these by their codes, and an agency set up later has only what the list names.</summary>
    [Fact]
    public void An_item_the_rules_need_is_neither_left_out_nor_written_otherwise_nor_switched_off()
    {
        var list = new JurisdictionPicklist(Guid.NewGuid(), PicklistTypes.FieldContactPersonRole);
        var roles = PicklistItem.AlwaysOnValues(PicklistTypes.FieldContactPersonRole);
        Assert.NotEmpty(roles);
        RegionPicklistEntry[] all = [.. roles.Select(r => Item(r, r))];

        Refused("picklist.locked", [all[0] with { IsActive = false }, .. all[1..]]);
        Refused(JurisdictionPicklist.RequiredItemCode, all[1..]);
        Refused(JurisdictionPicklist.RequiredItemCode, [all[0] with { Value = all[0].Value.ToLowerInvariant(), IsActive = false }, .. all[1..]]);
        Assert.True(list.Publish(all, true, User, Now));

        void Refused(string code, RegionPicklistEntry[] items) =>
            Assert.Equal(code, Assert.Throws<DomainException>(() => list.Publish(items, true, User, Now)).Code);
    }

    [Fact]
    public void Two_items_with_one_code_are_refused_whatever_their_letter_case() =>
        Assert.Throws<DomainException>(() => _list.Publish([Item("County", "A"), Item("county", "B")], false, User, Now));
}
