using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Common;

/// <summary>A part of a text a court order takes out, by where it starts and how long it is.</summary>
public readonly record struct CourtOrderTextSpan(int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>
/// The free-text review of a court order (roadmap 1.20 PR 5a, decision D23): what a person decided about one text of a record that
/// stays, and how what they marked is taken out of it. Pure, so that the review, the executor and the check after a restore do the
/// same thing to the same text.
/// </summary>
public static class CourtOrderTexts
{
    /// <summary>What stands in a text where the person was.</summary>
    public const string Mark = "[redacted]";

    public const string InvalidCode = "court-order.text";
    public const string UnreviewedCode = "court-order.text-unreviewed";

    /// <summary>The marked spans are replaced by <see cref="Mark"/> when the order is carried out.</summary>
    public const string Redact = "Redact";

    /// <summary>Somebody read the text, and nothing in it speaks of the person.</summary>
    public const string NoReference = "NoReference";

    /// <summary>The records request the text is of was made by the person about the removed record, and goes whole.</summary>
    public const string DeleteRequest = "DeleteRequest";

    /// <summary>Somebody opened a file on a report the person is taken out of: it does not show them or speak of them, and stays.</summary>
    public const string KeepFile = "KeepFile";

    /// <summary>The file shows the person, or speaks of them, and is deleted when the order is carried out.</summary>
    public const string DeleteFile = "DeleteFile";

    /// <summary>
    /// Beside a seal (amendment B8): the text's record is sealed too. It becomes a line of the order, and the scope opens again (D8).
    /// </summary>
    public const string JoinScope = "JoinScope";

    /// <summary>
    /// Beside a seal (amendment B8): the text speaks of the person, or may, and stays as it is on a record everybody reads. Nothing is taken out of
    /// it, since a lift could not give it back. The order keeps the count.
    /// </summary>
    public const string LeftAsItIs = "LeftAsItIs";

    public static readonly IReadOnlyList<string> Decisions = [Redact, NoReference, DeleteRequest, KeepFile, DeleteFile, JoinScope, LeftAsItIs];

    /// <summary>
    /// On the copy of a sealed record for an inspector who is not a criminal justice agency (B12): the text is printed as it is, but for what is kept from every such
    /// reader. The record is never changed by an answer for that copy, so its three answers are none of <see cref="Decisions"/>, which the executor reads.
    /// </summary>
    public const string PrintWhole = "PrintWhole";

    /// <summary>On the same copy: the text is printed without what somebody marked in it, besides what is kept from every such reader.</summary>
    public const string PrintMarked = "PrintMarked";

    /// <summary>On the same copy: the text is left off.</summary>
    public const string PrintNone = "PrintNone";

    /// <summary>What can be said of a text of a record that is printed for an inspector who is not a criminal justice agency.</summary>
    public static readonly IReadOnlyList<string> InspectionDecisions = [PrintWhole, PrintMarked, PrintNone];

    /// <summary>Whether a decision is about parts of the text, which somebody marks.</summary>
    public static bool TakesMarks(string decision) => decision is Redact or PrintMarked;

    /// <summary>What can be said of a text beside a record an order seals: nothing that changes it.</summary>
    public static readonly IReadOnlyList<string> DecisionsBesideSeal = [NoReference, JoinScope, LeftAsItIs];

    /// <summary>
    /// Whether a decision beside a seal lets the order be carried out. One that puts the text's record on the order does not: once it is a line the text
    /// is no longer beside the seal, and until then it waits.
    /// </summary>
    public static bool AnswersBesideSeal(string decision) => decision is NoReference or LeftAsItIs;

    /// <summary>How many spans one text can carry: more than a person marks by hand, and a bound on what is stored.</summary>
    public const int MaxSpans = 1000;

    /// <summary>SHA-256 of the text, in hexadecimal: whether it is still the text somebody read, or the one a redaction left.</summary>
    public static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>
    /// What a decision to delete a records request is about: who made it, and what they asked. Somebody else's name on it since makes it
    /// another request.
    /// </summary>
    public static string DigestOfRequest(string requesterName, string description) => Digest($"{requesterName}\n{description}");

    /// <summary>Which file a decision is about: where it is kept, and what was in it when it was stored.</summary>
    public static string DigestOfFile(string storageKey, string sha256) => Digest($"{storageKey}\n{sha256}");

    /// <summary>
    /// The spans in order, those that touch or overlap made one, and none that cuts a character in two. Refused when there is none, or
    /// one that is not inside the text.
    /// </summary>
    public static IReadOnlyList<CourtOrderTextSpan> Normalize(string text, IReadOnlyCollection<CourtOrderTextSpan> spans)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (spans.Count is 0 or > MaxSpans)
            throw new DomainException(InvalidCode, "Mark what is to be taken out of the text.");
        var result = new List<CourtOrderTextSpan>();
        foreach (var span in spans.OrderBy(s => s.Start).ThenBy(s => s.Length))
        {
            // By subtraction: a start and a length that add up past the largest number must not pass.
            if (span.Start < 0 || span.Length <= 0 || span.Start >= text.Length || span.Length > text.Length - span.Start)
                throw new DomainException(InvalidCode, "A mark is not inside the text. Read it again.");
            var start = char.IsLowSurrogate(text[span.Start]) && span.Start > 0 ? span.Start - 1 : span.Start;
            var end = span.End < text.Length && char.IsLowSurrogate(text[span.End]) ? span.End + 1 : span.End;
            if (result.Count > 0 && start <= result[^1].End)
                result[^1] = result[^1] with { Length = Math.Max(end, result[^1].End) - result[^1].Start };
            else
                result.Add(new CourtOrderTextSpan(start, end - start));
        }
        return result;
    }

    /// <summary>
    /// The text with every span replaced by <see cref="Mark"/>, or null when the spans are not ones <see cref="Normalize"/> gives for
    /// a text of this length: another text than the one they were marked in.
    /// </summary>
    public static string? Apply(string text, IReadOnlyList<CourtOrderTextSpan> spans)
    {
        var result = new StringBuilder(text.Length);
        var at = 0;
        foreach (var span in spans)
        {
            if (span.Start < at || span.Length <= 0 || span.Start > text.Length || span.Length > text.Length - span.Start)
                return null;
            result.Append(text, at, span.Start - at).Append(Mark);
            at = span.End;
        }
        return result.Append(text, at, text.Length - at).ToString();
    }

    /// <summary>
    /// Refuses a redaction its own field cannot hold: longer than the column (a mark can be longer than what it replaces), or, in a
    /// field the system keeps as JSON, one that cuts through its structure and would leave a value nothing can read.
    /// </summary>
    public static void EnsureStorable(string text, string redacted, int? maxLength)
    {
        if (maxLength is { } max && redacted.Length > max)
            throw new DomainException(InvalidCode, $"The text would be longer than its field holds ({max} characters). Take out more around the marks.");
        if (IsStructured(text) && !IsStructured(redacted))
            throw new DomainException(InvalidCode, "This field is kept in a fixed form. Mark inside its quoted values only.");
    }

    private static bool IsStructured(string text)
    {
        if (text.AsSpan().TrimStart() is not ['{' or '[', ..])
            return false;
        try
        {
            using var _ = JsonDocument.Parse(text);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>The spans as they are stored: <c>12:4,30:6</c>.</summary>
    public static string Write(IEnumerable<CourtOrderTextSpan> spans) =>
        string.Join(',', spans.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Start}:{s.Length}")));

    /// <summary>The spans <see cref="Write"/> stored, or null when it is not something it writes.</summary>
    public static IReadOnlyList<CourtOrderTextSpan>? Read(string? spans)
    {
        if (string.IsNullOrEmpty(spans))
            return [];
        var result = new List<CourtOrderTextSpan>();
        foreach (var part in spans.Split(','))
        {
            var at = part.IndexOf(':', StringComparison.Ordinal);
            if (at <= 0 || !int.TryParse(part.AsSpan(0, at), NumberStyles.None, CultureInfo.InvariantCulture, out var start)
                || !int.TryParse(part.AsSpan(at + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var length) || length == 0
                || (result.Count > 0 && start <= result[^1].End) || start > int.MaxValue - length)
                return null;
            result.Add(new CourtOrderTextSpan(start, length));
        }
        return result;
    }
}
