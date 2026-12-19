using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Reports;

/// <summary>
/// What a report run answers (roadmap 1.21, <c>Documents/specs/1.21-reports.md</c>, "Application Layer"): a table of
/// measures, row by row and, where the report has one, column by column (periods or areas), with the totals, the
/// comparisons (D4) and what every output states about how it counts (<see cref="ReportMetadata"/>). A standard report, a
/// saved or builder report, and their prints and files are all drawn from it.
/// </summary>
/// <remarks>
/// It names no record: a cell's records are its drill-down (D19), audited as a list of what was shown. Its audit row
/// is a <see cref="AuditKind.Report"/> (D30), which this type describes through <see cref="IAuditReportSummary"/>.
/// </remarks>
public sealed record ReportResult : IAuditReportSummary
{
    public required ReportMetadata Metadata { get; init; }

    /// <summary>The measures shown, in the order their cells take under each column (D1).</summary>
    public IReadOnlyList<ReportMeasureColumn> Measures { get; init; } = [];

    /// <summary>The column dimension's values in order (periods or areas); empty when the table has one column per measure.</summary>
    public IReadOnlyList<ReportHeading> Columns { get; init; } = [];

    /// <summary>The rows in the report's order, which is never by count where D16 forbids ranking.</summary>
    public IReadOnlyList<ReportRow> Rows { get; init; } = [];

    /// <summary>The totals, or null where a total would mislead (a breakdown whose rows overlap says so in its metadata).</summary>
    public ReportRow? Total { get; init; }

    /// <summary>
    /// The run as its audit row records it: every cell shown counts, the totals' included, and the suppressed ones (D43,
    /// only ever in a public output) are counted apart.
    /// </summary>
    public AuditReportSummary GetAuditReportSummary()
    {
        var cells = Rows.Append(Total).OfType<ReportRow>().SelectMany(r => r.Cells).ToList();
        return new(
            Metadata.DefinitionKey,
            Metadata.SavedReportId,
            Metadata.DefinitionVersion,
            Metadata.Audience,
            Metadata.From,
            Metadata.To,
            Metadata.AsOfUtc,
            Metadata.RecordsCounted,
            cells.Count,
            cells.Count(c => c.Suppressed));
    }
}

/// <summary>
/// What every output of a run states (D1, D2, D3, D4, D11, D34): which definition ran, for whom, as of when, over which
/// period, how each measure counts, and what was left out and why.
/// </summary>
public sealed record ReportMetadata
{
    /// <summary>The built-in definition's key (a standard report, the analytics summary); null for a saved or builder report.</summary>
    public string? DefinitionKey { get; init; }

    /// <summary>The built-in definition's version, or the saved report's version, at the run.</summary>
    public int? DefinitionVersion { get; init; }

    /// <summary>The saved report that ran; null for any other.</summary>
    public Guid? SavedReportId { get; init; }

    public required string Title { get; init; }

    public ReportAudience Audience { get; init; } = ReportAudience.Internal;

    /// <summary>The moment the figures are as of. There is no cache: it is the moment of the run (D34).</summary>
    public required DateTime AsOfUtc { get; init; }

    /// <summary>The first day of the period as applied (a relative period resolved), an agency-local date.</summary>
    public required DateOnly From { get; init; }

    /// <summary>The last day of the period as applied, included.</summary>
    public required DateOnly To { get; init; }

    public ReportComparison Comparison { get; init; } = ReportComparison.None;

    /// <summary>"How this is counted" for each measure, shown on screen and printed on every output (D1).</summary>
    public IReadOnlyList<ReportCountingNote> HowCounted { get; init; } = [];

    /// <summary>The period ends within the last 30 days, so recent reports are still being written, reviewed and classified (D4).</summary>
    public bool Provisional { get; init; }

    /// <summary>Records are queued for the report facts, so the figures are being refreshed (D34).</summary>
    public bool Refreshing { get; init; }

    /// <summary>How many records the figures count, each once.</summary>
    public int RecordsCounted { get; init; }

    /// <summary>Of those, how many are dated by their reported (else entered) date because their occurrence is unknown (D3, NIBRS DE 3).</summary>
    public int DateEstimated { get; init; }

    /// <summary>Of those, how many were reopened or amended and are waiting for review again (D2).</summary>
    public int WaitingForReview { get; init; }

    /// <summary>What the result leaves out, and why: a record type the reader cannot read is withheld, never shown as zero (D11).</summary>
    public IReadOnlyList<ReportWithheld> NotIncluded { get; init; } = [];

    /// <summary>
    /// The lines every output of the run carries, in order: the internal line every internal output carries for every
    /// reader ("Counts include only the records you may open.", D10), then what the report itself must say (D7's mixed
    /// cohorts, D16's caption).
    /// </summary>
    public IReadOnlyList<string> Captions { get; init; } = [];

    /// <summary>What the rows are, as the run applied the report's choice (<see cref="ReportParameters.Rows"/>).</summary>
    public string? Rows { get; init; }

    /// <summary>What the columns are, as applied (<see cref="ReportParameters.Columns"/>); "none" for one column per measure.</summary>
    public string? Columns { get; init; }

    /// <summary>The period grouping the columns use, when they are periods (D3).</summary>
    public ReportPeriodGrouping? Grouping { get; init; }

    /// <summary>Which date places a record in the period, as applied (D3); null for a figure at the time of the run.</summary>
    public ReportDateBasis? DateBasis { get; init; }

    /// <summary>The rows overlap (one record in several rows), so they sum to more than the total, and the output says so.</summary>
    public bool RowsOverlap { get; init; }
}

/// <summary>One measure's "How this is counted" text (D1).</summary>
public sealed record ReportCountingNote(string Measure, string Text);

/// <summary>A part of the result left out (D11): what it is ("Arrests") and why ("no permission").</summary>
public sealed record ReportWithheld(string What, string Reason);

/// <summary>A measure shown in the result: its key in the measure catalog, its title and its unit (D1).</summary>
public sealed record ReportMeasureColumn(string Key, string Title, string Unit);

/// <summary>One value of a dimension, as a row or column heading: its key (what drill-down names) and its label.</summary>
public sealed record ReportHeading(string Key, string Label);

/// <summary>One row: its dimension value and its cells, one per measure and column.</summary>
public sealed record ReportRow(string Key, string Label, IReadOnlyList<ReportCell> Cells);

/// <summary>
/// One figure: a measure's value for a row and column. A null <see cref="Value"/> is a figure the reader may not see,
/// withheld (D11) or suppressed (<see cref="Suppressed"/>, D43), never a zero.
/// </summary>
/// <param name="Measure">The measure's key.</param>
/// <param name="Column">The column's key, or null in a table with one column per measure.</param>
/// <param name="Value">A count, or a median, percentile or rate where the measure is one.</param>
public sealed record ReportCell(string Measure, string? Column, decimal? Value)
{
    /// <summary>The same figure for the prior period of the same length, when compared (D4).</summary>
    public ReportComparisonValue? PriorPeriod { get; init; }

    /// <summary>The same figure for the same period last year, when compared (D4).</summary>
    public ReportComparisonValue? SamePeriodLastYear { get; init; }

    /// <summary>
    /// Suppressed under the small-number rules of a public output (D43): its value is null, and so are its comparisons,
    /// since a prior figure and a percent change would give the value back.
    /// </summary>
    public bool Suppressed { get; init; }
}

/// <summary>
/// A figure in a comparison period, and the percent change to the run's: null where it is not shown, which is when the
/// earlier figure is under 10 (D4).
/// </summary>
public sealed record ReportComparisonValue(decimal? Value, decimal? PercentChange);
