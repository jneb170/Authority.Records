using System.Globalization;

namespace Modules.Records.Domain.Common.Nibrs.Submission;

/// <summary>
/// One record layout of a response file the state returns (roadmap 1.15, D13; "Responses" 1): its length and every field, at
/// 1-based positions, as the <c>nibrs-ucr-reporting</c> skill transcribes them in <c>references/record-layouts.md</c>. The
/// response reader reads positions from here only, as the writer reads <see cref="NibrsSegmentLayout"/>; a response record is
/// not a segment (it has no Segment Length or Level header), so it is a table of its own.
/// </summary>
public sealed class NibrsResponseLayout
{
    public NibrsResponseLayout(string name, int length, IEnumerable<NibrsField> fields)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(fields);
        var ordered = fields.OrderBy(f => f.Start).ToList();
        var previousEnd = 0;
        foreach (var field in ordered)
        {
            if (field.Length < 1 || field.Start < 1 || field.End > length)
                throw new ArgumentException($"{name}: {field.Name} ({field.Start}-{field.End}) is outside positions 1-{length}.", nameof(fields));
            if (field.Start <= previousEnd)
                throw new ArgumentException($"{name}: {field.Name} overlaps the field before it.", nameof(fields));
            previousEnd = field.End;
        }
        if (ordered.Select(f => f.Name).Distinct(StringComparer.Ordinal).Count() != ordered.Count)
            throw new ArgumentException($"{name}: two fields share a name.", nameof(fields));

        Name = name;
        Length = length;
        Fields = ordered;
    }

    public string Name { get; }

    /// <summary>The record length: a shorter line is padded with blanks to it ("Responses" 1).</summary>
    public int Length { get; }

    /// <summary>The fields, in position order.</summary>
    public IReadOnlyList<NibrsField> Fields { get; }

    /// <summary>A field's value in a line already <see cref="Length"/> long, blanks at either end trimmed; null when blank.</summary>
    internal string? Value(string line, NibrsField field)
    {
        var value = line.Substring(field.Start - 1, field.Length).Trim(' ');
        return value.Length == 0 ? null : value;
    }
}

/// <summary>
/// The FBI's response record layouts (roadmap 1.15, D13): the Error Data Set (146 characters) and the Warning Data Set (149),
/// from the FBI NIBRS Technical Specification as the skill transcribes them. The WDS order of Violation Number and Data Value
/// in Violation is the skill's <c>VERIFY</c> ("the figure for this record is cramped in the source PDF"): the reader follows
/// the skill, <c>ResponseReaderTests</c> pins it with a fixture, so a correction is this one table.
/// </summary>
public static class NibrsResponseLayouts
{
    public const int ErrorDataSetLength = 146;
    public const int WarningDataSetLength = 149;

    /// <summary>The ORI of the EDS ending record: the state reported nothing beyond the lines before it.</summary>
    public const string EndingRecordOri = "999999999";

    /// <summary>The Error Data Set record: one per rejected segment.</summary>
    public static class ErrorDataSet
    {
        public static readonly NibrsField Year = new("Year", 1, 4);
        public static readonly NibrsField Month = new("Month", 5, 2);
        public static readonly NibrsField SubmissionRecordNumber = new("Submission Record Number", 7, 7);
        public static readonly NibrsField ActionType = new("Segment Action Type", 14, 1);
        public static readonly NibrsField Ori = new("ORI", 15, 9);
        public static readonly NibrsField IncidentNumber = new("Incident Number", 24, 12);
        public static readonly NibrsField SegmentLevel = new("Segment Level", 36, 1);
        public static readonly NibrsField OffenseCode = new("UCR Offense Code", 37, 3);
        public static readonly NibrsField PersonSequenceNumber = new("Person Sequence Number", 40, 3);
        public static readonly NibrsField PropertyLossType = new("Type Property Loss/Etc.", 43, 1);
        public static readonly NibrsField DataElement = new("Data Element Number", 44, 3);
        public static readonly NibrsField ErrorNumber = new("Error Number", 47, 3);
        public static readonly NibrsField ValueInError = new("Data Value in Error", 50, 12);
        public static readonly NibrsField Message = new("Error Message", 62, 79);

