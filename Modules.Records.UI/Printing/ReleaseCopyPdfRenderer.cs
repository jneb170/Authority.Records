using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Copies;
using QuestPDF.Fluent;

namespace Modules.Records.UI.Printing;

/// <summary>
/// Draws an issued release copy with the 1.7 report document (roadmap 1.19, D20): the same layout as an internal print,
/// from a model that holds only what the copy includes and the placeholders for what it withholds (D18). Called inside
/// the issue command, so a copy that cannot be drawn is never recorded as issued.
/// </summary>
public sealed class ReleaseCopyPdfRenderer : IReleaseCopyRenderer
{
    public byte[] Render(RecordReport report) => new RecordReportPdfDocument(report).GeneratePdf();
}
