using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.Entities;

// Correct incident number (the owner's rulings of 14 December 2026 in Documents/rulings/web-incidents.md). The number
// is set when the report is created and is read only on every edit after that; a wrong one (a number the state rejects)
// is fixed by this separate act, with a reason, by someone granted incident.correct-number. The record keeps the latest
// correction, as it keeps its latest reopen, and the audit trail keeps every one.
public sealed partial class Incident
{
    /// <summary>The incident number before its latest correction. Null if the number was never corrected.</summary>
    public string? PreviousIncidentNum { get; private set; }

    /// <summary>Why the number was last corrected, as typed. Null if it was never corrected.</summary>
    public string? NumberCorrectionReason { get; private set; }

    /// <summary>When the number was last corrected (UTC).</summary>
    public DateTime? NumberCorrectedAtUtc { get; private set; }

    /// <summary>Who last corrected the number.</summary>
    public Guid? NumberCorrectedByUserId { get; private set; }

    /// <summary>
    /// Refuses a save that would change the incident number (the owner's ruling of 14 December 2026): only
    /// <see cref="CorrectIncidentNumber"/> changes it, so a page or API client cannot change it without the permission,
    /// the reason and the audit entry that act needs. Blanks around either side are not a change: a screen trims what it
    /// sends, and a number stored with them (an import, an older client) is still the report's, kept as it is.
    /// </summary>
    private void EnsureNumberUnchanged(IncidentDetails details)
    {
        if (!string.Equals(details.IncidentNum?.Trim(), IncidentNum?.Trim(), StringComparison.Ordinal))
            Refuse("incident.number.read-only",
                "The incident number can't be changed by editing the report. Use Correct incident number, which needs a reason.");
    }

    /// <summary>
    /// Whether the number may be corrected now, whatever the new number: not on a deleted, voided or archived report
    /// (each read only for good, or until restored), not while the report waits for review (it is read only then), and
    /// not while another user is editing it, whose save would carry the old number. The editor's own lock is no bar.
    /// </summary>
    public void EnsureIncidentNumberCorrectable(IModificationContext context, TimeSpan lockTimeout)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (IsDeleted)
            Refuse("incident.number.deleted", "This incident is deleted. Restore it before correcting its number.");
        if (Status == RecordStatus.Voided)
            Refuse("incident.number.voided", "A voided report can't be changed, so its number can't be corrected.");
        if (Status == RecordStatus.Archived)
            Refuse("incident.number.archived", "Archived reports are final, so the number can't be corrected.");
        EnsureNotAwaitingReview("renumbered");
        EnsureNotLockedByAnother(context.UserId, lockTimeout, $"Incident {RecordNumber}");
    }

    /// <summary>
    /// Replaces the incident number with <paramref name="newNumber"/>, keeping the number it replaces and
    /// <paramref name="reason"/> on the record. The new number is trimmed and put in capitals, and must be one NIBRS can
    /// report (<see cref="IncidentNumberCorrectionRules"/>) and differ from the current one. Whether another incident of
    /// the agency has it is the handler's check: the database's unique index is the last word.
    /// </summary>
    public void CorrectIncidentNumber(string newNumber, string reason, IModificationContext context, TimeSpan lockTimeout)
    {
        EnsureIncidentNumberCorrectable(context, lockTimeout);

        var number = IncidentNumberCorrectionRules.Normalize(newNumber);
        if (IncidentNumberCorrectionRules.Problem(number) is { } problem)
            Refuse(problem.Code, problem.Message);
        if (string.Equals(number, IncidentNum, StringComparison.Ordinal))
            Refuse("incident.number.unchanged", $"{number} is already this report's incident number.");

        var text = reason?.Trim() ?? string.Empty;
        if (text.Length == 0)
            Refuse("incident.number.reason-required", "Say why the incident number is being corrected.");
        if (text.Length > IncidentNumberCorrectionRules.ReasonMaxLength)
            Refuse("incident.number.reason-too-long",
                $"The reason can't be longer than {IncidentNumberCorrectionRules.ReasonMaxLength} characters.");

        var previous = IncidentNum;
        IncidentNum             = number;
        PreviousIncidentNum     = previous;
        NumberCorrectionReason  = text;
        NumberCorrectedAtUtc    = Clock.UtcNow;
        NumberCorrectedByUserId = context.UserId;

        AddDomainEvent(new IncidentNumberCorrectedDomainEvent(Id, context.UserId, previous, number, text));
    }
}
