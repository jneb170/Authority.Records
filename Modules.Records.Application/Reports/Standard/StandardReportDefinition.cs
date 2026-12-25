using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Reports.Measures;

namespace Modules.Records.Application.Reports.Standard;

/// <summary>One choice a report offers for its rows, columns, measure or split, and the permission it needs beyond the report's own.</summary>
public sealed record ReportChoice(string Key, string Label, string? Permission = null);

/// <summary>
/// A built-in report (roadmap 1.21, D14): a key and a version, the question it answers, and the choices it offers, each
/// from the measure catalog (D1). None is editable; the builder (PR 7) will copy one with "Save as".
/// </summary>
public sealed record StandardReportDefinition
{
    public required string Key { get; init; }

    /// <summary>Raised whenever what the report counts or shows changes, so an audit row names what ran (D30).</summary>
    public required int Version { get; init; }

    public required string Title { get; init; }
    public required string Question { get; init; }

    /// <summary>The permission that reads the report's records (D11); a reader without it does not see the report.</summary>
    public required string ReadPermission { get; init; }

    /// <summary>Any further permission the whole report needs (D16: <c>reports.officer</c>).</summary>
    public string? AlsoNeeds { get; init; }

    public required IReadOnlyList<ReportChoice> Rows { get; init; }
    public required IReadOnlyList<ReportChoice> Columns { get; init; }
    public required IReadOnlyList<ReportChoice> Measures { get; init; }
    public IReadOnlyList<ReportChoice> Splits { get; init; } = [];

    public IReadOnlyList<ReportDateBasis> DateBases { get; init; } = [];

    /// <summary>The grouping of a period column when none is chosen.</summary>
    public ReportPeriodGrouping DefaultGrouping { get; init; } = ReportPeriodGrouping.Month;

    /// <summary>Whether the report takes an area filter (D6).</summary>
    public bool TakesAreas { get; init; }

    /// <summary>The agency's layers its area filter takes beside ZIP codes and cities, once a run or the catalog has read them (1.12, D24).</summary>
    public IReadOnlyList<ReportAreaLayer> AreaLayers { get; init; } = [];

    /// <summary>What the code filter means for the report, or null where it takes none.</summary>
    public string? CodesAre { get; init; }

    public string DefaultRows => Rows[0].Key;
    public string DefaultColumns => Columns[0].Key;
    public string DefaultMeasure => Measures[0].Key;
}

/// <summary>The choices a run applied: the parameters' own, or the report's defaults.</summary>
public sealed record ReportChoices(
    string Rows, string Columns, string Measure, string? Split, ReportDateBasis? DateBasis, ReportPeriodGrouping? Grouping)
{
    public static ReportChoices For(StandardReportDefinition report, ReportParameters parameters) => new(
        parameters.Rows ?? report.DefaultRows,
        parameters.Columns ?? report.DefaultColumns,
        parameters.Measure ?? report.DefaultMeasure,
        parameters.Split,
        report.DateBases.Count == 0 ? null : parameters.DateBasis ?? report.DateBases[0],
        (parameters.Columns ?? report.DefaultColumns) == ReportDimensions.Period ? parameters.Grouping ?? report.DefaultGrouping : null);
}

/// <summary>The keys of the dimensions reports offer as rows and columns; an agency's own layers have theirs (<see cref="ReportAreaLayer.Key"/>).</summary>
public static class ReportDimensions
{
    public const string None = "none";
    public const string Period = "period";
    public const string Zip = "zip";
    public const string City = "city";
    public const string Category = "category";
    public const string Code = "code";
    public const string CrimeAgainst = "crime-against";
    public const string FamilyViolence = "family-violence";
    public const string Charge = "charge";
    public const string Level = "level";
    public const string NibrsCategory = "nibrs-category";
    public const string NibrsArrestOffense = "nibrs-arrest-offense";
    public const string Officer = "officer";
    public const string Unit = "unit";
    public const string Investigator = "investigator";
    public const string Status = "status";
    public const string AgeBand = "age-band";
    public const string Disposition = "disposition";
    public const string Summary = "summary";

    public const string AttemptedCompleted = "attempted-completed";
    public const string JuvenileAdult = "juvenile-adult";
}

/// <summary>The built-in reports (D14) and their keys.</summary>
public static class StandardReports
{
    public const string DailyActivity = "daily-activity";
    public const string Offenses = "offenses-by-period-and-area";
    public const string ArrestsByCharge = "arrests-by-charge";
    public const string CitationsByOfficer = "citations-by-officer";
    public const string CaseWorkload = "case-workload";
    public const string Clearance = "clearance";

