using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.StrikeCaseActivity;

/// <summary>
/// Strikes a mistaken activity-log entry. The entry stays visible, struck through, with who struck
/// it and why. Its author can strike it; so can a supervisor or admin.
/// </summary>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CaseActivity, SubjectKey = nameof(ActivityId))]
public sealed record StrikeCaseActivityCommand(Guid ActivityId, string Reason) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.CaseActivity(ActivityId)];
}

public sealed class StrikeCaseActivityValidator : AbstractValidator<StrikeCaseActivityCommand>
{
    public StrikeCaseActivityValidator()
    {
        RuleFor(x => x.ActivityId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Say why the entry is being struck.")
            .MaximumLength(CaseActivity.MaxStrikeReasonLength);
    }
}

public sealed class StrikeCaseActivityHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser) : IRequestHandler<StrikeCaseActivityCommand>
{
    public async Task Handle(StrikeCaseActivityCommand request, CancellationToken cancellationToken)
    {
        // The agency filter hides another agency's entries, so "not found" also covers "not yours".
        var entry = await db.CaseActivities.FirstOrDefaultAsync(a => a.Id == request.ActivityId, cancellationToken)
                    ?? throw new InvalidOperationException("Activity not found.");
        // Nor an entry on a case the user may not see (a restriction, D17; a deleted incident, D30): the same answer.
        var caseRecord = await CaseCommandSupport.LoadAsync(db, entry.CaseId, cancellationToken, "Activity not found.");
        var userId = tenantProvider.GetUserId();

        // A supervisor's override reaches only as far as their case.supervise does (roadmap 1.3, PR 5).
        var isManager = await CaseCommandSupport.SupervisesAsync(db, currentUser, caseRecord, cancellationToken);
        if (!isManager && entry.PerformedByUserId != userId)
            throw new UnauthorizedAccessException("Only the entry's author or a supervisor can strike it.");

        entry.Strike(request.Reason, userId, DateTime.UtcNow);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new InvalidOperationException("Someone else changed this entry at the same time. Reload the case and try again.");
        }
    }
}
