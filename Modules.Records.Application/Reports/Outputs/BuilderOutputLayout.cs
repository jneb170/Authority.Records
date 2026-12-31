using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Reports.Builder;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Measures;
using Modules.Records.Application.Reports.Queries;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Common;
using C = Modules.Records.Application.Reports.Builder.ReportFieldCatalog;

namespace Modules.Records.Application.Reports.Outputs;

/// <summary>
/// How a builder report (roadmap 1.28) reads in a file (D32): what ran, the filter in words for the output log, and a
/// row-level file's columns and rows. Its figures print as a standard report's do (<see cref="ReportOutputLayout"/>). Pure
/// formatting: what counts was decided by the run, and which rows a file withholds by <see cref="BuilderJuveniles"/>.
/// </summary>
internal static class BuilderOutputLayout
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>The most characters of a saved report's name the output log's filter in words keeps.</summary>
    internal const int DescribedNameLength = 60;

    /// <summary>The most columns of a row-level output one printed table holds besides the record and its date.</summary>
    internal const int MaxPrintedRowFields = ReportOutputLayout.MaxPrintedColumns - 1;

    /// <summary>
    /// The fields whose values are identifiers (a unit, a user, a charge, a court, a code group, an officer's name record or
    /// badge): the output log names how many a filter holds, never which (1.7: no identifier in the filter description).
    /// </summary>
    private static readonly IReadOnlySet<string> IdentifierFields = new HashSet<string>(StringComparer.Ordinal)
    {
        C.OwningUnit, C.AssignedUnit, C.Investigator, C.Officer, C.Court, C.Charge, C.MostSeriousCharge, C.CodeGroup,
    };

    /// <summary>The report's title: a saved report's name, else what the run calls it ("Custom report: Offenses").</summary>
    public static string Title(BuilderPlan plan) => plan.SavedReportName ?? $"Custom report: {plan.Source.Label}";

    /// <summary>The line naming the report: a saved report with its version, or a definition that is not saved.</summary>
    public static ReportDocumentField ReportLine(BuilderPlan plan) => plan.SavedReportName is { } name
        ? new("Report", $"{name} (saved report, version {plan.SavedReportVersion})")
        : new("Report", "Custom report (not saved)");

    /// <summary>
    /// What an aggregate builder file ran, as it prints: the report, the source, the period, the dimensions, the measures,
    /// the date that places a record, each filter by its values' labels, the sort, the comparison, how many records the
    /// figures count and when they are as of.
    /// </summary>
    public static List<ReportDocumentField> About(
        BuilderPlan plan, ReportResult result, IReadOnlyList<ReportDocumentField> filters, string asOf)
    {
        var m = result.Metadata;
        var definition = plan.Definition;
        var about = new List<ReportDocumentField>
        {
            ReportLine(plan),
            Source(plan),
            new("Period", ReportOutputLayout.AtRunTime(result) ? ReportOutputLayout.AtRunTimePeriod
                : $"{ReportOutputLayout.PrintDate(m.From)} to {ReportOutputLayout.PrintDate(m.To)}"),
        };
        if (definition.Rows.Count > 0)
            about.Add(new("Rows", string.Join(", then ", definition.Rows.Select(r => FieldLabel(plan, r)))));
        if (definition.Columns is { } columns)
            about.Add(new("Columns", columns == SavedReports.PeriodDimension
                ? $"Period, {ReportOutputLayout.GroupingLabel(definition.Grouping ?? ReportPeriodGrouping.Month)}"
                : FieldLabel(plan, columns)));
        about.Add(new("Measures", string.Join(", ", definition.Measures.Select(k => ReportMeasures.Get(k).Title))));
        about.Add(new("Dated by", plan.DateField.Label));
        about.AddRange(filters);
        if (Sorted(plan) is { } sorted)
            about.Add(new("Sorted by", sorted));
        if (ReportOutputLayout.Compared(result) is var compared and not ReportComparison.None)
            about.Add(new("Compared with", ReportOutputLayout.ComparisonLabel(compared, m.From, m.To)));
        about.Add(new("Records counted", Count(m.RecordsCounted)));
        about.Add(new("Figures as of", asOf));
        return about;
    }

    /// <summary>What a row-level file ran, as it prints: the report, the source, the period, the columns, the date, the filters, the sort and the rows.</summary>
    public static List<ReportDocumentField> RowsAbout(
        BuilderPlan plan, DateOnly from, DateOnly to, IReadOnlyList<ReportDocumentField> filters, int listed, string asOf)
    {
        var about = new List<ReportDocumentField>
        {
            ReportLine(plan),
            Source(plan),
            new("Period", $"{ReportOutputLayout.PrintDate(from)} to {ReportOutputLayout.PrintDate(to)}"),
            new("Columns", plan.RowFields.Count == 0 ? "None you may see" : string.Join(", ", plan.RowFields.Select(f => FieldLabel(plan, f)))),
            new("Dated by", plan.DateField.Label),
        };
        about.AddRange(filters);
        about.Add(new("Sorted by", Sorted(plan) ?? $"{plan.DateField.Label}{(plan.Definition.SortDescending ? ", newest first" : ", oldest first")}"));
        about.Add(new("Rows listed", Count(listed)));
        about.Add(new("Listed as of", asOf));
        return about;
    }

    private static ReportDocumentField Source(BuilderPlan plan) =>
        new("Source", $"{plan.Source.Label} ({char.ToLowerInvariant(plan.Source.Grain[0])}{plan.Source.Grain[1..]})");

    private static string? Sorted(BuilderPlan plan)
    {
        var definition = plan.Definition;
        if (AppliedSort(plan) is not { } sortBy)
            return null;
        var label = definition.Measures.Contains(sortBy, StringComparer.Ordinal) ? ReportMeasures.Get(sortBy).Title : FieldLabel(plan, sortBy);
        return definition.SortDescending ? $"{label}, descending" : label;
    }

    /// <summary>
    /// The sort the run applied: a table's (a dimension or a measure, whose permissions the plan required), or a list's when
    /// its column is one the reader sees; a list sorted by a column left out for them is in date order (<see cref="BuilderRows"/>).
    /// </summary>
    private static string? AppliedSort(BuilderPlan plan) => plan.Definition.SortBy is { } sortBy
        && (plan.Definition.Output != ReportOutput.Rows || plan.RowFields.Contains(sortBy, StringComparer.Ordinal))
        ? sortBy
        : null;

    private static string FieldLabel(BuilderPlan plan, string key) => plan.Source.Field(key)?.Label ?? key;

    /// <summary>
    /// "How this is counted" for a list of records (D32, every output says it): what a row is, and the date that places it
    /// in the period.
    /// </summary>
    public static ReportDocumentCounting RowsCounted(BuilderPlan plan) =>
        new("Each row", $"{plan.Source.Grain}, placed in the period by {plan.DateField.Describes}. " +
                        "A record with several such rows is listed once for each; only records you may open are listed.");

    /// <summary>
    /// The export's filter in words for the output log (D32; 1.7): the report, its period, the source, the dimensions, the
    /// measures or columns, the date, the filters and the sort, by their catalog keys so it says precisely what ran. A
    /// saved report is named by its name and version. A filter on identifiers (units, users, charges, courts, code groups,
    /// officers) says how many it names, never which. It says what ran for this reader: a list's columns they see (and how
    /// many were left out for them) and the sort the run applied. When listing every filter's values would pass the log's
    /// column, they are counted; past that, a list's columns and the measures are counted and the filters named by field
    /// only; past that, the filters are counted. Only a description longer still (a long name with two dimensions, a sort
    /// and both comparisons) is cut by the log, marked with an ellipsis.
    /// </summary>
    public static string Describe(BuilderPlan plan, DateOnly from, DateOnly to, ReportComparison comparison)
    {
        var text = "";
        foreach (var detail in Enum.GetValues<Detail>())
        {
            text = Describe(plan, from, to, comparison, detail);
            if (text.Length <= RecordOutputs.FilterDescriptionMaxLength)
                break;
        }
        return text;
    }

    /// <summary>How much of a definition the log's filter in words lists, from the most to the least.</summary>
    private enum Detail
    {
        Listed,
        ValuesCounted,
        FieldsOnly,
        Counted,
    }

    private static string Counted(int n, string one, string many) => $"{n.ToString(Invariant)} {(n == 1 ? one : many)}";

    private static string Describe(BuilderPlan plan, DateOnly from, DateOnly to, ReportComparison comparison, Detail detail)
    {
        var definition = plan.Definition;
        var parts = new List<string>
        {
            plan.SavedReportName is { } name
                ? $"saved report \"{(name.Length > DescribedNameLength ? name[..(DescribedNameLength - 1)] + "…" : name)}\" v{plan.SavedReportVersion}"
                : "custom report (not saved)",
            $"{ReportOutputLayout.Day(from)} to {ReportOutputLayout.Day(to)}",
            $"source {plan.Source.Key}",
        };
        if (definition.Output == ReportOutput.Rows)
        {
            var leftOut = definition.RowFields.Count - plan.RowFields.Count;
            parts.Add((detail >= Detail.FieldsOnly
                    ? $"list of {Counted(plan.RowFields.Count, "column", "columns")}"
                    : $"list of {string.Join(",", plan.RowFields)}")
                + (leftOut > 0 ? $" ({Counted(leftOut, "column", "columns")} left out)" : ""));
        }
        else
        {
            if (definition.Rows.Count > 0)
                parts.Add($"rows {string.Join(",", definition.Rows)}");
            if (definition.Columns is { } columns)
                parts.Add(columns == SavedReports.PeriodDimension
                    ? $"columns period {ReportOutputLayout.GroupingLabel(definition.Grouping ?? ReportPeriodGrouping.Month)}"
                    : $"columns {columns}");
            parts.Add(detail >= Detail.FieldsOnly
                ? Counted(definition.Measures.Count, "measure", "measures")
                : $"measures {string.Join(",", definition.Measures)}");
        }
        parts.Add($"dated by {plan.DateField.Key}");
        if (detail == Detail.Counted && definition.Filters.Count > 0)
            parts.Add(Counted(definition.Filters.Count, "filter", "filters"));
        else if (detail == Detail.FieldsOnly && definition.Filters.Count > 0)
            parts.Add($"filters on {string.Join(",", definition.Filters.Select(f => f.Field))}");
        else
        {
            foreach (var filter in definition.Filters)
            {
                var values = filter.Values ?? [];
                parts.Add(detail != Detail.Listed || IdentifierFields.Contains(filter.Field) || values.Any(v => Guid.TryParse(v, out _))
                    ? $"{filter.Field} {Counted(values.Count, "value", "values")}"
                    : $"{filter.Field} {string.Join(",", values.Select(v => v.Trim()))}");
            }
        }
        if (AppliedSort(plan) is { } sortBy)
            parts.Add($"sorted by {sortBy}{(definition.SortDescending ? " desc" : "")}");
        if (definition.Output != ReportOutput.Rows && comparison != ReportComparison.None)
            parts.Add($"compared with {ReportOutputLayout.ComparisonLabel(comparison, null, null)}");
        return string.Join("; ", parts);
    }

    /// <summary>
    /// Each filter of the definition as a line of what ran, its values by their labels as the screen shows them: a unit by
    /// its name, a charge by its description, a court, an investigator or a code group by its name, an officer as the
    /// citations read name them (one on no citation in the period says so). Any other value whose label cannot be found prints
    /// as "(no longer found)", never as an identifier.
    /// </summary>
    public static async Task<IReadOnlyList<ReportDocumentField>> FiltersAsync(
        BuilderPlan plan, ReportRunContext run, IReadOnlyList<BuilderRecord> records, CancellationToken cancellationToken)
    {
        var definition = plan.Definition;
        if (definition.Filters.Count == 0)
            return [];
        var labels = new Dictionary<(string Field, string Key), string>();
        var db = run.Db;

        IReadOnlyList<Guid> Ids(string field) => definition.Filters.Where(f => f.Field == field)
            .SelectMany(f => f.Values ?? []).Select(v => Guid.TryParse(v, out var id) ? id : (Guid?)null).OfType<Guid>().Distinct().ToList();

        foreach (var field in new[] { C.OwningUnit, C.AssignedUnit })
        {
            var ids = Ids(field);
            if (ids.Count == 0)
                continue;
            foreach (var unit in await db.OrgUnits.AsNoTracking().Where(u => u.AgencyId == run.AgencyId && ids.Contains(u.Id))
                         .Select(u => new { u.Id, u.Name }).ToListAsync(cancellationToken))
                labels[(field, unit.Id.ToString("D"))] = unit.Name + " (with the units beneath it)";
        }
        foreach (var field in new[] { C.Charge, C.MostSeriousCharge })
        {
            foreach (var (id, label) in await StandardReportEvaluators.ChargeLabelsAsync(run, Ids(field).Select(i => (Guid?)i), cancellationToken))
                labels[(field, id.ToString("D"))] = label;
        }
        if (Ids(C.Court) is { Count: > 0 } courts)
        {
            foreach (var court in await db.PicklistItems.AsNoTracking().Where(p => p.JurisdictionId == run.JurisdictionId && courts.Contains(p.Id))
                         .Select(p => new { p.Id, p.Label }).ToListAsync(cancellationToken))
                labels[(C.Court, court.Id.ToString("D"))] = court.Label;
        }
        if (Ids(C.Investigator) is { Count: > 0 } investigators)
        {
            var names = await ReportPeople.InvestigatorNamesAsync(run.Users, investigators, run.JurisdictionId, cancellationToken);
            foreach (var id in investigators)
                labels[(C.Investigator, id.ToString("D"))] = names.TryGetValue(id, out var name) ? name : "A former user";
        }
        if (definition.Filters.Any(f => f.Field == C.Officer))
        {
            var citations = records.Select(r => r.Fact).OfType<CitationFactColumns>().Select(c => c.CitationId);
            foreach (var (key, label) in await StandardReportEvaluators.OfficerLabelsAsync(run, citations, cancellationToken))
                labels[(C.Officer, key.Replace(BuilderEvaluation.KeySeparator, '/'))] = label;
        }
        foreach (var group in plan.CodeGroups)
            labels[(C.CodeGroup, group.Id.ToString("D"))] = group.Name;

        var named = new BuilderLabels();
        string Label(string field, string value)
        {
            // The value as the run spelled it (BuilderRuns.Canonical): an id in its one form, a code as the rows hold it.
            var key = value.Trim();
            if (Guid.TryParse(key, out var id))
                key = id.ToString("D");
            else if (plan.Filter(field)?.FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) is { } canonical)
                key = canonical;
            if (labels.TryGetValue((field, key), out var label))
                return label;
            if (field == C.Officer && key.StartsWith("badge:", StringComparison.Ordinal))
                return "Badge " + key[6..];
            // An officer is labelled as the citations read name them; one on no citation in the period is not missing.
            if (field == C.Officer && key.StartsWith("name:", StringComparison.Ordinal))
                return "An officer on no citation in this period";
            var text = named.Label(field, key);
            return Guid.TryParse(text, out _) || text.StartsWith("name:", StringComparison.Ordinal) ? "(no longer found)" : text;
        }

        return definition.Filters
            .Select(f => new ReportDocumentField($"Filter: {FieldLabel(plan, f.Field)}", string.Join("; ", (f.Values ?? []).Select(v => Label(f.Field, v)))))
            .ToList();
    }

    // ---- A list of records ----

    /// <summary>
    /// What a list's file says it withheld (D12), in the words of its source's rows: a victim's against the child victim age,
    /// an arrestee's or defendant's against the adult age, and every source's restricted records.
    /// </summary>
    public static string WithheldNote(BuilderPlan plan, int withheld, int adultCriminalAge, int childVictimAge)
    {
        var rows = $"{withheld.ToString("#,##0", Invariant)} {(withheld == 1 ? "row" : "rows")}";
        return plan.Source.Key switch
        {
            C.Victims => $"{rows} of a child victim or a juvenile's record withheld from this file: a victim under {childVictimAge} by any " +
                         "known date of birth or any age entered or estimated for them, or a record restricted as juvenile.",
            C.Arrests or C.ArrestCharges or C.Citations or C.Violations =>
                $"{rows} of a juvenile's record withheld from this file: a person under {adultCriminalAge} at the time by any known date " +
                "of birth or the age entered on the record, or a record restricted as juvenile.",
            _ => $"{rows} of a juvenile's record withheld from this file: a record restricted as juvenile (as an incident with a " +
                 "juvenile suspect, offender or arrestee is).",
        };
    }

    /// <summary>The heading of a row-level file's record column: the record type its source lists.</summary>
    public static string RecordHeading(BuilderPlan plan) => plan.Source.Key switch
    {
        C.Arrests or C.ArrestCharges => "Arrest",
        C.Citations or C.Violations => "Citation",
        C.Cases => "Case (incident)",
        _ => "Incident",
    };

    /// <summary>A row-level CSV: the record's type, record number and agency number, its date, then the definition's columns.</summary>
    public static (IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string?>> Rows) RowsCsv(
        BuilderPlan plan, IReadOnlyList<ReportRecordRow> rows)
    {
        var headers = new List<string> { "Record type", "Record", "Number", $"Date ({plan.DateField.Label.ToLowerInvariant()})" };
        headers.AddRange(plan.RowFields.Select(f => FieldLabel(plan, f)));
        var lines = rows.Select(r => (IReadOnlyList<string?>)[
                r.RecordType, r.RecordNumber.ToString(Invariant), r.Number, ReportOutputLayout.Day(r.Date), .. r.Values])
            .ToList();
        return (headers, lines);
    }

    /// <summary>
    /// A row-level file's printed tables: the record by its number and the date, then the columns, in parts of at most
    /// <see cref="MaxPrintedRowFields"/> columns each repeating the record and its date.
    /// </summary>
    public static IReadOnlyList<ReportDocumentTable> RowsTables(BuilderPlan plan, IReadOnlyList<ReportRecordRow> rows)
    {
        var record = RecordHeading(plan);
        var date = plan.DateField.Label;
        var fields = plan.RowFields.Select((f, i) => (Label: FieldLabel(plan, f), Index: i)).ToList();
        var parts = fields.Count == 0 ? [[]] : fields.Chunk(MaxPrintedRowFields).Select(c => c.ToList()).ToList();
        return parts.Select((part, i) => new ReportDocumentTable(
                parts.Count > 1 ? $"Columns ({i + 1} of {parts.Count})" : null,
                [record, date, .. part.Select(p => p.Label)],
                rows.Select(r => new ReportDocumentRow([
                    string.IsNullOrWhiteSpace(r.Number) ? "#" + r.RecordNumber.ToString(Invariant) : r.Number,
                    ReportOutputLayout.PrintDate(r.Date),
                    .. part.Select(p => r.Values[p.Index]),
                ])).ToList(),
                "No record was listed."))
            .ToList();
    }

    private static string Count(int n) => n.ToString("#,##0", Invariant);
}
