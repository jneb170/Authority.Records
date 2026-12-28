using Modules.Records.Application.Printing.Reports;

namespace Modules.Records.Application.Tests.Printing;

/// <summary>What the prints' attachments section says when there is nothing to list (roadmap 1.8, D25).</summary>
public sealed class AttachmentPrintSectionTests
{
    // With no rows the section reads neither the printer nor the pseudonyms.
    [Fact]
    public void A_record_with_no_files_says_so() =>
        Assert.Equal([new ReportNote(AttachmentPrintSection.NoFiles)], AttachmentPrintSection.Build([], null!, null!).Blocks);

    [Fact]
    public void A_case_whose_incident_was_not_read_says_only_the_case_has_none()
    {
        var blocks = AttachmentPrintSection.Build([], null!, null!, caseFilesOnly: true).Blocks;

        Assert.Equal([new ReportNote(AttachmentPrintSection.CaseFilesOnly), new ReportNote(AttachmentPrintSection.NoCaseFiles)], blocks);
        Assert.DoesNotContain(new ReportNote(AttachmentPrintSection.NoFiles), blocks);
    }
}
