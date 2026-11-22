namespace Modules.Records.Domain.Common;

/// <summary>
/// Where the investigative work on a <see cref="Entities.Case"/> stands now. This is not the
/// incident report's <see cref="RecordStatus"/> (a report closes when it is approved and final;
/// a case closes when the work ends), and it is not a disposition or a clearance.
/// Stored as the enum name, so the numeric values may be reordered but the names must stay stable.
/// </summary>
public enum CaseStatus
{
    /// <summary>Awaiting screening or a person. The only status with no primary investigator.</summary>
    Unassigned = 0,

    /// <summary>Being worked by the primary investigator.</summary>
    Active = 1,

    /// <summary>Waiting on forensic results.</summary>
    PendingLab = 2,

    /// <summary>Arrest warrant issued, suspect not in custody.</summary>
    PendingWarrant = 3,

    /// <summary>Filed with the prosecutor, awaiting a charging decision or trial.</summary>
    PendingProsecution = 4,

    /// <summary>No workable leads; not being worked and can be reopened. Requires a reason.</summary>
    Suspended = 5,

    /// <summary>Work finished. Requires a disposition and a reason.</summary>
    Closed = 6,
}

public static class CaseStatuses
{
    /// <summary>Statuses an investigator moves a case between while it is being worked.</summary>
    public static readonly IReadOnlyList<CaseStatus> Working =
    [
        CaseStatus.Active,
        CaseStatus.PendingLab,
        CaseStatus.PendingWarrant,
        CaseStatus.PendingProsecution,
    ];

    public static bool IsWorking(CaseStatus status) => Working.Contains(status);

    /// <summary>The case is open (anything but suspended or closed), so it counts toward caseload.</summary>
    public static bool IsOpen(CaseStatus status) => status is not (CaseStatus.Suspended or CaseStatus.Closed);

    public static string Label(CaseStatus status) => status switch
    {
        CaseStatus.Unassigned         => "Unassigned",
        CaseStatus.Active             => "Active",
        CaseStatus.PendingLab         => "Pending: lab",
        CaseStatus.PendingWarrant     => "Pending: warrant",
        CaseStatus.PendingProsecution => "Pending: prosecution",
        CaseStatus.Suspended          => "Suspended",
        CaseStatus.Closed             => "Closed",
        _                             => status.ToString(),
    };

    public static string Label(string status)
        => Enum.TryParse<CaseStatus>(status, out var parsed) ? Label(parsed) : status;
}
