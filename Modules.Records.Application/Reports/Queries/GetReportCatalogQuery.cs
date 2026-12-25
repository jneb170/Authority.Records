using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Reports.Builder;
using Modules.Records.Application.Reports.Measures;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Abstractions;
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

/// <summary>
/// The catalog: the standard reports, the measures they count, and the builder's sources and fields (1.28, D23) for a reader
/// who may build reports (empty for anyone else).
/// </summary>
public sealed record ReportCatalogDto(
    IReadOnlyList<StandardReportDto> Standard, IReadOnlyList<ReportMeasureDto> Measures, IReadOnlyList<ReportSourceDto> Sources);

/// <summary>
/// A builder source the reader may use (D22, D23): its grain, the dates that place its records in a period (the first is
/// the default), its measures, and the fields the reader may use, each with what it may be used as and its values.
/// </summary>
public sealed record ReportSourceDto(
    string Key, string Label, string Grain, IReadOnlyList<ReportDateField> DateFields, IReadOnlyList<string> Measures, IReadOnlyList<ReportFieldDto> Fields);

/// <summary>
/// A builder field (D23). <paramref name="Uses"/> says whether it is a dimension, a filter and a row-level column;
/// <paramref name="Values"/> lists a coded field's values (null where <paramref name="ValuesAre"/> describes open ones);
/// <paramref name="ByNameOnly"/> marks officers and investigators, which sort by name only and never by a count (D16).
/// </summary>
public sealed record ReportFieldDto(
    string Key, string Label, ReportFieldUses Uses, bool PublicSafe, bool MultiValued, bool ByNameOnly,
    IReadOnlyList<ReportFieldValue>? Values, string? ValuesAre);

/// <summary>
/// A standard report as the reader may run it. <paramref name="Route"/> says how: <c>standard</c> runs it through
/// <c>POST /reports/standard/{key}/run</c>; <c>daily-activity</c> reads <c>GET /reports/daily-activity</c>.
/// <paramref name="AreaLayers"/> are the agency's layers whose areas its area filter takes, beside ZIP codes and cities (1.12, D24).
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
    IReadOnlyList<ReportAreaLayer> AreaLayers,
    string? CodesAre);

/// <summary>One choice of rows, columns, measure or split; the first of each list is the report's default.</summary>
public sealed record ReportChoiceDto(string Key, string Label);

/// <summary>A measure (D1): its key, title, unit and kind, and what every output says about how it counts.</summary>
public sealed record ReportMeasureDto(string Key, string Title, string Unit, MeasureKind Kind, bool AtRunTime, string HowCounted);

public sealed class GetReportCatalogHandler(IApplicationDbContext db, ICurrentUserContext user, ITenantProvider tenant)
    : IRequestHandler<GetReportCatalogQuery, ReportCatalogDto>
{
    public async Task<ReportCatalogDto> Handle(GetReportCatalogQuery request, CancellationToken cancellationToken)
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
                ReportPeriodGrouping.Day, false, [], null));
        }
        var settings = await ReportSettings.ReadAsync(db, tenant.GetAgencyId(), cancellationToken);
        var layers = access.CanReadLocations
            ? await ReportAreaLayers.ReadAsync(db, tenant.GetAgencyId(), settings.Today(DateTime.UtcNow), cancellationToken)
            : [];
        foreach (var report in StandardReports.All.Where(r => Holds(r.ReadPermission) && Holds(r.AlsoNeeds)).Select(r => r.With(layers)))
        {
            reports.Add(new StandardReportDto(
                report.Key, report.Version, report.Title, report.Question, "standard",
                Choices(report.Rows), Choices(report.Columns), Choices(report.Measures), Choices(report.Splits),
                report.DateBases, report.DefaultGrouping, report.TakesAreas && access.CanReadLocations, report.AreaLayers, report.CodesAre));
        }

        var measures = ReportMeasures.All
            .Select(m => new ReportMeasureDto(m.Key, m.Title, m.Unit, m.Kind, m.AtRunTime, m.HowCounted))
            .ToList();

        // The builder's sources (1.28, D23) for a reader who may build: each source they may read, with the fields they may
        // use (a field that needs a permission they lack is left out, as a choice is), and no Texas field outside Texas (D44).
        var sources = new List<ReportSourceDto>();
        if (user.HasPermission(Permissions.ReportsBuild))
        {
            var state = settings.State;
            foreach (var source in ReportFieldCatalog.Sources.Where(s => s.Needs.All(Holds)))
            {
                var fields = source.Fields
                    .Where(f => f.Needs.All(Holds) && (!f.TexasOnly || state.HasDpsOffenseCodeList))
                    .Select(f => new ReportFieldDto(f.Key, f.Label, f.Uses, f.PublicSafe, f.MultiValued, f.ByNameOnly, f.Values, f.ValuesAre))
                    .ToList();
                sources.Add(new ReportSourceDto(source.Key, source.Label, source.Grain, source.DateFields, source.Measures, fields));
            }
        }
        return new ReportCatalogDto(reports, measures, sources);
    }
}
