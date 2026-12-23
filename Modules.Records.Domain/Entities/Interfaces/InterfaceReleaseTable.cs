namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>
/// What about a record, or the person a message is about, the law of a state speaks to before the record may go to another system
/// (roadmap 1G.0, D18, D19; the specification's "The release table"): the table's rows. What is held back everywhere by a rule of
/// the product itself (a record a court order is taking away, a deleted one, a restriction the agency applied, which only state
/// crime reporting still counts) is no row here: <c>InterfaceRelease.Decide</c> holds it back, in every state.
/// </summary>
public enum InterfaceReleaseSubject
{
    /// <summary>The person the message is about was a child at the conduct.</summary>
    Child,

    /// <summary>The message is about an adult, in a record that also names a child.</summary>
    AdultBesideAChild,

    /// <summary>A court sealed the record under the state's law on children's records.</summary>
    Sealed,

    /// <summary>The record is under an order of nondisclosure: closed to the public, open to criminal justice agencies.</summary>
    Nondisclosure,

    /// <summary>The record names a victim who is known by a pseudonym.</summary>
    ProtectedVictim,

    /// <summary>The record names a child as a victim.</summary>
    ChildVictim,

    /// <summary>The report is not yet approved.</summary>
    NotApproved,
}

/// <summary>What a cell of the table says. <see cref="Withhold"/> is first, so a value nobody set withholds.</summary>
public enum InterfaceReleaseAnswer
{
    Withhold = 0,
    Send,

    /// <summary>Sent without what the law keeps back: a pseudonym in place of a name, a child's part left out.</summary>
    SendChanged,
}

/// <summary>How well a cell is supported. Only a <see cref="Proposed"/> one is not used as written: it withholds.</summary>
public enum InterfaceReleaseBasis
{
    /// <summary>
    /// A reading nobody has checked against the statute's own text, or one that the text, once read, does not settle (the cell's
    /// reading says which). Decides withhold, whatever the cell says.
    /// </summary>
    Proposed = 0,

    /// <summary>Read against the statute's own text, on the date the cell's reading gives.</summary>
    Checked,

    /// <summary>The owner's ruling.</summary>
    Owner,

    /// <summary>A rule of this product or another of its specifications, no statute's: stricter than the law, or governed there.</summary>
    Product,
}

/// <summary>What must be true of the destination, or of the record, for a cell to answer more than withhold.</summary>
public enum InterfaceReleaseCondition
{
    None = 0,

    /// <summary>The system keeps children's records apart, under controls of their own (its connector declares it).</summary>
    KeepsChildrensRecordsApart,

    /// <summary>The connection takes juvenile referrals. Nothing records that yet (roadmap 1G.0 PR 17), so no connection meets it.</summary>
    TakesJuvenileReferrals,

    /// <summary>
    /// The juvenile justice information system's own connector, for conduct above fine-only, once a referral to juvenile court is
    /// recorded that was made on or before the 10th day after the child was taken into custody, and not while the child is in a first
    /// offender program (or its 90 days) or on informal disposition (Texas: Family Code 58.001(c), 58.104(a)). The product holds
    /// no such referral, so nothing meets it.
    /// </summary>
    JuvenileReferralRecorded,

    /// <summary>
    /// The message carries the order's mark, so that whoever receives the record knows of the order: its type has a field for it and
    /// its connector passes it on.
    /// </summary>
    CarriesOrderMark,

    /// <summary>The message type may go before the report is approved (D26).</summary>
    MessageTypeGoesBeforeApproval,
}

/// <summary>One cell: what may go to one kind of destination about one row, on what basis, and the law it was read from.</summary>
/// <param name="Reading">What it rests on, for the people who check the table; shown to nobody who works a record.</param>
public sealed record InterfaceReleaseCell(
    InterfaceReleaseAnswer Answer, InterfaceReleaseBasis Basis, string Reading, InterfaceReleaseCondition Condition = InterfaceReleaseCondition.None)
{
    /// <summary>What the cell decides when its condition is met: a reading nobody has checked withholds.</summary>
    public InterfaceReleaseAnswer Decides => Basis == InterfaceReleaseBasis.Proposed ? InterfaceReleaseAnswer.Withhold : Answer;
}

/// <summary>
/// The release table of one state (roadmap 1G.0, D19, first limit): by kind of destination, what the state's law lets it receive
/// from a rule, with no person deciding. Ours, locked and versioned, and shipped with the state's code: no agency edits it, and an
/// agency may only hold back more. A state without one releases nothing restricted (D20).
/// </summary>
/// <remarks>
/// It fails closed: a cell that is missing, or that the statute's own text has not been read to support
/// (<see cref="InterfaceReleaseBasis.Proposed"/>), withholds. A change to a cell raises <see cref="Version"/>, and what left keeps the
/// version that decided it. Before a real agency relies on it, the state's counsel signs it and the agency's own attorney confirms it
/// (<c>Documents/rulings/1G.0.md</c>).
/// </remarks>
public sealed partial class InterfaceReleaseTable
{
    private readonly IReadOnlyDictionary<(InterfaceReleaseSubject, InterfaceDestinationKind), InterfaceReleaseCell> _cells;

    public InterfaceReleaseTable(
        string state, int version, IReadOnlyDictionary<(InterfaceReleaseSubject, InterfaceDestinationKind), InterfaceReleaseCell> cells)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(state);
        ArgumentOutOfRangeException.ThrowIfLessThan(version, 1);
        State = state;
        Version = version;
        _cells = cells;
    }

    /// <summary>The longest <see cref="Name"/> a stored decision may hold.</summary>
    public const int NameMaxLength = 20;

    /// <summary>The state, by its postal code.</summary>
    public string State { get; }

    public int Version { get; }

    /// <summary>What a stored decision calls the table: the state and the version ("TX-1").</summary>
    public string Name => $"{State}-{Version}";

    /// <summary>The kinds of destination that have a column. Any other is sent nothing restricted, sealed or protected.</summary>
    public static readonly IReadOnlyList<InterfaceDestinationKind> Columns =
    [
        InterfaceDestinationKind.OwnSystem, InterfaceDestinationKind.Jail, InterfaceDestinationKind.Prosecutor,
        InterfaceDestinationKind.StateCrimeReporting, InterfaceDestinationKind.StateRepository,
    ];

    /// <summary>The cell for <paramref name="subject"/> and <paramref name="destination"/>, or null: nothing is written, so it withholds.</summary>
    public InterfaceReleaseCell? Cell(InterfaceReleaseSubject subject, InterfaceDestinationKind destination) =>
        _cells.GetValueOrDefault((subject, destination));
}
