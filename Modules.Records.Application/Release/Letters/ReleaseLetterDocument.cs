using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Release.Letters;

/// <summary>
/// A letter to a requester as it is drawn (roadmap 3.4): the agency's heading, the date, who it is to, the request it
/// answers, the paragraphs in order, and who signs. It holds only what the request and the clerk say: no field of a record
/// is ever part of it.
/// </summary>
/// <param name="ReferenceLines">The request's number and date, and the clerk's line about what was asked.</param>
/// <param name="Paragraphs">The agency's opening, the fixed statements and what the clerk typed, then the closing.</param>
/// <param name="Footer">The letter's number and, once final, its output number.</param>
/// <param name="Fees">For a statement of estimated charges: the estimate's lines, printed as a table after the opening.</param>
public sealed record ReleaseLetterDocument(
    string AgencyHeading,
    byte[]? Logo,
    string? AgencyAddressLine,
    string Date,
    string RecipientName,
    IReadOnlyList<string> AddressLines,
    IReadOnlyList<string> ReferenceLines,
    IReadOnlyList<ReleaseLetterParagraph> Paragraphs,
    string? SignerName,
    string? SignerTitle,
    IReadOnlyList<string> Enclosures,
    string Footer,
    ReleaseLetterFeeTable? Fees = null)
{
    /// <summary>Every line of the letter in reading order: what a test, or a reader without the PDF, reads.</summary>
    public IEnumerable<string> Lines()
    {
        yield return AgencyHeading;
        if (!string.IsNullOrWhiteSpace(AgencyAddressLine)) yield return AgencyAddressLine;
        yield return Date;
        yield return RecipientName;
        foreach (var line in AddressLines) yield return line;
        foreach (var line in ReferenceLines) yield return line;
        foreach (var (paragraph, index) in Paragraphs.Select((p, i) => (p, i)))
        {
            yield return paragraph.Text;
            if (index == 0 && Fees is not null)
                foreach (var line in Fees.Lines()) yield return line;
        }
        if (!string.IsNullOrWhiteSpace(SignerName)) yield return SignerName;
        if (!string.IsNullOrWhiteSpace(SignerTitle)) yield return SignerTitle;
        foreach (var line in Enclosures) yield return line;
        yield return Footer;
    }

    /// <summary>
    /// The SHA-256, hex, of what somebody read before making the letter final: every line but the date and the footer, which that step
    /// sets. A letter is made final only as it was read, so the agency's wording, heading or signer changed meanwhile is seen first.
    /// </summary>
    public string TextFingerprint()
    {
        string[] parts =
        [
            AgencyHeading, AgencyAddressLine ?? "", RecipientName, Joined(AddressLines), Joined(ReferenceLines), Joined(Paragraphs.Select(p => p.Text)),
            SignerName ?? "", SignerTitle ?? "", Joined(Enclosures),
            // Nothing is added for a letter without a table, so the fingerprints of the other letters are what they were.
            .. Fees is null ? Array.Empty<string>() : [Joined(Fees.Lines())],
        ];
        return ReleaseCopyFile.HashOf(System.Text.Encoding.UTF8.GetBytes(string.Join("\u001e", parts)));

        static string Joined(IEnumerable<string> lines) => string.Join("\u001f", lines);
    }
}

/// <summary>One line of an estimate as a statement letter prints it.</summary>
/// <param name="Note">Why the law changed the line, and the clerk's words about it.</param>
public sealed record ReleaseLetterFeeRow(string What, string Quantity, string Rate, string Amount, string? Note);

/// <summary>The lines of the estimate a statement letter carries, and their total.</summary>
/// <param name="Title">The estimate's number, above the table.</param>
public sealed record ReleaseLetterFeeTable(string Title, IReadOnlyList<ReleaseLetterFeeRow> Rows, string Total)
{
    public IEnumerable<string> Lines()
    {
        yield return Title;
        foreach (var row in Rows)
            yield return string.Join(" | ", new[] { row.What, row.Quantity, row.Rate, row.Amount, row.Note }.Where(part => !string.IsNullOrWhiteSpace(part)));
        yield return $"Estimated total: {Total}";
    }
}

/// <summary>
/// The estimate a statement of estimated charges carries, and the statement it updates, as the letter reads them. Null for
/// every other letter, and for one whose estimate is no longer tied to it (the letter was thrown away).
/// </summary>
/// <param name="OfRequest">Every cost statement of the request, the two among them.</param>
public sealed record ReleaseLetterFees(ReleaseFeeStatement Estimate, ReleaseFeeStatement? Replaced, IReadOnlyList<ReleaseFeeStatement> OfRequest)
{
    /// <summary>Why the letter no longer says what is so, once another estimate went out; null when it does.</summary>
    public ReleaseLetterGap? WhyOld(ReleaseRequest request) => Estimate.IsDraft ? Estimate.WhyLetterOld(request, OfRequest) : null;

