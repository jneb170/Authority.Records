using System.Text;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Common.Nibrs.Submission;

/// <summary>
/// The file format an agency's NIBRS submission is written in, from its state profile (roadmap 1.15, D7). Another state's
/// own segments, or an XML format, are a new value and a new <see cref="INibrsSubmissionWriter"/> over the same projection.
/// </summary>
public enum NibrsSubmissionFormat
{
    /// <summary>The FBI's flat file: Levels 0 to 7, never a Texas segment.</summary>
    FbiFlatFile,

    /// <summary>The FBI's Levels 0 to 7 with Texas DPS Segment Levels 8 and 9 after each incident's FBI segments.</summary>
    TexasDpsFlatFile,
}

/// <summary>
/// Writes NIBRS reports as the lines of a submission file (roadmap 1.15, D6, D7). Pure: the projection's reports and their
/// actions in, the lines or the reasons a report cannot be written out (D10). The preparation (PR 4) holds a report the
/// writer refuses, with the refusals as its reasons, and stores the file.
/// </summary>
public interface INibrsSubmissionWriter
{
    NibrsSubmissionFormat Format { get; }

    /// <summary>One report's lines in the order the file needs them (D11), or why none can be written.</summary>
    NibrsWriteResult Write(NibrsSubmissionHeader header, NibrsFileEntry entry);

    /// <summary>The Level 0 zero report for the header's reporting month (D20).</summary>
    NibrsWriteResult WriteZeroReport(NibrsSubmissionHeader header);

    /// <summary>
    /// The whole file: every entry it can write, Group A reports in incident number order, then Group B reports, then the
    /// zero report when <paramref name="zeroReport"/> (D11), each line ended by CR LF (D9). An entry that cannot be written
    /// is left out and its item carries the refusals.
    /// </summary>
    /// <param name="fileNumber">The submission's number within its reporting month, for the file name (D9).</param>
    NibrsSubmissionFile WriteFile(NibrsSubmissionHeader header, IReadOnlyList<NibrsFileEntry> entries, bool zeroReport, int fileNumber);
}

/// <summary>Chooses the writer for an agency's format (D7).</summary>
public static class NibrsSubmissionWriters
{
    private static readonly FbiFlatFileWriter Fbi = new();
    private static readonly TexasDpsFlatFileWriter TexasDps = new();

    public static INibrsSubmissionWriter For(NibrsSubmissionFormat format) => format switch
    {
        NibrsSubmissionFormat.FbiFlatFile => Fbi,
        NibrsSubmissionFormat.TexasDpsFlatFile => TexasDps,
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "No writer is built for this format."),
    };

    public static INibrsSubmissionWriter For(StateProfile state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return For(state.NibrsSubmissionFormat);
    }
}

