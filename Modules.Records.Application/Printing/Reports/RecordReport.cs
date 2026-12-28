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

/// <summary>
/// One record's report before it is logged: what a print command hands to <see cref="ReportPrinter.FinishAsync"/>, and what a
/// court order's return package (roadmap 1.20 PR 4) puts together, one for each record, under one output number of its own.
/// </summary>
/// <param name="OutputType">The print's type in the output log; null for a record with no print of its own (a citation), which only a package holds.</param>
/// <param name="Printed">The optional sections printed, as the output log records them.</param>
/// <param name="AttachedFiles">How many files the attachments section lists: listed, never printed.</param>
/// <param name="PhotosNotPrinted">Photos on the record that the report does not show.</param>
/// <param name="IncidentFiles">How many of a case report's <paramref name="AttachedFiles"/> are its incident's, which that report lists too.</param>
/// <param name="FilesWithheld">True when the index withholds a file from this printer by the pseudonym rule (1.8 D12).</param>
/// <param name="AlsoNames">Records of another module the report names, for its audit row (<see cref="RecordReport.AlsoNames"/>).</param>
/// <param name="NamesWithheld">True when an arrest's custody record names a child's relatives and this printer may not read them (post-MVP item 6, D11).</param>
internal sealed record RecordReportBody(
    string? OutputType,
    string RecordType,
    Guid RecordId,
    long RecordNumber,
    string Title,
    string RecordLabel,
    string? Watermark,
    IReadOnlyList<ReportSection> Sections,
    IReadOnlyList<string> Printed,
    IReadOnlyList<string> NotIncluded,
    bool ContainsJuvenile,
    int AttachedFiles = 0,
    int PhotosNotPrinted = 0,
    bool FilesWithheld = false,
    int IncidentFiles = 0,
    IReadOnlyList<AuditSubject>? AlsoNames = null,
    bool NamesWithheld = false);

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

/// <summary>A piece of a section: labelled fields, a table, a block of text, an image, or lines to sign on or to write on by hand.</summary>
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

/// <summary>
/// The close of a document that is signed and completed by hand (post-MVP item 12, PR 2: an affidavit's oath or declaration): words
/// printed in full and blank lines, one under the other and never split across pages. Nothing is filled in on a line.
/// </summary>
public sealed record ReportSigning(IReadOnlyList<ReportSigningPart> Parts) : ReportBlock;

/// <summary>Words, a blank line to sign or write on, or both: the words first.</summary>
/// <param name="Text">Printed in full; null for none.</param>
/// <param name="Line">What is printed under a blank line, e.g. "Affiant's signature"; null for no line.</param>
public sealed record ReportSigningPart(string? Text, string? Line = null);
