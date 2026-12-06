using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Incidents.Review.Commands;

/// <summary>
/// Takes an approved incident report for editing (roadmap 1.1 PR 3): acquires its lock and opens an amendment with the
/// reason, in one save. The reason is recorded on the report and in the audit trail; the save-time freeze then lets
/// this user change the report while the amendment is open. A report that is not approved is locked as before
/// (<c>AcquireIncidentLockCommand</c>). Returns the amendment's id. Until PR 3c a plain lock on an approved report still
/// works too: this records why, it does not yet stop a change without it.
/// </summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record StartIncidentAmendmentCommand(
    Guid IncidentId,
    // Typed by the user. A refused request's audit entry keeps it with SSN- and phone-shaped runs tokenized; once started,
    // the amendment's own audit entry carries the reason as typed, as a void's or a lock take-over's carries theirs.
    [property: AuditRedact(AuditMask.FreeText)] string Reason) : IRequest<Guid>, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class StartIncidentAmendmentValidator : AbstractValidator<StartIncidentAmendmentCommand>
{
    public StartIncidentAmendmentValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.Reason)
            .Must(r => !string.IsNullOrWhiteSpace(r)).WithMessage("Say why you are changing this approved report.")
            .MaximumLength(ReportReviewRules.MaxAmendmentReasonLength)
            .WithMessage($"The reason can't be longer than {ReportReviewRules.MaxAmendmentReasonLength} characters.");
    }
}

public sealed class StartIncidentAmendmentHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext)
    : IRequestHandler<StartIncidentAmendmentCommand, Guid>
{
    public async Task<Guid> Handle(StartIncidentAmendmentCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentReviewSupport.LoadAsync(db, tenantProvider, request.IncidentId, cancellationToken);
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(db, incident.AgencyId, cancellationToken);

        var amendment = incident.StartAmendment(modificationContext, request.Reason, lockTimeout);

        await db.SaveChangesAsync(cancellationToken);
        return amendment.Id;
    }
}
