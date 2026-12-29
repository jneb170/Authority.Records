using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>The rows behind the home page's notifications (roadmap 4.4).</summary>
public sealed class WorkNoticeTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 18, 0, 0, DateTimeKind.Utc);

    private static WorkNotice Notice(string kind, string recordType) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), kind, recordType, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Now);

    [Fact]
    public void A_notice_is_of_a_known_kind_about_a_record_it_can_lead_to()
    {
        Assert.All(WorkNoticeRecordTypes.All.Where(type => type != WorkNoticeRecordTypes.InterfaceConnection),
            type => Assert.Equal(type, Notice(WorkNoticeKinds.Returned, type).RecordType));
        Assert.Throws<ArgumentException>(() => Notice(WorkNoticeKinds.Returned, PinnedRecordTypes.Name));
        Assert.Throws<ArgumentException>(() => Notice("Deleted", PinnedRecordTypes.Incident));
    }

    [Fact]
    public void A_connection_is_named_only_by_the_notice_that_its_acceptance_stopped()
    {
        // The interface engine may write this notice and no other (InterfaceEngineSaveGuard): the pair cannot be mixed.
        Assert.Equal(WorkNoticeTopics.AcceptanceStop, Notice(WorkNoticeKinds.AcceptanceStopped, WorkNoticeRecordTypes.InterfaceConnection).Topic);
        Assert.Throws<ArgumentException>(() => Notice(WorkNoticeKinds.Returned, WorkNoticeRecordTypes.InterfaceConnection));
        Assert.Throws<ArgumentException>(() => Notice(WorkNoticeKinds.AcceptanceStopped, PinnedRecordTypes.Incident));
    }

    [Fact]
    public void Kinds_that_answer_each_other_share_a_topic_so_the_later_takes_the_place_of_the_earlier()
    {
        Assert.Equal(Notice(WorkNoticeKinds.Returned, PinnedRecordTypes.Incident).Topic, WorkNoticeKinds.TopicOf(WorkNoticeKinds.Approved));
        Assert.Equal(WorkNoticeKinds.TopicOf(WorkNoticeKinds.ReopenApproved), WorkNoticeKinds.TopicOf(WorkNoticeKinds.ReopenDeclined));
        // What a reviewer is told is not what the writer is told.
        Assert.NotEqual(WorkNoticeKinds.TopicOf(WorkNoticeKinds.Returned), WorkNoticeKinds.TopicOf(WorkNoticeKinds.BackForReview));
    }
}
