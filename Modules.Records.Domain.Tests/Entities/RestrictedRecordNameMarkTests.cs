using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>The one mark by which a name stays closed once the records that closed it are gone (roadmap 1.17, D20; 1.20 PR 7b-4): whose it is decides who finds the name by it.</summary>
public sealed class RestrictedRecordNameMarkTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 15, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Name = Guid.NewGuid(), Jurisdiction = Guid.NewGuid(), First = Guid.NewGuid(), Second = Guid.NewGuid();

    [Theory]
    [InlineData(RecordRestrictions.Juvenile, RecordRestrictions.Sealed, true)] // the first agency whose record a court had sealed
    [InlineData(RecordRestrictions.Sealed, RecordRestrictions.Sealed, false)]
    [InlineData(RecordRestrictions.Sealed, RecordRestrictions.Juvenile, false)]
    [InlineData(RecordRestrictions.Juvenile, RecordRestrictions.Sensitive, false)]
    public void KeepNameClosed_JoinsTheMarks_AndIsOfTheFirstAgencyWhoseRecordWasSealed(RecordRestrictions had, RecordRestrictions joins, bool goesToTheSecond)
    {
        var mark = RestrictedRecord.NameStillClosed(Name, Jurisdiction, First, had, Now);

        mark.KeepNameClosed(Second, joins, Now.AddDays(1));

        Assert.Equal((had | joins, goesToTheSecond ? Second : First), (mark.Flags, mark.AgencyId));
    }

    [Fact]
    public void KeepNameClosed_IsOfANameAlone() =>
        Assert.Throws<InvalidOperationException>(() => new RestrictedRecord(Guid.NewGuid(), Jurisdiction, First, RestrictableRecordTypes.Arrest, RecordRestrictions.Juvenile, Now)
            .KeepNameClosed(First, RecordRestrictions.Sealed, Now));
}
