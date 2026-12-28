using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// The incident's own NIBRS Administrative Segment fields (roadmap 1.2): DE 2A Cargo Theft and
/// DE 4 and DE 5, the exceptional clearance. DE 1 (ORI) is the agency's setting, DE 2 the incident
/// number and DE 3 its occurrence time, so they are not repeated here. Clearance by arrest is not
/// stored: an incident is cleared by arrest when it has a reportable arrestee.
/// </summary>
public sealed partial class Incident
{
    public const int ClearanceReasonMaxLength = 500;

    /// <summary>
    /// The administrative segment's columns, the Texas family violence override, the family violence section's answer
    /// (post-MVP item 7), the drug types reported first and the Texas drug seizure data (roadmap 1.10N): saved by their own
    /// commands (the NIBRS section, the family violence section, an exceptional clearance), not by the incident's save, so they
    /// do not move its content version (1.25 PR 5).
    /// </summary>
    private static readonly HashSet<string> NibrsAdministrativeColumns =
    [
        nameof(CargoTheft), nameof(ExceptionalClearance), nameof(ExceptionalClearanceDate), nameof(TexasFamilyViolenceOverride),
        nameof(FamilyViolenceAnswer), nameof(NibrsDrugPriority),
        nameof(TexasMarijuanaFieldType), nameof(TexasMarijuanaFieldCount), nameof(TexasMethamphetamineLabs), nameof(TexasAmphetamineLabs),
        nameof(TexasP2pLabs), nameof(TexasPcpLabs), nameof(TexasCrackCocaineLabs), nameof(TexasOtherLabs),
    ];

    /// <summary>
    /// The review columns (roadmap 1.1): a review step, or a change in an amendment sending the report back for approval
    /// (Amended), says nothing new about the report, so it does not move the content version an edit began from. A NIBRS
    /// answer saved on its own in the middle of an amendment would otherwise refuse the editor's own details save.
    /// </summary>
    private static readonly HashSet<string> ReviewColumns =
        [nameof(ReviewStatus), nameof(ApprovedAtUtc), nameof(ApprovedByUserId), nameof(ApprovalWasSelf)];

    /// <summary>
    /// Who checked the filled-in answers and when (roadmap 4.13, entry by type, E14): written by the submit and the open, and emptied by
    /// a NIBRS change, neither of which may refuse the editor's own details save.
    /// </summary>
    private static readonly HashSet<string> CheckColumns = [nameof(StateAnswersCheckedOnUtc), nameof(StateAnswersCheckedByUserId)];

    /// <inheritdoc />
    public override bool IsSavedSeparately(string column) =>
        NibrsAdministrativeColumns.Contains(column) || ReviewColumns.Contains(column) || CheckColumns.Contains(column);

    /// <summary>DE 2A: whether the incident involved a cargo theft. Null until answered.</summary>
    public bool? CargoTheft { get; private set; }

    /// <summary>DE 4: A to E (<see cref="NibrsCodes.ClearedExceptionally"/>), or null for N = Not Applicable.</summary>
    public string? ExceptionalClearance { get; private set; }

    /// <summary>DE 5: the agency-local date the incident was cleared exceptionally. Set exactly when <see cref="ExceptionalClearance"/> is.</summary>
    public DateOnly? ExceptionalClearanceDate { get; private set; }

    public bool IsClearedExceptionally => ExceptionalClearance is not null;

    /// <summary>
    /// Answers DE 2A. Part of the report, so the NIBRS segments' edit rules apply: free on a draft,
    /// the editor's lock afterwards, refused when voided or archived.
    /// </summary>
    public void SetCargoTheft(bool? cargoTheft, IModificationContext context)
    {
        EnsureCanEditNibrs(context);
        if (CargoTheft == cargoTheft)
            return;

        // The officer's own answer: it is no longer a filled-in one (roadmap 4.13, entry by type, E13).
        ByTheOfficer(Id, () => CargoTheft = cargoTheft);
        var answer = cargoTheft switch { true => "Y", false => "N", _ => "not answered" };
        RaiseNibrsChanged(IncidentNibrsSegments.Administrative, Id, IncidentNibrsChanges.Updated, $"Cargo theft (DE 2A) {answer}", context);
    }

