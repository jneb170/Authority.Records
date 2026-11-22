using Modules.Records.Application.Cases;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.ReadModels;

/// <summary>
/// One row per case, flattened with the incident fields every case queue shows. Rebuilt in full
/// from the <see cref="Case"/> and <see cref="Incident"/> aggregates on every case event, so the
/// projection is idempotent and the read-model rebuild produces exactly the same row.
/// </summary>
public sealed class CaseReadModel
{
    public const int MaxSummaryLength = 500;

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    public Guid IncidentId { get; private set; }
    public long IncidentRecordNumber { get; private set; }
    public string IncidentNum { get; private set; } = string.Empty;
    public string IncidentSummary { get; private set; } = string.Empty;
    public DateTime? IncidentOccurredOn { get; private set; }

    /// <summary>
    /// The incident was deleted or voided. Such a case is left out of every queue, count, caseload
    /// and task list (see <c>CaseReadModelQueries.Listed</c>); restoring a deleted incident brings it back.
    /// </summary>
    public bool IncidentRemoved { get; private set; }

    public string Status { get; private set; } = string.Empty;
    public Guid? PrimaryInvestigatorUserId { get; private set; }
    public Guid? AssignedUnitId { get; private set; }
    public string? Disposition { get; private set; }

    public DateTime OpenedAtUtc { get; private set; }
    public DateTime? AssignedAtUtc { get; private set; }
    public DateTime StatusChangedAtUtc { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>
    /// Latest activity-log entry (not struck) or supplement added since the case opened; null when
    /// there is none. See <c>CaseActivityClock</c>.
    /// </summary>
    public DateTime? LastActivityAtUtc { get; private set; }

    /// <summary>Latest supplement written on the incident since the case opened (the progress-supplement clock).</summary>
    public DateTime? LastSupplementAtUtc { get; private set; }

    /// <summary>Tasks on the case still open.</summary>
    public int OpenTaskCount { get; private set; }

    /// <summary>Earliest due date among the open tasks; null when there are none. Agency calendar date.</summary>
    public DateOnly? NextTaskDueOn { get; private set; }

    /// <summary>New, unassigned, never assigned and not yet screened: the "To screen" queue.</summary>
    public bool AwaitingScreening { get; private set; }

    /// <summary>Accepted or Declined when a screening decision was recorded.</summary>
    public string? ScreeningDecision { get; private set; }
    public DateTime? ScreenedAtUtc { get; private set; }

    /// <summary>
    /// Codes of the solvability factors present in the latest assessment, comma-separated; empty
    /// when it found none and null when the factors were never recorded.
    /// </summary>
    public string? SolvabilityFactors { get; private set; }
    public DateTime? SolvabilityAssessedAtUtc { get; private set; }

    /// <summary>"Suspend" or "Close" while a request waits for a supervisor: the "Awaiting approval" queue.</summary>
    public string? PendingRequestKind { get; private set; }

    /// <summary>The suspension reason or disposition asked for in the waiting request.</summary>
    public string? PendingRequestDisposition { get; private set; }
    public DateTime? PendingRequestedAtUtc { get; private set; }
    public Guid? PendingRequestedByUserId { get; private set; }

    /// <summary>
    /// When the latest request was returned to the investigator who asked, while that investigator
    /// still holds the case, it is still open and nothing newer has been asked; null otherwise.
    /// </summary>
    public DateTime? RequestReturnedAtUtc { get; private set; }

    /// <summary>Draft filings not yet sent to the prosecutor.</summary>
    public int FilingDraftCount { get; private set; }

    /// <summary>Filings sent and waiting for the prosecutor's decision.</summary>
    public int FilingsAwaitingDecision { get; private set; }

    /// <summary>A filing the prosecutor returned for more work has not been refiled.</summary>
    public bool FilingNeedsRefiling { get; private set; }

    /// <summary>The earliest arrest linked to the incident that no filing covers (by arrest or by defendant).</summary>
    public DateTime? UnfiledArrestAtUtc { get; private set; }

    /// <summary>The earliest arrest of a draft filing whose defendant is in custody: the in-custody filing clock.</summary>
    public DateTime? FilingInCustodySinceUtc { get; private set; }

    /// <summary>Status of the most recent filing, discarded drafts aside; null when never filed.</summary>
    public string? LatestFilingStatus { get; private set; }

    /// <summary>Open, and a draft to send, a returned filing to refile, or an arrest with no filing: the "To file" queue.</summary>
    public bool ToFile => FilingDraftCount > 0 || FilingNeedsRefiling || UnfiledArrestAtUtc != null;

    private CaseReadModel() { } // EF

    public static CaseReadModel From(Case source, CaseIncident? incident, CaseProgress progress)
    {
        var rm = new CaseReadModel { Id = source.Id };
        rm.Apply(source, incident, progress);
        return rm;
    }

    /// <summary>Overwrites every field from the aggregate. Safe to call repeatedly.</summary>
    public void Apply(Case source, CaseIncident? incident, CaseProgress progress)
    {
        JurisdictionId            = source.JurisdictionId;
        AgencyId                  = source.AgencyId;
        IncidentId                = source.IncidentId;
        Status                    = source.Status.ToString();
        PrimaryInvestigatorUserId = source.PrimaryInvestigatorUserId;
        AssignedUnitId            = source.AssignedUnitId;
        Disposition               = source.Disposition;
        OpenedAtUtc               = source.OpenedAtUtc;
        AssignedAtUtc             = source.AssignedAtUtc;
        StatusChangedAtUtc        = source.StatusChangedAtUtc;
        ClosedAtUtc               = source.ClosedAtUtc;
        UpdatedAtUtc              = source.ModifiedAt ?? source.StatusChangedAtUtc;
        LastActivityAtUtc         = progress.LastActivityAtUtc;
        LastSupplementAtUtc       = progress.LastSupplementAtUtc;
        OpenTaskCount             = progress.OpenTaskCount;
        NextTaskDueOn             = progress.NextTaskDueOn;
        AwaitingScreening         = source.AwaitingScreening;
        ScreeningDecision         = source.ScreeningDecision;
        ScreenedAtUtc             = source.ScreenedAtUtc;
        SolvabilityFactors        = progress.SolvabilityFactors;
        SolvabilityAssessedAtUtc  = progress.SolvabilityAssessedAtUtc;

        var pending = source.PendingClosureRequest;
        PendingRequestKind        = pending?.Kind;
        PendingRequestDisposition = pending?.Disposition;
        PendingRequestedAtUtc     = pending?.RequestedAtUtc;
        PendingRequestedByUserId  = pending?.RequestedByUserId;
        RequestReturnedAtUtc      = source.ReturnedClosureRequest?.DecidedAtUtc;

        var filing = progress.Filing ?? CaseFilingState.None;
        FilingDraftCount          = filing.DraftCount;
        FilingsAwaitingDecision   = filing.AwaitingDecisionCount;
        FilingNeedsRefiling       = filing.NeedsRefiling;
        UnfiledArrestAtUtc        = filing.UnfiledArrestAtUtc;
        FilingInCustodySinceUtc   = filing.InCustodySinceUtc;
        LatestFilingStatus        = filing.LatestStatus;

        if (incident is null)
            return;

        IncidentRecordNumber = incident.RecordNumber;
        IncidentNum          = incident.IncidentNum;
        IncidentSummary      = incident.Description.Length > MaxSummaryLength
            ? incident.Description[..MaxSummaryLength]
            : incident.Description;
        IncidentOccurredOn   = incident.OccurredOn;
        IncidentRemoved      = incident.IsRemoved;
    }
}
