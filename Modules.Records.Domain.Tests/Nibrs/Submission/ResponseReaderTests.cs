using System.Text;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Eds = Modules.Records.Domain.Common.Nibrs.Submission.NibrsResponseLayouts.ErrorDataSet;
using Wds = Modules.Records.Domain.Common.Nibrs.Submission.NibrsResponseLayouts.WarningDataSet;

namespace Modules.Records.Domain.Tests.Nibrs.Submission;

/// <summary>
/// The response reader (roadmap 1.15 PR 5c, "Responses" 1; D13): the FBI's Error Data Set (146) and Warning Data Set (149) by
/// their positions, the kind by the longest line, short lines padded, the EDS ending record, and a file in neither format kept
/// as "other" that matches nothing. The WDS fixture pins the skill's <c>VERIFY</c>: Violation Number at 48 to 59 before Data
/// Value in Violation at 60 to 71.
/// </summary>
public sealed class ResponseReaderTests
{
    private const string Ori = "TX0000000";

    /// <summary>An EDS line: each value at its field's start, the record number right-justified in seven digits.</summary>
    private static string Error(string number, string incident, int? recordNumber = 12, string level = "4", string? dataElement = "025",
        string? value = "XX", string message = "MUST BE PRESENT", string year = "2026", string month = "05", string ori = Ori)
    {
        var line = new StringBuilder(new string(' ', Eds.Layout.Length));
        Put(line, Eds.Year, year);
        Put(line, Eds.Month, month);
        if (recordNumber is { } r)
            Put(line, Eds.SubmissionRecordNumber, r.ToString("0000000"));
        Put(line, Eds.ActionType, "I");
        Put(line, Eds.Ori, ori);
        Put(line, Eds.IncidentNumber, incident);
        Put(line, Eds.SegmentLevel, level);
        Put(line, Eds.OffenseCode, "120");
        Put(line, Eds.PersonSequenceNumber, "001");
        Put(line, Eds.DataElement, dataElement);
        Put(line, Eds.ErrorNumber, number);
        Put(line, Eds.ValueInError, value);
        Put(line, Eds.Message, message);
        return line.ToString();
    }

    private static string Ending(string year = "2026", string month = "05")
    {
        var line = new StringBuilder(new string(' ', Eds.Layout.Length));
        Put(line, Eds.Year, year);
        Put(line, Eds.Month, month);
        Put(line, Eds.Ori, NibrsResponseLayouts.EndingRecordOri);
        return line.ToString();
    }

    private static void Put(StringBuilder line, NibrsField field, string? value)
    {
        if (value is null)
            return;
        Assert.True(value.Length <= field.Length, $"{field.Name} holds {field.Length}.");
        for (var i = 0; i < value.Length; i++)
            line[field.Start - 1 + i] = value[i];
    }

    private static byte[] File(params string[] lines) => Encoding.ASCII.GetBytes(string.Join("\r\n", lines) + "\r\n");

    [Fact]
    public void The_layouts_are_the_skills_positions_and_lengths()
    {
        Assert.Equal(146, Eds.Layout.Length);
        Assert.Equal(
        [
            ("Year", 1, 4), ("Month", 5, 2), ("Submission Record Number", 7, 7), ("Segment Action Type", 14, 1), ("ORI", 15, 9),
            ("Incident Number", 24, 12), ("Segment Level", 36, 1), ("UCR Offense Code", 37, 3), ("Person Sequence Number", 40, 3),
            ("Type Property Loss/Etc.", 43, 1), ("Data Element Number", 44, 3), ("Error Number", 47, 3), ("Data Value in Error", 50, 12),
            ("Error Message", 62, 79), ("Unused", 141, 6),
        ], Eds.Layout.Fields.Select(f => (f.Name, f.Start, f.Length)));
        Assert.Equal(149, Wds.Layout.Length);
        Assert.Equal(
        [
            ("Report Year", 1, 4), ("Report Month", 5, 2), ("Submission Record Number", 7, 7), ("Segment Action Type", 14, 1),
            ("ORI", 15, 9), ("Incident Number", 24, 12), ("Publication Effect", 36, 1), ("UCR Offense Code", 37, 3),
            ("Segment Level", 40, 1), ("Person Sequence Number", 41, 3), ("Type Property Loss/Etc.", 44, 1),
            ("Data Element Number", 45, 3), ("Violation Number", 48, 12), ("Data Value in Violation", 60, 12),
            ("Violation Message", 72, 78),
        ], Wds.Layout.Fields.Select(f => (f.Name, f.Start, f.Length)));
        // Every position of each record is a field's: nothing is read from a gap.
        Assert.Equal(146, Eds.Layout.Fields.Sum(f => f.Length));
        Assert.Equal(149, Wds.Layout.Fields.Sum(f => f.Length));
    }