        /// <summary>Positions 141 to 146: unused, so always blank in an EDS, which tells a trimmed WDS line apart.</summary>
        public static readonly NibrsField Unused = new("Unused", 141, 6);

        public static readonly NibrsResponseLayout Layout = new(
            $"Error Data Set ({ErrorDataSetLength})", ErrorDataSetLength,
            [
                Year, Month, SubmissionRecordNumber, ActionType, Ori, IncidentNumber, SegmentLevel, OffenseCode, PersonSequenceNumber,
                PropertyLossType, DataElement, ErrorNumber, ValueInError, Message, Unused,
            ]);
    }

    /// <summary>The Warning Data Set record: a data quality warning on a segment the state accepted.</summary>
    public static class WarningDataSet
    {
        public static readonly NibrsField Year = new("Report Year", 1, 4);
        public static readonly NibrsField Month = new("Report Month", 5, 2);
        public static readonly NibrsField SubmissionRecordNumber = new("Submission Record Number", 7, 7);
        public static readonly NibrsField ActionType = new("Segment Action Type", 14, 1);
        public static readonly NibrsField Ori = new("ORI", 15, 9);
        public static readonly NibrsField IncidentNumber = new("Incident Number", 24, 12);
        public static readonly NibrsField PublicationEffect = new("Publication Effect", 36, 1);
        public static readonly NibrsField OffenseCode = new("UCR Offense Code", 37, 3);
        public static readonly NibrsField SegmentLevel = new("Segment Level", 40, 1);
        public static readonly NibrsField PersonSequenceNumber = new("Person Sequence Number", 41, 3);
        public static readonly NibrsField PropertyLossType = new("Type Property Loss/Etc.", 44, 1);
        public static readonly NibrsField DataElement = new("Data Element Number", 45, 3);

        /// <summary>The skill's <c>VERIFY</c>: Violation Number before Data Value in Violation.</summary>
        public static readonly NibrsField ViolationNumber = new("Violation Number", 48, 12);
        public static readonly NibrsField ValueInViolation = new("Data Value in Violation", 60, 12);
        public static readonly NibrsField Message = new("Violation Message", 72, 78);

        public static readonly NibrsResponseLayout Layout = new(
            $"Warning Data Set ({WarningDataSetLength})", WarningDataSetLength,
            [
                Year, Month, SubmissionRecordNumber, ActionType, Ori, IncidentNumber, PublicationEffect, OffenseCode, SegmentLevel,
                PersonSequenceNumber, PropertyLossType, DataElement, ViolationNumber, ValueInViolation, Message,
            ]);
    }
}

/// <summary>
/// One record of a response file as read (roadmap 1.15, "Responses"): an error (EDS) or a warning (WDS), or the EDS ending
/// record. Every value is the field less its blank fill, null when blank; nothing is checked against a submission here.
/// </summary>
public sealed record NibrsResponseRecord
{
    /// <summary>The physical line of the response file it was read from, 1 first.</summary>
    public required int Line { get; init; }

    public required NibrsSubmissionResultKind Kind { get; init; }

    /// <summary>The EDS ending record (ORI <see cref="NibrsResponseLayouts.EndingRecordOri"/>), or the same on a WDS line: about no report.</summary>
    public bool IsEndingRecord => Ori == NibrsResponseLayouts.EndingRecordOri;

    public string? Year { get; init; }
    public string? Month { get; init; }

    /// <summary>The Submission Record Number as written; null when blank.</summary>
    public string? RecordNumberText { get; init; }

    /// <summary>
    /// The physical line of the submission's file the record names, 1 first: null when the field is blank or all zeros (the FBI
    /// leaves it blank for some errors, such as a missing segment), or not a number (<see cref="RecordNumberUnreadable"/>).
    /// </summary>
    public int? SubmissionRecordNumber { get; init; }

    /// <summary>The field holds something that is not a line number: never matched by it.</summary>
    public bool RecordNumberUnreadable { get; init; }

    public string? ActionType { get; init; }
    public string? Ori { get; init; }