    private static readonly ReportChoice Period = new(ReportDimensions.Period, "Period");
    private static readonly ReportChoice NoColumns = new(ReportDimensions.None, "None");
    private static readonly ReportChoice Zip = new(ReportDimensions.Zip, "ZIP code", Permissions.LocationRead);
    private static readonly ReportChoice City = new(ReportDimensions.City, "City", Permissions.LocationRead);

    public static readonly IReadOnlyList<StandardReportDefinition> All =
    [
        new()
        {
            Key = Offenses, Version = 1, Title = "Offenses by period and area",
            Question = "How much crime, where, compared with last year?",
            ReadPermission = Permissions.IncidentRead,
            Rows =
            [
                new(ReportDimensions.Category, "FBI category"),
                new(ReportDimensions.Code, "Offense"),
                new(ReportDimensions.CrimeAgainst, "Crime against"),
                new(ReportDimensions.FamilyViolence, "Family violence"),
                new(ReportDimensions.Zip, "ZIP code", Permissions.LocationRead),
                new(ReportDimensions.City, "City", Permissions.LocationRead),
            ],
            Columns = [Period, Zip, City, NoColumns],
            Measures =
            [
                new(ReportMeasures.Offenses, "Offenses"),
                new(ReportMeasures.OffensesNibrsConvention, "Offenses, as the FBI counts them"),
                new(ReportMeasures.IncidentsDistinct, "Incidents with a Group A offense"),
                new(ReportMeasures.Victims, "Victims"),
            ],
            Splits = [new(ReportDimensions.AttemptedCompleted, "Completed and attempted apart")],
            DateBases = [ReportDateBasis.Occurred, ReportDateBasis.Entered],
            TakesAreas = true,
            CodesAre = "NIBRS Group A offense codes",
        },
        new()
        {
            Key = ArrestsByCharge, Version = 1, Title = "Arrests by charge",
            Question = "What are we arresting for?",
            ReadPermission = Permissions.ArrestRead,
            Rows =
            [
                new(ReportDimensions.Charge, "Most serious charge"),
                new(ReportDimensions.Level, "Level of the most serious charge"),
                new(ReportDimensions.NibrsCategory, "FBI category of the most serious charge"),
                new(ReportDimensions.NibrsArrestOffense, "NIBRS arrest offense"),
            ],
            Columns = [Period, NoColumns, Zip, City],
            Measures =
            [
                new(ReportMeasures.Arrests, "Arrests"),
                new(ReportMeasures.Arrestees, "Persons arrested"),
                new(ReportMeasures.ArrestCharges, "Arrest charges"),
            ],
            Splits = [new(ReportDimensions.JuvenileAdult, "Juveniles and adults apart", Permissions.RestrictedJuvenile)],
            TakesAreas = true,
            CodesAre = "NIBRS codes of the charge counted",
        },
        new()
        {
            Key = CitationsByOfficer, Version = 1, Title = "Citations by officer",
            Question = "Who wrote how many citations and violations? (workload and court scheduling)",
            ReadPermission = Permissions.CitationRead,
            AlsoNeeds = Permissions.ReportsOfficer,
            Rows = [new(ReportDimensions.Officer, "Officer on the citation")],
            Columns = [Period, NoColumns],
            Measures = [new(ReportMeasures.Citations, "Citations and violations")],
            TakesAreas = true,
        },
        new()
        {
            Key = CaseWorkload, Version = 1, Title = "Case workload and aging",
            Question = "Is the investigative workload under control?",
            ReadPermission = Permissions.CaseRead,
            Rows =
            [
                new(ReportDimensions.Unit, "Assigned unit"),
                new(ReportDimensions.Investigator, "Investigator", Permissions.ReportsOfficer),
            ],
            Columns =
            [
                new(ReportDimensions.Status, "Status"),
                new(ReportDimensions.AgeBand, "Age"),
                new(ReportDimensions.Summary, "Summary"),
                new(ReportDimensions.Disposition, "Closed by disposition"),
            ],
            Measures = [new(ReportMeasures.CasesOpen, "Open cases")],
        },
        new()
        {
            Key = Clearance, Version = 1, Title = "Clearance rates",
            Question = "What share of offenses do we clear, and how?",
            ReadPermission = Permissions.IncidentRead,
            Rows =
            [
                new(ReportDimensions.Category, "FBI category"),
                new(ReportDimensions.Code, "Offense"),
            ],
            Columns = [NoColumns, Period],
            Measures = [new(ReportMeasures.ClearancesRate, "Offenses, clearances and rates")],
            DefaultGrouping = ReportPeriodGrouping.Year,
            TakesAreas = true,
            CodesAre = "NIBRS Group A offense codes",
        },
    ];

    public static StandardReportDefinition? Find(string? key) => All.FirstOrDefault(r => r.Key == key);
}
