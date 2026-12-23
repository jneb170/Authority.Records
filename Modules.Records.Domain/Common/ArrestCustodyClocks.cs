using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Common;

/// <summary>The hours an agency holds an arrest to (post-MVP item 5, D13): its settings, which only a state's law gives a default.</summary>
/// <param name="MagistrateHours">Hours after the arrest by which a magistrate sees the person; null where none are set.</param>
/// <param name="MisdemeanorReleaseHours">Hours by which a person arrested without a warrant is released when no magistrate has found
/// probable cause, for a misdemeanor.</param>
/// <param name="FelonyReleaseHours">The same for a felony.</param>
/// <param name="MagistrateWarningHours">How many hours before the magistrate limit it is shown as due.</param>
/// <param name="ReleaseWarningHours">The same before a release limit.</param>
/// <param name="ReleaseCountsFromMedicalRelease">Whether a release limit counts from a hospital's release of the person, where they were
/// taken to one before a magistrate saw them (<see cref="StateProfile.ReleaseCountsFromMedicalRelease"/>).</param>
public sealed record ArrestCustodyLimits(
    int? MagistrateHours, int? MisdemeanorReleaseHours, int? FelonyReleaseHours, int MagistrateWarningHours, int ReleaseWarningHours,
    bool ReleaseCountsFromMedicalRelease)
{
    public bool HasAny => MagistrateHours is not null || MisdemeanorReleaseHours is not null || FelonyReleaseHours is not null;

    public int? ReleaseHours(bool felony) => felony ? FelonyReleaseHours : MisdemeanorReleaseHours;

    /// <summary>
    /// The arrests that far back are past the hours: those made before this instant. "Not later than 48 hours after the arrest" is kept
    /// at the 48th hour itself.
    /// </summary>
    public static DateTime PastBefore(DateTime nowUtc, int hours) => nowUtc.AddHours(-hours);

    /// <summary>The arrests that far back are to be shown as due: those made at this instant or before it.</summary>
    public static DateTime DueFrom(DateTime nowUtc, int hours, int warningHours) => nowUtc.AddHours(-Math.Max(0, hours - warningHours));
}

public enum ArrestClockKind
{
    /// <summary>From the arrest until a magistrate sees the person.</summary>
    Magistrate,

    /// <summary>For an arrest without a warrant: until the person is released, unless a magistrate finds probable cause.</summary>
    Release,

    /// <summary>A juvenile's time in a juvenile processing office (<see cref="JuvenileCustodyClocks"/>).</summary>
    Processing,

    /// <summary>From a juvenile's arrest until a parent, guardian or the adult they live with is told.</summary>
    ParentTold,

    /// <summary>From a juvenile's arrest until their case is referred to juvenile court or handled in another way the law allows.</summary>
    Referral,
}

public enum ArrestClockState
{
    /// <summary>Not running yet: the hospital has not let the person go.</summary>
    Waiting,
    Running,

    /// <summary>Within the agency's warning hours of the limit.</summary>
    Due,

    /// <summary>The limit has passed and what it asks for has not happened.</summary>
    Past,

    /// <summary>What it asks for happened, in time or with no limit set.</summary>
    Met,

    /// <summary>What it asks for happened after the limit.</summary>
    MetLate,
}

/// <summary>One clock of an arrest, as it stands at a moment. The instants are UTC.</summary>
/// <param name="StartedAtUtc">When it began to run; null while <see cref="ArrestClockState.Waiting"/>.</param>
/// <param name="LimitHours">Null where the agency sets none: only the hours gone are shown.</param>
/// <param name="EndedAtUtc">When it stopped running; before the start where probable cause was found before the arrest, as on a warrant.</param>
/// <param name="Felony">Whether the arrest counts as one for a felony, which decides the release limit.</param>
/// <param name="LimitDays">The limit of a clock that counts days and not hours; null for the others.</param>
public sealed record ArrestClock(
    ArrestClockKind Kind, bool Felony, ArrestClockState State, DateTime? StartedAtUtc, int? LimitHours, DateTime? DueAtUtc, DateTime? WarnAtUtc, DateTime? EndedAtUtc,
    int? LimitDays = null)
{
    /// <summary>Within the warning time of its limit, or past it, and what it asks for has not happened.</summary>
    public bool NeedsSomeone => State is ArrestClockState.Due or ArrestClockState.Past;
}

