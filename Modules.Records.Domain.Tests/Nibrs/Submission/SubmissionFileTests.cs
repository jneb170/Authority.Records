using System.Text;
using Modules.Records.Domain.Common.Nibrs.Submission;
using static Modules.Records.Domain.Common.Nibrs.Submission.NibrsSegmentLayouts;
using static Modules.Records.Domain.Tests.Nibrs.Submission.SubmissionTestData;

namespace Modules.Records.Domain.Tests.Nibrs.Submission;

/// <summary>
/// The whole file (roadmap 1.15 PR 2): the order the FBI requires (D11; errors 050, 055 and 4.5), one ORI (059), each
/// entry's line range, CR LF and ASCII (D9), and the rules no single report can see (056 within the file, 088, 028 and 029).
/// </summary>
public sealed class SubmissionFileTests
{
    [Fact]
    public void Group_A_reports_come_first_in_incident_number_order_then_Group_B_then_the_zero_report()
    {
        // Given out of order: a Group B replacement, a first incident, a Group A delete, a Group A replacement, a first
        // Group B report. Everything is dated in May, so June's zero report may go with them.
        NibrsFileEntry[] entries =
        [
            NibrsFileEntry.Replacement(AcceptedGroupB("AR-26-000060"), GroupB("AR-26-000060", MayDate)),
            NibrsFileEntry.First(Assault("26-000300", MayDate)),
            NibrsFileEntry.Deletion(AcceptedIncident("26-000100")),
            NibrsFileEntry.Replacement(AcceptedIncident("26-000200"), Assault("26-000200", MayDate) with { Arrestees = [] }),
            NibrsFileEntry.First(GroupB("AR-26-000050", MayDate)),
        ];

        var file = Fbi.WriteFile(FileHeader(), entries, zeroReport: true, fileNumber: 1);

        Assert.Equal(
        [
            "1D",                                   // 26-000100 deleted
            "1D", "1I", "2I", "4I", "5I", "5I",     // 26-000200 replaced, with no arrestee
            "1I", "2I", "4I", "5I", "5I", "6I",     // 26-000300
            "7A",                                   // AR-26-000050
            "7D", "7A",                             // AR-26-000060 replaced
            "0A",
        ], Shape(file.Lines));
        Assert.Equal(["26-000100", "26-000200", "26-000200", "26-000300"],
            file.Lines.Where(l => l[4] == '1').Select(l => l[25..37].TrimEnd()));
        Assert.Equal(["AR-26-000050", "AR-26-000060", "AR-26-000060"], file.Lines.Where(l => l[4] == '7').Select(l => l[25..37].TrimEnd()));
    }

    [Fact]
    public void Each_item_knows_its_line_range_in_the_order_the_entries_were_given()
    {
        NibrsFileEntry[] entries =
        [
            NibrsFileEntry.First(GroupB("AR-26-000050", MayDate)),
            NibrsFileEntry.First(Assault("26-000300", MayDate)),
            NibrsFileEntry.First(Assault("26-0003000000000", MayDate)),   // refused: RMS-001
            NibrsFileEntry.Deletion(AcceptedIncident("26-000100")),
        ];

        var file = Fbi.WriteFile(FileHeader(), entries, zeroReport: true, fileNumber: 1);

        Assert.Equal(4, file.Items.Count);
        Assert.Same(entries[2], file.Items[2].Entry);
        Assert.Equal((8, 8), (file.Items[0].FirstLine, file.Items[0].LastLine));
        Assert.Equal((2, 7), (file.Items[1].FirstLine, file.Items[1].LastLine));
        Assert.Equal((1, 1), (file.Items[3].FirstLine, file.Items[3].LastLine));
        Assert.False(file.Items[2].IsWritten);
        Assert.Null(file.Items[2].FirstLine);
        Assert.Contains(file.Items[2].Result.Refusals, r => r.Rule == "RMS-001");
        Assert.Equal(9, file.ZeroReport!.FirstLine);
        Assert.Equal(9, file.Lines.Count);

        foreach (var item in file.Items.Where(i => i.IsWritten))
            Assert.Equal(item.Result.Lines, file.Lines.Skip(item.FirstLine!.Value - 1).Take(item.LineCount));
    }

