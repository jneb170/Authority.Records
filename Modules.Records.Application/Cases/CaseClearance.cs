using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

using Modules.Records.Application.Common.Scopes;

namespace Modules.Records.Application.Cases;

/// <summary>
/// The exceptional clearance a case closure asks for, as the screen or API sends it: the NIBRS
/// DE 4 reason (A to E), the DE 5 date, and the user's confirmation of the four conditions.
/// </summary>
public sealed record CaseClearanceInput(string Code, DateOnly Date, bool ConditionsConfirmed);

/// <summary>
/// Closing a case as <see cref="CaseDispositions.ClearedExceptionally"/> clears its incident
/// exceptionally in the same save (roadmap 1.2). Shared by the close and approve handlers.
/// </summary>
internal static class CaseClearance
{
    /// <summary>The reason recorded when a case's closure replaces an earlier exceptional clearance.</summary>
    public const string ReplacedByCaseClosure = "Replaced by the closure of the incident's case as cleared by exceptional means.";

    /// <summary>
    /// Separation of duties for a clearance set or removed on the incident directly rather than by
    /// closing its case. While the incident's case is still being worked (anything but closed), its
    /// end, clearance included, goes through the case, where a supervisor approves; and the case's
    /// own investigator does not clear or unclear it directly unless the agency allows
    /// self-approval (<see cref="ConfigurationKeys.CaseClosureApproval"/>). An incident with no case,
    /// or whose case is closed, is cleared directly by a holder of <see cref="Permissions.IncidentClear"/>.
    /// </summary>
    /// <param name="removing">
    /// Removing a clearance is allowed while the case is open (a reopened case can show the
    /// clearance no longer holds); setting one is not.
    /// </param>
    /// <returns>
    /// True when the change is self-approved: the case's own investigator makes it because the
    /// agency allows self-approval. The audit trail says so (separation of duties, permission model).
    /// </returns>
    public static async Task<bool> EnsureDirectChangeAllowedAsync(
        IApplicationDbContext db, Incident incident, Guid userId, bool removing, CancellationToken cancellationToken)
    {
        var check = await CheckDirectChangeAsync(db, incident, userId, removing, cancellationToken);
        if (check.Refusal is { } refusal)
            throw refusal;
        return check.SelfApproved;
    }

    /// <summary>
    /// The rule of <see cref="EnsureDirectChangeAllowedAsync"/> without throwing, so the incident's NIBRS view tells a
    /// holder of <see cref="Permissions.IncidentClear"/> beforehand that a change would be refused, and why.
    /// </summary>
    public static async Task<DirectClearanceCheck> CheckDirectChangeAsync(
        IApplicationDbContext db, Incident incident, Guid userId, bool removing, CancellationToken cancellationToken)
    {
        var caseRecord = await db.Cases.AsNoTracking()
            .Where(c => c.IncidentId == incident.Id)
            .Select(c => new { c.Status, c.PrimaryInvestigatorUserId })
            .FirstOrDefaultAsync(cancellationToken);
        if (caseRecord is null)
            return DirectClearanceCheck.Allowed;

        if (!removing && caseRecord.Status != CaseStatus.Closed)
        {
            return new DirectClearanceCheck(new DomainException("nibrs.clearance.case-open",
                $"Incident {incident.IncidentNum} has a case that is still open, so its exceptional clearance is set by closing "
                + "the case as \"Cleared by exceptional means\"."), SelfApproved: false);
        }

        if (caseRecord.PrimaryInvestigatorUserId != userId)
            return DirectClearanceCheck.Allowed;

        if (!await CaseCommandSupport.AllowsSelfApprovalAsync(db, incident.AgencyId, cancellationToken))
        {
            return new DirectClearanceCheck(new DomainException("nibrs.clearance.own-case",
                "You are the investigator on this incident's case, so someone else changes its exceptional clearance."), SelfApproved: false);
        }

        return new DirectClearanceCheck(Refusal: null, SelfApproved: true);
    }

    /// <summary>The clearance to record with the closure, or null for any other disposition.</summary>
    public static CaseExceptionalClearance? From(CaseClearanceInput? input) =>
        input is null ? null : CaseExceptionalClearance.Create(input.Code, input.Date);

