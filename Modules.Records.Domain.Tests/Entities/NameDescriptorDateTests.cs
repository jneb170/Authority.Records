using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Xunit;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>What a name dates itself is dated by the agency's day, not the UTC one.</summary>
public sealed class NameDescriptorDateTests
{
    // 9:30 PM on 10 March 2026 in Central time: already 11 March in UTC.
    private static readonly AgencyCalendar Evening = new(
        new DateTime(2026, 3, 11, 2, 30, 0, DateTimeKind.Utc), AgencyTimeZone.FromConfigValue("America/Chicago"));

    private static readonly DateTime AgencyDay = new(2026, 3, 10);

    private static readonly IModificationContext Context = new Ctx(Guid.NewGuid());

    private static readonly Guid Jurisdiction = Guid.NewGuid();

    // No CreatedAt, as before a save: the earlier description is dated by the calendar's own now.
    private static Name Person(string first, int? weight) =>
        new(Jurisdiction, Guid.NewGuid(), NameTypes.Person, "Rivera", first, null,
            null, null, null, null, null, null, weight, null, null, null, null, null, null, null, false, null);

    [Fact]
    public void AChangedDescription_AndTheOneBeforeIt_TakeTheAgencysDay()
    {
        var name = Person("Ana", 140);

        name.UpdateDetails(NameTypes.Person, "Rivera", "Ana", null, null, null, null, null, null,
            null, 150, null, null, null, null, null, null, null, false, null, Evening, Context);

        Assert.Equal(2, name.DescriptorHistory.Count);
        Assert.All(name.DescriptorHistory, e => Assert.Equal(AgencyDay, e.EffectiveDate));
        Assert.Equal(150, name.DescriptorTimeline.AsOf(AgencyDay)!.Descriptors.WeightLbs);
    }

    [Fact]
    public void ADescriptionTakenByAMerge_AndOneGivenBack_TakeTheAgencysDay()
    {
        var survivor = Person("Ana", 140);
        var retired = Person("Anna", 150);

        var merge = survivor.Merge(retired, [NameMergeFields.WeightLbs], "Same person", null, null,
            Evening, Context, TimeSpan.Zero);
        survivor.Unmerge(retired, merge, "Two people", Evening, Context, TimeSpan.Zero);

        Assert.Equal(140, survivor.WeightLbs);
        Assert.All(survivor.DescriptorHistory, e => Assert.Equal(AgencyDay, e.EffectiveDate));
    }

    private sealed record Ctx(Guid UserId) : IModificationContext
    {
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
