using Modules.Records.Application.Reports.Outputs;
using Modules.Records.Application.Reports.Public;
using QuestPDF.Fluent;

namespace Modules.Records.UI.Printing;

/// <summary>
/// Draws an issued media blotter or public statistics table with PR 5's report document (roadmap 1.21, D40): the same layout
/// as a report's PDF, from a model that holds only what the output prints. Called inside the issue command, so an output
/// that cannot be drawn is never recorded as issued.
/// </summary>
public sealed class PublicOutputPdfRenderer : IPublicOutputRenderer
{
    public byte[] Render(ReportDocument document) => new ReportPdfDocument(document).GeneratePdf();
}
