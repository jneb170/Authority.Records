using Modules.Records.Application.Arrests.Affidavits;
using Modules.Records.Application.Printing.Reports;
using QuestPDF.Fluent;

namespace Modules.Records.UI.Printing;

/// <summary>
/// Draws an arrest's affidavit with the 1.7 report document (post-MVP item 12, PR 2). Called inside the print command, before the
/// save, so the file that is kept is the PDF that was handed out, and a print that cannot be drawn is never logged.
/// </summary>
public sealed class AffidavitPdfRenderer : IAffidavitRenderer
{
    public byte[] Render(RecordReport report) => new RecordReportPdfDocument(report).GeneratePdf();
}
