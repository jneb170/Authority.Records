using Modules.Records.Application.Cases.Filing;
using QuestPDF.Fluent;

namespace Modules.Records.UI.Printing;

/// <summary>The filing packet's PDF for its ZIP (roadmap 1.8, D26): the document <c>POST /filings/{id}/packet/pdf</c> draws.</summary>
public sealed class FilingPacketPdfRenderer : IFilingPacketRenderer
{
    public byte[] Render(FilingPacket packet) => new FilingPacketPdfDocument(packet).GeneratePdf();
}
