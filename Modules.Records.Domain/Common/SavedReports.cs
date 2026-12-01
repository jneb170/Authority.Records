using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Common;

/// <summary>
/// The custom report builder's saved definitions and agency code groups (roadmap 1.28, <c>Documents/specs/1.21-reports.md</c>,
/// D22 to D26): who a definition is shared with, the shapes a definition may take, and the limits fixed in code. The field
/// catalog itself (which keys exist, what each needs) is the application's (<c>ReportFieldCatalog</c>): the domain checks
/// the shape only, so a definition is never stored half-formed.
/// </summary>
public static class SavedReports
{
    public const int NameMaxLength = 100;
    public const int DescriptionMaxLength = 500;

    /// <summary>The longest key of a source, field, measure, output or grouping.</summary>
    public const int KeyMaxLength = 40;

    /// <summary>D24: up to two dimensions, plus a period.</summary>
    public const int MaxDimensions = 2;

    /// <summary>D24: up to six measures.</summary>
    public const int MaxMeasures = 6;

    /// <summary>The most fields one definition filters on.</summary>
    public const int MaxFilters = 12;

    /// <summary>
    /// The most values all of a definition's filters hold together. With <see cref="MaxFilterCharacters"/> and the other
    /// limits it keeps a run's audit row whole (D30): the row's criteria are cut to a note of their length past 4,000
    /// characters, and to 50 items a list.
    /// </summary>
    public const int MaxFilterValues = 50;

    /// <summary>
    /// The longest filter value: a code, an area, a unit's or a code group's id, or a citing officer's key
    /// (<c>name:</c> and a name record's id, or <c>badge:</c> and a badge of up to 50 characters).
    /// </summary>
    public const int FilterValueMaxLength = 60;

    /// <summary>
    /// The most characters all of a definition's filter values hold together (44 unit ids, or 39 officers' keys), counted as
    /// the audit row writes them (<see cref="WrittenLength"/>), so its audit row stays whole, a drill-down's with the longest
    /// cell keys included.
    /// </summary>
    public const int MaxFilterCharacters = 1600;

    /// <summary>
    /// The characters <paramref name="value"/> takes in an audit row's criteria, which are JSON written with the default
    /// encoder: an apostrophe, a quotation mark, <c>&lt;</c>, <c>&gt;</c>, <c>&amp;</c>, <c>+</c> or a letter outside ASCII
    /// takes six (<c>\u00F1</c>), so a limit counted in typed characters would not bound the row.
    /// </summary>
    public static int WrittenLength(string? value) =>
        string.IsNullOrEmpty(value) ? 0 : System.Text.Json.JsonEncodedText.Encode(value).Value.Length;

    /// <summary>The most columns of a row-level output.</summary>
    public const int MaxRowFields = 12;

    /// <summary>The most units a definition or code group is shared with.</summary>
    public const int MaxSharedUnits = 20;

    /// <summary>The column the definition is stored in as JSON: room for the largest one the limits allow.</summary>
    public const int DefinitionMaxLength = 8000;

    /// <summary>The key of the period dimension, which a definition may use only as its columns.</summary>
    public const string PeriodDimension = "period";

