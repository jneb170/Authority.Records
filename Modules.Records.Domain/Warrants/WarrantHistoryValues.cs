namespace Modules.Records.Domain.Warrants;

// The fixed lists of a warrant's history (roadmap 1.16, PR 3; Documents/specs/1.16-warrants.md, D5, D15 to D19, D31,
// D33). Facts the agency records, not agency policy.

/// <summary>How a warrant was served (D15).</summary>
public enum WarrantServiceMethod
{
    /// <summary>By a finalized arrest of the agency whose arrestee is the subject.</summary>
    Arrested,

    /// <summary>The person was already held, here or on pickup from another agency.</summary>
    ServedInCustody,

    Surrendered,
    Other,
}

/// <summary>A closing entry other than service (D5).</summary>
public enum WarrantStatusKind
{
    Recalled,
    Quashed,
    Expired,
    ReturnedUnserved,
    Superseded,
    Cancelled,
}

/// <summary>Why a warrant was cancelled: NCIC's cancel, not clear (D5).</summary>
public enum WarrantCancelReason
{
    EnteredInError,
    Duplicate,
}

/// <summary>From whom the agency learned of a closing or a confirmation (D5).</summary>
public enum WarrantSource
{
    Court,
    Clerk,
    Prosecutor,
    Magistrate,
    OtherAgency,
    State,
    Other,
}

/// <summary>With whom a warrant was confirmed before service (D31).</summary>
public enum WarrantConfirmedWith
{
    Court,
    Clerk,
    DispatchOrRecords,
    StateFile,
    Other,
}

/// <summary>What a confirmation found (D31).</summary>
public enum WarrantConfirmationOutcome
{
    Confirmed,
    NotConfirmed,
    NoAnswer,
}

/// <summary>Whom a validation contacted (D18).</summary>
public enum WarrantValidationContact
{
    Court,
    Clerk,
    Prosecutor,
    Other,
}

/// <summary>What a validation found (D18).</summary>
public enum WarrantValidationOutcome
{
    StillValid,
    NoLongerValid,
}

/// <summary>What a terminal operator did in the state file (D19). Recorded by hand: the RMS sends nothing.</summary>
public enum WarrantStateFileEntryKind
{
    Entered,
    Modified,
    Located,
    Cleared,
    Cancelled,
    Purged,
}

/// <summary>The kinds of history entry, for the one history event (D5 to D33).</summary>
public enum WarrantHistoryKind
{
    Confirmation,
    ServiceAttempt,
    Locate,
    Service,
    Status,
    SecondPartyCheck,
    Validation,
    StateFileEntry,
}

/// <summary>What happened to a history entry.</summary>
public enum WarrantHistoryAction
{
    Recorded,
    Withdrawn,
}

/// <summary>
/// When a warrant's next validation falls due (D18), and the inverse the lists use so SQL and C# agree exactly: the first
/// validation is <c>firstDays</c> after its base date (the state file entry or the date received), later ones
/// <c>months</c> after the last validation that found it still valid, clamped to the month's end.
/// </summary>
public static class WarrantValidationDue
{
    public static DateOnly DueOn(DateOnly baseOn, bool baseIsValidation, int firstDays, int months) =>
        baseIsValidation ? baseOn.AddMonths(months) : baseOn.AddDays(firstDays);

    /// <summary>The latest first-validation base date whose due date is on or before <paramref name="cutoff"/>.</summary>
    public static DateOnly LatestFirstBase(DateOnly cutoff, int firstDays) => cutoff.AddDays(-firstDays);

    /// <summary>
    /// The latest validation date whose due date (that date plus <paramref name="months"/>, clamped to the month's end)
    /// is on or before <paramref name="cutoff"/>. <c>AddMonths</c> never decreases, so the dates that qualify are all those
    /// up to this one.
    /// </summary>
    public static DateOnly LatestValidationBase(DateOnly cutoff, int months)
    {
        var candidate = cutoff.AddMonths(-months);
        while (candidate.AddDays(1).AddMonths(months) <= cutoff)
            candidate = candidate.AddDays(1);
        while (candidate.AddMonths(months) > cutoff)
            candidate = candidate.AddDays(-1);
        return candidate;
    }
}
