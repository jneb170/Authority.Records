using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Reports.Builder;
using Modules.Records.Application.Reports.Measures;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Domain.Common;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Reports.Queries;

/// <summary>
/// Which report a drill-down, a row-level page or an export reads: exactly one of a standard report (by its key), a saved
/// report (by its id) or a builder definition sent with the request (roadmap 1.28).
/// </summary>
/// <remarks>
/// An audit container (<see cref="AuditContainerAttribute"/>), so a definition it carries keeps every filter on the
/// request's audit row (D30).
/// </remarks>
[AuditContainer]
public sealed record ReportReference(
    [property: AuditKeep] string? StandardKey = null,
    Guid? SavedReportId = null,
    ReportDefinition? Definition = null)
{
    /// <summary>A standard report's reference.</summary>
    public bool IsStandard => StandardKey is not null;
}

/// <summary>A reference names exactly one report: a standard one that exists, a saved one, or a definition the catalog allows.</summary>
public sealed class ReportReferenceValidator : AbstractValidator<ReportReference>
{
    public ReportReferenceValidator()
    {
        RuleFor(r => r)
            .Must(r => (r.StandardKey is not null ? 1 : 0) + (r.SavedReportId is not null ? 1 : 0) + (r.Definition is not null ? 1 : 0) == 1)
            .WithName(nameof(ReportReference))
            .WithMessage("Name one report: a standardKey, a savedReportId or a definition.");
        RuleFor(r => r.StandardKey)
            .Must(key => StandardReports.Find(key) is not null)
            .When(r => r.StandardKey is not null)
            .WithMessage($"Choose a standard report: {string.Join(", ", StandardReports.All.Select(r => r.Key))}.");
        RuleFor(r => r.SavedReportId).NotEqual(Guid.Empty).When(r => r.SavedReportId is not null);
        RuleFor(r => r.Definition!).SetValidator(new ReportDefinitionValidator()).When(r => r.Definition is not null);
    }
}

/// <summary>
/// A cell of a result: its measure, its row (null for the total row), its column (null, or <c>total</c>, for all
/// columns), which of its figures (the period's, or a comparison's: D1, a percent change drills into each of its two
/// counts) and, for a rate, which side (D1).
/// </summary>
public sealed record ReportCellReference(
    [property: AuditKeep] string Measure,
    [property: AuditKeep] string? Row,
    [property: AuditKeep] string? Column,
    ReportCellPeriod Period = ReportCellPeriod.Current,
    ReportCellPart? Part = null);

/// <summary>
/// A page of the rows a cell counted (D19): one per offense, victim, charge or record, each naming and linking its
/// record; for a distinct count, one per unit counted, naming its first record; for a median, each with its value. Its
/// total is the cell's. Audited as a List naming the records on the page (D31).
/// </summary>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.List)]
public sealed record GetReportCellRowsQuery(
    ReportReference Report,
    ReportParameters Parameters,
    ReportCellReference Cell,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<ReportCellRows>;

/// <summary>One row a cell counted, naming its record (D19).</summary>
/// <param name="RecordType">Incident, Arrest, Citation or Case.</param>
/// <param name="RecordNumber">The record's number, which its page's address uses; for a case, its incident's.</param>
/// <param name="Number">The agency's number for the record (an incident, arrest or citation number); for a case, its incident's.</param>
/// <param name="Date">The date that placed the row in the period; null for a figure at the time of the run.</param>
/// <param name="Detail">What was counted: the offense, the charge, the clearance.</param>
/// <param name="Value">The row's value, for a median or percentile (a number of days).</param>
/// <param name="Counted">How many counted rows this row stands for: more than one where a distinct count lists a unit once.</param>
public sealed record ReportCellRow(
    string RecordType, Guid RecordId, long RecordNumber, string? Number, DateOnly? Date, string? Detail, decimal? Value, int Counted) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => RecordType == AuditSubjects.Case
        ? AuditSubject.ById(AuditSubjects.Case, RecordId)
        : new AuditSubject(RecordType, RecordId, RecordNumber);
}

