using FluentValidation;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Reports.Builder;

/// <summary>
/// A builder definition against the field catalog (D24): the source is one of the catalog's, every dimension, filter,
/// measure, date, sort and row-level column is one the source offers for that use, each filter value is one its field
/// takes, and the output fits the dimensions. So an unknown field, value or combination is a 400 before anything runs.
/// What depends on the reader or the agency (a permission a field needs, a Texas field, a code group they may use) is
/// checked when it runs (<see cref="BuilderRuns"/>).
/// </summary>
public sealed class ReportDefinitionValidator : AbstractValidator<ReportDefinition>
{
    public ReportDefinitionValidator()
    {
        RuleFor(d => d.Source)
            .Must(s => ReportFieldCatalog.Find(s) is not null)
            .WithMessage($"Choose a source: {string.Join(", ", ReportFieldCatalog.Sources.Select(s => s.Key))}.");

        // A list sent as null is refused here, rather than read as empty by these checks and failing in the run.
        RuleFor(d => d.Rows).NotNull().WithMessage("Give the rows as a list (empty for none).");
        RuleFor(d => d.Measures).NotNull().WithMessage("Give the measures as a list (empty for a list of records).");
        RuleFor(d => d.Filters).NotNull().WithMessage("Give the filters as a list (empty for none).");
        RuleFor(d => d.RowFields).NotNull().WithMessage("Give the row-level columns as a list (empty unless the output is Rows).");

        RuleFor(d => d).Custom((definition, context) =>
        {
            if (ReportFieldCatalog.Find(definition.Source) is not { } source)
                return;
            void Fail(string property, string message) => context.AddFailure(property, message);
            var rows = definition.Rows ?? [];
            var measures = definition.Measures ?? [];
            var filters = definition.Filters ?? [];
            var rowFields = definition.RowFields ?? [];
            string Offered(ReportFieldUses use) =>
                string.Join(", ", source.Fields.Where(f => f.Can(use)).Select(f => f.Key));

            // Dimensions (D24): up to two besides the period, each once.
            foreach (var row in rows)
            {
                if (source.Field(row) is not { } field || !field.Can(ReportFieldUses.Dimension))
                    Fail(nameof(ReportDefinition.Rows), $"\"{row}\" is not a dimension of {source.Label.ToLowerInvariant()}. Choose from: {Offered(ReportFieldUses.Dimension)}.");
            }
            if (rows.Distinct(StringComparer.Ordinal).Count() != rows.Count)
                Fail(nameof(ReportDefinition.Rows), "A dimension is chosen twice.");
            var columns = definition.Columns;
            if (columns is not null && columns != SavedReports.PeriodDimension
                && (source.Field(columns) is not { } column || !column.Can(ReportFieldUses.Dimension)))
                Fail(nameof(ReportDefinition.Columns), $"The columns are {SavedReports.PeriodDimension} or a dimension: {Offered(ReportFieldUses.Dimension)}.");
            else if (columns is not null && rows.Contains(columns, StringComparer.Ordinal))
                Fail(nameof(ReportDefinition.Columns), "The columns are a dimension not already in the rows.");
            var dimensions = rows.Count + (columns is not null && columns != SavedReports.PeriodDimension ? 1 : 0);
            if (dimensions > SavedReports.MaxDimensions)
                Fail(nameof(ReportDefinition.Rows), $"A report has at most {SavedReports.MaxDimensions} dimensions, plus the period.");
            // D26: a code group dimension's rows are the groups its filter names, so the run never lists every group there is.
            if (rows.Append(columns).Contains(ReportFieldCatalog.CodeGroup, StringComparer.Ordinal)
                && filters.All(f => f?.Field != ReportFieldCatalog.CodeGroup))
                Fail(nameof(ReportDefinition.Filters), "A code group dimension shows the groups a code-group filter names: add the filter.");
            if (definition.Grouping is { } grouping && (columns != SavedReports.PeriodDimension || !Enum.IsDefined(grouping)))
                Fail(nameof(ReportDefinition.Grouping), "A grouping applies only when the columns are the period.");

            // The date (D3) and the measures (D24).
            if (definition.DateField is { } dateField && source.DateFields.All(d => d.Key != dateField))
                Fail(nameof(ReportDefinition.DateField), $"Choose the date from: {string.Join(", ", source.DateFields.Select(d => d.Key))}.");
            if (!Enum.IsDefined(definition.Output))
                Fail(nameof(ReportDefinition.Output), "Choose an output: Table, BarChart, LineChart or Rows.");
            if (definition.Output != ReportOutput.Rows)
            {
                if (measures.Count is 0 or > SavedReports.MaxMeasures)
                    Fail(nameof(ReportDefinition.Measures), $"Choose one to {SavedReports.MaxMeasures} measures of the source: {string.Join(", ", source.Measures)}.");
                foreach (var measure in measures.Where(m => !source.Measures.Contains(m)))
                    Fail(nameof(ReportDefinition.Measures), $"\"{measure}\" is not a measure of {source.Label.ToLowerInvariant()}. Choose from: {string.Join(", ", source.Measures)}.");
                if (measures.Distinct(StringComparer.Ordinal).Count() != measures.Count)
                    Fail(nameof(ReportDefinition.Measures), "A measure is chosen twice.");
                if (rowFields.Count > 0)
                    Fail(nameof(ReportDefinition.RowFields), "Only a list of records (output Rows) has columns of its own.");
            }

            // The output fits the dimensions (D24).
            switch (definition.Output)
            {
                case ReportOutput.BarChart when rows.Count != 1 || columns is not null:
                    Fail(nameof(ReportDefinition.Output), "A bar chart shows one dimension: one row dimension and no columns.");
                    break;
                case ReportOutput.LineChart when columns != SavedReports.PeriodDimension || rows.Count > 1:
                    Fail(nameof(ReportDefinition.Output), "A line chart shows the period: period columns, and at most one row dimension.");
                    break;
                case ReportOutput.Rows:
                    if (rows.Count > 0 || columns is not null || measures.Count > 0)
                        Fail(nameof(ReportDefinition.Output), "A list of records has columns of its own: give no dimensions and no measures.");
                    if (rowFields.Count is 0 or > SavedReports.MaxRowFields)
                        Fail(nameof(ReportDefinition.RowFields), $"Choose one to {SavedReports.MaxRowFields} columns: {Offered(ReportFieldUses.Row)}.");
                    foreach (var field in rowFields.Where(f => source.Field(f) is not { } known || !known.Can(ReportFieldUses.Row)))
                        Fail(nameof(ReportDefinition.RowFields), $"\"{field}\" is not a column a list of {source.Label.ToLowerInvariant()} may show. Choose from: {Offered(ReportFieldUses.Row)}.");
                    if (rowFields.Distinct(StringComparer.Ordinal).Count() != rowFields.Count)
                        Fail(nameof(ReportDefinition.RowFields), "A column is chosen twice.");
                    break;
            }

            // Filters (D24): "is one of", on fields the catalog allows, with values each field takes; no free text.
            if (filters.Count > SavedReports.MaxFilters)
                Fail(nameof(ReportDefinition.Filters), $"Filter on at most {SavedReports.MaxFilters} fields.");
            if (filters.Where(f => f is not null).Select(f => f.Field).Distinct(StringComparer.Ordinal).Count() != filters.Count(f => f is not null))
                Fail(nameof(ReportDefinition.Filters), "Filter each field once, with all its values.");
            if (filters.Where(f => f?.Values is not null).Sum(f => f.Values.Count) > SavedReports.MaxFilterValues)
                Fail(nameof(ReportDefinition.Filters), $"The filters hold at most {SavedReports.MaxFilterValues} values together.");
            if (filters.Where(f => f?.Values is not null).SelectMany(f => f.Values).Sum(SavedReports.WrittenLength) > SavedReports.MaxFilterCharacters)
                Fail(nameof(ReportDefinition.Filters),
                    $"The filter values hold at most {SavedReports.MaxFilterCharacters} characters together, a letter outside ASCII or a mark such as an apostrophe counting six.");
            for (var i = 0; i < filters.Count; i++)
            {
                var filter = filters[i];
                var at = $"{nameof(ReportDefinition.Filters)}[{i}]";
                if (filter is null)
                {
                    Fail(at, "A filter names a field and its values.");
                    continue;
                }
                if (source.Field(filter.Field) is not { } field || !field.Can(ReportFieldUses.Filter))
                {
                    Fail($"{at}.{nameof(ReportFilter.Field)}", $"\"{filter.Field}\" is not a field {source.Label.ToLowerInvariant()} may be filtered on. Choose from: {Offered(ReportFieldUses.Filter)}.");
                    continue;
                }
                if (filter.Values is not { Count: > 0 })
                {
                    Fail($"{at}.{nameof(ReportFilter.Values)}", "Give at least one value.");
                    continue;
                }
                var bad = filter.Values
                    .Where(v => string.IsNullOrWhiteSpace(v) || v.Length > SavedReports.FilterValueMaxLength || !field.Accepts(v))
                    .ToList();
                if (bad.Count > 0)
                    Fail($"{at}.{nameof(ReportFilter.Values)}", field.Values is { } values
                        ? $"Not a value of {field.Label.ToLowerInvariant()}: {string.Join(", ", bad)}. Choose from: {string.Join(", ", values.Select(v => v.Key))}."
                        : $"Not a value of {field.Label.ToLowerInvariant()} ({field.ValuesAre}): {string.Join(", ", bad)}.");
                if (filter.Values.Distinct(StringComparer.Ordinal).Count() != filter.Values.Count)
                    Fail($"{at}.{nameof(ReportFilter.Values)}", "A value is given twice.");
            }

            // The sort (D24): a row dimension or a measure; officers and investigators by name only (D16).
            if (definition.SortBy is { } sortBy)
            {
                if (definition.Output == ReportOutput.Rows)
                {
                    if (sortBy != BuilderRows.DateSort && !rowFields.Contains(sortBy, StringComparer.Ordinal))
                        Fail(nameof(ReportDefinition.SortBy), $"Sort a list of records by {BuilderRows.DateSort} or one of its columns.");
                }
                else if (!rows.Contains(sortBy, StringComparer.Ordinal) && !measures.Contains(sortBy, StringComparer.Ordinal))
                {
                    Fail(nameof(ReportDefinition.SortBy), "Sort by one of the row dimensions or one of the measures.");
                }
                else if (measures.Contains(sortBy, StringComparer.Ordinal)
                         && rows.Append(columns).OfType<string>().Select(source.Field).Any(f => f is { ByNameOnly: true }))
                {
                    Fail(nameof(ReportDefinition.SortBy),
                        "Officers and investigators are listed by name only, never sorted by a count (D16). Sort by the dimension, or leave the sort out.");
                }
            }
        });
    }
}

