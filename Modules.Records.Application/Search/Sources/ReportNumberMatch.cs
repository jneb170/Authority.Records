namespace Modules.Records.Application.Search.Sources;

/// <summary>
/// How a report's numbers are matched (roadmap 1.14, D8, D10, A5): the whole token, lower-cased on both sides and
/// escaped, as an exact number, a prefix or a contained run, and the term as a record number. A token of one or two
/// characters is matched only as a prefix, never as a contained run, which no trigram serves (A5); the validator lets
/// such a token through only as a record number, so this is a guard.
/// </summary>
internal sealed record ReportNumberMatch(string Exact, string Prefix, string Pattern, long RecordNumber, bool RecordNumberOnly)
{
    /// <summary>No record has this number: the record-number branch of a term that is not one matches nothing.</summary>
    public const long NoRecordNumber = -1;

    public static ReportNumberMatch For(SearchTerm term)
    {
        var exact = SearchText.Lower(term.Token);
        var prefix = SearchText.StartsWith(exact);
        return new ReportNumberMatch(
            exact,
            prefix,
            exact.Length >= 3 ? SearchText.Contains(exact) : prefix,
            term.RecordNumber ?? NoRecordNumber,
            term.IsRecordNumberOnly);
    }

    /// <summary>What a number of the record matched, best first, for the row's "matched on".</summary>
    public string MatchedOn(long recordNumber, params (string Label, string? Number)[] numbers)
    {
        if (recordNumber == RecordNumber)
            return "Record number";
        foreach (var (label, number) in numbers)
            if (number is not null && SearchText.Lower(number) == Exact)
                return label;
        foreach (var (label, number) in numbers)
            if (number is not null && SearchText.Lower(number).StartsWith(Exact, StringComparison.Ordinal))
                return label;
        foreach (var (label, number) in numbers)
            if (number is not null && SearchText.Lower(number).Contains(Exact, StringComparison.Ordinal))
                return label;
        return numbers.Length > 0 ? numbers[0].Label : "Record number";
    }

    /// <summary>The record's number as the agency writes it, else "#" and its record number.</summary>
    public static string Title(string? number, long recordNumber) =>
        string.IsNullOrWhiteSpace(number) ? $"#{recordNumber}" : number;
}
