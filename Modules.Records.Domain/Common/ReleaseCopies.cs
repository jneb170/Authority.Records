using System.Globalization;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Common;

/// <summary>The vocabulary of release copies (roadmap 1.19, <c>Documents/specs/1.19-records-release.md</c>).</summary>
public static class ReleaseCopies
{
    /// <summary>The record types a request may name and a copy may be made of (decision D22: incidents in this item).</summary>
    public const string IncidentRecord = "Incident";

    public static readonly IReadOnlyList<string> RecordTypes = [IncidentRecord];

    // ---- Kinds (D11) ----

    /// <summary>The front-page basic information about a crime and its arrests (Texas: Gov't Code 552.108(c)).</summary>
    public const string BasicInformation = "BasicInformation";

    /// <summary>The whole report, each element decided.</summary>
    public const string Report = "Report";

    public static readonly IReadOnlyList<string> Kinds = [BasicInformation, Report];

    // ---- Status ----

    public const string Draft = "Draft";
    public const string Issued = "Issued";
    public const string Discarded = "Discarded";

    public static readonly IReadOnlyList<string> Statuses = [Draft, Issued, Discarded];

    // ---- Decisions and confirmations ----

    public const string Included = "Included";
    public const string Withheld = "Withheld";

    public const string AgeConfirmation = "Age";
    public const string LocationConfirmation = "Location";

    public const int NoteMaxLength = 500;

    /// <summary>
    /// The one element that stands for a whole section the preparer cannot read (D22): its own elements' keys start with
    /// the prefix, e.g. <c>person.</c> under <c>persons</c>.
    /// </summary>
    public const string PersonsSection = "persons";
    public const string ArrestsSection = "arrests";
    public const string NarrativesSection = "narratives";

    /// <summary>The section placeholder an element's key falls under, or null for an element no placeholder hides.</summary>
    public static string? SectionOf(string elementKey) =>
        elementKey.StartsWith("person.", StringComparison.Ordinal) ? PersonsSection
        : elementKey.StartsWith("arrest.", StringComparison.Ordinal) ? ArrestsSection
        : elementKey.StartsWith("narrative.", StringComparison.Ordinal) ? NarrativesSection
        : null;

    /// <summary>An element key ("person.{id}.contact") and a confirmation key ("arrest.{id}") fit in this.</summary>
    public const int ElementKeyMaxLength = 100;
    public const int MaxSpansPerElement = 200;

    /// <summary>The copy's number as printed: the request's number and the copy's sequence, e.g. <c>R-2026-000012-2</c>.</summary>
    public static string FormatNumber(int year, long number, int sequence) => $"{ReleaseRequests.FormatNumber(year, number)}-{sequence}";

    public static string FormatSpans(IEnumerable<ReleaseClerkSpan> spans) =>
        string.Join(";", spans.OrderBy(s => s.Start).Select(s =>
            string.Create(CultureInfo.InvariantCulture, $"{s.Start}:{s.Length}:{s.ReasonCode}")));

    public static IReadOnlyList<ReleaseClerkSpan> ParseSpans(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return [];
        var spans = new List<ReleaseClerkSpan>();
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = part.Split(':', 3);
            if (fields.Length == 3
                && int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var start)
                && int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var length))
                spans.Add(new ReleaseClerkSpan(start, length, fields[2]));
        }
        return spans;
    }
}
