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
    string Footer)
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
        foreach (var paragraph in Paragraphs) yield return paragraph.Text;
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
        ];
        return ReleaseCopyFile.HashOf(System.Text.Encoding.UTF8.GetBytes(string.Join("\u001e", parts)));

        static string Joined(IEnumerable<string> lines) => string.Join("\u001f", lines);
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
        ReleaseLetterSigner signer, DateOnly letterDate, string? outputNumber)
    {
        var paragraphs = new List<ReleaseLetterParagraph> { new(wording.Opening, Fixed: false) };
        paragraphs.AddRange(ReleaseLetters.Statements(letter.Kind, state, letter.FactsWith(request), letter.TypedParagraph));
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
            outputNumber is null ? $"Letter {number} (draft)" : $"Letter {number}. Output {outputNumber}.");
    }
}
