using System.Globalization;

namespace Modules.Records.Domain.Common;

/// <summary>
/// The vocabulary of the outputs that leave the agency (roadmap 1.21, <c>Documents/specs/1.21-reports.md</c>, D37 to D43):
/// the media blotter and public statistics, prepared by one person and issued by another (D40). Each value is stored as
/// written, so a stored output reads the same after the code changes.
/// </summary>
public static class PublicOutputs
{
    // ---- Kinds: the output log's types (RecordOutputs.PublicReleaseTypes) ----

    public const string MediaBlotter = RecordOutputs.MediaBlotter;
    public const string PublicStatistics = RecordOutputs.PublicStatistics;

    public static readonly IReadOnlyList<string> Kinds = [MediaBlotter, PublicStatistics];

    // ---- A prepared output's status ----

    /// <summary>Prepared and waiting for issue.</summary>
    public const string Prepared = "Prepared";

    /// <summary>Issued: it left the agency, so it never changes again.</summary>
    public const string Issued = "Issued";

    public static readonly IReadOnlyList<string> Statuses = [Prepared, Issued];

    // ---- What the preparer decided about a held row (D39(c)) ----

    /// <summary>The preparer confirmed that a person whose age is unknown was not under the age at the time.</summary>
    public const string AgeConfirmed = "AgeConfirmed";

    /// <summary>The preparer left a held row off the blotter.</summary>
    public const string LeftOut = "LeftOut";

    public static readonly IReadOnlyList<string> Decisions = [AgeConfirmed, LeftOut];

    // ---- Periods of public statistics: complete calendar periods only (D41) ----

    public const string Month = "Month";
    public const string Quarter = "Quarter";
    public const string Year = "Year";

    public static readonly IReadOnlyList<string> Periods = [Month, Quarter, Year];

    // ---- Limits ----

    public const int KindMaxLength = 20;
    public const int TableMaxLength = 40;
    public const int PeriodMaxLength = 10;

    /// <summary>A held row's or a person's key (<c>incident.{id}</c>, <c>person.{id}.child</c>).</summary>
    public const int KeyMaxLength = 200;

    /// <summary>A cell's row or column key in a public table.</summary>
    public const int CellKeyMaxLength = 100;

    /// <summary>The most decisions one prepare records: a blotter is one day, so this is far above any day's held people.</summary>
    public const int MaxDecisions = 500;

    /// <summary>The hex SHA-256 of a fingerprint or a file.</summary>
    public const int Sha256Length = 64;

    /// <summary>"Media blotter", "Public statistics".</summary>
    public static string Label(string kind) => RecordOutputs.Label(kind);

    /// <summary>The first and last day of the calendar period of <paramref name="period"/> that holds <paramref name="day"/>.</summary>
    public static (DateOnly Start, DateOnly End) CalendarPeriod(string period, DateOnly day) => period switch
    {
        Month => (new DateOnly(day.Year, day.Month, 1), new DateOnly(day.Year, day.Month, 1).AddMonths(1).AddDays(-1)),
        Quarter => (new DateOnly(day.Year, (day.Month - 1) / 3 * 3 + 1, 1), new DateOnly(day.Year, (day.Month - 1) / 3 * 3 + 1, 1).AddMonths(3).AddDays(-1)),
        Year => (new DateOnly(day.Year, 1, 1), new DateOnly(day.Year, 12, 31)),
        _ => throw new ArgumentException($"'{period}' is not a period of public statistics.", nameof(period)),
    };

    /// <summary>True when <paramref name="start"/> to <paramref name="end"/> is exactly one calendar month, quarter or year (D41).</summary>
    public static bool IsCalendarPeriod(string period, DateOnly start, DateOnly end) =>
        Periods.Contains(period) && CalendarPeriod(period, start) == (start, end);

    /// <summary>How a period is named on an output and in the log: "March 2026", "Q1 2026", "2026".</summary>
    public static string PeriodLabel(string period, DateOnly start) => period switch
    {
        Month => start.ToString("MMMM yyyy", CultureInfo.InvariantCulture),
        Quarter => $"Q{(start.Month - 1) / 3 + 1} {start.Year.ToString(CultureInfo.InvariantCulture)}",
        _ => start.Year.ToString(CultureInfo.InvariantCulture),
    };
}
