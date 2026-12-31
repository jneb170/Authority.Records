using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>Where a connection stands (roadmap 1G.0, D2).</summary>
public enum InterfaceConnectionStatus
{
    /// <summary>Being set up: nothing moves.</summary>
    Setup = 0,

    /// <summary>Its set-up steps are done; messages run the whole path and end as test results (D4).</summary>
    Test,

    /// <summary>Turned on by a holder of <c>interface.activate</c>.</summary>
    Live,

    /// <summary>Turned off for now; it goes live again by the same act.</summary>
    Paused,

    /// <summary>Never used again. It keeps its history and, from later PRs, its ledger.</summary>
    Retired,
}

/// <summary>
/// The information exchange agreement a connection to another party's system runs under (D3; CJIS CA-3 b and c,
/// AC-20): the other party and its ORI, what the other party is in law (D18's kind of destination) and the named person
/// of the agency who confirmed that, the date signed and the next review date and, for a vendor's cloud, that the CJIS
/// Security Addendum is signed and the vendor makes no other use of the data.
/// </summary>
/// <param name="OtherParty">The other party's name, as the agreement gives it.</param>
/// <param name="OtherPartyOri">The other party's ORI: nine capital letters and digits.</param>
/// <param name="DestinationKind">What the other party is in law; it must be the kind the connector declares.</param>
/// <param name="KindConfirmedBy">The person of the agency who confirmed <paramref name="DestinationKind"/>, by name.</param>
/// <param name="SignedOn">The day the agreement was signed.</param>
/// <param name="ReviewDue">The day it must next be reviewed (three years after signing by default: CJIS CA-3 c).</param>
/// <param name="VendorCloud">The other system is a vendor's hosted service.</param>
/// <param name="SecurityAddendumSigned">For a vendor's cloud: the vendor signed the CJIS Security Addendum.</param>
/// <param name="NoOtherUseOfData">For a vendor's cloud: the vendor makes no other use of the agency's data.</param>
public sealed record InterfaceAgreement(
    string? OtherParty,
    string? OtherPartyOri,
    InterfaceDestinationKind DestinationKind,
    string? KindConfirmedBy,
    DateOnly? SignedOn,
    DateOnly? ReviewDue,
    bool VendorCloud,
    bool SecurityAddendumSigned,
    bool NoOtherUseOfData)
{
    /// <summary>No agreement recorded.</summary>
    public static InterfaceAgreement None { get; } =
        new(null, null, InterfaceDestinationKind.Unspecified, null, null, null, false, false, false);

    /// <summary>
    /// What a connection whose connector is <paramref name="connectorKind"/> still lacks to go live, in plain words; empty
    /// when the agreement is complete.
    /// </summary>
    public IReadOnlyList<string> Missing(InterfaceDestinationKind connectorKind)
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(OtherParty))
            missing.Add("the other party");
        if (!NibrsSettings.IsValidOri(OtherPartyOri))
            missing.Add("the other party's ORI");
        if (DestinationKind == InterfaceDestinationKind.Unspecified)
            missing.Add("what the other party is in law");
        else if (DestinationKind != connectorKind)
            missing.Add($"what the other party is in law matching the connector ({InterfaceKindLabels.Of(connectorKind)})");
        if (string.IsNullOrWhiteSpace(KindConfirmedBy))
            missing.Add("who confirmed what the other party is");
        if (SignedOn is null)
            missing.Add("the date signed");
        if (ReviewDue is null)
            missing.Add("the next review date");
        if (VendorCloud && !SecurityAddendumSigned)
            missing.Add("the vendor's signed CJIS Security Addendum");
        if (VendorCloud && !NoOtherUseOfData)
            missing.Add("the vendor's promise to make no other use of the data");
        return missing;
    }
}