    /// <summary>DE 2 or DE 41 as returned.</summary>
    public string? IncidentNumber { get; init; }

    public string? SegmentLevel { get; init; }
    public string? OffenseCode { get; init; }
    public string? PersonSequenceNumber { get; init; }
    public string? PropertyLossType { get; init; }
    public string? DataElement { get; init; }

    /// <summary>The error number (EDS) or the violation number (WDS).</summary>
    public string? Number { get; init; }

    /// <summary>The data value in error or in violation.</summary>
    public string? Value { get; init; }

    /// <summary>The state's message, as returned (free text the state wrote).</summary>
    public string? Message { get; init; }

    /// <summary>The WDS Publication Effect; null on an EDS.</summary>
    public string? PublicationEffect { get; init; }
}

/// <summary>A response file as read: its kind, its lines and records, and why it is neither format when it is not.</summary>
/// <param name="LineCount">The physical lines of the file (a final line break starts no line).</param>
/// <param name="Records">The records, in file order; none for <see cref="NibrsSubmissionResponseKind.Other"/>.</param>
/// <param name="HasEndingRecord">An EDS whose last record is the ending record.</param>
/// <param name="WhyOther">Why the file is neither an EDS nor a WDS; null when it is one.</param>
public sealed record NibrsResponseFile(
    NibrsSubmissionResponseKind Kind,
    int LineCount,
    IReadOnlyList<NibrsResponseRecord> Records,
    bool HasEndingRecord,
    string? WhyOther);

/// <summary>
/// Reads a response file the state returned (roadmap 1.15, D13; "Responses" 1). Pure: bytes in, records out, nothing checked
/// against a submission (that is the loading's, which also matches each record to an item).
/// <list type="bullet">
/// <item>The kind is decided by the longest line: 146 characters an Error Data Set, 149 a Warning Data Set. A shorter line is
/// padded with blanks to the record length, since positions 141 to 146 of an EDS are unused and trimmed trailing blanks must
/// not lose a line. A line of blanks is no record.</item>
/// <item>An EDS keeps positions 141 to 146 blank on every line, so a WDS whose trimmed lines happen to be 146 long at most is
/// never read as errors (a warning read as an error would reject a report the state accepted): such a file is neither.</item>
/// <item>Neither, and kept as <see cref="NibrsSubmissionResponseKind.Other"/> matching nothing (the clerk records outcomes by
/// hand): a longest line of any other length, a character outside printable ASCII (a UTF-8 byte order mark at the start is
/// dropped first), or a record (other than the ending record) with no error or violation number.</item>
/// </list>
/// Lines end with CR LF, LF or CR.
/// </summary>
public static class NibrsResponseReader
{
    private static readonly byte[] Utf8ByteOrderMark = [0xEF, 0xBB, 0xBF];

