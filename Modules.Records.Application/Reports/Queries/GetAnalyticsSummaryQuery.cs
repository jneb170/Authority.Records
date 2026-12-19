using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Citations;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Measures;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using M = Modules.Records.Application.Reports.Measures.ReportMeasures;

namespace Modules.Records.Application.Reports.Queries;

/// <summary>
/// The analytics page's tiles (roadmap 1.21, D20): the agency-wide counts that left the home page on 29 November, as
/// defined measures, for the last 7 days (the default), 28 days, the month or the year to date, each with the prior
/// period and the same period last year (D4). A tile for a record type the reader cannot read is absent (D11). Audited
/// as a Report: it shows counts, never records (D30).
/// </summary>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.Report)]
public sealed record GetAnalyticsSummaryQuery(ReportRelativePeriod Period = ReportRelativePeriod.Last7Days) : IRequest<AnalyticsSummaryDto>
{
    /// <summary>The key the summary's audit rows name.</summary>
    public const string Key = "analytics";

    public const int Version = 1;
}

/// <summary>The tiles, and what every output of them states.</summary>
public sealed record AnalyticsSummaryDto(ReportMetadata Metadata, IReadOnlyList<AnalyticsTile> Tiles) : IAuditReportSummary
{
    public AuditReportSummary GetAuditReportSummary() => new(
        Metadata.DefinitionKey, null, Metadata.DefinitionVersion, Metadata.Audience, Metadata.From, Metadata.To, Metadata.AsOfUtc,
        Metadata.RecordsCounted, Tiles.Count, 0);
}

/// <summary>
/// One tile (D20): its measure's figure, its comparisons (none for a figure at the time of the run), and the standard
/// report that counts it the same way, where the reader may run one.
/// </summary>
public sealed record AnalyticsTile(
    string Key,
    string Title,
    string Measure,
    string Unit,
    decimal? Value,
    ReportComparisonValue? PriorPeriod,
    ReportComparisonValue? SamePeriodLastYear,
    string HowCounted,
    AnalyticsTileReport? Report);

/// <summary>The standard report a tile links to, with the parameters that count it the same way.</summary>
public sealed record AnalyticsTileReport(string Key, ReportParameters Parameters, string? Row);

public sealed class GetAnalyticsSummaryQueryValidator : AbstractValidator<GetAnalyticsSummaryQuery>
{
    public GetAnalyticsSummaryQueryValidator() => RuleFor(q => q.Period).IsInEnum();
}

public sealed class GetAnalyticsSummaryHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext user,
    IAgencyModules modules,
    IUserLookupService users) : IRequestHandler<GetAnalyticsSummaryQuery, AnalyticsSummaryDto>
{
    private const string All = "all";

    public async Task<AnalyticsSummaryDto> Handle(GetAnalyticsSummaryQuery request, CancellationToken cancellationToken) =>
        await StandardReportRuns.Guarded(async () =>
        {
            var parameters = new ReportParameters { Relative = request.Period, Comparison = ReportComparison.Both };
            var run = await ReportRunContext.CreateAsync(db, tenant, user, modules, users, parameters, DateTime.UtcNow, cancellationToken);
            var access = run.Access;
            var tiles = new List<AnalyticsTile>();
            var notIncluded = new List<ReportWithheld>();
            var counted = new HashSet<ReportRecordKey>();
            // D2, D3: of the incidents the tiles count, those dated by their reported (else entered) date and those waiting for
            // review again.
            var estimated = new HashSet<Guid>();
            var waiting = new HashSet<Guid>();

            AnalyticsTile Tile(string key, string title, string measure, IReadOnlyList<ReportItem> items, AnalyticsTileReport? report, string? row = null)
            {
                var table = new ReportTable { Measures = [measure], Rows = [new ReportHeading(All, title)], Items = items };
                var (_, rows, _) = table.Build(run.Period, run.Settings);
                var cell = rows.Single(r => r.Key == All).Cells.Single();
                counted.UnionWith(items.Where(i => i.Date is not { } d || run.Period.Current.Contains(d)).Select(i => i.Record));
                var definition = ReportMeasures.Get(measure);
                return new AnalyticsTile(key, title, measure, definition.Unit, cell.Value, cell.PriorPeriod, cell.SamePeriodLastYear, definition.HowCounted,
                    report is null ? null : report with { Row = row });
            }
            static List<ReportItem> AsOne(IEnumerable<ReportItem> items, string measure) =>
                items.Where(i => i.Measure == measure).Select(i => i with { Row = All, Column = null }).ToList();
            bool MayRun(string reportKey) => StandardReports.Find(reportKey) is { } r && (r.AlsoNeeds is null || user.HasPermission(r.AlsoNeeds));

            if (access.CanReadIncidents)
            {
                var entered = await FactRows.IncidentsAsync(run, run.Period.Ranges, ReportDateBasis.Entered, cancellationToken);
                waiting.UnionWith(entered.Where(i => i.AwaitingReview && run.Period.Current.Contains(i.Date)).Select(i => i.IncidentId));
                tiles.Add(Tile("incidents-entered", "Incidents entered", M.IncidentsEntered,
                    entered.Select(i => Item(M.IncidentsEntered, ReportLabels.Incident(i.IncidentId, i.RecordNumber), i.Date)).ToList(), null));

                // Group A offenses by violent, property and other: the offenses report's figures, row by row.
                var offenseChoices = new ReportChoices(ReportDimensions.Category, ReportDimensions.None, M.Offenses, null, ReportDateBasis.Occurred, null);
                var offenses = await StandardReportEvaluators.EvaluateAsync(StandardReports.Find(StandardReports.Offenses)!, offenseChoices, run, cancellationToken);
                estimated.UnionWith(offenses.DateEstimated);
                waiting.UnionWith(offenses.WaitingForReview);
                var link = new AnalyticsTileReport(StandardReports.Offenses,
                    parameters with { Rows = ReportDimensions.Category, Columns = ReportDimensions.None, Measure = M.Offenses }, null);
                foreach (var category in ReportLabels.Categories)
                {
                    tiles.Add(Tile("offenses-" + category.Key.ToLowerInvariant(), category.Label, M.Offenses,
                        AsOne(offenses.Table.Items.Where(i => i.Row == category.Key), M.Offenses), link, category.Key));
                }

                // Only the open ones are read: every incident the agency ever reported would pass the read limit.
                var open = await FactRows.IncidentsAsync(run, null, ReportDateBasis.Entered, cancellationToken, nameof(RecordStatus.Open));
                tiles.Add(Tile("incidents-open", "Open incidents", M.IncidentsOpenNow,
                    open.Where(i => i.Status == nameof(RecordStatus.Open))
                        .Select(i => Item(M.IncidentsOpenNow, ReportLabels.Incident(i.IncidentId, i.RecordNumber), null)).ToList(), null));
            }
            else
            {
                notIncluded.Add(ReportLabels.Withheld("Incidents and offenses", Permissions.IncidentRead));
            }

            if (access.CanReadArrests)
            {
                var arrests = await FactRows.ArrestsAsync(run, run.Period.Ranges, cancellationToken);
                tiles.Add(Tile("arrests", "Arrests", M.Arrests,
                    arrests.Select(a => Item(M.Arrests, ReportLabels.Arrest(a.ArrestId, a.RecordNumber), a.Date)).ToList(),
                    new AnalyticsTileReport(StandardReports.ArrestsByCharge,
                        parameters with { Rows = ReportDimensions.Charge, Columns = ReportDimensions.None, Measure = M.Arrests }, null)));
            }
            else
            {
                notIncluded.Add(ReportLabels.Withheld("Arrests", Permissions.ArrestRead));
            }

            if (access.CanReadCitations)
            {
                var citations = await FactRows.CitationsAsync(run, run.Period.Ranges, cancellationToken);
                tiles.Add(Tile("citations", "Citations issued", M.Citations,
                    citations.Select(c => Item(M.Citations, ReportLabels.Citation(c.CitationId, c.RecordNumber), c.Date)).ToList(),
                    MayRun(StandardReports.CitationsByOfficer)
                        ? new AnalyticsTileReport(StandardReports.CitationsByOfficer, parameters with { Columns = ReportDimensions.None }, null)
                        : null));

                // As the Citations list's "needing correction" filter reads them, when the report runs.
                var needing = CitationIssueReadiness.IssuedNeedingCorrection(db);
                var corrections = await FactRows.ReadAsync(
                    db.CitationFacts.AsNoTracking().WhereCitationVisibleTo(db, access).Where(f => needing.Contains(f.CitationId))
                        .Select(f => new { f.CitationId, f.RecordNumber }), cancellationToken);
                tiles.Add(Tile("citations-needing-correction", "Issued citations needing correction", M.CitationsNeedingCorrection,
                    corrections.Select(c => Item(M.CitationsNeedingCorrection, ReportLabels.Citation(c.CitationId, c.RecordNumber), null)).ToList(), null));
            }
            else
            {
                notIncluded.Add(ReportLabels.Withheld("Citations", Permissions.CitationRead));
            }

            if (access.CanReadCases)
            {
                var caseChoices = new ReportChoices(ReportDimensions.Unit, ReportDimensions.Summary, M.CasesOpen, null, null, null);
                var cases = await StandardReportEvaluators.EvaluateAsync(StandardReports.Find(StandardReports.CaseWorkload)!, caseChoices, run, cancellationToken);
                var link = new AnalyticsTileReport(StandardReports.CaseWorkload,
                    parameters with { Rows = ReportDimensions.Unit, Columns = ReportDimensions.Summary }, null);
                tiles.Add(Tile("cases-open", "Open cases", M.CasesOpen, AsOne(cases.Table.Items, M.CasesOpen), link));
                tiles.Add(Tile("cases-stalled", "Open cases with no recent activity", M.CasesStalled, AsOne(cases.Table.Items, M.CasesStalled), link));
            }
            else
            {
                notIncluded.Add(ReportLabels.Withheld("Cases", Permissions.CaseRead));
            }

            var evaluation = new ReportEvaluation
            {
                Table = new ReportTable { Measures = [], Rows = [], Items = [] },
                Explained = tiles.Select(t => t.Measure).Distinct().ToList(),
                NotIncluded = notIncluded,
                DateEstimated = estimated,
                WaitingForReview = waiting,
            };
            var metadata = StandardReportRuns.Metadata(run, GetAnalyticsSummaryQuery.Key, GetAnalyticsSummaryQuery.Version, "Analytics", evaluation, null, counted.Count);
            return new AnalyticsSummaryDto(metadata, tiles);
        });

    private static ReportItem Item(string measure, ReportRecordKey record, DateOnly? date) =>
        new(measure, All, null, date, record, record.Type + ":" + record.Id);
}
