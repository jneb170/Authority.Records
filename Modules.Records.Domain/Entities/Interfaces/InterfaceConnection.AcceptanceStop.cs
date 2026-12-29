using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>
/// Why a connection's acceptance stopped, by name (roadmap 1G.0 PR 23, automatic acceptance, A16). Stored as text: the release before
/// honours any stop, whatever its word.
/// </summary>
public static class InterfaceAcceptanceStopReasons
{
    /// <summary>More automatic acceptances of live traffic within an hour than the connection's limit.</summary>
    public const string TooMany = "TooMany";

    /// <summary>Of the latest automatic acceptances, as many as the connection's limit were undone or overruled by a person.</summary>
    public const string OftenOverruled = "OftenOverruled";

    /// <summary>Tries that failed on our side, one after another.</summary>
    public const string OurErrors = "OurErrors";

    /// <summary>A new mapping was put live, and the request did not say that acceptance goes on.</summary>
    public const string MappingChanged = "MappingChanged";

    /// <summary>The review date of the agreement the connection runs under has passed (D3).</summary>
    public const string AgreementDue = "AgreementDue";

    public static readonly IReadOnlyList<string> All = [TooMany, OftenOverruled, OurErrors, MappingChanged, AgreementDue];
}

/// <summary>Why a person starts a connection's acceptance again (A17): a short list, said in the history and the audit row.</summary>
public static class InterfaceAcceptanceResumeReasons
{
    public const string CauseFixed = "CauseFixed";
    public const string VolumeWasRight = "VolumeWasRight";
    public const string DecisionsChecked = "DecisionsChecked";
    public const string MappingChecked = "MappingChecked";
    public const string AgreementReviewed = "AgreementReviewed";

    public static readonly IReadOnlyDictionary<string, string> InWords = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [CauseFixed] = "what caused it was found and fixed",
        [VolumeWasRight] = "that much data was expected, and what was accepted is right",
        [DecisionsChecked] = "the latest decisions were read and are right",
        [MappingChecked] = "the new matching was checked against real messages",
        [AgreementReviewed] = "the agreement was reviewed and its date changed",
    };
}

/// <summary>What a change did to a connection's automatic acceptance as a whole: said on the change's event, which the home page's notifications hear (A18).</summary>
public enum InterfaceAcceptanceTurn
{
    Stopped = 1,
    StartedAgain = 2,
}

/// <summary>A change of the two limits that waits for a second person (A13, A16).</summary>
public sealed record InterfaceAcceptanceLimitsProposal(int HourlyLimit, int OverruledLimit, Guid ProposedByUserId, DateTime ProposedAtUtc, DateTime LapsesUtc);

// The limits that stop a connection's acceptance, the stop and the start again (roadmap 1G.0 PR 23, A16 to A18;
// Documents/specs/1G.0-automatic-acceptance.md, "When a connection stops itself"). The stop's two columns came with PR 22, which honours them.
public sealed partial class InterfaceConnection
{
    public const int HourlyLimitDefault = 30;
    public const int HourlyLimitMin = 5;
    public const int HourlyLimitMax = 1000;
    public const int OverruledLimitDefault = 3;
    public const int OverruledLimitMin = 1;
    public const int OverruledLimitMax = 10;

    /// <summary>How many of the latest automatic acceptances <see cref="AcceptanceOverruledLimit"/> is counted over.</summary>
    public const int OverruledOfLatest = 20;

    /// <summary>
    /// Within how long of its acceptance an undoing counts. A value typed over and a deleted draft count whenever that was: a report does
    /// not say when.
    /// </summary>
    public static readonly TimeSpan OverruledWithin = TimeSpan.FromDays(7);

    /// <summary>How many tries in a row may fail on our side before acceptance stops. Fixed.</summary>
    public const int ErrorsInARowLimit = 5;

    public const string NotStoppedCode = "interface.acceptance.not-stopped";
    public const string AgreementDueCode = "interface.acceptance.agreement-due";
    public const string LimitsCode = "interface.acceptance.limits";

    /// <summary>From when the limits count: the last start of acceptance after a stop. Null while it never stopped: everything counts.</summary>
    public DateTime? AcceptanceCountedFromUtc { get; private set; }

    /// <summary>More automatic acceptances of live traffic than this within 60 minutes stop acceptance (<see cref="InterfaceAcceptanceStopReasons.TooMany"/>).</summary>
    public int AcceptanceHourlyLimit { get; private set; } = HourlyLimitDefault;

    /// <summary>This many of the latest <see cref="OverruledOfLatest"/> undone or overruled stop acceptance (<see cref="InterfaceAcceptanceStopReasons.OftenOverruled"/>).</summary>
    public int AcceptanceOverruledLimit { get; private set; } = OverruledLimitDefault;

    /// <summary>Which version of the two limits this is, from 0. A change names the one its maker read.</summary>
    public int AcceptanceLimitsRevision { get; private set; }

