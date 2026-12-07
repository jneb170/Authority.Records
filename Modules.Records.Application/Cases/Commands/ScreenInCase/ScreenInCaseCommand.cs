using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.ScreenInCase;

/// <summary>
/// Screens a new case in for follow-up. With an investigator it is assigned in the same step and
/// becomes active; without one it stays in the unassigned queue (routed to the unit, if given)
/// for whoever hands out the unit's cases. Supervisors and admins only.
/// </summary>
[RequiresPermission(Permissions.CaseSupervise)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Case, SubjectKey = nameof(CaseId))]
public sealed record ScreenInCaseCommand(Guid CaseId, Guid? UnitId, Guid? InvestigatorUserId, string? Reason = null) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Case(CaseId), RecordTarget.Unit(UnitId ?? Guid.Empty)];
}

public sealed class ScreenInCaseValidator : AbstractValidator<ScreenInCaseCommand>
{
    public ScreenInCaseValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.Reason).MaximumLength(Case.MaxReasonLength);
    }
}

public sealed class ScreenInCaseHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICaseAssigneeDirectory directory) : IRequestHandler<ScreenInCaseCommand>
{
    public async Task Handle(ScreenInCaseCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);

        var unitId = request.UnitId == Guid.Empty ? null : request.UnitId;
        var investigator = request.InvestigatorUserId == Guid.Empty ? null : request.InvestigatorUserId;

        var byUserId = tenantProvider.GetUserId();
        await CaseCommandSupport.EnsureUnitAsync(db, unitId, caseRecord.AgencyId, cancellationToken);
        if (investigator is { } who)
        {
            await CaseVisibility.EnsureNotSelfGrantedAsync(
                db, caseRecord.IncidentId, who, byUserId, "Assigning this case to yourself", cancellationToken);
            await CaseCommandSupport.EnsureAssigneeAsync(directory, who, caseRecord.AgencyId, cancellationToken);
        }

        var now = DateTime.UtcNow;
        caseRecord.ScreenIn(unitId, byUserId, now);
        if (investigator is { } assignee)
            caseRecord.Assign(assignee, caseRecord.AssignedUnitId, request.Reason, byUserId, now);

        await db.SaveChangesAsync(cancellationToken);
    }
}
