using System.Runtime.CompilerServices;
using Modules.Records.Application.Release.Letters;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Modules.Records.UI.Printing;

/// <summary>
/// Draws a letter to the requester of a public records request (roadmap 3.4, post-MVP item 17) on a letter page: the
/// agency's heading, the date, who it is to, the request it answers, the paragraphs, and a blank line above the name and
/// title of who signs. Pure layout: <see cref="ReleaseLetterDocument"/> holds every word, and no word of a record is in it.
/// The footer of every page carries the letter's number and its output number, so a page found alone can be traced.
/// </summary>
public sealed class ReleaseLetterPdfDocument(ReleaseLetterDocument letter) : IDocument
{
    // Arimo is embedded in this assembly and registered by the citation document's static constructor.
    private const string FontFamily = "Arimo";

    static ReleaseLetterPdfDocument() => RuntimeHelpers.RunClassConstructor(typeof(CitationTexasPdfDocument).TypeHandle);

    private const float BodySize = 11f;
    private const float SmallSize = 8f;
    private const string Rule = "#9CA3AF";
    private const string Muted = "#4B5563";

    private readonly Image? _logo = LoadLogo(letter.Logo);

    /// <summary>A logo that will not decode is left off, so one bad upload never stops an agency's letters.</summary>
    private static Image? LoadLogo(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0) return null;
        try { return Image.FromBinaryData(bytes); }
        catch { return null; }
    }

    public DocumentMetadata GetMetadata() => new()
    {
        Title = letter.Footer,
        Author = letter.AgencyHeading,
        Subject = letter.ReferenceLines.Count > 0 ? letter.ReferenceLines[0] : letter.Footer,
    };

    public void Compose(IDocumentContainer container)
    {
        container.Page(page =>
        {
            page.Size(PageSizes.Letter);
            page.Margin(1, Unit.Inch);
            page.DefaultTextStyle(t => t.FontSize(BodySize).FontFamily(FontFamily).FontColor(Colors.Black).LineHeight(1.25f));

            page.Header().ShowOnce().Element(Header);
            page.Content().PaddingTop(18).Element(Content);
            page.Footer().Element(Footer);
        });
    }

    private void Header(IContainer c) => c.BorderBottom(1).BorderColor(Rule).PaddingBottom(6).Row(row =>
    {
        if (_logo is not null)
            row.ConstantItem(56).Height(48).Image(_logo).FitArea();
        row.RelativeItem().PaddingLeft(_logo is null ? 0 : 8).Column(col =>
        {
            col.Item().Text(letter.AgencyHeading).Bold().FontSize(14);
            if (letter.AgencyAddressLine is { } address)
                col.Item().Text(address).FontSize(9).FontColor(Muted);
        });
    });

    private void Content(IContainer c) => c.Column(col =>
    {
        col.Item().Text(letter.Date);

        col.Item().PaddingTop(16).Column(to =>
        {
            to.Item().Text(letter.RecipientName);
            foreach (var line in letter.AddressLines)
                to.Item().Text(line);
        });

        col.Item().PaddingTop(16).Column(re =>
        {
            foreach (var (line, index) in letter.ReferenceLines.Select((line, index) => (line, index)))
                re.Item().Text(index == 0 ? $"Re: {line}" : line).Bold();
        });

        col.Item().PaddingTop(16).Text($"Dear {letter.RecipientName}:");

        foreach (var (paragraph, index) in letter.Paragraphs.Select((paragraph, index) => (paragraph, index)))
        {
            col.Item().PaddingTop(10).Text(paragraph.Text);
            // A statement of estimated charges: the estimate's lines after the opening, before what the law has the letter say of them.
            if (index == 0 && letter.Fees is { } fees)
                col.Item().PaddingTop(12).Element(c => FeeTable(c, fees));
        }

        // Kept on one page: a signature is never alone at the top of the next.
        col.Item().ShowEntire().PaddingTop(18).Column(sign =>
        {
            sign.Item().Text("Sincerely,");
            // The blank line a signature goes on.
            sign.Item().PaddingTop(34).Width(220).LineHorizontal(0.75f).LineColor(Colors.Black);
            if (letter.SignerName is { } name)
                sign.Item().PaddingTop(3).Text(name);
            if (letter.SignerTitle is { } title)
                sign.Item().Text(title);
            sign.Item().Text(letter.AgencyHeading);
        });

        if (letter.Enclosures.Count > 0)
            col.Item().PaddingTop(16).Column(enclosed =>
            {
                foreach (var line in letter.Enclosures)
                    enclosed.Item().Text(line).FontSize(9.5f);
            });
    });

    private static void FeeTable(IContainer c, ReleaseLetterFeeTable fees) => c.Column(col =>
    {
        col.Item().Text(fees.Title).Bold();
        col.Item().PaddingTop(4).Table(t =>
        {
            t.ColumnsDefinition(cols =>
            {
                cols.RelativeColumn(5);
                cols.RelativeColumn(2);
                cols.RelativeColumn(3);
                cols.ConstantColumn(72);
            });
            t.Header(h =>
            {
                foreach (var (title, right) in new[] { ("Charge", false), ("How many", false), ("Rate", false), ("Amount", true) })
                {
                    var cell = h.Cell().BorderBottom(1).BorderColor(Colors.Black).PaddingVertical(3);
                    (right ? cell.AlignRight() : cell).Text(title).Bold().FontSize(9.5f);
                }
            });
            foreach (var row in fees.Rows)
            {
                t.Cell().BorderBottom(0.5f).BorderColor(Rule).PaddingVertical(3).PaddingRight(6).Column(what =>
                {
                    what.Item().Text(row.What).FontSize(9.5f);
                    if (row.Note is { } note)
                        what.Item().Text(note).FontSize(SmallSize).FontColor(Muted);
                });
                t.Cell().BorderBottom(0.5f).BorderColor(Rule).PaddingVertical(3).PaddingRight(6).Text(row.Quantity).FontSize(9.5f);
                t.Cell().BorderBottom(0.5f).BorderColor(Rule).PaddingVertical(3).PaddingRight(6).Text(row.Rate).FontSize(9.5f);
                t.Cell().BorderBottom(0.5f).BorderColor(Rule).PaddingVertical(3).AlignRight().Text(row.Amount).FontSize(9.5f);
            }
            t.Cell().ColumnSpan(3).PaddingVertical(4).AlignRight().PaddingRight(6).Text("Estimated total").Bold();
            t.Cell().PaddingVertical(4).AlignRight().Text(fees.Total).Bold();
        });
    });

    private void Footer(IContainer c) => c.BorderTop(1).BorderColor(Rule).PaddingTop(4).Row(row =>
    {
        row.RelativeItem().Text(letter.Footer).FontSize(SmallSize).FontColor(Muted);
        row.ConstantItem(90).AlignRight().Text(t =>
        {
            t.DefaultTextStyle(s => s.FontSize(SmallSize).FontColor(Muted));
            t.Span("Page ");
            t.CurrentPageNumber();
            t.Span(" of ");
            t.TotalPages();
        });
    });
}

/// <summary>Draws a letter when it is made final. Called inside that command, so a letter that cannot be drawn is never recorded as final.</summary>
public sealed class ReleaseLetterPdfRenderer : IReleaseLetterRenderer
{
    public byte[] Render(ReleaseLetterDocument document) => new ReleaseLetterPdfDocument(document).GeneratePdf();
}