/// <summary>What an activation is decided on (D3, D5, D35), gathered by the handler from the connector, the host and the agency.</summary>
/// <param name="ReachesRealSystem">The connector reaches a system outside this server (not the loopback, not a simulator).</param>
/// <param name="ConnectorDestination">The kind of destination the connector declares.</param>
/// <param name="NeedsAgreement">The connector is to another party's system, so an agreement is needed (D3).</param>
/// <param name="LiveTrafficAllowed">The host's <c>Interfaces:LiveTraffic</c> switch (D5).</param>
/// <param name="SecondPersonRequired">The agency's setting: the last editor may not put it live (D35).</param>
public sealed record InterfaceActivation(
    bool ReachesRealSystem,
    InterfaceDestinationKind ConnectorDestination,
    bool NeedsAgreement,
    bool LiveTrafficAllowed,
    bool SecondPersonRequired,
    Guid ByUserId,
    DateOnly AgencyToday,
    DateTime AtUtc)
{
    /// <summary>What sending on it still needs (PR 13): an address the platform operator approved and a signing secret, where its connector asks for them. In plain words.</summary>
    public IReadOnlyList<string> SendingNeeds { get; init; } = [];
}

/// <summary>
/// One agency's set-up of one connector (roadmap 1G.0, D1 and D2; <c>Documents/specs/1G.0-interface-engine.md</c>). It is
/// made in <see cref="InterfaceConnectionStatus.Setup"/>, goes to <see cref="InterfaceConnectionStatus.Test"/> when its
/// set-up steps are done, and goes live only by <see cref="Activate"/> (<c>interface.activate</c>), never when made. It is
/// never deleted: a retired connection keeps its history, and its identifier is never used for another.
/// </summary>
/// <remarks>
/// Every change raises an event, written as the change's audit row, and adds a row to its own history
/// (<see cref="Changes"/>), which the people who read connections see without holding <c>audit.read</c>. Going live needs
/// the agreement for a connector to another party's system (D3), the host's live-traffic switch for one that reaches a
/// real system (D5), and, when the agency asks for it, someone other than its last editor (D35). Saves are checked
/// against <see cref="AggregateRoot.Version"/>.
/// </remarks>
public sealed partial class InterfaceConnection : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int NameMaxLength = 100;
    public const int ConnectorKeyMaxLength = 64;
    public const int OtherPartyMaxLength = 200;
    public const int ConfirmedByMaxLength = 200;
    public const int StatusMaxLength = 16;
    public const int DestinationKindMaxLength = 40;
    public const int SystemKindMaxLength = 32;

    /// <summary>How long after signing an agreement is next reviewed, by default (CJIS CA-3 c: every three years).</summary>
    public const int DefaultReviewYears = 3;

    private readonly List<InterfaceConnectionChange> _changes = [];

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The connector's key in the product's registry; never changes.</summary>
    public string ConnectorKey { get; private set; } = string.Empty;

    /// <summary>
    /// The kind of system it is to, copied from the connector when the connection is made (roadmap 1G.1, D33): what the database holds an agency to one live connection to the
    /// state's switch by. Never changes, as the connector does not.
    /// </summary>
    public InterfaceSystemKind SystemKind { get; private set; }

    public string Name { get; private set; } = string.Empty;
    public InterfaceConnectionStatus Status { get; private set; }

    public string? AgreementOtherParty { get; private set; }
    public string? AgreementOtherPartyOri { get; private set; }
    public InterfaceDestinationKind AgreementDestinationKind { get; private set; }
    public string? AgreementKindConfirmedBy { get; private set; }
    public DateOnly? AgreementSignedOn { get; private set; }
    public DateOnly? AgreementReviewDue { get; private set; }
    public bool AgreementVendorCloud { get; private set; }
    public bool AgreementSecurityAddendumSigned { get; private set; }
    public bool AgreementNoOtherUseOfData { get; private set; }

    /// <summary>
    /// Who last changed what the connection is (its name or agreement): the person D35 keeps from putting it live. A rule for incoming data is
    /// not such a change: where a second person is required it is proposed and confirmed on its own (A13).
    /// </summary>
    public Guid? LastEditedByUserId { get; private set; }

    /// <summary>Its history, newest last. Not loaded unless asked for; a change adds to it without loading it.</summary>
    public IReadOnlyCollection<InterfaceConnectionChange> Changes => _changes;

    private InterfaceConnection() { } // EF Core materialization: must not raise events.

    /// <summary>The agreement as recorded.</summary>
    public InterfaceAgreement Agreement => new(
        AgreementOtherParty, AgreementOtherPartyOri, AgreementDestinationKind, AgreementKindConfirmedBy, AgreementSignedOn,
        AgreementReviewDue, AgreementVendorCloud, AgreementSecurityAddendumSigned, AgreementNoOtherUseOfData);

    /// <summary>A new connection of the agency to <paramref name="connectorKey"/>, in set-up.</summary>
    public static InterfaceConnection Create(
        Guid jurisdictionId, Guid agencyId, string connectorKey, string name, Guid byUserId, DateTime atUtc,
        InterfaceSystemKind systemKind = InterfaceSystemKind.Unspecified)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty)
            throw new ArgumentException("A connection belongs to an agency.");
        var key = connectorKey?.Trim();
        if (string.IsNullOrEmpty(key) || key.Length > ConnectorKeyMaxLength)
            throw new DomainException("interface.connector", "Choose a connector.");

        var connection = new InterfaceConnection
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            ConnectorKey = key,
            SystemKind = systemKind,
            Name = CheckedName(name),
            Status = InterfaceConnectionStatus.Setup,
            AgreementDestinationKind = InterfaceDestinationKind.Unspecified,
            LastEditedByUserId = byUserId,
        };
        connection.AddDomainEvent(new InterfaceConnectionCreatedDomainEvent(connection.Id, agencyId, key, connection.Name));
        connection.Record(InterfaceConnectionChangeKinds.Created, $"Created for the connector {key}, in set-up.", byUserId, atUtc);
        return connection;
    }

    /// <summary>Renames it. A name that does not change records nothing.</summary>
    public void Rename(string name, Guid byUserId, DateTime atUtc)
    {
        EnsureNotRetired();
        var checkedName = CheckedName(name);
        if (checkedName == Name)
            return;
        var before = Name;
        Name = checkedName;
        LastEditedByUserId = byUserId;
        AddDomainEvent(new InterfaceConnectionChangedDomainEvent(Id, AgencyId, Name, "renamed"));
        Record(InterfaceConnectionChangeKinds.Renamed, $"Renamed from \"{before}\" to \"{Name}\".", byUserId, atUtc);
    }

    /// <summary>
    /// Records the agreement (D3). <paramref name="requiredFor"/> is the connector's kind of destination when the connector
    /// needs one (null otherwise): a live or paused connection then keeps a complete agreement, so a change cannot leave it
    /// running without one. <paramref name="agencyToday"/> bounds its dates (<see cref="Checked"/>). An agreement that does
    /// not change records nothing.
    /// </summary>
    public void RecordAgreement(
        InterfaceAgreement agreement, InterfaceDestinationKind? requiredFor, DateOnly agencyToday, Guid byUserId, DateTime atUtc)
    {
        EnsureNotRetired();
        var next = Checked(agreement, agencyToday);
        var before = Agreement;
        if (next == before)
            return;
        if (requiredFor is { } kind && Status is InterfaceConnectionStatus.Live or InterfaceConnectionStatus.Paused
            && next.Missing(kind) is { Count: > 0 } missing)
            throw new DomainException("interface.agreement-missing",
                $"This connection is {InterfaceKindLabels.Of(Status).ToLowerInvariant()}, so its agreement must stay complete. It would lack {Join(missing)}.");

        AgreementOtherParty = next.OtherParty;
        AgreementOtherPartyOri = next.OtherPartyOri;
        AgreementDestinationKind = next.DestinationKind;
        AgreementKindConfirmedBy = next.KindConfirmedBy;
        AgreementSignedOn = next.SignedOn;
        AgreementReviewDue = next.ReviewDue;
        AgreementVendorCloud = next.VendorCloud;
        AgreementSecurityAddendumSigned = next.SecurityAddendumSigned;
        AgreementNoOtherUseOfData = next.NoOtherUseOfData;
        LastEditedByUserId = byUserId;

        var changed = ChangedParts(before, next);
        AddDomainEvent(new InterfaceConnectionChangedDomainEvent(Id, AgencyId, Name, $"agreement changed ({string.Join(", ", changed)})"));
        Record(InterfaceConnectionChangeKinds.AgreementChanged, $"Agreement changed: {string.Join(", ", changed)}.", byUserId, atUtc);
    }

    /// <summary>
    /// Moves it from set-up to test (D2), once nothing is left in <paramref name="outstandingSteps"/> (the set-up steps the
    /// connector needs that are not done, in plain words).
    /// </summary>
    public void StartTesting(IReadOnlyCollection<string> outstandingSteps, Guid byUserId, DateTime atUtc)
    {
        EnsureNotRetired();
        if (Status != InterfaceConnectionStatus.Setup)
            throw WrongStatus("start testing");
        if (outstandingSteps.Count > 0)
            throw new DomainException("interface.connection.steps",
                $"Finish setting it up first: {Join(outstandingSteps.ToList())}.");
        ChangeStatus(InterfaceConnectionStatus.Test, byUserId, atUtc);
    }

    /// <summary>
    /// Puts it live, from test or paused (D2). Refused for a connector that reaches a real system while the host's live
    /// traffic is off (D5); without a complete agreement, or with one past its review date, when the connector needs one
    /// (D3); and to the person who last changed it when the agency requires a second person (D35).
    /// </summary>
    public void Activate(InterfaceActivation activation)
    {
        EnsureNotRetired();
        if (Status is not (InterfaceConnectionStatus.Test or InterfaceConnectionStatus.Paused))
            throw WrongStatus("put it live");
        if (activation.ReachesRealSystem && !activation.LiveTrafficAllowed)
            throw new DomainException("interface.live-traffic-off",
                "This connector reaches a real outside system, and this server does not allow real traffic. It stays in test.");
        if (activation.NeedsAgreement)
        {
            if (Agreement.Missing(activation.ConnectorDestination) is { Count: > 0 } missing)
                throw new DomainException("interface.agreement-missing",
                    $"Record the agreement this connection runs under before it goes live. It lacks {Join(missing)}.");
            if (AgreementReviewDue < activation.AgencyToday)
                throw new DomainException("interface.agreement-review-due",
                    "The agreement this connection runs under was due for review. Record the review before it goes live.");
        }
        if (activation.SendingNeeds.Count > 0)
            throw new DomainException("interface.sending.not-ready", $"Nothing can be sent on this connection yet: {Join(activation.SendingNeeds)}.");
        if (activation.SecondPersonRequired && LastEditedByUserId == activation.ByUserId)
            throw new DomainException("interface.second-person",
                "Your agency requires a second person to put a change live, and you made the last change to this connection.");
        ChangeStatus(InterfaceConnectionStatus.Live, activation.ByUserId, activation.AtUtc);
    }

    /// <summary>Pauses a live connection.</summary>
    public void Pause(Guid byUserId, DateTime atUtc)
    {
        EnsureNotRetired();
        if (Status != InterfaceConnectionStatus.Live)
            throw WrongStatus("pause it");
        ChangeStatus(InterfaceConnectionStatus.Paused, byUserId, atUtc);
    }

    /// <summary>Retires it for good (D2): it keeps its history, and nothing about it changes again.</summary>
    public void Retire(Guid byUserId, DateTime atUtc)
    {
        EnsureNotRetired();
        ChangeStatus(InterfaceConnectionStatus.Retired, byUserId, atUtc);
    }

    /// <summary>
    /// Says that a person had <paramref name="messages"/> of its held or failed messages processed again together (PR 9): one audit
    /// row with the cause and how many. It changes nothing of the connection, its version neither: the caller marks its row changed, so
    /// that the event is saved, and a pause at the same moment is a conflict.
    /// </summary>
    public void MessagesSentBack(bool testMode, InterfaceMessageOutcome outcome, InterfaceHeldCause cause, int messages)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(messages, 1);
        AddEventWithoutChange(new InterfaceMessagesSentBackDomainEvent(Id, AgencyId, Name, testMode, outcome, cause, messages));
    }

    /// <summary>
    /// As <see cref="MessagesSentBack"/>, for <paramref name="records"/> records that a person had sent again together (PR 12b), null where how many is not to be said;
    /// <paramref name="what"/> says which, naming none.
    /// </summary>
    public void RecordsSentAgain(string what, int? records)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(records ?? 0, nameof(records));
        AddEventWithoutChange(new InterfaceRecordsSentAgainDomainEvent(Id, AgencyId, Name, what, records));
    }

    /// <summary>A connection is never deleted (D2): retire it instead.</summary>
    public override void SoftDelete(Guid userId) =>
        throw new DomainException("interface.connection.never-deleted", "A connection is never deleted. Retire it instead.");

    /// <summary>
    /// The name trimmed, 1 to <see cref="NameMaxLength"/> characters, holding nothing a role's name may not (1.3R, R4,
    /// <see cref="AgencyRole.UnsafeCharacter"/>): its audit rows and history print it between double quotes, so a quote or
    /// an invisible character inside could make a row read as other text.
    /// </summary>
    public static string CheckedName(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > NameMaxLength)
            throw new DomainException("interface.connection.name", $"Give the connection a name of 1 to {NameMaxLength} characters.");
        if (UnsafeInName(trimmed) is { } unsafeText)
            throw new DomainException("interface.connection.name", $"A connection's name cannot hold {unsafeText}.");
        return trimmed;
    }

    /// <summary>What in a name it may not hold, in words, or null (<see cref="CheckedName"/>).</summary>
    public static string? UnsafeInName(string name) => AgencyRole.UnsafeCharacter(name);

    /// <summary>
    /// The agreement with its text trimmed, its ORI in capitals and, when only the date signed is given, its next review
    /// <see cref="DefaultReviewYears"/> after it. Refuses text over its length, a date signed after
    /// <paramref name="agencyToday"/>, and a next review that is not after the date signed or is more than
    /// <see cref="DefaultReviewYears"/> after today (CJIS CA-3 c: an agreement is reviewed at least that often, and an agency
    /// may review it sooner, never later).
    /// </summary>
    public static InterfaceAgreement Checked(InterfaceAgreement agreement, DateOnly agencyToday)
    {
        var party = Blank(agreement.OtherParty);
        if (party is { Length: > OtherPartyMaxLength })
            throw new DomainException("interface.agreement.other-party", $"The other party's name is at most {OtherPartyMaxLength} characters.");
        var ori = NibrsSettings.NormalizeOri(agreement.OtherPartyOri);
        if (ori is not null && !NibrsSettings.IsValidOri(ori))
            throw new DomainException("interface.agreement.ori", "An ORI is nine capital letters and digits.");
        var confirmedBy = Blank(agreement.KindConfirmedBy);
        if (confirmedBy is { Length: > ConfirmedByMaxLength })
            throw new DomainException("interface.agreement.confirmed-by", $"Who confirmed it is at most {ConfirmedByMaxLength} characters.");
        if (!Enum.IsDefined(agreement.DestinationKind))
            throw new DomainException("interface.agreement.kind", "Choose what the other party is in law.");
        if (agreement.SignedOn > agencyToday)
            throw new DomainException("interface.agreement.signed-on", "The date signed is today or earlier: record an agreement once it is signed.");
        var reviewDue = agreement.ReviewDue ?? agreement.SignedOn?.AddYears(DefaultReviewYears);
        if (agreement.SignedOn is { } signed && reviewDue is { } due && due <= signed)
            throw new DomainException("interface.agreement.review-due", "The next review comes after the date signed.");
        if (reviewDue > agencyToday.AddYears(DefaultReviewYears))
            throw new DomainException("interface.agreement.review-due",
                $"The next review is at most {DefaultReviewYears} years from today (CJIS CA-3).");
        return new InterfaceAgreement(party, ori, agreement.DestinationKind, confirmedBy, agreement.SignedOn, reviewDue,
            agreement.VendorCloud,
            // The vendor's promises mean nothing for a system that is not a vendor's cloud.
            agreement.VendorCloud && agreement.SecurityAddendumSigned,
            agreement.VendorCloud && agreement.NoOtherUseOfData);
    }

    private void ChangeStatus(InterfaceConnectionStatus to, Guid byUserId, DateTime atUtc)
    {
        var from = Status;
        Status = to;
        AddDomainEvent(new InterfaceConnectionStatusChangedDomainEvent(Id, AgencyId, Name, from, to));
        Record(InterfaceConnectionChangeKinds.StatusChanged,
            $"{InterfaceKindLabels.Of(from)} to {InterfaceKindLabels.Of(to).ToLowerInvariant()}.", byUserId, atUtc);
    }

    private void Record(string kind, string summary, Guid byUserId, DateTime atUtc) =>
        _changes.Add(InterfaceConnectionChange.For(this, kind, summary, byUserId, atUtc));

    private void EnsureNotRetired()
    {
        if (Status == InterfaceConnectionStatus.Retired)
            throw new DomainException("interface.connection.retired", "This connection is retired. Nothing about it changes again.");
    }

    private DomainException WrongStatus(string what) =>
        new("interface.connection.status",
            $"You cannot {what} while the connection is {InterfaceKindLabels.Of(Status).ToLowerInvariant()}.");

    private static IReadOnlyList<string> ChangedParts(InterfaceAgreement before, InterfaceAgreement after)
    {
        var parts = new List<string>();
        if (before.OtherParty != after.OtherParty) parts.Add("other party");
        if (before.OtherPartyOri != after.OtherPartyOri) parts.Add("ORI");
        if (before.DestinationKind != after.DestinationKind) parts.Add("what the other party is");
        if (before.KindConfirmedBy != after.KindConfirmedBy) parts.Add("who confirmed it");
        if (before.SignedOn != after.SignedOn) parts.Add("date signed");
        if (before.ReviewDue != after.ReviewDue) parts.Add("review date");
        if (before.VendorCloud != after.VendorCloud) parts.Add("vendor's cloud");
        if (before.SecurityAddendumSigned != after.SecurityAddendumSigned) parts.Add("CJIS Security Addendum");
        if (before.NoOtherUseOfData != after.NoOtherUseOfData) parts.Add("no other use of the data");
        return parts;
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Join(IReadOnlyList<string> parts) => parts.Count switch
    {
        0 => string.Empty,
        1 => parts[0],
        _ => string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1],
    };
}