    /// <summary>
    /// Checks a definition's shape (D24): a source; at most two dimensions besides the period, none twice; at most six
    /// measures, none twice; the filters within their limits, one per field; a known output; row-level columns only for a
    /// row-level output, where measures and dimensions have no place. Throws <see cref="DomainException"/>
    /// (<c>saved-report.definition</c>) for the first problem.
    /// </summary>
    public static SavedReportDefinition Checked(SavedReportDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        static DomainException Bad(string message) => new("saved-report.definition", message);
        static bool IsKey(string? key) => !string.IsNullOrWhiteSpace(key) && key.Length <= KeyMaxLength && key.Trim() == key;

        if (!IsKey(definition.Source))
            throw Bad("A report has one source.");
        var rows = definition.Rows ?? [];
        var measures = definition.Measures ?? [];
        var filters = definition.Filters ?? [];
        var rowFields = definition.RowFields ?? [];

        if (rows.Any(r => !IsKey(r) || r == PeriodDimension))
            throw Bad("Each row is a dimension of the source; the period is a column.");
        if (rows.Distinct(StringComparer.Ordinal).Count() != rows.Count)
            throw Bad("A dimension is chosen twice.");
        if (definition.Columns is { } columns && (!IsKey(columns) || rows.Contains(columns, StringComparer.Ordinal)))
            throw Bad("The columns are the period or a dimension not already in the rows.");
        var dimensions = rows.Count + (definition.Columns is { } c && c != PeriodDimension ? 1 : 0);
        if (dimensions > MaxDimensions)
            throw Bad($"A report has at most {MaxDimensions} dimensions, plus a period.");
        if ((definition.Grouping is null) != (definition.Columns != PeriodDimension))
            throw Bad("A period column has a grouping, and only a period column has one.");
        if (definition.Grouping is { } grouping && !IsKey(grouping))
            throw Bad("The grouping is a key.");
        if (definition.DateField is { } dateField && !IsKey(dateField))
            throw Bad("The date is a field of the source.");

        if (measures.Count > MaxMeasures || measures.Any(m => !IsKey(m)) || measures.Distinct(StringComparer.Ordinal).Count() != measures.Count)
            throw Bad($"A report counts one to {MaxMeasures} measures, each once.");

        if (filters.Count > MaxFilters)
            throw Bad($"A report filters on at most {MaxFilters} fields.");
        if (filters.Any(f => f is null || !IsKey(f.Field) || f.Values is null || f.Values.Count == 0))
            throw Bad("Each filter names a field and at least one value.");
        if (filters.Select(f => f.Field).Distinct(StringComparer.Ordinal).Count() != filters.Count)
            throw Bad("Each field is filtered once, with all its values.");
        if (filters.Sum(f => f.Values.Count) > MaxFilterValues)
            throw Bad($"A report's filters hold at most {MaxFilterValues} values together.");
        if (filters.SelectMany(f => f.Values).Any(v => string.IsNullOrWhiteSpace(v) || v.Length > FilterValueMaxLength))
            throw Bad($"A filter value is at most {FilterValueMaxLength} characters.");
        if (filters.SelectMany(f => f.Values).Sum(WrittenLength) > MaxFilterCharacters)
            throw Bad($"A report's filter values hold at most {MaxFilterCharacters} characters together, a letter outside ASCII or a mark such as an apostrophe counting six.");

        if (definition.SortBy is { } sortBy && !IsKey(sortBy))
            throw Bad("The sort is a dimension or a measure of the report.");
        if (!SavedReportOutputs.All.Contains(definition.Output))
            throw Bad($"The output is one of: {string.Join(", ", SavedReportOutputs.All)}.");

        if (definition.Output == SavedReportOutputs.Rows)
        {
            if (rows.Count > 0 || definition.Columns is not null || measures.Count > 0)
                throw Bad("A list of records has columns of its own: no dimensions and no measures.");
            if (rowFields.Count is 0 || rowFields.Count > MaxRowFields || rowFields.Any(f => !IsKey(f))
                || rowFields.Distinct(StringComparer.Ordinal).Count() != rowFields.Count)
                throw Bad($"A list of records has one to {MaxRowFields} columns, each once.");
        }
        else
        {
            if (measures.Count == 0)
                throw Bad($"A report counts one to {MaxMeasures} measures, each once.");
            if (rowFields.Count > 0)
                throw Bad("Only a list of records has columns of its own.");
        }

        return definition with { Rows = rows, Measures = measures, Filters = filters, RowFields = rowFields };
    }
}

/// <summary>Who may run a saved report or use a code group besides its owner (D25, D26).</summary>
public static class ReportSharings
{
    /// <summary>Only the owner (the default).</summary>
    public const string Private = "Private";

    /// <summary>Members of the listed units and the units beneath them.</summary>
    public const string Units = "Units";

    /// <summary>Every holder of <c>reports.run</c> in the agency.</summary>
    public const string Agency = "Agency";

    public const int MaxLength = 10;

    public static readonly IReadOnlyList<string> All = [Private, Units, Agency];

