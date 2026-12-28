using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Reports.Measures;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Reports.Standard;

/// <summary>
/// One run of a standard report, as both its figures and its drill-down need it: the readiness answer (D34), the
/// reader's permissions for the report and for each choice it made (D11, D16, D17), the evaluation, and the result's
/// metadata. Reads that run past the timeout are refused with <c>report-too-large</c> (D34).
/// </summary>
internal static class StandardReportRuns
{
    public sealed record Evaluated(StandardReportDefinition Report, ReportChoices Choices, ReportRunContext Run, ReportEvaluation Evaluation);

    public static async Task<Evaluated> EvaluateAsync(
        string key,
        ReportParameters parameters,
        IApplicationDbContext db,
        ITenantProvider tenant,
        ICurrentUserContext user,
        IAgencyModules modules,
        IUserLookupService users,
        CancellationToken cancellationToken)
    {
        var report = StandardReports.Find(key) ?? throw new ReportCellNotFoundException();
        return await Guarded(async () =>
        {
            var run = await ReportRunContext.CreateAsync(db, tenant, user, modules, users, parameters, DateTime.UtcNow, cancellationToken);
            var choices = ReportChoices.For(report, parameters);
            RequirePermissions(report, choices, run);
            var offered = await ReportAreaLayers.OfferedAsync(report, choices, run, cancellationToken);
            var evaluation = await StandardReportEvaluators.EvaluateAsync(offered, choices, run, cancellationToken);
            var ofAreas = await ReportAreaRows.CaptionsAsync(run, offered, choices, evaluation, cancellationToken);
            return new Evaluated(offered, choices, run, evaluation with { Captions = [.. evaluation.Captions, .. ofAreas] });
        });
    }

    /// <summary>The run's result: its cells, totals, comparisons and what it states about them.</summary>
    public static ReportResult Result(Evaluated evaluated)
    {
        var (report, choices, run, evaluation) = evaluated;
        var (columns, rows, total) = evaluation.Table.Build(run.Period, run.Settings);
        var counted = Counted(evaluation.Table.Items, evaluation.Table.Measures, run.Period);
        return new ReportResult
        {
            Metadata = Metadata(run, report.Key, report.Version, report.Title, evaluation, choices, counted),
            Measures = evaluation.Table.Measures.Select(Column).ToList(),
            Columns = columns,
            Rows = rows,
            Total = total,
        };
    }

    public static ReportMeasureColumn Column(string key)
    {
        var measure = ReportMeasures.Get(key);
        return new ReportMeasureColumn(measure.Key, measure.Title, measure.Unit);
    }

    public static ReportMetadata Metadata(
        ReportRunContext run, string key, int version, string title, ReportEvaluation evaluation, ReportChoices? choices, int counted) => new()
    {
        DefinitionKey = key,
        DefinitionVersion = version,
        Title = title,
        Audience = Abstractions.Audit.ReportAudience.Internal,
        AsOfUtc = run.AsOfUtc,
        From = run.Period.Current.From,
        To = run.Period.Current.To,
        Comparison = run.Parameters.Comparison,
        HowCounted = evaluation.Explained
            .SelectMany(m => ReportMeasures.Get(m) is { Kind: MeasureKind.Rate } rate ? [m, rate.Numerator!, rate.Denominator!] : new[] { m })
            .Distinct(StringComparer.Ordinal)
            .Select(m => new ReportCountingNote(m, ReportMeasures.Get(m).HowCountedFor(choices?.DateBasis)))
            .ToList(),
        Provisional = run.Period.Provisional && evaluation.Explained.Any(m => !ReportMeasures.Get(m).AtRunTime),
        Refreshing = run.Readiness == Facts.ReportFactsStatus.Refreshing,
        RecordsCounted = counted,
        DateEstimated = evaluation.DateEstimated.Count,
        WaitingForReview = evaluation.WaitingForReview.Count,
        NotIncluded = evaluation.NotIncluded,
        Captions = [ReportLabels.InternalLine, .. evaluation.Captions],
        Rows = choices?.Rows,
        Columns = choices?.Columns,
        Grouping = evaluation.Table.ColumnKind == ReportColumnKind.Period ? evaluation.Table.Grouping : null,
        DateBasis = choices?.DateBasis,
        RowsOverlap = evaluation.RowsOverlap,
    };