    /// <summary>What an exceptional clearance is called when a reader of the case who may not see its incident is refused it.</summary>
    private const string ClearingTheIncident = "Clearing the incident by exceptional means";

    /// <summary>
    /// Whoever closes in one step or approves a closure that clears the incident needs
    /// <see cref="Permissions.IncidentClear"/>, as setting the clearance directly does. Under
    /// self-approval an investigator without it asks for closure, and a holder approves.
    /// </summary>
    public static async Task EnsureMayClearAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, Guid incidentId, CancellationToken cancellationToken)
    {
        // The clearance changes the incident, which a reader of the case may not see (covered only by its assigned unit).
        await CaseVisibility.EnsureIncidentSeenAsync(db, incidentId, ClearingTheIncident, cancellationToken);
        // At a scope that covers the incident it clears (roadmap 1.3, PR 5), as setting the clearance directly needs.
        if (!await RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.IncidentClear, RecordTarget.Incident(incidentId), cancellationToken))
            throw new UnauthorizedAccessException(
                "Closing a case as cleared by exceptional means clears its incident, which needs the permission to set exceptional clearances. "
                + "Ask for closure instead, or ask someone who holds it.");
    }

    /// <summary>
    /// When the investigator asks for closure with a clearance, refuses what the incident would refuse on approval: an
    /// incident that is deleted, voided or archived, a clearance dated after the agency's today (DE 5, error 105), or
    /// one dated on or after an arrest the incident reports (071). So a request is not accepted that no approver could
    /// approve.
    /// </summary>
    public static async Task EnsureRequestMayBeApprovedAsync(
        IApplicationDbContext db,
        Case caseRecord,
        CaseExceptionalClearance clearance,
        CancellationToken cancellationToken)
    {
        await CaseVisibility.EnsureIncidentSeenAsync(db, caseRecord.IncidentId, ClearingTheIncident, cancellationToken);
        var incident = await db.Incidents.AsNoTracking().FirstOrDefaultAsync(i => i.Id == caseRecord.IncidentId, cancellationToken)
                       ?? throw new InvalidOperationException("The case's incident was not found, so it can't be cleared.");
        incident.EnsureClearanceMayChange();

        var settings = await AgencyNibrsSettings.GetAsync(db, caseRecord.AgencyId, cancellationToken);
        if (clearance.Date > settings.Today(DateTime.UtcNow))
        {
            throw new Domain.Common.Exceptions.DomainException("nibrs.clearance.future-date",
                "The exceptional clearance date can't be after today (DE 5, error 105).");
        }

        await EnsureNotClearedByArrestAsync(db, caseRecord.IncidentId, caseRecord.JurisdictionId, clearance.Date, settings, cancellationToken);
    }

    /// <summary>
    /// Refuses an exceptional clearance dated on or after an arrest the incident reports: the
    /// incident was cleared by that arrest, and DE 4 does not apply to an incident already cleared
    /// by arrest (error 071 reports the same conflict when the arrest is linked later). An arrest
    /// after the clearance date leaves the clearance standing, as the FBI keeps it.
    /// </summary>
    public static async Task EnsureNotClearedByArrestAsync(
        IApplicationDbContext db, Guid incidentId, Guid jurisdictionId, DateOnly date, AgencyNibrsSettings settings, CancellationToken cancellationToken)
    {
        var arrests = await NibrsArresteeLoader.ForIncidentAsync(db, incidentId, jurisdictionId, settings, cancellationToken);
        // The message names no arrest: whoever clears may not be allowed to open the arrests.
        if (arrests.ArresteesOn(incidentId).Any(a => a.Primary.ArrestDate <= date))
        {
            throw new Domain.Common.Exceptions.DomainException("nibrs.clearance.arrested",
                $"An arrest reported on this incident was made on or before {date:yyyy-MM-dd}, so the incident is cleared by arrest and can't be "
                + "cleared exceptionally on that date (DE 4, error 071). Check the arrests linked to it: correct a date, or turn off "
                + "\"report as arrestee\" on a link whose arrest did not clear this incident.");
        }
    }

    /// <summary>
    /// Applies the clearance to the case's incident, tracked by <paramref name="db"/> so the caller's
    /// save writes it with the case. The incident's own rules apply: refused when it is voided,
    /// archived, deleted or open in another user's hands, or when the date is after today.
    /// <para>
    /// The case closure's free-text reason is not copied to the incident: it stays in the case
    /// history, as the case events keep it out of the audit trail. When the closure replaces an
    /// earlier clearance, the reason recorded is that the case's closure replaced it.
    /// </para>
    /// </summary>
    public static async Task ApplyAsync(
        IApplicationDbContext db,
        Case caseRecord,
        CaseExceptionalClearance clearance,
        IModificationContext context,
        CancellationToken cancellationToken,
        Guid? conditionsConfirmedByUserId = null)
    {
        await CaseVisibility.EnsureIncidentSeenAsync(db, caseRecord.IncidentId, ClearingTheIncident, cancellationToken);
        var incident = await db.Incidents.FirstOrDefaultAsync(i => i.Id == caseRecord.IncidentId, cancellationToken)
                       ?? throw new InvalidOperationException("The case's incident was not found, so it can't be cleared.");
        var settings = await AgencyNibrsSettings.GetAsync(db, incident.AgencyId, cancellationToken);
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(db, incident.AgencyId, cancellationToken);

        await EnsureNotClearedByArrestAsync(db, incident.Id, incident.JurisdictionId, clearance.Date, settings, cancellationToken);

        var reason = incident.IsClearedExceptionally ? ReplacedByCaseClosure : null;
        incident.ClearExceptionally(
            clearance.Code, clearance.Date, conditionsConfirmed: true, reason, caseRecord.Id,
            settings.Today(DateTime.UtcNow), context, lockTimeout, conditionsConfirmedByUserId);
    }
}

