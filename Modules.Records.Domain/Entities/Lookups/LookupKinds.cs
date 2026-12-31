namespace Modules.Records.Domain.Entities.Lookups;

/// <summary>What a lookup asks about (roadmap 1G.1, D1). Stored by name; criminal history, designed and not built, will be the seventh.</summary>
public enum LookupKind
{
    Person = 0,
    Vehicle,
    Driver,
    Gun,
    Article,
    Boat,
}

/// <summary>
/// The access the state gave an operator (D7): our names for the three roles on Texas DPS's user request form. It decides nothing until criminal history is built: each covers
/// the six kinds there are.
/// </summary>
public enum LookupAccessLevel
{
    InquiryOnly = 0,
    LessThanFull,
    Full,
}

/// <summary>
/// How a lookup ended (D11, D17, D28). None says what came back: not that there was a record, and not that there was none. Stored by name; a new one goes at the end.
/// </summary>
public enum LookupOutcome
{
    /// <summary>Logged, and not ended yet: it was handed over if <see cref="Lookup.HandedOverAtUtc"/> is set.</summary>
    Asked = 0,

    /// <summary>Every source answered, failed or ran out of time: the lookup's sources say which.</summary>
    Ended,

    /// <summary>Our own check refused it (<see cref="Lookup.Refusal"/>), and nothing was sent.</summary>
    RefusedByUs,

    /// <summary>The connection was not live, or stopped being live before the hand-over (D33): nothing was sent.</summary>
    NotConnected,

    /// <summary>The switch did not say in time that it took the ask (D25): the search may have been made.</summary>
    NotKnownTaken,

    /// <summary>The switch refused the operator.</summary>
    StateRefusedOperator,

    /// <summary>The switch refused this connection or its device.</summary>
    StateRefusedConnection,

    /// <summary>The switch refused the ask as it was written.</summary>
    StateRefusedRequest,

    /// <summary>The server restarted before the hand-over: nothing was sent.</summary>
    RestartedNotSent,

    /// <summary>The server restarted after the hand-over: the search may have been made, and its answers were not shown.</summary>
    RestartedNotShown,

    /// <summary>That it was about to be handed over could not be saved (D17), so nothing was sent.</summary>
    NotLogged,
}

/// <summary>Why our own check refused a lookup (D7, D8, D10, D33). Stored by name; a new one goes at the end.</summary>
public enum LookupRefusal
{
    None = 0,
    NoOri,
    NotAnOperator,
    CertificationExpired,
    TrainingExpired,
    HourlyLimit,
    AgencyBusy,
    NotConnected,
}

/// <summary>Where one source of a lookup stands (D11). It never says what the source answered: a record and "no record" read the same.</summary>
public enum LookupSourceState
{
    Waiting = 0,

    /// <summary>It answered. Whether that was shown to the person who asked is <see cref="LookupSource.ShownAtUtc"/>.</summary>
    Answered,

    /// <summary>It did not answer in time.</summary>
    NoAnswer,

    /// <summary>It said that it could not answer, or the connection to it failed.</summary>
    Failed,

    /// <summary>The ask never came to it: it was not sent, or the switch refused it whole.</summary>
    NotAsked,
}

/// <summary>Plain words for the kinds, as audit rows and the log show them.</summary>
public static class LookupLabels
{
    public static string Of(LookupKind kind) => kind switch
    {
        LookupKind.Person => "person",
        LookupKind.Vehicle => "vehicle",
        LookupKind.Driver => "driver",
        LookupKind.Gun => "gun",
        LookupKind.Article => "article",
        LookupKind.Boat => "boat",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static string Of(LookupAccessLevel level) => level switch
    {
        LookupAccessLevel.InquiryOnly => "Inquiry only",
        LookupAccessLevel.LessThanFull => "Less than full access",
        LookupAccessLevel.Full => "Full access",
        _ => throw new ArgumentOutOfRangeException(nameof(level)),
    };
}