    public ReleaseFeeStatementFacts Facts(ReleaseRequest request) => new(
        Estimate.TotalCents, Estimate.LessCostlyWay,
        Replaced is null ? null : ReleaseFeeStatements.FormatNumber(request.DisplayNumber, Replaced.Sequence), Replaced?.SentOn, Replaced?.TotalCents);

    public ReleaseLetterFeeTable Table(ReleaseRequest request) => new(
        $"Estimate {ReleaseFeeStatements.FormatNumber(request.DisplayNumber, Estimate.Sequence)}",
        Estimate.Lines.OrderBy(l => l.Position).Select(l => new ReleaseLetterFeeRow(
            ReleaseFees.LineText(l.Kind, l.Purpose), ReleaseFees.QuantityText(l.Kind, l.Quantity), ReleaseFees.RateText(l.Kind, l.RateCents),
            ReleaseFees.Money(l.AmountCents),
            string.Join(" ", new[] { l.Rule, l.Note }.Where(part => !string.IsNullOrWhiteSpace(part))) is { Length: > 0 } note ? note : null)).ToList(),
        ReleaseFees.Money(Estimate.TotalCents));

    /// <summary>
    /// Reads the estimate of a statement letter with its lines, and the statement it updates. <paramref name="tracked"/>: for a
    /// step that changes the estimate with the letter (sent, thrown away).
    /// </summary>
    public static async Task<ReleaseLetterFees?> ReadAsync(
        Abstractions.IApplicationDbContext db, ReleaseLetter letter, bool tracked, CancellationToken cancellationToken)
    {
        if (letter.Kind != ReleaseLetters.CostStatement || letter.FeeStatementId is not { } id)
            return null;
        var query = db.ReleaseFeeStatements.Include(s => s.Lines).Where(s => s.RequestId == letter.RequestId).OrderBy(s => s.Sequence);
        var statements = await (tracked ? query : query.AsNoTracking()).ToListAsync(cancellationToken);
        var estimate = statements.FirstOrDefault(s => s.Id == id);
        return estimate is null || estimate.LetterId != letter.Id
            ? null
            : new ReleaseLetterFees(estimate, statements.FirstOrDefault(s => s.Id == estimate.ReplacesStatementId), statements);
    }
}

/// <summary>
/// Draws a letter: the host renders the document to the PDF that is stored when the letter is made final. Called inside
/// that command, before the save, so a letter that cannot be drawn is never recorded as final.
/// </summary>
public interface IReleaseLetterRenderer
{
    byte[] Render(ReleaseLetterDocument document);
}

/// <summary>Who signs a letter, as it prints them.</summary>
public sealed record ReleaseLetterSigner(string? Name, string? Title);

/// <summary>What the agency puts at the top of every letter.</summary>
public sealed record ReleaseLetterHead(string Heading, byte[]? Logo, string? AddressLine);

/// <summary>Composes the document of a letter, draft or final, from the letter, its request and the agency's wording.</summary>
internal static class ReleaseLetterComposer
{
    public static ReleaseLetterDocument Compose(
        ReleaseLetter letter, ReleaseRequest request, StateProfile state, ReleaseLetterHead head, (string Opening, string Closing) wording,
        ReleaseLetterSigner signer, DateOnly letterDate, string? outputNumber, ReleaseLetterFees? fees = null)
    {
        var paragraphs = new List<ReleaseLetterParagraph> { new(wording.Opening, Fixed: false) };
        paragraphs.AddRange(ReleaseLetters.Statements(letter.Kind, state, letter.FactsWith(request, fees?.Facts(request)), letter.TypedParagraph));
        paragraphs.Add(new(wording.Closing, Fixed: false));

        var reference = new List<string>
        {
            $"Request {request.DisplayNumber}, received {ReleaseLetters.Day(request.ReceivedOn)}",
        };
        if (!string.IsNullOrWhiteSpace(letter.About))
            reference.Add($"About: {letter.About}");

        var number = ReleaseLetters.FormatNumber(request.DisplayNumber, letter.Sequence);
        return new ReleaseLetterDocument(
            head.Heading, head.Logo, string.IsNullOrWhiteSpace(head.AddressLine) ? null : head.AddressLine.Trim(),
            ReleaseLetters.Day(letterDate),
            letter.RecipientName,
            (letter.Address ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            reference,
            paragraphs.Where(p => !string.IsNullOrWhiteSpace(p.Text)).ToList(),
            signer.Name, signer.Title,
            letter.Kind == ReleaseLetters.RulingNotice && letter.EnclosureConfirmed
                ? ["Enclosure: copy of this office's written communication to the Attorney General"]
                : [],
            outputNumber is null ? $"Letter {number} (draft)" : $"Letter {number}. Output {outputNumber}.",
            fees?.Table(request));
    }
}