    /// <summary>
    /// Clears the incident by exceptional means (DE 4 and DE 5), or replaces an earlier exceptional
    /// clearance.
    /// <para>
    /// <b>No lock, on purpose.</b> A clearance is an update to a report already made (NIBRS User
    /// Manual 3.4), recorded by whoever clears the case, usually after the report is closed. It
    /// changes only DE 4 and DE 5, which no other form edits, so it does not take the incident's
    /// lock and is allowed on a draft, open or closed incident; requiring a supervisor to reopen or
    /// override every closed report would keep clearances out of the system. It is refused while
    /// another user holds an active lock, so it cannot interleave with an edit in progress, and the
    /// incident's concurrency token rejects a racing save. Who may clear is decided by the
    /// <c>incident.clear</c> permission, checked before this is called.
    /// </para>
    /// </summary>
    /// <param name="code">A to E. Removing a clearance is <see cref="RemoveExceptionalClearance"/>.</param>
    /// <param name="date">DE 5, agency-local; not after <paramref name="agencyToday"/> (error 105).</param>
    /// <param name="conditionsConfirmed">
    /// The user confirmed the four conditions DE 4 requires: the offender is identified, there is
    /// probable cause to arrest, charge and prosecute, the offender's location is known, and a reason
    /// outside the agency's control prevents the arrest.
    /// </param>
    /// <param name="reason">Why; required when an existing clearance is replaced.</param>
    /// <param name="caseId">The case whose closure clears the incident, if any.</param>
    /// <param name="conditionsConfirmedByUserId">
    /// Who confirmed the four conditions, when not the user making the change: the investigator who
    /// asked for the case's closure, which a supervisor approves.
    /// </param>
    public void ClearExceptionally(
        string code,
        DateOnly date,
        bool conditionsConfirmed,
        string? reason,
        Guid? caseId,
        DateOnly agencyToday,
        IModificationContext context,
        TimeSpan lockTimeout,
        Guid? conditionsConfirmedByUserId = null,
        bool selfApproved = false)
    {
        EnsureCanChangeClearance(context, lockTimeout);

        var normalized = code?.Trim().ToUpperInvariant();
        if (normalized is null || !NibrsCodes.ClearedExceptionally.Contains(normalized))
        {
            throw new DomainException("nibrs.clearance.code",
                "Choose how the incident was cleared exceptionally: A to E (DE 4, error 104).");
        }

        if (date > agencyToday)
        {
            throw new DomainException("nibrs.clearance.future-date",
                "The exceptional clearance date can't be after today (DE 5, error 105).");
        }

        if (!conditionsConfirmed)
        {
            throw new DomainException("nibrs.clearance.conditions",
                "Confirm all four conditions for an exceptional clearance: the offender is identified, there is probable cause to "
                + "arrest, charge and prosecute, the offender's location is known, and a reason outside the agency's control prevents the arrest.");
        }

        var text = NormalizeClearanceReason(reason);

        // The same clearance again changes nothing, so it needs no reason (a retried request).
        if (ExceptionalClearance == normalized && ExceptionalClearanceDate == date)
            return;

        if (IsClearedExceptionally && text is null)
        {
            throw new DomainException("nibrs.clearance.reason-required",
                "The incident is already cleared exceptionally. Give a reason for changing the clearance.");
        }

        var previousCode = ExceptionalClearance;
        var previousDate = ExceptionalClearanceDate;
        ExceptionalClearance = normalized;
        ExceptionalClearanceDate = date;

        AddDomainEvent(new IncidentExceptionalClearanceChangedDomainEvent(
            Id, previousCode, previousDate, normalized, date, ConditionsConfirmed: true, text, caseId, context.UserId,
            conditionsConfirmedByUserId ?? context.UserId, selfApproved));
    }

    /// <summary>
    /// Removes the exceptional clearance (DE 4 back to N = Not Applicable, DE 5 blank), with a
    /// reason. The same rules as <see cref="ClearExceptionally"/> apply.
    /// </summary>
    public void RemoveExceptionalClearance(string reason, IModificationContext context, TimeSpan lockTimeout, bool selfApproved = false)
    {
        EnsureCanChangeClearance(context, lockTimeout);

        var text = NormalizeClearanceReason(reason)
            ?? throw new DomainException("nibrs.clearance.reason-required", "Give a reason for removing the exceptional clearance.");

        if (!IsClearedExceptionally)
            return;

        var previousCode = ExceptionalClearance;
        var previousDate = ExceptionalClearanceDate;
        ExceptionalClearance = null;
        ExceptionalClearanceDate = null;

        AddDomainEvent(new IncidentExceptionalClearanceChangedDomainEvent(
            Id, previousCode, previousDate, null, null, ConditionsConfirmed: false, text, null, context.UserId, null, selfApproved));
    }

    /// <summary>
    /// The incident's state still lets its exceptional clearance change: it is not deleted, voided or archived. A
    /// request to close its case as cleared exceptionally is refused on the same terms, so no approver is left with a
    /// request they cannot approve. Whether another user holds the lock is checked only when the clearance changes.
    /// </summary>
    public void EnsureClearanceMayChange()
    {
        if (IsDeleted)
            throw new DomainException("record.deleted", "Deleted incidents can't be changed.");

        if (Status == RecordStatus.Voided)
            throw new DomainException("record.voided", "The incident has been voided and can no longer be changed.");

        if (Status == RecordStatus.Archived)
            throw new DomainException("record.archived", "Archived incidents can't be changed.");
    }

    private void EnsureCanChangeClearance(IModificationContext context, TimeSpan lockTimeout)
    {
        EnsureClearanceMayChange();
        EnsureNotLockedByAnother(context.UserId, lockTimeout, $"Incident {IncidentNum}");
    }

    private static string? NormalizeClearanceReason(string? reason)
    {
        var text = reason?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;

        if (text.Length > ClearanceReasonMaxLength)
        {
            throw new DomainException("nibrs.clearance.reason-too-long",
                $"The reason can't be longer than {ClearanceReasonMaxLength} characters.");
        }

        return text;
    }
}
