using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One entry in a case's activity log: a piece of investigative work (an interview, a canvass,
/// a lab submission) with when it was done, who did it and a short summary. Long accounts belong
/// in a supplement (a <see cref="Narrative"/> on the incident), which the entry can point to.
/// <para>
/// Logged through <see cref="Case.LogActivity"/>, which checks the case's state, but stored as
/// its own row with its own concurrency token rather than inside the case: two people logging
/// on the same case at once never conflict, and logging never touches the case's assignment or
/// status. Entries are never edited or removed. A mistaken one is struck with a reason and stays
/// visible.
/// </para>
/// </summary>
public sealed class CaseActivity : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int MaxSummaryLength = 2000;
    public const int MaxTypeCodeLength = 50;
    public const int MaxStrikeReasonLength = Case.MaxReasonLength;

    /// <summary>How far ahead of the server clock a performed time may be (device clocks drift).</summary>
    public static readonly TimeSpan AllowedClockSkew = TimeSpan.FromMinutes(5);

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid CaseId { get; private set; }
    public Guid IncidentId { get; private set; }

    /// <summary>Value of a <c>CaseActivityType</c> picklist item, e.g. "VictimContact".</summary>
    public string TypeCode { get; private set; } = string.Empty;

    /// <summary>When the work was done. Not the entry time, which is <see cref="LoggedOnUtc"/>.</summary>
    public DateTime PerformedOnUtc { get; private set; }
    public Guid PerformedByUserId { get; private set; }

    public DateTime LoggedOnUtc { get; private set; }
    public Guid LoggedByUserId { get; private set; }

    public string Summary { get; private set; } = string.Empty;

    /// <summary>A supplement on the case's incident that holds the full account. Optional.</summary>
    public Guid? NarrativeId { get; private set; }

    public DateTime? StruckOnUtc { get; private set; }
    public Guid? StruckByUserId { get; private set; }
    public string? StrikeReason { get; private set; }

    public bool IsStruck => StruckOnUtc.HasValue;

    private CaseActivity() { } // EF Core materialization: must not raise events.

    internal CaseActivity(
        Case caseRecord,
        string typeCode,
        DateTime performedOnUtc,
        string summary,
        Guid? narrativeId,
        Guid byUserId,
        DateTime nowUtc)
    {
        Id                = Guid.NewGuid();
        JurisdictionId    = caseRecord.JurisdictionId;
        AgencyId          = caseRecord.AgencyId;
        CaseId            = caseRecord.Id;
        IncidentId        = caseRecord.IncidentId;
        TypeCode          = typeCode;
        PerformedOnUtc    = performedOnUtc;
        PerformedByUserId = byUserId;
        LoggedOnUtc       = nowUtc;
        LoggedByUserId    = byUserId;
        Summary           = summary;
        NarrativeId       = narrativeId;

        AddDomainEvent(new CaseActivityLoggedDomainEvent(CaseId, IncidentId, Id, TypeCode, PerformedOnUtc, byUserId));
    }

    /// <summary>
    /// Strikes a mistaken entry. It stays in the log, shown struck through with who struck it,
    /// when and why, and stops counting as activity on the case.
    /// </summary>
    public void Strike(string reason, Guid byUserId, DateTime nowUtc)
    {
        if (IsStruck)
            throw new DomainException("case.activity.already-struck", "This entry is already struck.");

        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("case.activity.strike-reason", "Say why the entry is being struck.");

        var text = reason.Trim();
        if (text.Length > MaxStrikeReasonLength)
            throw new DomainException(
                "case.activity.strike-reason-length",
                $"The reason must not exceed {MaxStrikeReasonLength} characters.");

        StruckOnUtc    = nowUtc;
        StruckByUserId = byUserId;
        StrikeReason   = text;

        AddDomainEvent(new CaseActivityStruckDomainEvent(CaseId, IncidentId, Id, byUserId));
    }
}
