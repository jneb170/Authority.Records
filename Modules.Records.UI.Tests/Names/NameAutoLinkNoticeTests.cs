using Modules.Records.UI.Services;

namespace Modules.Records.UI.Tests.Names;

/// <summary>The automatic-link notice shows once, on the record it was left for.</summary>
public sealed class NameAutoLinkNoticeTests
{
    [Fact]
    public void Is_read_once_and_only_by_its_record()
    {
        var notice = new NameAutoLinkNotice();
        notice.Set(1042, ["Height", "Primary phone"]);

        Assert.False(notice.TryTake(1043, out _));
        Assert.True(notice.TryTake(1042, out var proposed));
        Assert.Equal(["Height", "Primary phone"], proposed);

        // A refresh or a return visit finds nothing.
        Assert.False(notice.TryTake(1042, out _));
    }

    [Fact]
    public void A_link_with_nothing_lost_still_shows()
    {
        var notice = new NameAutoLinkNotice();
        notice.Set(7, null);

        Assert.True(notice.TryTake(7, out var proposed));
        Assert.Empty(proposed);
    }
}
