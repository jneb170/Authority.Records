using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.AssignCase;

/// <summary>
/// Assigns or reassigns the primary investigator (and optionally the unit). Supervisors and admins
/// only. On a reassignment the open tasks the previous investigator held move to the new one with
/// their due dates; tasks given to anyone else stay where they are.
/// </summary>
[RequiresPermission(Permissions.CaseSupervise)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Case, SubjectKey = nameof(CaseId))]
public sealed record AssignCaseCommand(Guid CaseId, Guid InvestigatorUserId, Guid? UnitId, string? Reason) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Case(CaseId), RecordTarget.Unit(UnitId ?? Guid.Empty)];
}

public sealed class AssignCaseValidator : AbstractValidator<AssignCaseCommand>
{
    public AssignCaseValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.InvestigatorUserId).NotEmpty().WithMessage("Choose the investigator to assign.");
        RuleFor(x => x.Reason).MaximumLength(Case.MaxReasonLength);
    }
}

public sealed class AssignCaseHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICaseAssigneeDirectory directory) : IRequestHandler<AssignCaseCommand>
{
    public async Task Handle(AssignCaseCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);
        var byUserId = tenantProvider.GetUserId();

        await CaseVisibility.EnsureNotSelfGrantedAsync(
            db, caseRecord.IncidentId, request.InvestigatorUserId, byUserId, "Assigning this case to yourself", cancellationToken);
        await CaseCommandSupport.EnsureAssigneeAsync(directory, request.InvestigatorUserId, caseRecord.AgencyId, cancellationToken);
        await CaseCommandSupport.EnsureUnitAsync(db, request.UnitId, caseRecord.AgencyId, cancellationToken);

        var previous = caseRecord.PrimaryInvestigatorUserId;
        var now = DateTime.UtcNow;
        caseRecord.Assign(request.InvestigatorUserId, request.UnitId, request.Reason, byUserId, now);

        if (previous is { } from && from != request.InvestigatorUserId)
        {
            var handOver = await db.CaseTasks
                .Where(t => t.CaseId == caseRecord.Id && t.Status == CaseTaskStatus.Open && t.AssigneeUserId == from)
                .ToListAsync(cancellationToken);
            if (handOver.Count > 0)
            {
                var today = (await CaseCommandSupport.GetClockAsync(db, caseRecord.AgencyId, now, cancellationToken)).Today;
                foreach (var task in handOver)
                    task.Change(request.InvestigatorUserId, task.DueOn, byUserId, now, today);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
