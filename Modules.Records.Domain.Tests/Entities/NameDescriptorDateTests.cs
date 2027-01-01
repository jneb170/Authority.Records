using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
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

        Weigh(name, 150, Evening);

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

    // 8:00 AM on 11 March in Guam: still 10 March in UTC.
    private static readonly AgencyCalendar MorningAheadOfUtc = new(
        new DateTime(2026, 3, 10, 22, 0, 0, DateTimeKind.Utc), AgencyTimeZone.FromConfigValue("Pacific/Guam"));

    [Fact]
    public void AnAgencyAheadOfUtc_ChangesAndRecordsADescription_OnItsOwnDay()
    {
        var name = Person("Ana", 140);

        Weigh(name, 150, MorningAheadOfUtc);
        name.RecordDescriptors(new DateTime(2026, 3, 11), new NameDescriptors(null, 160, null, null, null), null, MorningAheadOfUtc, Context);

        Assert.Equal(3, name.DescriptorHistory.Count);
        Assert.All(name.DescriptorHistory, e => Assert.Equal(new DateTime(2026, 3, 11), e.EffectiveDate));
        Assert.Equal(160, name.WeightLbs);
    }

    /// <summary>Two agencies share the name index: just after midnight in Guam it is still the day before in Central time.</summary>
    [Fact]
    public void AChange_IsNeverDatedBeforeTheDescriptionItReplaces()
    {
        var name = Person("Ana", 140);
        Weigh(name, 150, MorningAheadOfUtc);

        Weigh(name, 140, new AgencyCalendar(MorningAheadOfUtc.UtcNow.AddHours(1), Evening.Zone));

        var current = name.DescriptorTimeline.Current!;
        Assert.Equal((140, 140), (name.WeightLbs, current.Descriptors.WeightLbs));
        Assert.Equal(new DateTime(2026, 3, 11), current.EffectiveDate);
        Assert.Equal(3, name.DescriptorHistory.Count);
    }

    [Fact]
    public void ADescription_CannotTakeEffectOnTheAgencysTomorrow_ThoughItIsTodayInUtc()
    {
        var ex = Assert.Throws<DomainException>(() => Person("Ana", 140).RecordDescriptors(
            AgencyDay.AddDays(1), new NameDescriptors(null, 150, null, null, null), null, Evening, Context));

        Assert.Equal("name.descriptors.future", ex.Code);
    }

    private static void Weigh(Name name, int weight, AgencyCalendar calendar) =>
        name.UpdateDetails(NameTypes.Person, "Rivera", "Ana", null, null, null, null, null, null,
            null, weight, null, null, null, null, null, null, null, false, null, calendar, Context);

    private sealed record Ctx(Guid UserId) : IModificationContext
    {
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
