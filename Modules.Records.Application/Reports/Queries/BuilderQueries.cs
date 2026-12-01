using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Reports.Builder;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Reports.Queries;

/// <summary>
/// Runs a builder definition sent with the request (roadmap 1.28, D22 to D25): what the builder screen runs when the user
/// presses Run. Its figures count only the records the reader may open (D10); a dimension or filter that needs a permission
/// the reader lacks is refused, naming it (D25). Running a definition that is not saved is building, so the handler also
/// needs <see cref="Permissions.ReportsBuild"/>. Audited as a Report whose row keeps the whole definition (D30).
/// </summary>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.Report)]
public sealed record RunReportDefinitionQuery(ReportDefinition Definition, ReportParameters Parameters) : IRequest<ReportResult>;

public sealed class RunReportDefinitionQueryValidator : AbstractValidator<RunReportDefinitionQuery>
{
    public RunReportDefinitionQueryValidator()
    {
        RuleFor(q => q.Definition).NotNull().SetValidator(new ReportDefinitionValidator());
        RuleFor(q => q.Definition.Output).NotEqual(ReportOutput.Rows).When(q => q.Definition is not null)
            .WithMessage("A list of records is read a page at a time (POST /reports/rows).");
        RuleFor(q => q.Parameters).NotNull().SetValidator(new BuilderParametersValidator());
    }
}

public sealed class RunReportDefinitionHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext user,
    IAgencyModules modules,
    IUserLookupService users,
    IUserOrganization organization) : IRequestHandler<RunReportDefinitionQuery, ReportResult>
{
    public async Task<ReportResult> Handle(RunReportDefinitionQuery request, CancellationToken cancellationToken)
    {
        var reader = await BuilderReader.CreateAsync(db, tenant, user, modules, organization, cancellationToken);
        var (plan, run, evaluated) = await BuilderRuns.EvaluateAsync(new BuilderDefinition(request.Definition, null), request.Parameters, reader, tenant, users, cancellationToken);
        return BuilderRuns.Result(plan, run, evaluated.Evaluation);
    }
}

/// <summary>
/// Runs a saved report (D25) for a reader it is shared with: always under the reader's own permissions and visibility, so
/// two readers can see different figures. One not shared with them, deleted, or another agency's is not found. Audited as
/// a Report naming the saved report and its version (D30).
/// </summary>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.Report)]
public sealed record RunSavedReportQuery(Guid SavedReportId, ReportParameters Parameters) : IRequest<ReportResult>;

public sealed class RunSavedReportQueryValidator : AbstractValidator<RunSavedReportQuery>
{
    public RunSavedReportQueryValidator()
    {
        RuleFor(q => q.SavedReportId).NotEmpty();
        RuleFor(q => q.Parameters).NotNull().SetValidator(new BuilderParametersValidator());
    }
}

public sealed class RunSavedReportHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext user,
    IAgencyModules modules,
    IUserLookupService users,
    IUserOrganization organization) : IRequestHandler<RunSavedReportQuery, ReportResult>
{
    public async Task<ReportResult> Handle(RunSavedReportQuery request, CancellationToken cancellationToken)
    {
        var reader = await BuilderReader.CreateAsync(db, tenant, user, modules, organization, cancellationToken);
        var resolved = await BuilderRuns.ResolveAsync(new ReportReference(SavedReportId: request.SavedReportId), reader, cancellationToken);
        if (resolved.Definition.Output == ReportOutput.Rows)
            throw new ValidationException([new ValidationFailure(nameof(RunSavedReportQuery.SavedReportId), "This report lists records: read it a page at a time (POST /reports/rows).")]);
        var (plan, run, evaluated) = await BuilderRuns.EvaluateAsync(resolved, request.Parameters, reader, tenant, users, cancellationToken);
        return BuilderRuns.Result(plan, run, evaluated.Evaluation);
    }
}

/// <summary>
/// A page of a builder report's row-level output (D23, D24): a saved report or a definition sent with the request whose
/// output is a list of records. Each row names and links its record; a column the reader may not see is left out and named
/// (D11). Audited as a List naming the records on the page (D31).
/// </summary>
[RequiresPermission(Permissions.ReportsRun)]
[Audited(AuditKind.List)]
public sealed record GetReportRowsQuery(
    ReportReference Report,
    ReportParameters Parameters,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<ReportRecordsPage>;

public sealed class GetReportRowsQueryValidator : AbstractValidator<GetReportRowsQuery>
{
    public GetReportRowsQueryValidator()
    {
        RuleFor(q => q.Report).NotNull().SetValidator(new ReportReferenceValidator());
        RuleFor(q => q.Report.StandardKey).Null().When(q => q.Report is not null)
            .WithMessage("A standard report has no list of records: drill into its cells (POST /reports/cell-rows).");
        RuleFor(q => q.Report.Definition!.Output).Equal(ReportOutput.Rows).When(q => q.Report?.Definition is not null)
            .OverridePropertyName("Report.Definition.Output")
            .WithMessage("Only a list of records (output Rows) has rows; drill into a table's cells instead.");
        RuleFor(q => q.Parameters).NotNull().SetValidator(new BuilderParametersValidator());
        this.AddPagingRules(q => q.PageNumber, q => q.PageSize);
    }
}

public sealed class GetReportRowsHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext user,
    IAgencyModules modules,
    IUserLookupService users,
    IUserOrganization organization) : IRequestHandler<GetReportRowsQuery, ReportRecordsPage>
{
    public async Task<ReportRecordsPage> Handle(GetReportRowsQuery request, CancellationToken cancellationToken)
    {
        var reader = await BuilderReader.CreateAsync(db, tenant, user, modules, organization, cancellationToken);
        var resolved = await BuilderRuns.ResolveAsync(request.Report, reader, cancellationToken);
        if (resolved.Definition.Output != ReportOutput.Rows)
            throw new ValidationException([new ValidationFailure("Report", "This report is a table: drill into its cells (POST /reports/cell-rows).")]);
        return await Standard.StandardReportRuns.Guarded(async () =>
        {
            var plan = await BuilderRuns.PlanAsync(resolved, reader, cancellationToken);
            var run = await Running.ReportRunContext.CreateAsync(db, tenant, user, modules, users, request.Parameters, DateTime.UtcNow, cancellationToken);
            return await BuilderRows.PageAsync(plan, run, request.PageNumber, request.PageSize, cancellationToken);
        });
    }
}
