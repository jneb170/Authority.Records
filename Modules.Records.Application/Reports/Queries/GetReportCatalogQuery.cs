using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Reports.Measures;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Reports.Queries;

/// <summary>
/// The standard reports the reader may run, with the choices each offers them, and every measure's "How this is counted"
/// (roadmap 1.21, D1, D14). A report whose records the reader cannot read is not listed (D11), and a choice that needs a
/// permission they lack (an area, officers, the juvenile split) is left out. Reading the catalog reads no record: a
/// Reference read.
/// </summary>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.Reference)]
public sealed record GetReportCatalogQuery : IRequest<ReportCatalogDto>;

/// <summary>The catalog: the reports, then the measures they count.</summary>
public sealed record ReportCatalogDto(IReadOnlyList<StandardReportDto> Standard, IReadOnlyList<ReportMeasureDto> Measures);

/// <summary>
/// A standard report as the reader may run it. <paramref name="Route"/> says how: <c>standard</c> runs it through
/// <c>POST /reports/standard/{key}/run</c>; <c>daily-activity</c> reads <c>GET /reports/daily-activity</c>.
/// </summary>
public sealed record StandardReportDto(
    string Key,
    int Version,
    string Title,
    string Question,
    string Route,
    IReadOnlyList<ReportChoiceDto> Rows,
    IReadOnlyList<ReportChoiceDto> Columns,
    IReadOnlyList<ReportChoiceDto> Measures,
    IReadOnlyList<ReportChoiceDto> Splits,
    IReadOnlyList<ReportDateBasis> DateBases,
    ReportPeriodGrouping DefaultGrouping,
    bool TakesAreas,
    string? CodesAre);

/// <summary>One choice of rows, columns, measure or split; the first of each list is the report's default.</summary>
public sealed record ReportChoiceDto(string Key, string Label);

/// <summary>A measure (D1): its key, title, unit and kind, and what every output says about how it counts.</summary>
public sealed record ReportMeasureDto(string Key, string Title, string Unit, MeasureKind Kind, bool AtRunTime, string HowCounted);

public sealed class GetReportCatalogHandler(IApplicationDbContext db, ICurrentUserContext user)
    : IRequestHandler<GetReportCatalogQuery, ReportCatalogDto>
{
    public Task<ReportCatalogDto> Handle(GetReportCatalogQuery request, CancellationToken cancellationToken)
    {
        var access = db.Access;
        bool Holds(string? permission) => permission switch
        {
            null => true,
            Permissions.IncidentRead => access.CanReadIncidents,
            Permissions.ArrestRead => access.CanReadArrests,
            Permissions.CitationRead => access.CanReadCitations,
            Permissions.CaseRead => access.CanReadCases,
            Permissions.LocationRead => access.CanReadLocations,
            Permissions.RestrictedJuvenile => access.Qualifies.HasFlag(RecordRestrictions.Juvenile),
            _ => user.HasPermission(permission),
        };
        IReadOnlyList<ReportChoiceDto> Choices(IEnumerable<ReportChoice> choices) =>
            choices.Where(c => Holds(c.Permission)).Select(c => new ReportChoiceDto(c.Key, c.Label)).ToList();

        var reports = new List<StandardReportDto>();
        // D15: daily activity has a section per record type; listed while the reader can read any of them.
        if (access.CanReadIncidents || access.CanReadArrests || access.CanReadCitations || access.CanReadCases)
        {
            reports.Add(new StandardReportDto(StandardReports.DailyActivity, DailyActivity.Version, "Daily activity",
                "What happened yesterday, or on this shift?", StandardReports.DailyActivity, [], [], [], [], [ReportDateBasis.Approved],
                ReportPeriodGrouping.Day, false, null));
        }
        foreach (var report in StandardReports.All.Where(r => Holds(r.ReadPermission) && Holds(r.AlsoNeeds)))
        {
            reports.Add(new StandardReportDto(
                report.Key, report.Version, report.Title, report.Question, "standard",
                Choices(report.Rows), Choices(report.Columns), Choices(report.Measures), Choices(report.Splits),
                report.DateBases, report.DefaultGrouping, report.TakesAreas && access.CanReadLocations, report.CodesAre));
        }

        var measures = ReportMeasures.All
            .Select(m => new ReportMeasureDto(m.Key, m.Title, m.Unit, m.Kind, m.AtRunTime, m.HowCounted))
            .ToList();
        return Task.FromResult(new ReportCatalogDto(reports, measures));
    }
}
