using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.LogCaseActivity;

/// <summary>
/// Adds an entry to a case's activity log. The primary investigator logs on their own case;
/// supervisors and admins on any case. The entry is recorded as performed by the signed-in user.
/// Needs no lock on the case or the incident: the entry is a new row of its own.
/// </summary>
/// <param name="TypeCode">Value of an active <c>CaseActivityType</c> picklist item.</param>
/// <param name="PerformedOnUtc">When the work was done, which may be earlier than now.</param>
/// <param name="NarrativeId">A supplement on the case's incident with the full account. Optional.</param>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Case, SubjectKey = nameof(CaseId))]
public sealed record LogCaseActivityCommand(
    Guid CaseId,
    string TypeCode,
    DateTime PerformedOnUtc,
    string Summary,
    Guid? NarrativeId = null) : IRequest<Guid>, IRateLimitedCommand, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Case(CaseId)];
}

public sealed class LogCaseActivityValidator : AbstractValidator<LogCaseActivityCommand>
{
    public LogCaseActivityValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.TypeCode).NotEmpty().WithMessage("Choose the type of activity.")
            .MaximumLength(CaseActivity.MaxTypeCodeLength);
        RuleFor(x => x.PerformedOnUtc).NotEqual(default(DateTime)).WithMessage("Enter when the activity was done.");
        RuleFor(x => x.Summary).NotEmpty().WithMessage("Describe what was done.")
            .MaximumLength(CaseActivity.MaxSummaryLength)
            .WithMessage($"Keep the summary under {CaseActivity.MaxSummaryLength} characters. Put a longer account in a supplement and link it.");
    }
}

public sealed class LogCaseActivityHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser) : IRequestHandler<LogCaseActivityCommand, Guid>
{
    public async Task<Guid> Handle(LogCaseActivityCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);
        var userId = tenantProvider.GetUserId();

        await CaseCommandSupport.EnsureCanWorkAsync(db, caseRecord, userId, currentUser, "log activity on", cancellationToken);

        var typeCode = request.TypeCode.Trim();
        await CaseCommandSupport.EnsureActivityTypeAsync(db, caseRecord.AgencyId, typeCode, "Choose one of the agency's activity types.", cancellationToken);
        await CaseCommandSupport.EnsureNarrativeOnIncidentAsync(db, currentUser, caseRecord, request.NarrativeId, cancellationToken);

        var performedOn = CaseCommandSupport.AsUtc(request.PerformedOnUtc);

        var entry = caseRecord.LogActivity(typeCode, performedOn, request.Summary, request.NarrativeId, userId, DateTime.UtcNow);
        db.CaseActivities.Add(entry);
        await db.SaveChangesAsync(cancellationToken);
        return entry.Id;
    }
}
