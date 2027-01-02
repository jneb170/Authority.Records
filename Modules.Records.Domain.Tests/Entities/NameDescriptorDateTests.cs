using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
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

    // 8:00 AM on 11 March in Guam: still 10 March in UTC.
    private static readonly AgencyCalendar MorningAheadOfUtc = new(
        new DateTime(2026, 3, 10, 22, 0, 0, DateTimeKind.Utc), AgencyTimeZone.FromConfigValue("Pacific/Guam"));

    [Fact]
    public void AnAgencyAheadOfUtc_RecordsADescription_OnItsOwnDay()
    {
        var name = Person("Ana", 140);

        var given = Assert.Single(name.RecordDescriptors(
            new DateTime(2026, 3, 11), new NameDescriptors(null, 160, null, null, null), null, NothingBefore, MorningAheadOfUtc, Context));

        Assert.Equal((new DateOnly(2026, 3, 11), true), (given.Day, given.IsShown));
        Assert.Equal(160, name.WeightLbs);
    }

    private static readonly NameDescriptorPast NothingBefore =
        new(DateOnly.FromDateTime(AgencyDay), new Dictionary<string, IReadOnlyList<NameDescriptorPast.Said>>());

    [Fact]
    public void ADescription_CannotTakeEffectOnTheAgencysTomorrow_ThoughItIsTodayInUtc()
    {
        var ex = Assert.Throws<DomainException>(() => Person("Ana", 140).RecordDescriptors(
            AgencyDay.AddDays(1), new NameDescriptors(null, 150, null, null, null), null, NothingBefore, Evening, Context));

        Assert.Equal("name.descriptors.future", ex.Code);
    }

    private sealed record Ctx(Guid UserId) : IModificationContext
    {
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
