using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Reports.Queries;

/// <summary>
/// Runs a standard report (roadmap 1.21, D14 to D18) for the reader: its figures count only the records they may open
/// (D10), a record type they cannot read is withheld rather than shown as zero (D11), and the run is audited as a Report
/// naming no record (D30). Needs <see cref="Permissions.ReportsRun"/>, then the report's own reads, checked in the handler
/// (<c>report-needs-permission</c>, naming the permission).
/// </summary>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.Report)]
public sealed record RunStandardReportQuery([property: AuditKeep] string Key, ReportParameters Parameters) : IRequest<ReportResult>;

public sealed class RunStandardReportQueryValidator : AbstractValidator<RunStandardReportQuery>
{
    public RunStandardReportQueryValidator()
    {
        RuleFor(q => q.Key)
            .Must(key => StandardReports.Find(key) is not null)
            .WithMessage($"Choose a standard report: {string.Join(", ", StandardReports.All.Select(r => r.Key))}.");
        RuleFor(q => q.Parameters).NotNull().SetValidator(new ReportParametersValidator());
        StandardReportRuns.AddChoiceRules(this, q => q.Key, q => q.Parameters);
    }
}

public sealed class RunStandardReportHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext user,
    IAgencyModules modules,
    IUserLookupService users) : IRequestHandler<RunStandardReportQuery, ReportResult>
{
    public async Task<ReportResult> Handle(RunStandardReportQuery request, CancellationToken cancellationToken)
    {
        var evaluated = await StandardReportRuns.EvaluateAsync(request.Key, request.Parameters, db, tenant, user, modules, users, cancellationToken);
        return StandardReportRuns.Result(evaluated);
    }
}
