using Modules.Records.Application.Common.Behaviors;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Tests.Nibrs;

/// <summary>
/// The NIBRS file and response downloads refuse a file that would name more records than one audit row holds, rather than
/// name some (roadmap 1.15 PR 5c; owner ruling on #661, question 2): the submission itself takes one place. So does the list of
/// a response's unmatched lines, at a list's cap (1.15 PR 6a).
/// </summary>
public sealed class NibrsSubmissionExportCapTests
{
    [Fact]
    public void A_download_names_every_record_or_is_refused()
    {
        const int max = AuditBehavior<object, object>.MaxSubjects;
        NibrsSubmissionSendingSupport.EnsureExportNamesFit(max - 1);
        Assert.Equal("nibrs.submission.too-many-records",
            Assert.Throws<DomainException>(() => NibrsSubmissionSendingSupport.EnsureExportNamesFit(max)).Code);
        Assert.Equal("nibrs.submission.too-many-records",
            Assert.Throws<DomainException>(() => NibrsSubmissionSendingSupport.EnsureExportNamesFit(4, max: 4)).Code);
    }

    [Fact]
    public void The_unmatched_lines_list_names_every_record_its_lines_may_be_about_or_is_refused()
    {
        const int max = AuditBehavior<object, object>.MaxListSubjects;
        GetNibrsSubmissionResultsHandler.EnsureListNamesFit(max - 1);
        Assert.Equal("nibrs.submission.too-many-records",
            Assert.Throws<DomainException>(() => GetNibrsSubmissionResultsHandler.EnsureListNamesFit(max)).Code);
        GetNibrsSubmissionResultsHandler.EnsureListNamesFit(3, max: 4);
        Assert.Equal("nibrs.submission.too-many-records",
            Assert.Throws<DomainException>(() => GetNibrsSubmissionResultsHandler.EnsureListNamesFit(4, max: 4)).Code);
    }
}
