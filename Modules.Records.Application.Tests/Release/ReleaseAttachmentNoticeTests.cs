using Modules.Records.Application.Release.Copies;

namespace Modules.Records.Application.Tests.Release;

/// <summary>
/// The release workbench's notice of the incident's files (roadmap 1.8, D28): a copy never carries one, so the preparer is told
/// how many there are of those they may see, or that they may not see them.
/// </summary>
public sealed class ReleaseAttachmentNoticeTests
{
    [Fact]
    public void No_files_needs_no_notice() => Assert.Null(CopyRules.AttachmentNotice(0));

    [Fact]
    public void The_notice_counts_the_files_in_the_singular_and_the_plural()
    {
        Assert.Equal("This incident has 1 attachment; it is not in the copy. A request that covers it is answered outside this copy.",
            CopyRules.AttachmentNotice(1));
        Assert.Equal("This incident has 12 attachments; they are not in the copy. A request that covers them is answered outside this copy.",
            CopyRules.AttachmentNotice(12));
    }

    [Fact]
    public void A_preparer_who_may_not_list_the_files_is_told_so_and_given_no_count()
    {
        var notice = CopyRules.AttachmentNotice(null);
        Assert.NotNull(notice);
        Assert.Contains("never in a release copy", notice);
        Assert.DoesNotMatch(@"\d", notice);
    }
}
