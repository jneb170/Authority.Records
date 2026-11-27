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
/// (<c>AcquireIncidentLockCommand</c>). Returns the amendment's id.
/// </summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record StartIncidentAmendmentCommand(Guid IncidentId, string Reason) : IRequest<Guid>;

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