    /// <summary>
    /// Checks a sharing and its units: units only, and at least one, for <see cref="Units"/>; none twice. Returns the
    /// units to store.
    /// </summary>
    public static IReadOnlyList<Guid> Checked(string sharing, IReadOnlyCollection<Guid>? unitIds, string what)
    {
        if (!All.Contains(sharing))
            throw new DomainException("report-sharing.invalid", $"Share the {what} as one of: {string.Join(", ", All)}.");
        var units = (unitIds ?? []).ToList();
        if (sharing == Units)
        {
            if (units.Count == 0 || units.Contains(Guid.Empty))
                throw new DomainException("report-sharing.units", $"Name the units the {what} is shared with.");
            if (units.Count > SavedReports.MaxSharedUnits)
                throw new DomainException("report-sharing.units", $"Share the {what} with at most {SavedReports.MaxSharedUnits} units.");
            return units.Distinct().Order().ToList();
        }
        if (units.Count > 0)
            throw new DomainException("report-sharing.units", $"Units are named only when the {what} is shared with units.");
        return [];
    }

    /// <summary>The units as stored: their ids, space-separated; null for none.</summary>
    public static string? Join(IReadOnlyList<Guid> units) => units.Count == 0 ? null : string.Join(' ', units.Select(u => u.ToString("D")));

    public static IReadOnlyList<Guid> Parse(string? stored) =>
        string.IsNullOrWhiteSpace(stored) ? [] : stored.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToList();

    /// <summary>The longest stored list of units.</summary>
    public const int UnitsMaxLength = SavedReports.MaxSharedUnits * 37;
}

/// <summary>What a builder report shows (D24).</summary>
public static class SavedReportOutputs
{
    /// <summary>A table of the measures.</summary>
    public const string Table = "Table";

    /// <summary>A bar chart over one dimension, with its table.</summary>
    public const string BarChart = "BarChart";

    /// <summary>A line chart over the period, with its table.</summary>
    public const string LineChart = "LineChart";

    /// <summary>A list of the source's records with the chosen columns (row-level output).</summary>
    public const string Rows = "Rows";

    public static readonly IReadOnlyList<string> All = [Table, BarChart, LineChart, Rows];
}

/// <summary>
/// A builder definition as a saved report keeps it (D24, D25): the source, the dimensions and the period's grouping, the
/// measures, the date that places a record in the period, the filters, the sort, the output and a row-level output's
/// columns. It holds no period: the period is chosen at each run, so a saved report runs for any period unchanged.
/// </summary>
public sealed record SavedReportDefinition
{
    public string Source { get; init; } = string.Empty;

    /// <summary>The row dimensions: none, one, or two (each row then one pair of values).</summary>
    public IReadOnlyList<string> Rows { get; init; } = [];

    /// <summary>The column dimension: the period, a dimension, or none.</summary>
    public string? Columns { get; init; }

    /// <summary>The period's grouping, for a period column.</summary>
    public string? Grouping { get; init; }

    public IReadOnlyList<string> Measures { get; init; } = [];

    /// <summary>The date field that places a record in the period; null for the source's default.</summary>
    public string? DateField { get; init; }

    public IReadOnlyList<SavedReportFilter> Filters { get; init; } = [];

    /// <summary>A row dimension, a measure, or (for a list of records) one of its columns; null for the report's own order.</summary>
    public string? SortBy { get; init; }

    public bool SortDescending { get; init; }

    public string Output { get; init; } = SavedReportOutputs.Table;

    /// <summary>The columns of a row-level output.</summary>
    public IReadOnlyList<string> RowFields { get; init; } = [];
}

/// <summary>A filter of a builder definition: the field, and the values it is one of (D24).</summary>
public sealed record SavedReportFilter(string Field, IReadOnlyList<string> Values);

/// <summary>What an agency code group lists (D26).</summary>
public static class ReportCodeGroupKinds
{
    /// <summary>NIBRS offense codes: an offense's, a victim's offense, a charge's NIBRS code.</summary>
    public const string Nibrs = "Nibrs";

    /// <summary>Texas DPS offense codes of charges (D44): a Texas agency only.</summary>
    public const string DpsOffense = "DpsOffense";

    public const int MaxLength = 20;

    public static readonly IReadOnlyList<string> All = [Nibrs, DpsOffense];

    /// <summary>The most codes one group lists.</summary>
    public const int MaxCodes = 150;

    /// <summary>The longest code: a NIBRS code, or an eight-digit DPS offense code.</summary>
    public const int CodeMaxLength = 20;

    /// <summary>The longest stored list of codes.</summary>
    public const int CodesMaxLength = MaxCodes * (CodeMaxLength + 1);
}
