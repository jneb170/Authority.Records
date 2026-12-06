using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Common;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Nibrs.Commands;

/// <summary>
/// Answers NIBRS DE 2A Cargo Theft for an incident (null clears the answer). Part of the report, so
/// the incident's lock rules apply.
/// </summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record SetIncidentCargoTheftCommand(Guid IncidentId, bool? CargoTheft) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class SetIncidentCargoTheftValidator : AbstractValidator<SetIncidentCargoTheftCommand>
{
    public SetIncidentCargoTheftValidator() => RuleFor(x => x.IncidentId).NotEmpty();
}

public sealed class SetIncidentCargoTheftHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IModificationContext context) : IRequestHandler<SetIncidentCargoTheftCommand>
{
    public async Task Handle(SetIncidentCargoTheftCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);
        incident.SetCargoTheft(request.CargoTheft, context);
        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>
/// Clears an incident by exceptional means (NIBRS DE 4 and DE 5), or replaces its exceptional
/// clearance, with a reason. Needs <see cref="Permissions.IncidentClear"/>, not the incident's lock:
/// see <see cref="Incident.ClearExceptionally"/> for why, and for the rules it enforces. An incident
/// whose case is still open is cleared by closing the case instead, and the case's investigator
/// does not clear it here (<c>CaseClearance.EnsureDirectChangeAllowedAsync</c>).
/// </summary>
/// <param name="Code">DE 4: A Death of Offender, B Prosecution Declined, C In Custody of Other Jurisdiction, D Victim Refused to Cooperate, E Juvenile/No Custody.</param>
/// <param name="Date">DE 5, the agency-local date the incident was cleared.</param>
/// <param name="ConditionsConfirmed">The user confirmed all four conditions for an exceptional clearance.</param>
/// <param name="Reason">Why: what the four conditions rest on, or why an earlier clearance is replaced.</param>
[RequiresPermission(Permissions.IncidentClear)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record SetExceptionalClearanceCommand(
    Guid IncidentId,
    string Code,
    DateOnly Date,
    bool ConditionsConfirmed,
    string Reason) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class SetExceptionalClearanceValidator : AbstractValidator<SetExceptionalClearanceCommand>
{
    public SetExceptionalClearanceValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.Code).Must(c => NibrsCodes.ClearedExceptionally.Contains(c?.Trim().ToUpperInvariant()))
            .WithMessage("Choose how the incident was cleared exceptionally: A to E.");
        RuleFor(x => x.Date).NotEmpty().WithMessage("Enter the date the incident was cleared.");
        RuleFor(x => x.ConditionsConfirmed).Equal(true)
            .WithMessage("Confirm all four conditions for an exceptional clearance.");
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Say why the incident is cleared exceptionally.")
            .MaximumLength(Incident.ClearanceReasonMaxLength);
    }
}

public sealed class SetExceptionalClearanceHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IModificationContext context) : IRequestHandler<SetExceptionalClearanceCommand>
{
    public async Task Handle(SetExceptionalClearanceCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);
        var selfApproved = await CaseClearance.EnsureDirectChangeAllowedAsync(db, incident, context.UserId, removing: false, cancellationToken);
        var settings = await AgencyNibrsSettings.GetAsync(db, incident.AgencyId, cancellationToken);
        await CaseClearance.EnsureNotClearedByArrestAsync(db, incident.Id, incident.JurisdictionId, request.Date, settings, cancellationToken);
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(db, incident.AgencyId, cancellationToken);

        incident.ClearExceptionally(
            request.Code, request.Date, request.ConditionsConfirmed, request.Reason, caseId: null,
            settings.Today(DateTime.UtcNow), context, lockTimeout, selfApproved: selfApproved);
        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>Removes an incident's exceptional clearance (DE 4 back to N = Not Applicable), with a reason.</summary>
[RequiresPermission(Permissions.IncidentClear)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record RemoveExceptionalClearanceCommand(Guid IncidentId, string Reason) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class RemoveExceptionalClearanceValidator : AbstractValidator<RemoveExceptionalClearanceCommand>
{
    public RemoveExceptionalClearanceValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Give a reason for removing the exceptional clearance.")
            .MaximumLength(Incident.ClearanceReasonMaxLength);
    }
}

public sealed class RemoveExceptionalClearanceHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IModificationContext context) : IRequestHandler<RemoveExceptionalClearanceCommand>
{
    public async Task Handle(RemoveExceptionalClearanceCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);
        var selfApproved = await CaseClearance.EnsureDirectChangeAllowedAsync(db, incident, context.UserId, removing: true, cancellationToken);
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(db, incident.AgencyId, cancellationToken);

        incident.RemoveExceptionalClearance(request.Reason, context, lockTimeout, selfApproved);
        await db.SaveChangesAsync(cancellationToken);
    }
}