/// <summary>A page of a cell's rows, with what the cell is.</summary>
/// <param name="Refreshing">The figures are being refreshed (D34): changes made since the last pass may not show yet.</param>
public sealed record ReportCellRows(
    string Measure,
    string MeasureTitle,
    string Unit,
    string? RowLabel,
    string? ColumnLabel,
    ReportCellPeriod Period,
    ReportCellPart? Part,
    DateOnly From,
    DateOnly To,
    bool Refreshing,
    IReadOnlyList<ReportCellRow> Items,
    int TotalCount,
    int PageNumber,
    int PageSize) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Items.Select(i => i.GetAuditSubject());
}

public sealed class GetReportCellRowsQueryValidator : AbstractValidator<GetReportCellRowsQuery>
{
    public GetReportCellRowsQueryValidator()
    {
        RuleFor(q => q.Report).NotNull().SetValidator(new ReportReferenceValidator());
        When(q => q.Report is null || q.Report.IsStandard, () =>
        {
            RuleFor(q => q.Parameters).NotNull().SetValidator(new ReportParametersValidator());
            StandardReportRuns.AddChoiceRules(this, q => q.Report?.StandardKey ?? string.Empty, q => q.Parameters);
        }).Otherwise(() =>
        {
            RuleFor(q => q.Parameters).NotNull().SetValidator(new BuilderParametersValidator());
            RuleFor(q => q.Report.Definition!.Output).NotEqual(ReportOutput.Rows).When(q => q.Report.Definition is not null)
                .OverridePropertyName("Report.Definition.Output")
                .WithMessage("A list of records has no cells: read it a page at a time (POST /reports/rows).");
        });
        RuleFor(q => q.Cell).NotNull();
        RuleFor(q => q.Cell.Measure).NotEmpty().MaximumLength(ReportLimits.MaxChoiceLength).When(q => q.Cell is not null);
        // Counted as the audit row writes them (a letter outside ASCII takes six characters), since the criteria keep them.
        RuleFor(q => q.Cell.Row).Must(r => SavedReports.WrittenLength(r) <= ReportLimits.MaxCellRowLength).When(q => q.Cell is not null)
            .WithMessage($"A row key is at most {ReportLimits.MaxCellRowLength} characters as the audit row writes it.");
        RuleFor(q => q.Cell.Column).Must(c => SavedReports.WrittenLength(c) <= ReportLimits.MaxCellColumnLength).When(q => q.Cell is not null)
            .WithMessage($"A column key is at most {ReportLimits.MaxCellColumnLength} characters as the audit row writes it.");
        RuleFor(q => q.Cell.Period).IsInEnum().When(q => q.Cell is not null);
        RuleFor(q => q.Cell.Part).IsInEnum().When(q => q.Cell?.Part is not null);
        this.AddPagingRules(q => q.PageNumber, q => q.PageSize);
    }
}

