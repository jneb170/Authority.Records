using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Reports.Measures;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Reports.Queries;

/// <summary>
/// Which report a drill-down, an export or a builder run reads. A standard report by its key; the builder (PR 7) adds a
/// saved report and an inline definition.
/// </summary>
public sealed record ReportReference([property: AuditKeep] string StandardKey);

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
        RuleFor(q => q.Report).NotNull();
        RuleFor(q => q.Report.StandardKey)
            .Must(key => StandardReports.Find(key) is not null)
            .When(q => q.Report is not null)
            .WithMessage($"Choose a standard report: {string.Join(", ", StandardReports.All.Select(r => r.Key))}.");
        RuleFor(q => q.Parameters).NotNull().SetValidator(new ReportParametersValidator());
        StandardReportRuns.AddChoiceRules(this, q => q.Report?.StandardKey ?? string.Empty, q => q.Parameters);
        RuleFor(q => q.Cell).NotNull();
        RuleFor(q => q.Cell.Measure).NotEmpty().MaximumLength(ReportLimits.MaxChoiceLength).When(q => q.Cell is not null);
        RuleFor(q => q.Cell.Row).MaximumLength(100).When(q => q.Cell is not null);
        RuleFor(q => q.Cell.Column).MaximumLength(100).When(q => q.Cell is not null);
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
    IUserLookupService users) : IRequestHandler<GetReportCellRowsQuery, ReportCellRows>
{
    public async Task<ReportCellRows> Handle(GetReportCellRowsQuery request, CancellationToken cancellationToken)
    {
        var evaluated = await StandardReportRuns.EvaluateAsync(
            request.Report.StandardKey, request.Parameters, db, tenant, user, modules, users, cancellationToken);
        var (_, _, run, evaluation) = evaluated;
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
        var rows = Rows(counted, items);

        var totalCount = rows.Count;
        var lastPage = Math.Max(1, (int)Math.Ceiling(totalCount / (double)request.PageSize));
        var page = Math.Clamp(request.PageNumber, 1, lastPage);
        var pageRows = rows.Skip((page - 1) * request.PageSize).Take(request.PageSize).ToList();
        var numbers = await NumbersAsync(pageRows.Select(r => r.Item.Record).ToList(), cancellationToken);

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
    private static List<(ReportItem Item, int Counted)> Rows(MeasureDefinition measure, IReadOnlyList<ReportItem> items)
    {
        var ordered = items
            .OrderBy(i => i.Date ?? DateOnly.MinValue)
            .ThenBy(i => i.Record.Number)
            .ThenBy(i => i.Unit, StringComparer.Ordinal);
        return measure.Kind == MeasureKind.DistinctCount
            ? ordered.GroupBy(i => i.Unit, StringComparer.Ordinal).Select(g => (g.First(), g.Count())).ToList()
            : ordered.Select(i => (i, 1)).ToList();
    }

    /// <summary>The agency's number for each record on the page, read through the lists' visibility.</summary>
    private async Task<IReadOnlyDictionary<ReportRecordKey, string>> NumbersAsync(IReadOnlyList<ReportRecordKey> records, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var result = new Dictionary<ReportRecordKey, string>();
        var incidents = records.Where(r => r.Type == AuditSubjects.Incident).Select(r => r.Id).Distinct().ToList();
        if (incidents.Count > 0)
        {
            foreach (var i in await db.Incidents.AsNoTracking().WhereVisibleTo(access).Where(i => incidents.Contains(i.Id))
                         .Select(i => new { i.Id, i.RecordNumber, i.IncidentNum }).ToListAsync(cancellationToken))
                result[new ReportRecordKey(AuditSubjects.Incident, i.Id, i.RecordNumber)] = i.IncidentNum;
        }
        var arrests = records.Where(r => r.Type == AuditSubjects.Arrest).Select(r => r.Id).Distinct().ToList();
        if (arrests.Count > 0)
        {
            foreach (var a in await db.Arrests.AsNoTracking().WhereVisibleTo(access).Where(a => arrests.Contains(a.Id))
                         .Select(a => new { a.Id, a.RecordNumber, a.ArrestNum }).ToListAsync(cancellationToken))
                result[new ReportRecordKey(AuditSubjects.Arrest, a.Id, a.RecordNumber)] = a.ArrestNum;
        }
        var citations = records.Where(r => r.Type == AuditSubjects.Citation).Select(r => r.Id).Distinct().ToList();
        if (citations.Count > 0)
        {
            foreach (var c in await db.Citations.AsNoTracking().WhereVisibleTo(access).Where(c => citations.Contains(c.Id))
                         .Select(c => new { c.Id, c.RecordNumber, c.CitationNum }).ToListAsync(cancellationToken))
                result[new ReportRecordKey(AuditSubjects.Citation, c.Id, c.RecordNumber)] = c.CitationNum;
        }
        var cases = records.Where(r => r.Type == AuditSubjects.Case).ToList();
        if (cases.Count > 0)
        {
            var numbers = cases.Select(c => c.Number).Distinct().ToList();
            var byNumber = await db.Incidents.AsNoTracking().WhereVisibleTo(access).Where(i => numbers.Contains(i.RecordNumber))
                .Select(i => new { i.RecordNumber, i.IncidentNum }).ToListAsync(cancellationToken);
            foreach (var c in cases)
            {
                if (byNumber.FirstOrDefault(i => i.RecordNumber == c.Number) is { } incident)
                    result[c] = incident.IncidentNum;
            }
        }
        return result;
    }
}