/// <summary>
/// What every segment of one file shares: the agency's ORI (one per file, error 059, D11), the reporting month the clerk
/// prepares, the date the file is written, and the agency's Level 1 form (D8).
/// </summary>
public sealed class NibrsSubmissionHeader
{
    /// <param name="ori">DE 1, the agency's ORI now: nine capital letters and digits.</param>
    /// <param name="reportingYear">The reporting month's year.</param>
    /// <param name="reportingMonth">The reporting month, 1 to 12: the month the submission reports (D2).</param>
    /// <param name="writtenOn">The agency-local date the file is written, not before the reporting month.</param>
    /// <param name="reportsCargoTheft">The setting <c>NibrsReportsCargoTheft</c>: Level 1 is 0088 with DE 2A when true, else 0087.</param>
    public NibrsSubmissionHeader(string? ori, int reportingYear, int reportingMonth, DateOnly writtenOn, bool reportsCargoTheft)
    {
        if (!NibrsSettings.IsValidOri(ori))
        {
            throw new DomainException("nibrs.submission.ori-required",
                "Set the agency's nine-character ORI before writing a NIBRS submission (FBI error 101).");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(reportingMonth, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(reportingMonth, 12);
        ArgumentOutOfRangeException.ThrowIfLessThan(reportingYear, 1991);
        var monthStart = new DateOnly(reportingYear, reportingMonth, 1);
        if (monthStart > writtenOn)
            throw new ArgumentOutOfRangeException(nameof(reportingMonth), "The reporting month can't start after the date the file is written.");

        Ori = NibrsSettings.NormalizeOri(ori)!;
        ReportingYear = reportingYear;
        ReportingMonth = reportingMonth;
        WrittenOn = writtenOn;
        ReportsCargoTheft = reportsCargoTheft;
    }

    public string Ori { get; }

    public int ReportingYear { get; }

    public int ReportingMonth { get; }

    public DateOnly WrittenOn { get; }

    public bool ReportsCargoTheft { get; }

    /// <summary>The header's Year of Submission (D2, <see cref="NibrsFileReadings.SubmissionMonthIsReportingMonth"/>).</summary>
    public int SubmissionYear => NibrsFileReadings.SubmissionMonthIsReportingMonth ? ReportingYear : WrittenOn.Year;

    /// <summary>The header's Month of Submission (D2, <see cref="NibrsFileReadings.SubmissionMonthIsReportingMonth"/>).</summary>
    public int SubmissionMonth => NibrsFileReadings.SubmissionMonthIsReportingMonth ? ReportingMonth : WrittenOn.Month;

    /// <summary>The last day of the month the header names: error 170 refuses an incident dated after it.</summary>
    public DateOnly SubmissionMonthEnd => new DateOnly(SubmissionYear, SubmissionMonth, 1).AddMonths(1).AddDays(-1);

    /// <summary>The first day of the reporting month: a zero report conflicts with an incident or arrest dated in it (028, 029).</summary>
    public DateOnly ReportingMonthStart => new(ReportingYear, ReportingMonth, 1);

    /// <summary>The last day of the reporting month.</summary>
    public DateOnly ReportingMonthEnd => ReportingMonthStart.AddMonths(1).AddDays(-1);
}

/// <summary>What the writer does with a report (D4).</summary>
public enum NibrsFileAction
{
    /// <summary>A report the state does not hold: I for a Group A incident, A for a Group B arrest.</summary>
    First,

    /// <summary>An accepted report that changed: its delete with the accepted keys, then the whole report again (D4).</summary>
    Replacement,

    /// <summary>A report the state must delete: a D with the accepted keys.</summary>
    Deletion,
}

/// <summary>
/// What the state holds for a report, as a delete names it (D4): its type, the ORI, number and date it was accepted
/// with, and whether it was a standalone Texas Segment 9, which has no Level 1 to delete (D12). The last has no default:
/// it comes from the accepted projection (<see cref="From"/>), since the stored keys alone cannot say it.
/// </summary>
public sealed record NibrsAcceptedReport(NibrsReportType ReportType, NibrsReportKeys Keys, bool StandaloneSegment9)
{
    /// <summary>The accepted report's type and keys, from the projection the state accepted.</summary>
    public static NibrsAcceptedReport From(INibrsReport accepted)
    {
        ArgumentNullException.ThrowIfNull(accepted);
        return new(accepted.ReportType, accepted.Keys, IsStandaloneSegment9(accepted));
    }

    /// <summary>
    /// A Texas Segment 9 sent "without any NIBRS segments levels (1-7)": an incident whose report has Segment 9 lines and
    /// no Group A offense (1.2, <c>NibrsIncidentReport.WhyNotReported</c>).
    /// </summary>
    public static bool IsStandaloneSegment9(INibrsReport report) =>
        report is NibrsIncidentReport incident && incident.Offenses.Count == 0 && incident.TexasSexualAssault.Count > 0;
}

/// <summary>One report the file is asked to carry, with its action (D4).</summary>
public sealed class NibrsFileEntry
{
    private NibrsFileEntry(NibrsFileAction action, INibrsReport? report, NibrsAcceptedReport? accepted)
    {
        if (report is not null and not NibrsIncidentReport and not NibrsGroupBArrestReport)
            throw new ArgumentException($"The writer writes Group A Incident and Group B Arrest Reports, not {report.GetType().Name}.", nameof(report));
        if (report is not null && accepted is not null && report.ReportType != accepted.ReportType)
            throw new ArgumentException($"A {accepted.ReportType} report can't be replaced by a {report.ReportType} report.", nameof(report));

        Action = action;
        Report = report;
        Accepted = accepted;
    }

    public NibrsFileAction Action { get; }

    /// <summary>The report as the record reports it now; null for a deletion.</summary>
    public INibrsReport? Report { get; }

    /// <summary>What the state holds; null for a first report.</summary>
    public NibrsAcceptedReport? Accepted { get; }

    public NibrsReportType ReportType => Report?.ReportType ?? Accepted!.ReportType;

    /// <summary>A report the state does not hold (I or A). A report never accepted never gets a D (4.6.1).</summary>
    public static NibrsFileEntry First(INibrsReport report) =>
        new(NibrsFileAction.First, report ?? throw new ArgumentNullException(nameof(report)), null);

    /// <summary>An accepted report that changed: the D with <paramref name="accepted"/>'s keys, then <paramref name="report"/> whole.</summary>
    public static NibrsFileEntry Replacement(NibrsAcceptedReport accepted, INibrsReport report) =>
        new(NibrsFileAction.Replacement,
            report ?? throw new ArgumentNullException(nameof(report)),
            accepted ?? throw new ArgumentNullException(nameof(accepted)));

    /// <summary>A report the state must delete.</summary>
    public static NibrsFileEntry Deletion(NibrsAcceptedReport accepted) =>
        new(NibrsFileAction.Deletion, null, accepted ?? throw new ArgumentNullException(nameof(accepted)));

    /// <summary>The number the file orders the entry by: the report's DE 2 or DE 41, else the accepted one.</summary>
    internal string OrderNumber => Report is { } report ? NumberOf(report) : Accepted!.Keys.Number;

    /// <summary>Every DE 2 or DE 41 the entry's lines carry: the accepted one a delete names and the report's own.</summary>
    internal IReadOnlyList<string> Numbers =>
        new[] { Accepted?.Keys.Number, Report is { } report ? NumberOf(report) : null }
            .OfType<string>().Distinct(StringComparer.Ordinal).ToList();

    internal static string NumberOf(INibrsReport report) => report switch
    {
        NibrsIncidentReport incident => incident.Administrative.IncidentNumber,
        NibrsGroupBArrestReport groupB => groupB.Arrestee.TransactionNumber,
        _ => report.Keys.Number,
    };
}

/// <summary>
/// Why the writer cannot write a report (D10). <paramref name="Segment"/> is what the refusal is about, one of
/// <see cref="NibrsSegments"/> (the owner's answer on #644, question 3): a reader is told the reason only as they may read
/// that part of the report (an arrestee, property). <paramref name="Rule"/> is the rule the refusal repeats at the file's
/// boundary (an FBI error number, a DPS T- number or an RMS- id), or null for the writer's own; <paramref name="Reason"/>
/// names the segment and field, never a value or another record.
/// </summary>
public sealed record NibrsWriteRefusal(string Segment, string? Rule, string Reason)
{
    public string Segment { get; init; } = NibrsSegments.Require(Segment);
}

/// <summary>A report's lines, or the refusals that kept every one of its lines out (both halves of a replacement or neither, D4).</summary>
public sealed class NibrsWriteResult
{
    private NibrsWriteResult(IReadOnlyList<string> lines, IReadOnlyList<NibrsWriteRefusal> refusals)
    {
        Lines = lines;
        Refusals = refusals;
    }

    public IReadOnlyList<string> Lines { get; }

    public IReadOnlyList<NibrsWriteRefusal> Refusals { get; }

    public bool IsWritten => Refusals.Count == 0;

    internal static NibrsWriteResult From(IReadOnlyList<string> lines, IReadOnlyList<NibrsWriteRefusal> refusals) =>
        refusals.Count == 0 ? new(lines.ToList(), []) : new([], refusals.Distinct().ToList());

    internal static NibrsWriteResult Refused(params NibrsWriteRefusal[] refusals) => From([], refusals);
}

/// <summary>
/// One entry of a written file: the entry, its result, and where its lines are. Line numbers are 1-based, as the FBI's
/// Error Data Set numbers a submission's records (PR 5 maps a response line to its item by them).
/// </summary>
/// <param name="Entry">The entry; null for the zero report.</param>
/// <param name="FirstLine">The number of the item's first line in the file; null when nothing was written.</param>
public sealed record NibrsFileItem(NibrsFileEntry? Entry, NibrsWriteResult Result, int? FirstLine)
{
    public int LineCount => Result.Lines.Count;

    public bool IsWritten => Result.IsWritten;

    /// <summary>The number of the item's last line; null when nothing was written.</summary>
    public int? LastLine => FirstLine is { } first ? first + LineCount - 1 : null;
}

/// <summary>A written submission file: its name, its text (ASCII, CR LF), and an item per entry in the order given.</summary>
public sealed class NibrsSubmissionFile
{
    internal NibrsSubmissionFile(string fileName, IReadOnlyList<string> lines, IReadOnlyList<NibrsFileItem> items, NibrsFileItem? zeroReport)
    {
        FileName = fileName;
        Lines = lines;
        Content = string.Concat(lines.Select(l => l + NibrsFileReadings.LineEnding));
        Items = items;
        ZeroReport = zeroReport;
    }

    public string FileName { get; }

    /// <summary>The lines in file order, without their line endings.</summary>
    public IReadOnlyList<string> Lines { get; }

    /// <summary>The file's text: every line followed by CR LF (D9).</summary>
    public string Content { get; }

    /// <summary>One item per entry, in the order the entries were given.</summary>
    public IReadOnlyList<NibrsFileItem> Items { get; }

    /// <summary>The zero report, when one was asked for.</summary>
    public NibrsFileItem? ZeroReport { get; }

    /// <summary>The file's bytes: ASCII, since the writer refuses any character outside it.</summary>
    public byte[] ToBytes() => Encoding.ASCII.GetBytes(Content);
}
