using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

public sealed class RecentRecordTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 18, 0, 0, DateTimeKind.Utc);

    private static RecentRecord Note(string type, RecentRecordAct act) => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), type, Guid.NewGuid(), act, Now);

    [Fact]
    public void A_record_opened_or_used_says_when_and_which()
    {
        var opened = Note(PinnedRecordTypes.Vehicle, RecentRecordAct.Opened);
        Assert.Equal((Now, null, Now), (opened.LastOpenedAtUtc, opened.LastUsedAtUtc, opened.LastAtUtc));
        var used = Note(PinnedRecordTypes.Vehicle, RecentRecordAct.Used);
        Assert.Equal((null, Now, Now), (used.LastOpenedAtUtc, used.LastUsedAtUtc, used.LastAtUtc));
    }

    [Fact]
    public void Only_a_type_with_a_page_of_its_own_is_kept()
    {
        Assert.All(PinnedRecordTypes.All, type => Assert.Equal(type, Note(type, RecentRecordAct.Opened).RecordType));
        Assert.Throws<ArgumentException>(() => Note("Mugshot", RecentRecordAct.Opened));
    }
}
