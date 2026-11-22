using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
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
[RequiresRole(RoleNames.Investigator, RoleNames.Officer, RoleNames.Supervisor, RoleNames.Admin)]
public sealed record LogCaseActivityCommand(
    Guid CaseId,
    string TypeCode,
    DateTime PerformedOnUtc,
    string Summary,
    Guid? NarrativeId = null) : IRequest<Guid>, IRateLimitedCommand;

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

        CaseCommandSupport.EnsureCanWork(caseRecord, userId, currentUser, "log activity on");

        var typeCode = request.TypeCode.Trim();
        var knownType = await db.PicklistItems.AnyAsync(p =>
            p.AgencyId == caseRecord.AgencyId &&
            p.PicklistType == PicklistTypes.CaseActivityType &&
            p.Value == typeCode &&
            p.IsActive, cancellationToken);
        if (!knownType)
            throw new InvalidOperationException("Choose one of the agency's activity types.");

        if (request.NarrativeId is { } narrativeId && narrativeId != Guid.Empty)
        {
            var onIncident = await db.NarrativeLinks.AnyAsync(l =>
                l.NarrativeId == narrativeId &&
                l.OwnerType == NarrativeOwnerTypes.Incident &&
                l.OwnerId == caseRecord.IncidentId, cancellationToken)
                && await db.Narratives.AnyAsync(n => n.Id == narrativeId, cancellationToken);
            if (!onIncident)
                throw new InvalidOperationException("Link a supplement written on this case's incident.");
        }

        var performedOn = request.PerformedOnUtc.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(request.PerformedOnUtc, DateTimeKind.Utc)
            : request.PerformedOnUtc.ToUniversalTime();

        var entry = caseRecord.LogActivity(typeCode, performedOn, request.Summary, request.NarrativeId, userId, DateTime.UtcNow);
        db.CaseActivities.Add(entry);
        await db.SaveChangesAsync(cancellationToken);
        return entry.Id;
    }
}
