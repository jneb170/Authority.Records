namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>
/// Which way a connector moves messages (roadmap 1G.0, D1). <see cref="Unspecified"/> is never a declaration: the
/// connector contract refuses a connector that leaves it.
/// </summary>
public enum InterfaceDirection
{
    Unspecified = 0,

    /// <summary>The other system sends to us: a call for service, a file of calls.</summary>
    Inbound,

    /// <summary>We send to the other system: an arrest to the jail, a filing to the prosecutor.</summary>
    Outbound,

    /// <summary>Both ways.</summary>
    Both,

    /// <summary>We ask and are answered, one question of one person's at a time (roadmap 1G.1, D2): the state's switch. It is sent no record, and sends none.</summary>
    Asks,
}

/// <summary>How a connector's messages travel (D1). <see cref="Unspecified"/> is never a declaration.</summary>
public enum InterfaceTransport
{
    Unspecified = 0,

    /// <summary>Inside this server: the loopback connector and the simulators. Nothing leaves the host.</summary>
    InProcess,

    /// <summary>A file a signed-in person uploads (roadmap 4.6).</summary>
    FileUpload,

    /// <summary>The other system calls our systems routes with a key (PR 3, PR 11).</summary>
    HttpsIn,

    /// <summary>We call the other system at an address the platform operator approved (PR 13).</summary>
    HttpsOut,
}

/// <summary>What kind of system a connector talks to, as the catalog groups them (D1).</summary>
public enum InterfaceSystemKind
{
    Unspecified = 0,

    /// <summary>A test bench inside this server: nothing outside it is reached.</summary>
    TestBench,
    Dispatch,
    Jail,
    Prosecutor,
    Court,
    StateCrimeReporting,
    StateSwitch,
    CriminalHistory,
    Crash,
}

/// <summary>
/// What the other party is in law, for the release decision (D18; the specification's "The release table"). The
/// connector declares it; a connection to another party's system records it again in its agreement, confirmed by a
/// named person of the agency (D3). The five kinds after <see cref="ReceivesNothing"/> have a column in the release
/// table; every later kind has none yet, and until one is written and checked a connector of that kind is sent no
/// restricted, sealed, pseudonym-protected or child-victim record. <see cref="Unspecified"/> is never a declaration.
/// </summary>
public enum InterfaceDestinationKind
{
    Unspecified = 0,

    /// <summary>An inbound-only connector: nothing is ever sent to it, so no release decision is made for it.</summary>
    ReceivesNothing,

    /// <summary>
    /// A system the agency itself runs, or a vendor's under the CJIS Security Addendum that no other agency and no
    /// analytics of the vendor's can read. The loopback connector and the simulators are this kind: what they are sent
    /// never leaves the server.
    /// </summary>
    OwnSystem,

    /// <summary>An adult jail, the county's or the agency's own.</summary>
    Jail,

    /// <summary>A prosecutor; a connection says whether it takes juvenile referrals.</summary>
    Prosecutor,

    /// <summary>The state's UCR program: no names.</summary>
    StateCrimeReporting,

    /// <summary>The state's criminal history repository.</summary>
    StateRepository,

    // Kinds with no column in the release table yet (the specification's "Kinds with no column yet").
    Magistrate,
    MunicipalOrJusticeCourt,
    CriminalCourt,
    JuvenileJustice,
    OtherCriminalJusticeAgency,
    ChildProtectiveServices,
    StateRegistry,
    SharedIndex,
    VictimNotification,

    /// <summary>The state's message switch (roadmap 1G.1): it is asked lookups and is sent no record, so the release table has no column for it and never will.</summary>
    StateSwitch,
}

/// <summary>Why a send did not deliver (roadmap 1G.0, D27), so the monitor can group failures by cause. Stored by name; a new one goes at the end.</summary>
public enum InterfaceFailureCause
{
    None = 0,

    /// <summary>No answer at all.</summary>
    NoAnswer,

    /// <summary>An answer, too late.</summary>
    TimedOut,

    /// <summary>The other system failed (a 5xx).</summary>
    ServerError,

    /// <summary>The other system refused our credential (401, 403): the connection's problem, not the record's.</summary>
    CredentialRefused,

    /// <summary>The other system asked us to slow down (429): the connection's problem.</summary>
    SlowDown,

    /// <summary>The other system refused the record (another 4xx, a validation error): needs a person.</summary>
    RecordRefused,

    /// <summary>An error on our side: the connector failed, the message could not be made, or the server stopped during the try.</summary>
    OurError,
}

/// <summary>Plain words for the kinds, as screens and audit rows show them.</summary>
public static class InterfaceKindLabels
{
    /// <summary>Why a record was held back, as a person reads it: the reason, and nothing of the record.</summary>
    public static string Of(InterfaceWithheldReason reason) => reason switch
    {
        InterfaceWithheldReason.HeldForCourtOrder => "A court order is taking it away",
        InterfaceWithheldReason.SealedByOrder => "Sealed by a court",
        InterfaceWithheldReason.Deleted => "Deleted",
        InterfaceWithheldReason.AboutAChild => "About a child",
        InterfaceWithheldReason.AgeNotKnown => "No date of birth, so it cannot be said that the person is an adult",
        InterfaceWithheldReason.NamesAnotherChild => "Names a child",
        InterfaceWithheldReason.RestrictedByAgency => "Marked sensitive or internal by the agency",
        InterfaceWithheldReason.UnderNondisclosure => "Under an order of nondisclosure",
        InterfaceWithheldReason.ProtectedVictim => "Names a victim known by a pseudonym",
        InterfaceWithheldReason.ChildVictim => "Names a child who is a victim",
        InterfaceWithheldReason.NotApproved => "Not approved yet",
        InterfaceWithheldReason.NotCarried => "The connection does not carry this kind of record",
        _ => "Held back",
    };