public sealed class GetReportCellRowsHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext user,
    IAgencyModules modules,
    IUserLookupService users,
    IUserOrganization organization) : IRequestHandler<GetReportCellRowsQuery, ReportCellRows>
{
    public async Task<ReportCellRows> Handle(GetReportCellRowsQuery request, CancellationToken cancellationToken)
    {
        var (run, evaluation) = await EvaluateAsync(request, cancellationToken);
        var table = evaluation.Table;
        var cell = request.Cell;

        // Only a measure the result shows has cells; a rate's drill-down names the side it lists.
        if (!table.Measures.Contains(cell.Measure))
            throw new ReportCellNotFoundException();
        var measure = ReportMeasures.Get(cell.Measure);
        var counted = measure.Kind == MeasureKind.Rate
            ? cell.Part switch
            {
                ReportCellPart.Numerator => ReportMeasures.Get(measure.Numerator!),
                ReportCellPart.Denominator => ReportMeasures.Get(measure.Denominator!),
                _ => throw new ValidationException([new FluentValidation.Results.ValidationFailure("Cell.Part", "A rate lists its numerator's rows or its denominator's: choose one.")]),
            }
            : cell.Part is null ? measure : throw new ReportCellNotFoundException();

        var items = table.Select(counted.Key, cell.Row, cell.Column, cell.Period, run.Period, run.Settings);
        var rows = Rows(counted, items, table.CountsUnits);

        var totalCount = rows.Count;
        var lastPage = Math.Max(1, (int)Math.Ceiling(totalCount / (double)request.PageSize));
        var page = Math.Clamp(request.PageNumber, 1, lastPage);
        var pageRows = rows.Skip((page - 1) * request.PageSize).Take(request.PageSize).ToList();
        var numbers = await ReportRecordNumbers.LoadAsync(db, pageRows.Select(r => r.Item.Record).ToList(), cancellationToken);

        var columns = table.Columns(run.Period, run.Settings);
        // The days of the cell's own column (a month of a period breakdown), not the whole period's.
        var range = table.CellRange(counted.Key, cell.Column, cell.Period, run.Period, run.Settings);
        var row = table.RowKey(cell.Row);
        return new ReportCellRows(
            counted.Key,
            counted.Title,
            counted.Unit,
            row is null ? "Total" : table.Rows.FirstOrDefault(r => r.Key == row)?.Label,
            cell.Column is null ? null : columns.FirstOrDefault(c => c.Key == cell.Column)?.Label,
            cell.Period,
            cell.Part,
            range.From,
            range.To,
            run.Readiness == Facts.ReportFactsStatus.Refreshing,
            pageRows.Select(r => new ReportCellRow(
                r.Item.Record.Type,
                r.Item.Record.Id,
                r.Item.Record.Number,
                numbers.TryGetValue(r.Item.Record, out var number) ? number : null,
                r.Item.Date,
                r.Item.Detail,
                r.Item.Value,
                r.Counted)).ToList(),
            totalCount,
            page,
            request.PageSize);
    }

    /// <summary>
    /// The rows a figure counted, in order: each item, or for a distinct count each unit once (its earliest item, with how
    /// many items it stands for), so the list's total is the figure.
    /// </summary>
    private static List<(ReportItem Item, int Counted)> Rows(MeasureDefinition measure, IReadOnlyList<ReportItem> items, bool countsUnits)
    {
        IEnumerable<ReportItem> ordered = items
            .OrderBy(i => i.Date ?? DateOnly.MinValue)
            .ThenBy(i => i.Record.Number)
            .ThenBy(i => i.Unit, StringComparer.Ordinal);
        // A builder's row in several rows or columns of a multi-valued dimension (an offense with a knife and hands, in the
        // total) is one row of its source, so it stands for one row, not one per value.
        if (countsUnits)
            ordered = ordered.DistinctBy(i => i.Source is { } source ? (object)source : i);
        if (measure.Kind == MeasureKind.DistinctCount)
            return ordered.GroupBy(i => i.Unit, StringComparer.Ordinal).Select(g => (g.First(), g.Count())).ToList();
        // A builder table counts each unit once (ReportTable.CountsUnits): its drill-down lists each once too.
        return countsUnits
            ? ordered.DistinctBy(i => i.Unit, StringComparer.Ordinal).Select(i => (i, 1)).ToList()
            : ordered.Select(i => (i, 1)).ToList();
    }

    /// <summary>The run a drill-down reads: a standard report's, or a builder definition's (1.28), for the same reader.</summary>
    private async Task<(ReportRunContext Run, Standard.ReportEvaluation Evaluation)> EvaluateAsync(GetReportCellRowsQuery request, CancellationToken cancellationToken)
    {
        if (request.Report.StandardKey is { } key)
        {
            var (_, _, run, evaluation) = await StandardReportRuns.EvaluateAsync(key, request.Parameters, db, tenant, user, modules, users, cancellationToken);
            return (run, evaluation);
        }
        var reader = await BuilderReader.CreateAsync(db, tenant, user, modules, organization, cancellationToken);
        var resolved = await BuilderRuns.ResolveAsync(request.Report, reader, cancellationToken);
        if (resolved.Definition.Output == ReportOutput.Rows)
            throw new ValidationException([new FluentValidation.Results.ValidationFailure("Report", "A list of records has no cells: read it a page at a time (POST /reports/rows).")]);
        var (_, builderRun, evaluated) = await BuilderRuns.EvaluateAsync(resolved, request.Parameters, reader, tenant, users, cancellationToken);
        return (builderRun, evaluated.Evaluation);
    }
}
