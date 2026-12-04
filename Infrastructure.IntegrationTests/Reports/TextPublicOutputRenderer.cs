using System.Text;
using Modules.Records.Application.Reports.Outputs;
using Modules.Records.Application.Reports.Public;

namespace Infrastructure.IntegrationTests.Reports;

/// <summary>
/// Stands in for the PDF renderer, which lives in the UI host: writes every text the print model holds, header and footer
/// included, as UTF-8, so a test can look for what an issued public output holds and for what it must never hold. The UI tests
/// (<c>PublicOutputPdfRendererTests</c>) extract the text of a real PDF drawn from the same print model.
/// </summary>
public sealed class TextPublicOutputRenderer : IPublicOutputRenderer
{
    public byte[] Render(ReportDocument document)
    {
        var text = new StringBuilder();
        var h = document.Header;
        text.AppendLine(h.AgencyHeader).AppendLine(document.Title).AppendLine(h.Marking).AppendLine(h.OutputNumber).AppendLine(h.PrintedBy)
            .AppendLine(h.PrintedAt).AppendLine(h.Recipient);
        foreach (var field in document.About)
            text.Append(field.Label).Append(": ").AppendLine(field.Value);
        foreach (var line in document.Captions.Concat(document.Notes).Concat(document.NotIncluded))
            text.AppendLine(line);
        foreach (var table in document.Tables)
        {
            text.AppendLine(table.Title).AppendLine(string.Join(" | ", table.Headers));
            foreach (var row in table.Rows)
                text.AppendLine(string.Join(" | ", row.Cells));
            if (table.Rows.Count == 0)
                text.AppendLine(table.Empty);
        }
        foreach (var note in document.HowCounted)
            text.Append(note.Measure).Append(": ").AppendLine(note.Text);
        return Encoding.UTF8.GetBytes(text.ToString());
    }
}