    /// <summary>What became of a record that a rule was for, as the ledger's page and its print say it.</summary>
    public static string Of(InterfaceLedgerOutcome outcome) => outcome switch
    {
        InterfaceLedgerOutcome.Sent => "Sent",
        InterfaceLedgerOutcome.Withheld => "Held back",
        InterfaceLedgerOutcome.NotConfirmed => "Not confirmed",
        InterfaceLedgerOutcome.Refused => "Refused",
        _ => outcome.ToString(),
    };

    /// <summary>What was changed in a message before it left, by the release table's row.</summary>
    public static string Of(InterfaceReleaseSubject change) => change switch
    {
        InterfaceReleaseSubject.AdultBesideAChild => "A child's part of the record was left out",
        InterfaceReleaseSubject.ProtectedVictim => "A victim's pseudonym was sent in place of the name",
        _ => "Changed as the release table says",
    };

    /// <summary>What went wrong with a send (D27), as the start of a sentence about the records it was met with.</summary>
    public static string Of(InterfaceFailureCause cause) => cause switch
    {
        InterfaceFailureCause.NoAnswer => "The other system did not answer",
        InterfaceFailureCause.TimedOut => "The other system answered too late",
        InterfaceFailureCause.ServerError => "The other system failed",
        InterfaceFailureCause.CredentialRefused => "The other system refused our credential",
        InterfaceFailureCause.SlowDown => "The other system asked us to slow down",
        InterfaceFailureCause.RecordRefused => "The other system refused the record",
        InterfaceFailureCause.OurError => "A problem on our side",
        _ => "Not known",
    };

    /// <summary>What is wrong with a connection whose records wait (<see cref="InterfaceConnectionHealth.HasProblem"/>), by why the last try failed.</summary>
    public static string ProblemOf(InterfaceFailureCause cause) =>
        cause is InterfaceFailureCause.CredentialRefused or InterfaceFailureCause.SlowDown ? Of(cause) : "The other system is not answering";

    public static string Of(InterfaceKeyState state) => state switch
    {
        InterfaceKeyState.Working => "Works",
        InterfaceKeyState.WorkingUntilReplaced => "Replaced, still works for now",
        InterfaceKeyState.WaitingForConnection => "Waits for the connection",
        InterfaceKeyState.ReplacedWaiting => "Replaced, waits for the connection",
        InterfaceKeyState.Revoked => "Revoked",
        InterfaceKeyState.Replaced => "Replaced",
        InterfaceKeyState.Expired => "Expired",
        InterfaceKeyState.Unused => $"Disabled: not used for {InterfaceKey.UnusedDays} days",
        InterfaceKeyState.TestingIsOver => "Test is over",
        InterfaceKeyState.ConnectionRetired => "The connection is retired",
        _ => state.ToString(),
    };

    public static string Of(InterfaceDestinationKind kind) => kind switch
    {
        InterfaceDestinationKind.ReceivesNothing => "Receives nothing from us",
        InterfaceDestinationKind.OwnSystem => "The agency's own system",
        InterfaceDestinationKind.Jail => "Jail",
        InterfaceDestinationKind.Prosecutor => "Prosecutor",
        InterfaceDestinationKind.StateCrimeReporting => "State crime reporting",
        InterfaceDestinationKind.StateRepository => "State criminal history repository",
        InterfaceDestinationKind.Magistrate => "Magistrate",
        InterfaceDestinationKind.MunicipalOrJusticeCourt => "Municipal or justice court",
        InterfaceDestinationKind.CriminalCourt => "Criminal court",
        InterfaceDestinationKind.JuvenileJustice => "Juvenile court or juvenile justice agency",
        InterfaceDestinationKind.OtherCriminalJusticeAgency => "Another criminal justice agency",
        InterfaceDestinationKind.ChildProtectiveServices => "Child protective services",
        InterfaceDestinationKind.StateRegistry => "State registry or crash system",
        InterfaceDestinationKind.SharedIndex => "Shared index",
        InterfaceDestinationKind.VictimNotification => "Victim notification service",
        InterfaceDestinationKind.StateSwitch => "The state's message switch, which is asked and sent nothing",
        _ => "Not declared",
    };

    public static string Of(InterfaceConnectionStatus status) => status switch
    {
        InterfaceConnectionStatus.Setup => "Set-up",
        InterfaceConnectionStatus.Test => "Test",
        InterfaceConnectionStatus.Live => "Live",
        InterfaceConnectionStatus.Paused => "Paused",
        InterfaceConnectionStatus.Retired => "Retired",
        _ => status.ToString(),
    };
}