    [Fact]
    public void Every_line_is_one_ORI_ASCII_and_ended_by_CR_LF()
    {
        var file = Texas.WriteFile(FileHeader(), [NibrsFileEntry.First(TexasAssault()), NibrsFileEntry.First(GroupB())], zeroReport: false, fileNumber: 2);

        Assert.All(file.Lines, l => Assert.Equal(Ori, l[16..25]));
        Assert.EndsWith("\r\n", file.Content, StringComparison.Ordinal);
        Assert.Equal(file.Lines, file.Content.Split("\r\n")[..^1]);
        Assert.DoesNotContain("\n", file.Content.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("\r", file.Content.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);

        var bytes = file.ToBytes();
        Assert.Equal(file.Content.Length, bytes.Length);
        Assert.All(bytes, b => Assert.True(b is (>= 0x20 and <= 0x7E) or 0x0D or 0x0A, $"Byte {b:X2} is not printable ASCII, CR or LF."));
        Assert.Equal(file.Content, Encoding.ASCII.GetString(bytes));
        Assert.All(file.Lines, l => Read(l));
    }

    [Fact]
    public void A_file_with_nothing_written_is_empty()
    {
        var file = Fbi.WriteFile(FileHeader(), [NibrsFileEntry.First(Assault(ori: null))], zeroReport: false, fileNumber: 1);

        Assert.Empty(file.Lines);
        Assert.Equal(string.Empty, file.Content);
        Assert.False(file.Items[0].IsWritten);
        Assert.Null(file.ZeroReport);
    }

    [Fact]
    public void Of_two_entries_naming_one_number_the_one_carrying_its_delete_is_written_whatever_the_order()
    {
        NibrsFileEntry[] entries =
        [
            NibrsFileEntry.First(Assault("26-000100", MayDate)),
            NibrsFileEntry.Deletion(AcceptedIncident("26-000100")),
            NibrsFileEntry.First(GroupB("AR-26-000050", MayDate)),
            NibrsFileEntry.Replacement(AcceptedGroupB("AR-26-000050"), GroupB("AR-26-000050", MayDate)),
        ];

        foreach (var given in new[] { entries, entries.Reverse().ToArray() })
        {
            var file = Fbi.WriteFile(FileHeader(), given, zeroReport: false, fileNumber: 1);
            var items = file.Items.ToDictionary(i => i.Entry!);

            Assert.Contains(items[entries[0]].Result.Refusals, r => r.Reason.Contains("same incident number", StringComparison.Ordinal));
            Assert.True(items[entries[1]].IsWritten);
            Assert.Contains(items[entries[2]].Result.Refusals, r => r.Reason.Contains("same arrest transaction number", StringComparison.Ordinal));
            Assert.True(items[entries[3]].IsWritten);
            Assert.Equal(["1D", "7D", "7A"], Shape(file.Lines));
        }
    }

    [Fact]
    public void Two_adds_or_two_deletes_of_one_number_write_the_first_in_file_order()
    {
        var adds = Fbi.WriteFile(FileHeader(),
            [NibrsFileEntry.First(Assault("26-000100", MayDate)), NibrsFileEntry.First(Assault("26-000100", MayDate))],
            zeroReport: false, fileNumber: 1);
        Assert.True(adds.Items[0].IsWritten);
        Assert.False(adds.Items[1].IsWritten);

        var deletes = Fbi.WriteFile(FileHeader(),
            [NibrsFileEntry.Deletion(AcceptedIncident("26-000100")), NibrsFileEntry.Replacement(AcceptedIncident("26-000100"), Assault("26-000100", MayDate))],
            zeroReport: false, fileNumber: 1);
        Assert.True(deletes.Items[0].IsWritten);
        Assert.False(deletes.Items[1].IsWritten);
    }

    [Fact]
    public void A_replacement_whose_number_changed_is_written_before_a_new_report_that_took_its_old_number()
    {
        // The incident was accepted as 26-000100 and is now numbered 26-000500, and another incident is now 26-000100.
        // The replacement deletes 26-000100 at the state, so the new 26-000100 waits for the next file, when the state no
        // longer holds the number (an I now would be refused as a duplicate, 056).
        NibrsFileEntry[] entries =
        [
            NibrsFileEntry.First(Assault("26-000100", MayDate)),
            NibrsFileEntry.Replacement(AcceptedIncident("26-000100"), Assault("26-000500", MayDate)),
        ];

        var file = Fbi.WriteFile(FileHeader(), entries, zeroReport: false, fileNumber: 1);

        Assert.False(file.Items[0].IsWritten);
        Assert.True(file.Items[1].IsWritten);
        Assert.Equal("1D", Shape(file.Lines)[0]);
        Assert.Equal("26-000100", file.Lines[0][25..37].TrimEnd());
        Assert.All(file.Lines.Skip(1), l => Assert.Equal("26-000500", l[25..37].TrimEnd()));
    }

    [Fact]
    public void A_Group_B_transaction_number_equal_to_an_incident_number_in_the_file_is_refused_088()
    {
        var file = Fbi.WriteFile(FileHeader(),
            [NibrsFileEntry.First(GroupB("26-000100", MayDate)), NibrsFileEntry.First(Assault("26-000100", MayDate))],
            zeroReport: false, fileNumber: 1);

        Assert.True(file.Items[1].IsWritten);
        Assert.Contains(file.Items[0].Result.Refusals, r => r.Rule == "088");
    }

    [Fact]
    public void The_zero_report_is_refused_beside_a_report_dated_in_its_month()
    {
        var incident = Fbi.WriteFile(FileHeader(), [NibrsFileEntry.First(Assault(date: JuneDate))], zeroReport: true, fileNumber: 1);
        Assert.Contains(incident.ZeroReport!.Result.Refusals, r => r.Rule == "028");
        Assert.Null(incident.ZeroReport.FirstLine);
        Assert.DoesNotContain(incident.Lines, l => l[4] == '0');

        var groupB = Fbi.WriteFile(FileHeader(), [NibrsFileEntry.First(GroupB(date: JuneDate))], zeroReport: true, fileNumber: 1);
        Assert.Contains(groupB.ZeroReport!.Result.Refusals, r => r.Rule == "029");

        // A report the writer refused is still due, so the month is not empty (D20): an arrestee arrested after the month.
        var refused = Fbi.WriteFile(FileHeader(),
            [NibrsFileEntry.First(Assault(date: JuneDate) with { Arrestees = [ArresteeSegment(date: new DateOnly(2026, 7, 2))] })],
            zeroReport: true, fileNumber: 1);
        Assert.False(refused.Items[0].IsWritten);
        Assert.Contains(refused.ZeroReport!.Result.Refusals, r => r.Rule == "028");
        Assert.Empty(refused.Lines);

        // A delete does not stand in the zero report's way.
        var delete = Fbi.WriteFile(FileHeader(), [NibrsFileEntry.Deletion(AcceptedIncident(date: JuneDate))], zeroReport: true, fileNumber: 1);
        Assert.True(delete.ZeroReport!.IsWritten);
        Assert.Equal(["1D", "0A"], Shape(delete.Lines));
    }

    [Theory]
    [InlineData(2026, 5, 31, true)]
    [InlineData(2026, 6, 1, false)]
    [InlineData(2026, 6, 30, false)]
    public void The_zero_report_s_month_runs_from_its_first_day_to_its_last(int year, int month, int day, bool zeroReportWritten)
    {
        var date = new DateOnly(year, month, day);

        var incident = Fbi.WriteFile(FileHeader(), [NibrsFileEntry.First(Assault(date: date))], zeroReport: true, fileNumber: 1);
        var replacement = Fbi.WriteFile(FileHeader(),
            [NibrsFileEntry.Replacement(AcceptedIncident(), Assault(date: date) with { Arrestees = [] })], zeroReport: true, fileNumber: 1);
        var groupB = Fbi.WriteFile(FileHeader(), [NibrsFileEntry.First(GroupB(date: date))], zeroReport: true, fileNumber: 1);

        Assert.Equal(zeroReportWritten, incident.ZeroReport!.IsWritten);
        Assert.Equal(zeroReportWritten, replacement.ZeroReport!.IsWritten);
        Assert.Equal(zeroReportWritten, groupB.ZeroReport!.IsWritten);
    }

    [Fact]
    public void A_zero_report_alone_is_one_line()
    {
        var file = Fbi.WriteFile(FileHeader(), [], zeroReport: true, fileNumber: 1);

        Assert.Equal(["0A"], Shape(file.Lines));
        Assert.Equal((1, 1), (file.ZeroReport!.FirstLine, file.ZeroReport.LastLine));
        Assert.Equal(ZeroReport.IncidentNumber, file.Lines[0][25..37]);
    }

    [Fact]
    public void A_Texas_file_keeps_each_incident_s_Segments_8_and_9_with_it_before_any_Group_B_report()
    {
        var file = Texas.WriteFile(FileHeader(),
        [
            NibrsFileEntry.First(GroupB("AR-26-000050", MayDate)),
            NibrsFileEntry.First(StandaloneSegment9("26-000400")),
            NibrsFileEntry.First(TexasAssault("26-000100", MayDate)),
        ], zeroReport: false, fileNumber: 1);

        Assert.Equal(["1I", "2I", "4I", "5I", "5I", "6I", "8I", "9I", "9I", "9I", "7A"], Shape(file.Lines));
        Assert.Equal("26-000400", file.Lines[9][25..37].TrimEnd());
    }
}