/// <summary>
/// The parameters of a builder run (D24): the period and the comparison. The standard reports' own choices (rows,
/// columns, measure, split, date basis, grouping) and filters (areas, units, codes) are the definition's here, so they are
/// refused rather than read two ways.
/// </summary>
public sealed class BuilderParametersValidator : AbstractValidator<ReportParameters>
{
    public BuilderParametersValidator()
    {
        Include(new ReportParametersValidator());
        const string inDefinition = "A custom report takes this from its definition.";
        RuleFor(p => p.Rows).Null().WithMessage(inDefinition);
        RuleFor(p => p.Columns).Null().WithMessage(inDefinition);
        RuleFor(p => p.Measure).Null().WithMessage(inDefinition);
        RuleFor(p => p.Split).Null().WithMessage(inDefinition);
        RuleFor(p => p.DateBasis).Null().WithMessage(inDefinition + " Choose its date field.");
        RuleFor(p => p.Grouping).Null().WithMessage(inDefinition);
        RuleFor(p => p.Areas).Must(a => a is null || a.Count == 0).WithMessage(inDefinition + " Filter it on zip or city.");
        RuleFor(p => p.AreaLayerId).Null().WithMessage(inDefinition);
        RuleFor(p => p.Codes).Must(c => c is null || c.Count == 0).WithMessage(inDefinition + " Filter it on a code field.");
        RuleFor(p => p.OwningUnitIds).Must(u => u is null || u.Count == 0).WithMessage(inDefinition + " Filter it on owning-unit.");
    }
}
