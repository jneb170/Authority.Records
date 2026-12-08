using Modules.Records.Domain.Common.Nibrs.Submission;
using static Modules.Records.Domain.Common.Nibrs.Submission.NibrsSegmentLayouts;
using static Modules.Records.Domain.Tests.Nibrs.Submission.SubmissionTestData;

namespace Modules.Records.Domain.Tests.Nibrs.Submission;

/// <summary>
/// One test per reading of the file the sources do not settle (roadmap 1.15, "Risks", 2; "Owner decisions", 4 and 5), each
/// named for the reading it pins, so DPS's answer changes one constant in <see cref="NibrsFileReadings"/> and the test
/// that names it.
/// </summary>
public sealed class NibrsFileReadingsTests
{
    [Fact]
    public void D2_the_header_month_is_the_reporting_month_not_the_month_the_file_is_written()
    {
        Assert.True(NibrsFileReadings.SubmissionMonthIsReportingMonth);

        // June 2026 prepared on 3 July 2026: every segment says 06 2026.
        var header = new NibrsSubmissionHeader(Ori, 2026, 6, new DateOnly(2026, 7, 3), reportsCargoTheft: true);
        var file = Texas.WriteFile(header, [NibrsFileEntry.First(TexasAssault()), NibrsFileEntry.First(GroupB())], zeroReport: false, fileNumber: 1);

        Assert.All(file.Lines, l => Assert.Equal("062026", l[6..12]));
        Assert.Equal((2026, 6), (header.SubmissionYear, header.SubmissionMonth));
        Assert.Equal(new DateOnly(2026, 6, 30), header.SubmissionMonthEnd);
    }

    [Fact]
    public void D4_a_change_is_a_delete_then_the_whole_report_in_the_same_file()
    {
        Assert.True(NibrsFileReadings.ReplacementInOneFile);

        var file = Fbi.WriteFile(FileHeader(),
            [NibrsFileEntry.Replacement(AcceptedIncident(), Assault()), NibrsFileEntry.Replacement(AcceptedGroupB(), GroupB())],
            zeroReport: false, fileNumber: 1);

        Assert.Equal(["1D", "1I", "2I", "4I", "5I", "5I", "6I", "7D", "7A"], Shape(file.Lines));
    }

    [Fact]
    public void D8_each_segment_is_written_in_its_long_form()
    {
        var lines = Texas.Lines(NibrsFileEntry.First(TexasAssault()))
            .Concat(Fbi.Lines(NibrsFileEntry.First(GroupB())))
            .Concat(Fbi.WriteZeroReport(FileHeader()).Lines);

        Assert.Equal(
            ["0088 1", "0071 2", "0141 4", "0046 5", "0046 5", "0110 6", "0318 8", "0127 9", "0127 9", "0066 7", "0043 0"],
            lines.Select(l => $"{l[..4]} {l[4]}"));
        Assert.All(lines, l => Assert.Equal(int.Parse(l[..4]), l.Length));

        // Level 1 is 0087 for an agency that does not report cargo theft: the agency's one form.
        var noCargoTheft = FileHeader(reportsCargoTheft: false);
        Assert.Equal("0087", Fbi.Lines(NibrsFileEntry.First(Assault(cargoTheft: null)), noCargoTheft)[0][..4]);
        Assert.Equal("0087", Fbi.Lines(NibrsFileEntry.Deletion(AcceptedIncident()), noCargoTheft)[0][..4]);
        Assert.Equal("0088", Fbi.Lines(NibrsFileEntry.Deletion(AcceptedIncident()))[0][..4]);
    }

    [Fact]
    public void D9_lines_end_with_CR_LF_and_the_file_is_named_ORI_YYYYMM_n()
    {
        Assert.Equal("\r\n", NibrsFileReadings.LineEnding);

        var file = Fbi.WriteFile(FileHeader(month: 3), [], zeroReport: true, fileNumber: 2);

        Assert.Equal("TX0000000-202603-2.txt", file.FileName);
        Assert.Equal(file.Lines[0] + "\r\n", file.Content);
        Assert.Throws<ArgumentOutOfRangeException>(() => NibrsFileReadings.FileName(Ori, 2026, 3, 0));
    }

    [Fact]
    public void D12_Texas_Segments_8_and_9_take_the_incident_s_action_and_a_Level_1_delete_removes_them()
    {
        Assert.True(NibrsFileReadings.Level1DeleteRemovesTexasSegments);

        // A replacement deletes the incident at Level 1, with no delete of its own for Segments 8 and 9, and writes them
        // again after the I, so the old ones are not left beside the new (T-810).
        var lines = Texas.Lines(NibrsFileEntry.Replacement(AcceptedIncident(), TexasAssault()));
        Assert.Equal(["1D", "1I", "2I", "4I", "5I", "5I", "6I", "8I", "9I", "9I"], Shape(lines));

        // A delete alone is the Level 1 D: Segments 8 and 9 go with it.
        Assert.Equal(["1D"], Shape(Texas.Lines(NibrsFileEntry.Deletion(AcceptedIncident()))));

        // A standalone Segment 9 has no Level 1 to delete, so its change is held for DPS's portal.
        Assert.NotEmpty(Texas.Refusals(NibrsFileEntry.Deletion(Accepted(StandaloneSegment9()))));
        Assert.Equal("I", TexasSegment9.Layout.Read(lines[^1])[Header.ActionType]);
    }
}