    /// <summary>How many records the period's figures count, each once (a figure at the run counts what it holds now).</summary>
    public static int Counted(IEnumerable<ReportItem> items, IReadOnlyCollection<string> measures, ReportPeriod period) =>
        CountedRecords(items, measures, [period.Current]).Count();

    /// <summary>The records the figures of the ranges count, each once (a figure at the run counts what it holds now).</summary>
    public static IEnumerable<ReportRecordKey> CountedRecords(
        IEnumerable<ReportItem> items, IReadOnlyCollection<string> measures, IReadOnlyList<ReportDateRange> ranges)
    {
        var shown = measures
            .SelectMany(m => ReportMeasures.Get(m) is { Kind: MeasureKind.Rate } rate ? [m, rate.Numerator!, rate.Denominator!] : new[] { m })
            .ToHashSet(StringComparer.Ordinal);
        return items
            .Where(i => shown.Contains(i.Measure))
            .Where(i => i.Date is not { } d || ranges.Any(r => r.Contains(d)))
            .Select(i => i.Record)
            .Distinct();
    }

    /// <summary>
    /// The reader holds what the report reads and what each choice adds (D11): the report's record type, the officer
    /// permission where officers are named (D16, D17), the location read for an area (D6), and the juvenile permission
    /// for the juvenile split.
    /// </summary>
    private static void RequirePermissions(StandardReportDefinition report, ReportChoices choices, ReportRunContext run)
    {
        RequireRead(run, report.ReadPermission);
        if (report.AlsoNeeds is { } also)
            run.Require(also);

        foreach (var choice in new[]
                 {
                     report.Rows.FirstOrDefault(r => r.Key == choices.Rows),
                     report.Columns.FirstOrDefault(c => c.Key == choices.Columns),
                     report.Splits.FirstOrDefault(s => s.Key == choices.Split),
                 })
        {
            if (choice?.Permission is { } permission)
                RequireRead(run, permission);
        }
        if (run.Parameters.Areas.Count > 0 || ReportAreaRows.Is(choices.Rows) || ReportAreaRows.Is(choices.Columns))
            RequireRead(run, Permissions.LocationRead);
    }

    /// <summary>A read is as the lists apply it (the permission, the module): <see cref="RecordAccess"/> says.</summary>
    private static void RequireRead(ReportRunContext run, string permission)
    {
        switch (permission)
        {
            case Permissions.IncidentRead:
                run.Require(run.Access.CanReadIncidents, permission);
                break;
            case Permissions.ArrestRead:
                run.Require(run.Access.CanReadArrests, permission);
                break;
            case Permissions.CitationRead:
                run.Require(run.Access.CanReadCitations, permission);
                break;
            case Permissions.CaseRead:
                // Cases follow their incidents (CanReadCases needs both); the refusal names what is missing.
                run.Require(run.Access.CanReadIncidents, Permissions.IncidentRead);
                run.Require(run.Access.CanReadCases, permission);
                break;
            case Permissions.LocationRead:
                run.Require(run.Access.CanReadLocations, permission);
                break;
            case Permissions.RestrictedJuvenile:
                run.Require(run.Access.Qualifies.HasFlag(RecordRestrictions.Juvenile), permission);
                break;
            default:
                run.Require(permission);
                break;
        }
    }

    /// <summary>Turns a read that ran past the timeout into <c>report-too-large</c> (D34).</summary>
    public static async Task<T> Guarded<T>(Func<Task<T>> run)
    {
        try
        {
            return await run();
        }
        catch (Exception ex) when (IsTimeout(ex))
        {
            throw new ReportTooLargeException("This report took too long to count. Narrow the period or the filters.");
        }
    }

