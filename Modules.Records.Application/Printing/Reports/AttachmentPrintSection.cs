using Modules.Records.Application.Attachments;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Printing.Reports;

/// <summary>
/// The "Attachments" section of the incident, arrest and case prints (roadmap 1.8, D25): an index of the record's files, not
/// the files. Each is listed by its reference, type, title, kind, size, who added it and when, and the full SHA-256 of the file
/// as stored, which is what lets a court tell the file it is shown is the one the agency holds (D16). No image is embedded: a
/// print that drew the files would be unbounded and would carry photos past the pseudonym rule onto paper. A file withheld from
/// the printer (D12) is listed as withheld, by its reference, type and when it was added only; a removed one is not listed.
/// </summary>
internal static class AttachmentPrintSection
{
    public const string Title = "Attachments";

    /// <summary>What the section says of a record with no files.</summary>
    public const string NoFiles = "No files attached.";

    /// <summary>Said once above the index, so no reader takes it for the files.</summary>
    public const string Lead = "Files are listed, not printed. Each SHA-256 was taken when its file was added: a copy whose SHA-256 matches is that file, unaltered.";

    /// <summary>
    /// Said first on a case print whose reader may not see the incident, so the section on its own page is not taken for all
    /// the files there are. It says nothing of whether the incident has any.
    /// </summary>
    public const string CaseFilesOnly = "Only the case's own files are listed: the incident's are not available to you.";

    /// <summary>What the section says when the case has no files and the incident's were not read.</summary>
    public const string NoCaseFiles = "The case has no files attached.";

    /// <param name="rows">The files in the order to print them (for a case, its own, then its incident's).</param>
    /// <param name="pseudonyms">A victim's pseudonym in force replaces their name in a title, as in every free text the print holds.</param>
    /// <param name="caseFilesOnly">A case print whose reader may not see the incident: the rows are the case's own only.</param>
    public static ReportSection Build(IReadOnlyList<AttachmentIndexRow> rows, ReportPrinter p, PseudonymSubstitution pseudonyms,
        bool caseFilesOnly = false)
    {
        ReportBlock[] first = caseFilesOnly ? [new ReportNote(CaseFilesOnly)] : [];
        if (rows.Count == 0)
            return new ReportSection(PrintSections.Attachments, Title, [.. first, new ReportNote(caseFilesOnly ? NoCaseFiles : NoFiles)]);
        return new ReportSection(PrintSections.Attachments, Title, [
            .. first,
            new ReportNote(Lead),
            new ReportTable(["Reference", "Type", "Title", "Kind", "Size", "Added"],
                rows.Select(r => (IReadOnlyList<string?>)(r.Withheld
                    ? [r.Reference, r.TypeLabel, AttachmentIndex.WithheldTitle, null, null, p.Time(r.AddedAtUtc)]
                    : [r.Reference, r.TypeLabel, pseudonyms.Text(r.Title), r.Kind,
                        r.SizeBytes is { } size ? AttachmentIndex.Size(size) : null, $"{r.AddedBy}, {p.Time(r.AddedAtUtc)}"])).ToList(),
                Widths: [0.8f, 1.2f, 2f, 0.9f, 0.7f, 1.6f]),
            // A hash is 64 characters: a table of its own keeps each on one line.
            new ReportTable(["Reference", "SHA-256"],
                rows.Select(r => (IReadOnlyList<string?>)[r.Reference, r.Withheld ? PseudonymSubstitution.WithheldCell : r.Sha256]).ToList(),
                Widths: [1f, 5f]),
        ]);
    }
}
