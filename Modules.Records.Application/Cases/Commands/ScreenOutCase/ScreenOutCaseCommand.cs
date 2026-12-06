using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.ScreenOutCase;

/// <summary>
/// Screens a new case out: it will not be assigned and closes at intake with the reason. When the
/// victim has been told, saying how logs a victim-contact entry first, so the notification is part
/// of the case like any other contact. Supervisors and admins only.
/// </summary>
/// <param name="DeclineReason">One of <see cref="CaseScreening.DeclineReasons"/>.</param>
/// <param name="VictimNotifiedBy">One of <see cref="CaseScreening.VictimNotificationMethods"/>, or null when the victim has not been told.</param>
[RequiresPermission(Permissions.CaseSupervise)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Case, SubjectKey = nameof(CaseId))]
public sealed record ScreenOutCaseCommand(
    Guid CaseId,
    string DeclineReason,
    string Explanation,
    string? VictimNotifiedBy = null) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Case(CaseId)];
}

public sealed class ScreenOutCaseValidator : AbstractValidator<ScreenOutCaseCommand>
{
    public ScreenOutCaseValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.DeclineReason).Must(CaseScreening.IsDeclineReason)
            .WithMessage("Choose why the case is not being assigned.");
        RuleFor(x => x.Explanation).NotEmpty().WithMessage("Explain why the case is not being assigned.")
            .MaximumLength(Case.MaxReasonLength);
        RuleFor(x => x.VictimNotifiedBy)
            .Must(CaseScreening.IsVictimNotificationMethod)
            .When(x => !string.IsNullOrEmpty(x.VictimNotifiedBy))
            .WithMessage("Choose how the victim was told.");
    }
}

public sealed class ScreenOutCaseHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    : IRequestHandler<ScreenOutCaseCommand>
{
    /// <summary>The activity type a victim notification is logged as.</summary>
    public const string VictimContactType = "VictimContact";

    public async Task Handle(ScreenOutCaseCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);
        var byUserId = tenantProvider.GetUserId();
        var now = DateTime.UtcNow;

        if (!string.IsNullOrEmpty(request.VictimNotifiedBy))
        {
            await CaseCommandSupport.EnsureActivityTypeAsync(
                db, caseRecord.AgencyId, VictimContactType,
                "The agency's activity types have no active \"Victim contact\" type to record the notification with.",
                cancellationToken);

            // Logged before the case closes: a closed case takes no new activity.
            var method = CaseScreening.VictimNotificationLabel(request.VictimNotifiedBy).ToLowerInvariant();
            db.CaseActivities.Add(caseRecord.LogActivity(
                VictimContactType,
                now,
                $"Victim told ({method}) that the case will not be assigned for follow-up: {CaseScreening.DeclineReasonLabel(request.DeclineReason).ToLowerInvariant()}.",
                narrativeId: null,
                byUserId,
                now));
        }

        var openTasks = await CaseCommandSupport.CountOpenTasksAsync(db, caseRecord.Id, cancellationToken);
        caseRecord.ScreenOut(request.DeclineReason, request.Explanation, byUserId, now, openTasks);
        await db.SaveChangesAsync(cancellationToken);
    }
}