    private static bool IsTimeout(Exception? exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is TimeoutException)
                return true;
        }
        return false;
    }

    /// <summary>
    /// The choices and filters of <paramref name="parameters"/> against <paramref name="report"/> (D24): each choice is one
    /// the report offers, a date basis only where it takes one, a grouping only with period columns, areas and codes only
    /// where it takes them, a split only with the measure it splits.
    /// </summary>
    public static void AddChoiceRules<T>(AbstractValidator<T> validator, Func<T, string> key, System.Linq.Expressions.Expression<Func<T, ReportParameters>> parameters)
    {
        validator.RuleFor(parameters).Custom((p, context) =>
        {
            if (p is null)
                return;
            var report = StandardReports.Find(key(context.InstanceToValidate));
            if (report is null)
                return;
            var prefix = context.PropertyPath;
            void Fail(string property, string message) => context.AddFailure($"{prefix}.{property}", message);
            bool Offers(IReadOnlyList<ReportChoice> choices, string? value) => value is null || choices.Any(c => c.Key == value);
            // Which layers an agency has is asked when the report runs (ReportAreaLayers.OfferedAsync).
            bool OffersOrLayer(IReadOnlyList<ReportChoice> choices, string? value) =>
                Offers(choices, value) || (ReportAreaLayer.IdOf(value) is not null && ReportAreaLayers.OffersLayers(choices));
            string From(IReadOnlyList<ReportChoice> choices) =>
                string.Join(", ", choices.Select(c => c.Key)) + (ReportAreaLayers.OffersLayers(choices) ? ", or a layer of your agency's" : string.Empty);

            if (!OffersOrLayer(report.Rows, p.Rows))
                Fail(nameof(p.Rows), $"Choose rows from: {From(report.Rows)}.");
            if (!OffersOrLayer(report.Columns, p.Columns))
                Fail(nameof(p.Columns), $"Choose columns from: {From(report.Columns)}.");
            if (!Offers(report.Measures, p.Measure))
                Fail(nameof(p.Measure), $"Choose a measure from: {string.Join(", ", report.Measures.Select(m => m.Key))}.");
            if (p.Split is not null && !Offers(report.Splits, p.Split))
                Fail(nameof(p.Split), report.Splits.Count == 0
                    ? "This report has no split."
                    : $"Choose a split from: {string.Join(", ", report.Splits.Select(s => s.Key))}.");
            else if (p.Split is not null && (p.Measure ?? report.DefaultMeasure) != report.DefaultMeasure)
                Fail(nameof(p.Split), $"The split applies to {ReportMeasures.Get(report.DefaultMeasure).Title.ToLowerInvariant()} only.");
            if (p.DateBasis is { } basis && !report.DateBases.Contains(basis))
                Fail(nameof(p.DateBasis), report.DateBases.Count == 0
                    ? "This report's dates are fixed by its measures."
                    : $"Choose a date basis from: {string.Join(", ", report.DateBases)}.");
            if (p.Grouping is not null && (p.Columns ?? report.DefaultColumns) != ReportDimensions.Period)
                Fail(nameof(p.Grouping), "A grouping applies only when the columns are periods.");
            // A null list or a blank code is ReportParametersValidator's failure, which runs beside this rule: not read here.
            if (p.Areas is { Count: > 0 } && !report.TakesAreas)
                Fail(nameof(p.Areas), "This report takes no area filter.");
            else if (p.AreaLayerId is not null && p.Areas is { Count: 0 })
                Fail(nameof(p.Areas), "Choose which of the layer's areas to count.");
            if (p.Codes is { Count: > 0 } && report.CodesAre is null)
                Fail(nameof(p.Codes), "This report takes no code filter.");
            else if (p.Codes is { Count: > 0 })
            {
                var groupAOnly = report.Key is StandardReports.Offenses or StandardReports.Clearance;
                var unknown = p.Codes
                    .Where(c => !string.IsNullOrWhiteSpace(c))
                    .Where(c => !(groupAOnly ? ReportLabels.IsGroupA(c.Trim().ToUpperInvariant()) : NibrsOffenses.IsKnown(c.Trim().ToUpperInvariant())))
                    .ToList();
                if (unknown.Count > 0)
                    Fail(nameof(p.Codes), $"Not {report.CodesAre}: {string.Join(", ", unknown)}.");
            }
        });
    }
}