    public static NibrsResponseFile Read(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var bytes = content.AsSpan();
        if (bytes.StartsWith(Utf8ByteOrderMark))
            bytes = bytes[Utf8ByteOrderMark.Length..];

        var text = System.Text.Encoding.ASCII.GetString(bytes);
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        // A final line break starts no line.
        var lineCount = lines.Length > 0 && lines[^1].Length == 0 ? lines.Length - 1 : lines.Length;

        foreach (var b in bytes)
        {
            if (b is not (>= 0x20 and <= 0x7E or 0x0D or 0x0A))
                return Other(lineCount, "It holds a character outside printable ASCII.");
        }

        var records = Enumerable.Range(0, lineCount)
            .Where(i => !string.IsNullOrWhiteSpace(lines[i]))
            .Select(i => (Line: i + 1, Text: lines[i]))
            .ToList();
        if (records.Count == 0)
            return Other(lineCount, "It holds no record.");

        var longest = records.Max(r => r.Text.Length);
        var layout = longest switch
        {
            NibrsResponseLayouts.ErrorDataSetLength => NibrsResponseLayouts.ErrorDataSet.Layout,
            NibrsResponseLayouts.WarningDataSetLength => NibrsResponseLayouts.WarningDataSet.Layout,
            _ => null,
        };
        if (layout is null)
        {
            // A file whose every line lost its trailing blanks is not told apart: an EDS line is then 140 characters at most,
            // and a WDS line with a short message as short, at other positions; reading one as the other could reject a report
            // the state accepted. Kept as other, the clerk records outcomes by hand.
            return Other(lineCount, string.Create(CultureInfo.InvariantCulture,
                $"Its longest line is {longest} characters: an Error Data Set's are {NibrsResponseLayouts.ErrorDataSetLength} and a Warning Data Set's {NibrsResponseLayouts.WarningDataSetLength}. A file whose lines lost their trailing blanks can't be read: ask the state for the file as sent, or record the outcomes by hand."));
        }

        var errors = layout == NibrsResponseLayouts.ErrorDataSet.Layout;
        var read = new List<NibrsResponseRecord>(records.Count);
        foreach (var (line, raw) in records)
        {
            var padded = raw.PadRight(layout.Length, ' ');
            if (errors && layout.Value(padded, NibrsResponseLayouts.ErrorDataSet.Unused) is not null)
            {
                return Other(lineCount, string.Create(CultureInfo.InvariantCulture,
                    $"Line {line} uses positions 141 to 146, which an Error Data Set leaves blank."));
            }

            var record = errors ? ReadError(layout, padded, line) : ReadWarning(layout, padded, line);
            if (!record.IsEndingRecord && record.Number is null)
            {
                return Other(lineCount, string.Create(CultureInfo.InvariantCulture,
                    $"Line {line} has no {(errors ? "error" : "violation")} number."));
            }
            read.Add(record);
        }

        var hasEnding = errors && read[^1].IsEndingRecord;
        return new NibrsResponseFile(
            errors ? NibrsSubmissionResponseKind.ErrorDataSet : NibrsSubmissionResponseKind.WarningDataSet, lineCount, read, hasEnding, WhyOther: null);
    }

    private static NibrsResponseFile Other(int lineCount, string why) =>
        new(NibrsSubmissionResponseKind.Other, lineCount, [], HasEndingRecord: false, why);

    private static NibrsResponseRecord ReadError(NibrsResponseLayout layout, string line, int number)
    {
        var recordNumber = layout.Value(line, NibrsResponseLayouts.ErrorDataSet.SubmissionRecordNumber);
        var (parsed, unreadable) = RecordNumber(recordNumber);
        return new NibrsResponseRecord
        {
            Line = number,
            Kind = NibrsSubmissionResultKind.Error,
            Year = layout.Value(line, NibrsResponseLayouts.ErrorDataSet.Year),
            Month = layout.Value(line, NibrsResponseLayouts.ErrorDataSet.Month),
            RecordNumberText = recordNumber,
            SubmissionRecordNumber = parsed,
            RecordNumberUnreadable = unreadable,
            ActionType = layout.Value(line, NibrsResponseLayouts.ErrorDataSet.ActionType),
            Ori = layout.Value(line, NibrsResponseLayouts.ErrorDataSet.Ori),
            IncidentNumber = layout.Value(line, NibrsResponseLayouts.ErrorDataSet.IncidentNumber),
            SegmentLevel = layout.Value(line, NibrsResponseLayouts.ErrorDataSet.SegmentLevel),
            OffenseCode = layout.Value(line, NibrsResponseLayouts.ErrorDataSet.OffenseCode),
            PersonSequenceNumber = layout.Value(line, NibrsResponseLayouts.ErrorDataSet.PersonSequenceNumber),
            PropertyLossType = layout.Value(line, NibrsResponseLayouts.ErrorDataSet.PropertyLossType),
            DataElement = layout.Value(line, NibrsResponseLayouts.ErrorDataSet.DataElement),
            Number = layout.Value(line, NibrsResponseLayouts.ErrorDataSet.ErrorNumber),
            Value = layout.Value(line, NibrsResponseLayouts.ErrorDataSet.ValueInError),
            Message = layout.Value(line, NibrsResponseLayouts.ErrorDataSet.Message),
        };
    }

