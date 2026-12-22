using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Printing.Reports;

/// <summary>
/// A printed report of one record (1.7): incident, arrest or case. Holds every word already formatted, so the PDF
/// document is pure layout and a test can check what prints without rendering. Built by the print commands after
/// the output is logged; one renderer draws every report.
/// </summary>
/// <param name="Title">"Incident report", "Arrest report", "Case report".</param>
/// <param name="RecordLabel">How the record is named on every page, e.g. "Incident 26-000123".</param>
/// <param name="Watermark">"VOID" or "DRAFT" across every page, or null.</param>
/// <param name="NotIncluded">Sections left out because the viewer may not see them, e.g. "Narratives (no permission)".</param>
public sealed record RecordReport(
    ReportHeader Header,
    string Title,
    string RecordLabel,
    string? Watermark,
    IReadOnlyList<ReportSection> Sections,
    IReadOnlyList<string> NotIncluded) : IAuditSubjects
{
    /// <summary>
    /// Records the paper names beside those the print was asked for (an evidence receipt's reports), for the audit row; not printed.
    /// </summary>
    public IReadOnlyList<AuditSubject> AlsoNames { get; init; } = [];

    IEnumerable<AuditSubject> IAuditSubjects.GetAuditSubjects() => AlsoNames;

    /// <summary>A file name for the PDF, from the record label and the output number.</summary>
    public string FileName
    {
        get
        {
            var name = $"{RecordLabel} {Header.OutputNumber}".Replace(' ', '-');
            var cleaned = string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
            return cleaned + ".pdf";
        }
    }
}

/// <summary>What every page carries: the agency, the marking, and who printed it when, under which output number.</summary>
/// <param name="Marking">The fixed internal-copy line and the agency's own handling marking.</param>
/// <param name="Logo">The agency's print logo (PNG or JPEG), or null.</param>
/// <param name="PrintedAt">Agency-local time with its zone label, e.g. "11/26/2026 10:15 CST".</param>
public sealed record ReportHeader(
    string AgencyHeader,
    byte[]? Logo,
    string Marking,
    string OutputNumber,
    string PrintedBy,
    string PrintedAt,
    string? Recipient,
    bool ContainsJuvenile);

/// <summary>One titled section of a report, of one or more blocks.</summary>
public sealed record ReportSection(string Code, string Title, IReadOnlyList<ReportBlock> Blocks);

/// <summary>A piece of a section: labelled fields, a table, a block of text, an image, or lines to sign on.</summary>
public abstract record ReportBlock;

/// <summary>Label and value pairs, laid out in columns.</summary>
public sealed record ReportFields(IReadOnlyList<ReportField> Fields) : ReportBlock;

public sealed record ReportField(string Label, string? Value);

/// <summary>A table with a header row. Every row has one cell per header.</summary>
/// <param name="Widths">
/// The columns' widths relative to each other, one per header, e.g. [1, 5] for a narrow reference beside a 64-character hash;
/// null (or a count that does not match) for equal columns.
/// </param>
public sealed record ReportTable(
    IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string?>> Rows, string? Empty = null, IReadOnlyList<float>? Widths = null)
    : ReportBlock;

/// <summary>A titled block of free text (a narrative), with a line of who and when.</summary>
public sealed record ReportText(string Heading, string? Meta, string Body) : ReportBlock;

/// <summary>An image (the arrest photo), with a caption.</summary>
public sealed record ReportImage(byte[] Content, string Caption) : ReportBlock;

/// <summary>A single line of plain text, e.g. "No narratives."</summary>
public sealed record ReportNote(string Text) : ReportBlock;

/// <summary>Lines for people to sign on, side by side and never split across pages (roadmap 1.11, D7: a hand-off's receipt).</summary>
public sealed record ReportSignatures(IReadOnlyList<ReportSignature> Signatures) : ReportBlock;

/// <summary>One person's place to sign and date.</summary>
/// <param name="Role">What they sign as, e.g. "Received by".</param>
/// <param name="Name">Their name as printed above the line.</param>
/// <param name="Detail">What identifies them beside the name: their organisation, their staff or badge number.</param>
public sealed record ReportSignature(string Role, string Name, string? Detail);