/// <summary>The kinds of change a connection's history names.</summary>
public static class InterfaceConnectionChangeKinds
{
    public const string Created = "Created";
    public const string Renamed = "Renamed";
    public const string AgreementChanged = "AgreementChanged";
    public const string StatusChanged = "StatusChanged";
    public const string KeyMade = "KeyMade";
    public const string KeyStopped = "KeyStopped";
    public const string SecretStored = "SecretStored";
    public const string AutomaticAcceptance = "AutomaticAcceptance";
    public const string DeviceNameChanged = "DeviceNameChanged";
    public const int MaxLength = 32;
}

/// <summary>
/// One change to a connection, in its own history (D2): when, by whom and what, in plain words. Written only by the
/// connection's own methods, never changed. It names the user who made the change and nothing of any record.
/// </summary>
public sealed class InterfaceConnectionChange
{
    public const int SummaryMaxLength = 500;

    /// <summary>Who made a change no person made: a key disabled because it was not used (PR 3).</summary>
    public static readonly Guid TheSystem = Guid.Empty;

    public Guid Id { get; private set; }
    public Guid ConnectionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public DateTime ChangedAtUtc { get; private set; }
    public Guid ChangedByUserId { get; private set; }

    /// <summary>The connection's version the change made: the history's order, whatever the clock said.</summary>
    public long ConnectionVersion { get; private set; }

    public string Kind { get; private set; } = string.Empty;
    public string Summary { get; private set; } = string.Empty;

    private InterfaceConnectionChange() { } // EF Core materialization.

    internal static InterfaceConnectionChange For(InterfaceConnection connection, string kind, string summary, Guid byUserId, DateTime atUtc) => new()
    {
        Id = Guid.NewGuid(),
        ConnectionId = connection.Id,
        AgencyId = connection.AgencyId,
        ChangedAtUtc = atUtc,
        ChangedByUserId = byUserId,
        ConnectionVersion = connection.Version,
        Kind = kind,
        Summary = summary.Length > SummaryMaxLength ? summary[..SummaryMaxLength] : summary,
    };
}