    [Fact]
    public void An_error_data_set_is_read_by_its_positions_and_ends_with_its_ending_record()
    {
        var read = NibrsResponseReader.Read(File(
            Error("404", "26-000100", recordNumber: 3, value: "XX"),
            Error("652", "AR-26-000050", recordNumber: 41, level: "7", dataElement: "052", value: null, message: "DISPOSITION MUST BE ENTERED"),
            Ending()));

        Assert.Equal((NibrsSubmissionResponseKind.ErrorDataSet, 3, true, null), (read.Kind, read.LineCount, read.HasEndingRecord, read.WhyOther));
        Assert.Equal(3, read.Records.Count);
        var first = read.Records[0];
        Assert.Equal(
            (1, NibrsSubmissionResultKind.Error, "2026", "05", 3, "I", Ori, "26-000100", "4", "120", "001", "025", "404", "XX", "MUST BE PRESENT"),
            (first.Line, first.Kind, first.Year, first.Month, first.SubmissionRecordNumber, first.ActionType, first.Ori, first.IncidentNumber,
             first.SegmentLevel, first.OffenseCode, first.PersonSequenceNumber, first.DataElement, first.Number, first.Value, first.Message));
        Assert.False(first.IsEndingRecord);
        Assert.Equal(("AR-26-000050", "7", "652", 41, (string?)null), (read.Records[1].IncidentNumber, read.Records[1].SegmentLevel,
            read.Records[1].Number, read.Records[1].SubmissionRecordNumber, read.Records[1].Value));
        Assert.True(read.Records[2].IsEndingRecord);
        Assert.Null(read.Records[2].Number);
    }

    [Fact]
    public void An_error_data_set_without_its_ending_record_has_none_and_an_ending_record_before_the_last_line_is_not_the_end()
    {
        var none = NibrsResponseReader.Read(File(Error("404", "26-000100")));
        Assert.Equal((NibrsSubmissionResponseKind.ErrorDataSet, false), (none.Kind, none.HasEndingRecord));

        var early = NibrsResponseReader.Read(File(Ending(), Error("404", "26-000100")));
        Assert.Equal((NibrsSubmissionResponseKind.ErrorDataSet, false), (early.Kind, early.HasEndingRecord));
        Assert.True(early.Records[0].IsEndingRecord);
    }

    [Fact]
    public void A_warning_data_set_is_read_with_the_violation_number_before_the_value_in_violation()
    {
        // The skill's VERIFY, pinned: positions 48 to 59 hold the Violation Number, 60 to 71 the Data Value in Violation.
        const string line =
            "2026" + "05" + "0000007" + "I" + Ori + "26-000100   " + "N" + "13A" + "4" + "001" + " " + "026"
            + "W-0123      " + "99          " + "AGE OF VICTIM IS UNUSUALLY HIGH";
        var padded = line.PadRight(149);
        Assert.Equal(149, padded.Length);

        var read = NibrsResponseReader.Read(File(padded));

        Assert.Equal((NibrsSubmissionResponseKind.WarningDataSet, false), (read.Kind, read.HasEndingRecord));
        var warning = Assert.Single(read.Records);
        Assert.Equal(
            (NibrsSubmissionResultKind.Warning, 7, "I", Ori, "26-000100", "N", "13A", "4", "001", "026", "W-0123", "99", "AGE OF VICTIM IS UNUSUALLY HIGH"),
            (warning.Kind, warning.SubmissionRecordNumber, warning.ActionType, warning.Ori, warning.IncidentNumber, warning.PublicationEffect,
             warning.OffenseCode, warning.SegmentLevel, warning.PersonSequenceNumber, warning.DataElement, warning.Number, warning.Value,
             warning.Message));
    }

    [Fact]
    public void A_missing_record_number_names_no_line_zeros_name_none_and_letters_are_unreadable()
    {
        var zeros = Error("075", "26-000100", recordNumber: null).ToCharArray();
        "0000000".CopyTo(0, zeros, Eds.SubmissionRecordNumber.Start - 1, 7);
        var letters = Error("075", "26-000100", recordNumber: null).ToCharArray();
        "00A0012".CopyTo(0, letters, Eds.SubmissionRecordNumber.Start - 1, 7);

        var read = NibrsResponseReader.Read(File(Error("075", "26-000100", recordNumber: null), new string(zeros), new string(letters)));

        Assert.Equal(NibrsSubmissionResponseKind.ErrorDataSet, read.Kind);
        Assert.Equal(
            [(null, null, false), ("0000000", null, false), ("00A0012", null, true)],
            read.Records.Select(r => (r.RecordNumberText, r.SubmissionRecordNumber, r.RecordNumberUnreadable)));
        Assert.All(read.Records, r => Assert.Equal("26-000100", r.IncidentNumber));
    }