    private static NibrsResponseRecord ReadWarning(NibrsResponseLayout layout, string line, int number)
    {
        var recordNumber = layout.Value(line, NibrsResponseLayouts.WarningDataSet.SubmissionRecordNumber);
        var (parsed, unreadable) = RecordNumber(recordNumber);
        return new NibrsResponseRecord
        {
            Line = number,
            Kind = NibrsSubmissionResultKind.Warning,
            Year = layout.Value(line, NibrsResponseLayouts.WarningDataSet.Year),
            Month = layout.Value(line, NibrsResponseLayouts.WarningDataSet.Month),
            RecordNumberText = recordNumber,
            SubmissionRecordNumber = parsed,
            RecordNumberUnreadable = unreadable,
            ActionType = layout.Value(line, NibrsResponseLayouts.WarningDataSet.ActionType),
            Ori = layout.Value(line, NibrsResponseLayouts.WarningDataSet.Ori),
            IncidentNumber = layout.Value(line, NibrsResponseLayouts.WarningDataSet.IncidentNumber),
            PublicationEffect = layout.Value(line, NibrsResponseLayouts.WarningDataSet.PublicationEffect),
            OffenseCode = layout.Value(line, NibrsResponseLayouts.WarningDataSet.OffenseCode),
            SegmentLevel = layout.Value(line, NibrsResponseLayouts.WarningDataSet.SegmentLevel),
            PersonSequenceNumber = layout.Value(line, NibrsResponseLayouts.WarningDataSet.PersonSequenceNumber),
            PropertyLossType = layout.Value(line, NibrsResponseLayouts.WarningDataSet.PropertyLossType),
            DataElement = layout.Value(line, NibrsResponseLayouts.WarningDataSet.DataElement),
            Number = layout.Value(line, NibrsResponseLayouts.WarningDataSet.ViolationNumber),
            Value = layout.Value(line, NibrsResponseLayouts.WarningDataSet.ValueInViolation),
            Message = layout.Value(line, NibrsResponseLayouts.WarningDataSet.Message),
        };
    }

    /// <summary>The line a Submission Record Number names: none when blank or all zeros; unreadable when not digits.</summary>
    private static (int? Line, bool Unreadable) RecordNumber(string? text)
    {
        if (text is null || text.All(c => c == '0'))
            return (null, false);
        return text.All(char.IsAsciiDigit) && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var line)
            ? (line, false)
            : (null, true);
    }
}

/// <summary>
/// One line of a submission's own file, as the response loading reads it to check that a record's Submission Record Number
/// names a line carrying the same incident or transaction number (roadmap 1.15, "Responses" 2 and 3), and to take the
/// header's month and year (D2). Positions from <see cref="NibrsSegmentLayouts.Header"/>: DE 2, and DE 41 on Level 7, are at
/// 26 to 37 on every level.
/// </summary>
/// <param name="Number">DE 2 or DE 41 as written, less its blank fill; null when blank.</param>
public sealed record NibrsSubmittedLine(string? Level, string? ActionType, string? Month, string? Year, string? Ori, string? Number)
{
    /// <summary>The lines of a file the writer wrote (ASCII, CR LF, D9), 1 first at index 0.</summary>
    public static IReadOnlyList<NibrsSubmittedLine> ReadFile(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var text = System.Text.Encoding.ASCII.GetString(content);
        var lines = text.Split(NibrsFileReadings.LineEnding);
        var count = lines.Length > 0 && lines[^1].Length == 0 ? lines.Length - 1 : lines.Length;
        return lines.Take(count).Select(Of).ToList();
    }

    private static NibrsSubmittedLine Of(string line) => new(
        Field(line, NibrsSegmentLayouts.Header.SegmentLevel),
        Field(line, NibrsSegmentLayouts.Header.ActionType),
        Field(line, NibrsSegmentLayouts.Header.SubmissionMonth),
        Field(line, NibrsSegmentLayouts.Header.SubmissionYear),
        Field(line, NibrsSegmentLayouts.Header.Ori),
        Field(line, NibrsSegmentLayouts.Header.IncidentNumber));

    private static string? Field(string line, NibrsField field)
    {
        if (line.Length < field.End)
            return null;
        var value = line.Substring(field.Start - 1, field.Length).Trim(' ');
        return value.Length == 0 ? null : value;
    }
}
