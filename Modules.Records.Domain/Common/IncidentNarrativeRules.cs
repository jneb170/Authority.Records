using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Common;

/// <summary>
/// Which narrative changes an incident's lifecycle allows (issue #123).
/// <list type="bullet">
/// <item>Draft and Open: anything, as before.</item>
/// <item>Closed: the report is final. Its own narratives can't be added, edited, deleted or
/// restored; follow-up goes in as a supplement (a narrative flagged as one, written from the case
/// page), and supplements stay editable by their rules. Reopening the incident lifts this.</item>
/// <item>Archived, Voided or deleted: nothing changes.</item>
/// </list>
/// </summary>
public static class IncidentNarrativeRules
{
    public static void EnsureCanChange(RecordStatus status, bool incidentIsDeleted, bool isSupplement)
    {
        if (incidentIsDeleted)
            Refuse("incident.narrative.deleted", "This incident has been deleted, so its narratives can't be changed.");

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
                    "This report is closed, so its narratives can't be changed. Write a supplement from the case page, or ask a supervisor to reopen the report.");
                break;
        }
    }

    /// <summary>Supplements follow an opened report: not on a draft, and not once it is archived or void.</summary>
    public static void EnsureCanAddSupplement(RecordStatus status, bool incidentIsDeleted)
    {
        if (status == RecordStatus.Draft)
            Refuse("incident.supplement.draft", "Supplements are added after the report is opened. Add a narrative to the draft instead.");

        EnsureCanChange(status, incidentIsDeleted, isSupplement: true);
    }

    private static void Refuse(string code, string message) => throw new DomainException(code, message);
}
