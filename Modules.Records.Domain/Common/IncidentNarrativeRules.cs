using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Common;

/// <summary>
/// Which narrative changes an incident's lifecycle allows (issue #123).
/// <list type="bullet">
/// <item>Draft and Open: anything, as before.</item>
/// <item>Closed: the report is final. Its own narratives can't be added, edited, deleted or
/// restored; follow-up goes in as a supplement (a narrative flagged as one, written from the incident
/// or the case page), and supplements stay editable by their rules. Reopening the incident lifts this.</item>
/// <item>Archived or Voided: nothing changes.</item>
/// </list>
/// A deleted incident does not freeze its narratives: its agency can still restore or delete
/// them, as <c>AgencyRecordAccess</c> intends, but nothing new is added to it.
/// </summary>
public static class IncidentNarrativeRules
{
    /// <summary>Before an existing narrative is locked, edited, deleted or restored.</summary>
    public static void EnsureCanChange(RecordStatus status, bool isSupplement)
    {
        switch (status)
        {
            case RecordStatus.Archived:
                Refuse("incident.narrative.archived", "This incident is archived, so its narratives can't be changed.");
                break;
            case RecordStatus.Voided:
                Refuse("incident.narrative.voided", "This incident is void, so its narratives can't be changed.");
                break;
            case RecordStatus.Closed when !isSupplement:
                Refuse(
                    "incident.narrative.closed",
                    "This report is closed, so its narratives can't be changed. Write a supplement instead, or ask a supervisor to reopen the report.");
                break;
        }
    }

    /// <summary>
    /// Before a narrative is added. Not to a deleted incident; a supplement only to an opened
    /// report (not a draft, and not once it is archived or void).
    /// </summary>
    public static void EnsureCanAdd(RecordStatus status, bool incidentIsDeleted, bool isSupplement)
    {
        if (incidentIsDeleted)
            Refuse("incident.narrative.deleted", "This incident has been deleted, so narratives can't be added to it.");

        if (isSupplement && status == RecordStatus.Draft)
            Refuse("incident.supplement.draft", "Supplements are added after the report is opened. Add a narrative to the draft instead.");

        EnsureCanChange(status, isSupplement);
    }

    private static void Refuse(string code, string message) => throw new DomainException(code, message);
}
