using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Arrests.Review;

/// <summary>
/// Takes an approved arrest report for editing (the owner's ruling on #501: "require a reason, as incident amendments
/// do"): acquires its lock and opens an amendment with the reason, in one save, as <c>StartIncidentAmendmentCommand</c>
/// does for an incident report. The reason is recorded on the arrest and in the audit trail; the save-time freeze then
/// lets this user change the arrest while the amendment is open, and refuses a change without one
/// (<c>arrest.amendment.required</c>). An arrest whose report is not approved is locked as before. Returns the
/// amendment's id.
/// </summary>
[RequiresPermission(Permissions.ArrestWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record StartArrestAmendmentCommand(
    Guid ArrestId,
    // Typed by the user. A refused request's audit entry keeps it with SSN- and phone-shaped runs tokenized; once started,
    // the amendment's own audit entry carries the reason, masked the same way (1.4 PR 4b, typed reasons on change rows).
    [property: AuditRedact(AuditMask.FreeText)] string Reason) : IRequest<Guid>, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(ArrestId)];
}

public sealed class StartArrestAmendmentValidator : AbstractValidator<StartArrestAmendmentCommand>
{
    public StartArrestAmendmentValidator()
    {
        RuleFor(x => x.ArrestId).NotEmpty();
        // The same words as the incident's (StartIncidentAmendmentValidator): the screens share the reason dialog.
        RuleFor(x => x.Reason)
            .Must(r => !string.IsNullOrWhiteSpace(r)).WithMessage("Say why you are changing this approved report.")
            .MaximumLength(ReportReviewRules.MaxAmendmentReasonLength)
            .WithMessage($"The reason can't be longer than {ReportReviewRules.MaxAmendmentReasonLength} characters.");
    }
}

public sealed class StartArrestAmendmentHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext)
    : IRequestHandler<StartArrestAmendmentCommand, Guid>
{
    public async Task<Guid> Handle(StartArrestAmendmentCommand request, CancellationToken cancellationToken)
    {
        var arrest = await ArrestReviewSupport.LoadAsync(db, tenantProvider, request.ArrestId, cancellationToken);
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(db, arrest.AgencyId, cancellationToken);

        var amendment = arrest.StartAmendment(modificationContext, request.Reason, lockTimeout);

        await db.SaveChangesAsync(cancellationToken);
        return amendment.Id;
    }
}