    public int? ProposedHourlyLimit { get; private set; }
    public int? ProposedOverruledLimit { get; private set; }
    public Guid? LimitsProposedByUserId { get; private set; }
    public DateTime? LimitsProposedAtUtc { get; private set; }

    /// <summary>The proposal of limits that waits at <paramref name="nowUtc"/>, or null: none was made, or it lapsed as a rule's does.</summary>
    public InterfaceAcceptanceLimitsProposal? LimitsProposalAt(DateTime nowUtc) =>
        ProposedHourlyLimit is { } hourly && ProposedOverruledLimit is { } overruled && LimitsProposedByUserId is { } by
        && LimitsProposedAtUtc is { } at && nowUtc - at < InterfaceConnectionAcceptance.ProposalLasts
            ? new(hourly, overruled, by, at, at + InterfaceConnectionAcceptance.ProposalLasts)
            : null;

    /// <summary>
    /// Stops the connection's acceptance (A16): from now every kind that is on is read as a trial, and the older column says off, so the
    /// release before accepts nothing either. The connection keeps running: messages are stored and suggestions wait for people. By nobody:
    /// the engine found a limit reached, or a person's request had this follow (a new mapping). False, and nothing changed, when it is
    /// stopped already or retired.
    /// </summary>
    /// <param name="found">What was found, in words that finish "Automatic acceptance stopped:" and name no record.</param>
    /// <param name="followedRequestOf">
    /// The person whose request had the stop follow (a new matching put live), who needs no notification of it; nobody when the engine
    /// found a limit reached. The history line and the audit row are the system's either way.
    /// </param>
    public bool StopAcceptance(
        IReadOnlyCollection<InterfaceConnectionAcceptance> rules, string reason, string found, DateTime atUtc, Guid? followedRequestOf = null)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (!InterfaceAcceptanceStopReasons.All.Contains(reason))
            throw new ArgumentOutOfRangeException(nameof(reason), reason, "Not a reason acceptance stops for.");
        if (Status == InterfaceConnectionStatus.Retired || AcceptanceIsStopped)
            return false;
        AcceptanceStoppedUtc = atUtc;
        AcceptanceStopReason = reason;
        KeepTheCheckboxTrue(rules);
        Say($"automatic acceptance stopped: {found}. Incoming data waits for a person until someone starts it again", InterfaceConnectionChange.TheSystem, atUtc,
            InterfaceAcceptanceTurn.Stopped, followedRequestOf);
        return true;
    }

    /// <summary>
    /// A person starts acceptance again (A17): the stop is cleared and the limits count from now. Refused while the cause still holds:
    /// an agreement whose review date is past. It needs no second person, because it restores what was agreed before.
    /// </summary>
    /// <param name="reason">One of <see cref="InterfaceAcceptanceResumeReasons"/>.</param>
    public void ResumeAcceptance(IReadOnlyCollection<InterfaceConnectionAcceptance> rules, string reason, DateOnly agencyToday, Guid byUserId, DateTime atUtc)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (byUserId == Guid.Empty)
            throw new ArgumentException("A person starts acceptance again.", nameof(byUserId));
        EnsureNotRetired();
        if (!AcceptanceIsStopped)
            throw new DomainException(NotStoppedCode, "Automatic acceptance is not stopped on this connection.");
        if (!InterfaceAcceptanceResumeReasons.InWords.TryGetValue(reason, out var why))
            throw new DomainException("interface.acceptance.resume-reason", "Choose why acceptance is started again.");
        if (AgreementIsDue(agencyToday))
            throw new DomainException(AgreementDueCode,
                $"The agreement this connection runs under was due for review on {AgreementReviewDue:yyyy-MM-dd}. Record the review and its next date under Agreement, then start acceptance again.");
        AcceptanceStoppedUtc = null;
        AcceptanceStopReason = null;
        AcceptanceCountedFromUtc = atUtc;
        KeepTheCheckboxTrue(rules);
        Say($"automatic acceptance started again: {why}", byUserId, atUtc, InterfaceAcceptanceTurn.StartedAgain);
    }

    /// <summary>True when the agreement's review date is recorded and past on the agency's day (D3): acceptance stops, and is not started again, while it is.</summary>
    public bool AgreementIsDue(DateOnly agencyToday) => AgreementReviewDue is { } due && due < agencyToday;

    /// <summary>
    /// Sets the two limits (A16). A higher one accepts more: where the agency requires a second person it is only proposed, and the limits
    /// stand as they were until someone else confirms (<see cref="ConfirmAcceptanceLimits"/>). A lower one takes effect at once, and with it
    /// a proposal that waited is cleared. A request that changes nothing records nothing.
    /// </summary>
    /// <exception cref="RecordVersionConflictException">The limits were changed since <paramref name="expectedRevision"/>.</exception>
    public InterfaceAcceptanceChange SetAcceptanceLimits(
        int hourlyLimit, int overruledLimit, int expectedRevision, bool secondPersonRequired, Guid byUserId, DateTime atUtc)
    {
        if (byUserId == Guid.Empty)
            throw new ArgumentException("A person sets a limit.", nameof(byUserId));
        EnsureNotRetired();
        if (AcceptanceLimitsRevision != expectedRevision)
            throw new RecordVersionConflictException("limits");
        if (hourlyLimit is < HourlyLimitMin or > HourlyLimitMax)
            throw new DomainException(LimitsCode, $"The limit in an hour is a number from {HourlyLimitMin} to {HourlyLimitMax}.");
        if (overruledLimit is < OverruledLimitMin or > OverruledLimitMax)
            throw new DomainException(LimitsCode, $"The limit of undone or overruled changes is a number from {OverruledLimitMin} to {OverruledLimitMax}.");

        var raises = hourlyLimit > AcceptanceHourlyLimit || overruledLimit > AcceptanceOverruledLimit;
        if (raises && secondPersonRequired)
        {
            // What is lower holds from now; only what is higher waits.
            var (hourlyNow, overruledNow) = (Math.Min(hourlyLimit, AcceptanceHourlyLimit), Math.Min(overruledLimit, AcceptanceOverruledLimit));
            if (hourlyNow != AcceptanceHourlyLimit || overruledNow != AcceptanceOverruledLimit)
            {
                (AcceptanceHourlyLimit, AcceptanceOverruledLimit) = (hourlyNow, overruledNow);
                Say($"limits of automatic acceptance set to {LimitsInWords(hourlyNow, overruledNow)}", byUserId, atUtc);
            }
            ProposedHourlyLimit = hourlyLimit;
            ProposedOverruledLimit = overruledLimit;
            LimitsProposedByUserId = byUserId;
            LimitsProposedAtUtc = atUtc;
            AcceptanceLimitsRevision++;
            Say($"limits of automatic acceptance: {LimitsInWords(hourlyLimit, overruledLimit)} proposed; it waits for a second person", byUserId, atUtc);
            return InterfaceAcceptanceChange.Proposed;
        }

        if (hourlyLimit == AcceptanceHourlyLimit && overruledLimit == AcceptanceOverruledLimit && ProposedHourlyLimit is null)
            return InterfaceAcceptanceChange.Set;
        (AcceptanceHourlyLimit, AcceptanceOverruledLimit) = (hourlyLimit, overruledLimit);
        ClearLimitsProposal();
        AcceptanceLimitsRevision++;
        Say($"limits of automatic acceptance set to {LimitsInWords(hourlyLimit, overruledLimit)}", byUserId, atUtc);
        return InterfaceAcceptanceChange.Set;
    }

    /// <summary>The second person's confirmation of the proposed limits: they hold from now. Refused to the proposer and once the proposal lapsed.</summary>
    public void ConfirmAcceptanceLimits(int expectedRevision, Guid byUserId, DateTime atUtc)
    {
        if (byUserId == Guid.Empty)
            throw new ArgumentException("A person confirms a limit.", nameof(byUserId));
        EnsureNotRetired();
        if (LimitsProposalAt(atUtc) is not { } proposal)
            throw new DomainException(NoProposalCode, "No limits wait to be confirmed. A proposal lapses after 7 days.");
        if (AcceptanceLimitsRevision != expectedRevision)
            throw new RecordVersionConflictException("limits");
        if (proposal.ProposedByUserId == byUserId)
            throw new DomainException(SecondPersonCode, "Your agency requires a second person for this, and you proposed it. Someone else confirms it.");
        (AcceptanceHourlyLimit, AcceptanceOverruledLimit) = (proposal.HourlyLimit, proposal.OverruledLimit);
        ClearLimitsProposal();
        AcceptanceLimitsRevision++;
        Say($"limits of automatic acceptance set to {LimitsInWords(proposal.HourlyLimit, proposal.OverruledLimit)}, confirmed as they were proposed", byUserId, atUtc);
    }

    /// <summary>Takes the proposed limits back, by the proposer or anyone else who may set them. The limits stand as they were.</summary>
    public void TakeBackAcceptanceLimitsProposal(int expectedRevision, Guid byUserId, DateTime atUtc)
    {
        EnsureNotRetired();
        if (ProposedHourlyLimit is null)
            throw new DomainException(NoProposalCode, "No limits wait to be confirmed.");
        if (AcceptanceLimitsRevision != expectedRevision)
            throw new RecordVersionConflictException("limits");
        ClearLimitsProposal();
        AcceptanceLimitsRevision++;
        Say("limits of automatic acceptance: the proposal that waited for a second person was taken back", byUserId, atUtc);
    }

    private void ClearLimitsProposal()
    {
        ProposedHourlyLimit = null;
        ProposedOverruledLimit = null;
        LimitsProposedByUserId = null;
        LimitsProposedAtUtc = null;
    }

    private static string LimitsInWords(int hourly, int overruled) =>
        $"more than {hourly} in an hour, or {overruled} of the latest {OverruledOfLatest} undone or overruled";
}
