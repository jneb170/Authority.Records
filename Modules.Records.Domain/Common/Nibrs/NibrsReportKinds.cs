namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>The record a NIBRS report is built from (roadmap 1.2, specification section 5).</summary>
public enum NibrsReportSourceKind
{
    /// <summary>An incident: its Group A Incident Report.</summary>
    Incident,

    /// <summary>An arrest that is the primary record of a Group B Arrest Report.</summary>
    Arrest,

    /// <summary>A citation that is the primary record of a Group B Arrest Report (an apprehension with no arrest).</summary>
    Citation,
}

/// <summary>The kind of report the state holds for a source record.</summary>
public enum NibrsReportType
{
    /// <summary>
    /// A Group A Incident Report: segments 1 to 7, with the Texas segments 8 and 9 for an agency whose state has the
    /// DPS addendum, including a standalone Segment 9 with no Group A offense.
    /// </summary>
    GroupAIncident,

    /// <summary>A Group B Arrest Report (Segment 7): one apprehension for a Group B offense with no Group A incident.</summary>
    GroupBArrest,
}

/// <summary>Where a report the state accepted stands now.</summary>
public enum NibrsReportStatus
{
    /// <summary>What the state accepted is what the record reports now.</summary>
    Accepted,

    /// <summary>
    /// A reportable field changed since the state accepted the report, or the state holds a copy this agency did not record
    /// (roadmap 1.15, 056 and 759): resubmit it, a delete and then the whole report.
    /// </summary>
    ChangedSinceAcceptance,

    /// <summary>
    /// The record is no longer that kind of report (voided, deleted, no Group A offense, a Group B apprehension now an
    /// arrestee on a Group A incident): ask the state to delete it (action D).
    /// </summary>
    DeletionNeeded,

    /// <summary>The state deleted the report. If the record becomes reportable again it is treated as never accepted.</summary>
    Deleted,
}

/// <summary>
/// What a delete action needs to name the report the state holds (errors 197, 797 to 799): the ORI, and DE 2 and DE 3
/// for a Group A report, or DE 41 and DE 42 for a Group B report, as the state accepted them.
/// </summary>
/// <param name="Ori">DE 1, the agency's ORI when the report was accepted; null when it was not set.</param>
/// <param name="Number">DE 2 Incident Number, or DE 41 Arrest Transaction Number.</param>
/// <param name="Date">DE 3 Incident Date, or DE 42 Arrest Date.</param>
public sealed record NibrsReportKeys(string? Ori, string Number, DateOnly? Date);

/// <summary>Why a record is not that kind of report now (roadmap 1.2, specification section 5).</summary>
public enum NibrsNotReportedReason
{
    Deleted,
    Voided,
    Draft,
    NoGroupAOffense,

    /// <summary>A Group B apprehension now reported as an arrestee on a Group A incident.</summary>
    ArresteeOnIncident,

    /// <summary>DE 45 is a Group A offense, reported with an incident.</summary>
    WaitingForIncident,

    /// <summary>A draft arrest or an unissued citation.</summary>
    NotReportedYet,

    /// <summary>No NIBRS offense, or another agency reports the arrest.</summary>
    NotReportable,

    /// <summary>The apprehension's primary record is now another record.</summary>
    ReportedUnderAnotherRecord,
}

/// <summary>
/// Why a record is not that kind of report now: a <see cref="Reason"/> and its <see cref="Detail"/>, which may name
/// another record or a linked incident. What is stored, listed, audited or answered to a command is
/// <see cref="Neutral"/>, which names no other record; the detail is shown only by a view that has checked the reader
/// may open what it names.
/// </summary>
public sealed record NibrsNotReported(NibrsNotReportedReason Reason, string Detail)
{
    /// <summary>The reason in words that name no other record and no incident.</summary>
    public string Neutral => Reason switch
    {
        NibrsNotReportedReason.Deleted => "The record is deleted.",
        NibrsNotReportedReason.Voided => "The incident is voided.",
        NibrsNotReportedReason.Draft => "The incident is a draft; it is reported once it is opened.",
        NibrsNotReportedReason.NoGroupAOffense => "The incident reports no Group A offense now.",
        NibrsNotReportedReason.ArresteeOnIncident => "Now reported with another report, not as a Group B Arrest Report.",
        NibrsNotReportedReason.WaitingForIncident => "Its arrest offense (DE 45) is a Group A offense now, which is reported with an incident.",
        NibrsNotReportedReason.NotReportedYet => "Not reportable now (a draft arrest or an unissued citation).",
        NibrsNotReportedReason.NotReportable => "No longer reported to NIBRS (its arrest offense, charges or type of arrest).",
        NibrsNotReportedReason.ReportedUnderAnotherRecord => "Reported under another record of the same apprehension.",
        _ => "No longer reported.",
    };
}