/// <summary>The clearance input's rules, for the close and request-closure validators.</summary>
internal static class CaseClearanceValidation
{
    public static void Add<T>(AbstractValidator<T> validator, Func<T, string> disposition, Func<T, CaseClearanceInput?> clearance)
    {
        validator.RuleFor(x => clearance(x)).NotNull()
            .When(x => disposition(x) == CaseDispositions.ClearedExceptionally)
            .WithName("ExceptionalClearance")
            .WithMessage("\"Cleared by exceptional means\" needs the reason (A to E) and the date the incident was cleared.");

        validator.RuleFor(x => clearance(x)).Null()
            .When(x => disposition(x) != CaseDispositions.ClearedExceptionally)
            .WithName("ExceptionalClearance")
            .WithMessage("An exceptional clearance goes only with the disposition \"Cleared by exceptional means\".");

        validator.RuleFor(x => clearance(x)!.Code)
            .Must(c => NibrsCodes.ClearedExceptionally.Contains(c?.Trim().ToUpperInvariant()))
            .When(x => clearance(x) is not null)
            .WithName("ExceptionalClearance.Code")
            .WithMessage("Choose how the incident was cleared exceptionally: A to E.");

        validator.RuleFor(x => clearance(x)!.Date).NotEmpty()
            .When(x => clearance(x) is not null)
            .WithName("ExceptionalClearance.Date")
            .WithMessage("Enter the date the incident was cleared.");

        validator.RuleFor(x => clearance(x)!.ConditionsConfirmed).Equal(true)
            .When(x => clearance(x) is not null)
            .WithName("ExceptionalClearance.ConditionsConfirmed")
            .WithMessage("Confirm all four conditions for an exceptional clearance.");
    }
}

/// <summary>Whether a direct change of an incident's exceptional clearance is allowed (<see cref="CaseClearance.CheckDirectChangeAsync"/>).</summary>
/// <param name="Refusal">The refusal the command would throw, or null when the change is allowed.</param>
/// <param name="SelfApproved">The case's own investigator makes the change because the agency allows self-approval.</param>
internal sealed record DirectClearanceCheck(DomainException? Refusal, bool SelfApproved)
{
    public static DirectClearanceCheck Allowed { get; } = new(Refusal: null, SelfApproved: false);
}
