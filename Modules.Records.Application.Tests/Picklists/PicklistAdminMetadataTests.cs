using Modules.Records.Domain.Common;
using Modules.Records.Application.Picklists;

namespace Modules.Records.Application.Tests.Picklists;

/// <summary>Every picklist type shows up in a named group with its own description on the admin page.</summary>
public sealed class PicklistAdminMetadataTests
{
    private const string FallbackDescription = "Additional configurable dropdown values used across records.";

    public static TheoryData<string> AllTypes()
    {
        var data = new TheoryData<string>();
        foreach (var type in PicklistTypes.All)
            data.Add(type);
        return data;
    }

    [Theory]
    [MemberData(nameof(AllTypes))]
    public void EveryType_HasAGroupAndADescription(string type)
    {
        Assert.NotEqual("other", PicklistAdminMetadata.GetGroupKey(type));
        Assert.NotEqual(FallbackDescription, PicklistAdminMetadata.GetDescription(type));
        Assert.False(string.IsNullOrWhiteSpace(PicklistAdminMetadata.GetDisplayName(type)));
    }

    [Fact]
    public void GroupOrders_AreDistinct()
    {
        var groups = PicklistTypes.All.Select(PicklistAdminMetadata.GetGroupKey).Distinct().ToList();

        Assert.Equal(groups.Count, groups.Select(PicklistAdminMetadata.GetGroupOrder).Distinct().Count());
        Assert.All(groups, g => Assert.NotEqual("Other Picklists", PicklistAdminMetadata.GetGroupName(g)));
    }
}