    [Fact]
    public void Trimmed_lines_are_padded_to_the_record_and_blank_lines_are_no_record_whatever_the_line_ending()
    {
        var full = Error("404", "26-000100", recordNumber: 3);
        var trimmed = Error("401", "26-000200", recordNumber: 9, message: "SHORT").TrimEnd();
        var ending = Ending().TrimEnd();
        Assert.True(trimmed.Length < 146 && ending.Length < 146);

        // LF alone, a blank line between, a CR alone, no final line break.
        var bytes = Encoding.ASCII.GetBytes(full + "\n\n" + trimmed + "\r" + "   " + "\r\n" + ending);
        var read = NibrsResponseReader.Read(bytes);

        Assert.Equal((NibrsSubmissionResponseKind.ErrorDataSet, 5, true), (read.Kind, read.LineCount, read.HasEndingRecord));
        Assert.Equal([1, 3, 5], read.Records.Select(r => r.Line));
        Assert.Equal(("401", 9, "SHORT"), (read.Records[1].Number, read.Records[1].SubmissionRecordNumber, read.Records[1].Message));

        // A UTF-8 byte order mark at the start is not part of the first line.
        var marked = NibrsResponseReader.Read([0xEF, 0xBB, 0xBF, .. File(full)]);
        Assert.Equal((NibrsSubmissionResponseKind.ErrorDataSet, 3), (marked.Kind, marked.Records[0].SubmissionRecordNumber));
    }

    [Fact]
    public void A_file_in_neither_format_is_other_and_holds_no_record()
    {
        var error = Error("404", "26-000100");

        // A longest line of another length, trimmed throughout or too long.
        Assert.Equal(NibrsSubmissionResponseKind.Other, NibrsResponseReader.Read(File(error.TrimEnd())).Kind);
        Assert.Equal(NibrsSubmissionResponseKind.Other, NibrsResponseReader.Read(File(error + "X")).Kind);
        Assert.Equal(NibrsSubmissionResponseKind.Other, NibrsResponseReader.Read(File(new string('A', 147))).Kind);
        // Text that is not ASCII, a spreadsheet, nothing but blanks.
        Assert.Equal(NibrsSubmissionResponseKind.Other, NibrsResponseReader.Read(Encoding.UTF8.GetBytes(error.Replace("MUST", "MÜST") + "\r\n")).Kind);
        Assert.Equal(NibrsSubmissionResponseKind.Other, NibrsResponseReader.Read([0x50, 0x4B, 0x03, 0x04, 0x14, 0x00]).Kind);
        Assert.Equal(NibrsSubmissionResponseKind.Other, NibrsResponseReader.Read(File("   ", "")).Kind);
        // A WDS whose trimmed lines are 146 long at most is not read as errors: an EDS leaves 141 to 146 blank.
        var warning = new string(' ', 149).ToCharArray();
        "2026050000007I".CopyTo(0, warning, 0, 14);
        Ori.CopyTo(0, warning, 14, 9);
        "W-0123".CopyTo(0, warning, 47, 6);
        "VALUE OUT OF THE USUAL RANGE FOR THIS DATA ELEMENT AND OFFENSE CODE".CopyTo(0, warning, 71, 67);
        "ABCDEFGH".CopyTo(0, warning, 138, 8);
        var trimmedWarning = new string(warning).TrimEnd();
        Assert.Equal(146, trimmedWarning.Length);
        var misread = NibrsResponseReader.Read(File(trimmedWarning));
        Assert.Equal((NibrsSubmissionResponseKind.Other, 0), (misread.Kind, misread.Records.Count));
        // A record with no error number.
        var noNumber = error.ToCharArray();
        "   ".CopyTo(0, noNumber, Eds.ErrorNumber.Start - 1, 3);
        Assert.Equal(NibrsSubmissionResponseKind.Other, NibrsResponseReader.Read(File(new string(noNumber))).Kind);

        var other = NibrsResponseReader.Read(File(error.TrimEnd()));
        Assert.Equal((0, false, 1), (other.Records.Count, other.HasEndingRecord, other.LineCount));
        Assert.NotNull(other.WhyOther);
        // Why names no value from the file.
        Assert.DoesNotContain("26-000100", other.WhyOther);
    }

    [Fact]
    public void A_submitted_files_lines_give_their_header_and_number_by_the_writers_positions()
    {
        var lines = NibrsSubmittedLine.ReadFile(Encoding.ASCII.GetBytes(
            "00871I052026    TX000000026-000100   20260504 10N                              \r\n" +
            "00667A052026    TX0000000AR-26-000050" + new string(' ', 29) + "\r\n"));
        Assert.Equal(2, lines.Count);
        Assert.Equal(("1", "I", "05", "2026", Ori, "26-000100"), (lines[0].Level, lines[0].ActionType, lines[0].Month, lines[0].Year, lines[0].Ori, lines[0].Number));
        Assert.Equal(("7", "A", "AR-26-000050"), (lines[1].Level, lines[1].ActionType, lines[1].Number));
    }
}