/// <summary>
/// The clocks that run from an arrest (post-MVP item 5, D13 and D14 of <c>Documents/specs/arrest-to-court.md</c>), worked out when they are
/// asked for and never stored. They count elapsed time between instants, so a change to or from daylight saving time neither adds nor
/// takes an hour. An arrest whose time of day is not known counts from the start of its day, which shows the most it can have been.
/// </summary>
public static class ArrestCustodyClocks
{
    /// <summary>The clocks of a person the agency holds, or held: a person cited, let go or turned over has none.</summary>
    /// <param name="custody">What is recorded; null while nobody has answered where the person went.</param>
    /// <param name="felony">Whether one of the charges is a felony. An arrest with no charge yet counts as a misdemeanor, the shorter limit.</param>
    /// <param name="onWarrant">Whether the arrest was made on a warrant, which a magistrate gave: no release limit then.</param>
    public static IReadOnlyList<ArrestClock> For(
        ArrestCustodyEntry? custody, DateTime arrestedAtUtc, bool felony, bool onWarrant, ArrestCustodyLimits limits, DateTime nowUtc)
    {
        if (custody?.Answer is { } answer && !ArrestCustodyAnswers.Holding.Contains(answer))
            return [];

        var clocks = new List<ArrestClock>
        {
            // Shown without a limit too: how long the person has waited is worth knowing in any state.
            Clock(ArrestClockKind.Magistrate, felony, arrestedAtUtc, limits.MagistrateHours, limits.MagistrateWarningHours,
                Earliest(custody?.MagistrateAtUtc, custody?.ReleasedAtUtc), nowUtc),
        };
        if (!onWarrant && limits.ReleaseHours(felony) is { } hours)
            clocks.Add(Clock(ArrestClockKind.Release, felony, ReleaseStart(custody, arrestedAtUtc, limits), hours, limits.ReleaseWarningHours,
                // The law asks whether a magistrate has found probable cause, which seeing the person does not say (D19).
                Earliest(custody?.ProbableCauseAtUtc, custody?.ReleasedAtUtc), nowUtc));
        return clocks;
    }

    /// <summary>
    /// The arrest, or the medical release of a person taken to a hospital before a magistrate saw them (D20). When they were taken there is
    /// not recorded, so a magistrate's time before the medical release, or with none yet, is read as the hospital coming after it.
    /// </summary>
    private static DateTime? ReleaseStart(ArrestCustodyEntry? custody, DateTime arrestedAtUtc, ArrestCustodyLimits limits)
    {
        if (!limits.ReleaseCountsFromMedicalRelease || custody is null)
            return arrestedAtUtc;
        if (custody.MedicalReleaseAtUtc is { } released)
            return custody.MagistrateAtUtc < released ? arrestedAtUtc : released;
        return custody.Answer == ArrestCustodyAnswers.Hospital && custody.MagistrateAtUtc is null ? null : arrestedAtUtc;
    }

    internal static ArrestClock Clock(ArrestClockKind kind, bool felony, DateTime? started, int? limitHours, int warningHours, DateTime? ended, DateTime nowUtc)
    {
        var due = limitHours is { } hours ? started?.AddHours(hours) : null;
        var warn = limitHours is { } limit ? started?.AddHours(Math.Max(0, limit - warningHours)) : null;
        return new ArrestClock(kind, felony, StateOf(started, due, warn, ended, nowUtc), started, limitHours, due, warn, ended);
    }

    internal static ArrestClockState StateOf(DateTime? started, DateTime? due, DateTime? warn, DateTime? ended, DateTime nowUtc) =>
        ended is { } end ? (due is null || end <= due ? ArrestClockState.Met : ArrestClockState.MetLate)
        : started is null ? ArrestClockState.Waiting
        : nowUtc > due ? ArrestClockState.Past
        : nowUtc >= warn ? ArrestClockState.Due
        : ArrestClockState.Running;

    internal static DateTime? Earliest(params DateTime?[] times) => times.Min();
}
