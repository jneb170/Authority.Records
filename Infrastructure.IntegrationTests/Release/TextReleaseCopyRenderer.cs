using System.Text;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Copies;

namespace Infrastructure.IntegrationTests.Release;

/// <summary>
/// Stands in for the PDF renderer, which lives in the UI host: writes every text the report model holds, header and
/// footer included, as UTF-8, so a test can look for what a copy holds and for what it must never hold. The UI tests
/// extract the text of a real PDF (D18).
/// </summary>
public sealed class TextReleaseCopyRenderer : IReleaseCopyRenderer, Modules.Records.Application.Arrests.Affidavits.IAffidavitRenderer
{
    public byte[] Render(RecordReport report)
    {
        var text = new StringBuilder();
        var h = report.Header;
        text.AppendLine(h.AgencyHeader).AppendLine(report.Title).AppendLine(report.RecordLabel).AppendLine(report.Watermark)
            .AppendLine(h.Marking).AppendLine(h.OutputNumber).AppendLine(h.PrintedBy).AppendLine(h.PrintedAt).AppendLine(h.Recipient);
        foreach (var section in report.Sections)
        {
            text.AppendLine(section.Title);
            foreach (var block in section.Blocks)
            {
                switch (block)
                {
                    case ReportFields fields:
                        foreach (var field in fields.Fields)
                            text.Append(field.Label).Append(": ").AppendLine(field.Value);
                        break;
                    case ReportTable table:
                        text.AppendLine(string.Join(" | ", table.Headers));
                        foreach (var row in table.Rows)
                            text.AppendLine(string.Join(" | ", row));
                        break;
                    case ReportText body:
                        text.AppendLine(body.Heading).AppendLine(body.Meta).AppendLine(body.Body);
                        break;
                    case ReportNote note:
                        text.AppendLine(note.Text);
                        break;
                    case ReportSigning signing:
                        foreach (var part in signing.Parts)
                            text.AppendLine(part.Text).AppendLine(part.Line is null ? null : $"__________ {part.Line}");
                        break;
                    case ReportImage image:
                        text.AppendLine(image.Caption);
                        break;
                }
            }
        }
        foreach (var missing in report.NotIncluded)
            text.AppendLine(missing);
        return Encoding.UTF8.GetBytes(text.ToString());
    }
}
