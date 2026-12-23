using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Reports.Public;

/// <summary>How a record carrying a restriction is treated on the media blotter (D37, D39).</summary>
public enum BlotterRestrictionRule
{
    /// <summary>Left out of the blotter, and counted for its preparer only (D39(a)): Juvenile, Sensitive.</summary>
    LeaveOut,

    /// <summary>Never enters the blotter, and is never shown, counted, or counted as left out (D37): Sealed, Internal, Nondisclosed.</summary>
    Drop,
}

/// <summary>How a record carrying a restriction is treated in public statistics (D37, the owner's ruling on question 6).</summary>
public enum AggregateRestrictionRule
{
    /// <summary>Counted, as the NIBRS submission counts it: Juvenile, Sensitive.</summary>
    Count,

    /// <summary>
    /// Counted unless the agency chose to leave such records out (<c>PublicStatisticsRestrictedRecords</c>): Sealed,
    /// Internal, and 3.3's nondisclosure mark.
    /// </summary>
    CountUnlessLeftOut,

    /// <summary>Never counted: 3.3's mark for a record held for a court order.</summary>
    NotCounted,
}

/// <summary>What a record carrying a restriction puts on a release copy (roadmap 1.19), on the copy's own report or on a record linked to it.</summary>
public enum ReleaseRestrictionRule
{
    /// <summary>
    /// The mark itself changes nothing: the clerk decides each item, and the copy's own rules protect a child, an offender under
    /// the juvenile age and a victim under a pseudonym (1.19, D12 to D15), marked or not. Juvenile, Sensitive, Internal.
    /// </summary>
    ClerkDecides,

    /// <summary>
    /// Everything about the person the court order names is withheld, whatever the clerk decides (3.3 D15, D26): their items, the
    /// arrests of them, and their details in free text. Nondisclosed.
    /// </summary>
    WithholdPerson,

    /// <summary>No copy of a report that carries it, or is linked to a record that does. Sealed (3.3 D26), held for a court order.</summary>
    Refuse,
}

/// <summary>What one restriction does to each output for the public.</summary>
public sealed record PublicRestrictionRules(BlotterRestrictionRule Blotter, AggregateRestrictionRule Aggregate, ReleaseRestrictionRule Release);

/// <summary>
/// The one place that says what a record restriction does to an output that leaves the agency for the public (roadmap 1.21, D37;
/// 3.3 D15): every <see cref="RecordRestrictions"/> value is classified here for the media blotter, for public statistics and for
/// release copies, and a value not classified fails closed. A record carrying one is dropped from the blotter, public statistics
/// that would count it are refused ("a restriction the public rules do not know"), and so is a release copy of it. A new output
/// for the public, or a decision about what an interface may send outside law enforcement, asks this table rather than keeping a
/// list of its own. <c>PublicOutputRestrictionCoverageTests</c> fails when a value is added without its row.
/// </summary>
/// <remarks>These rules are for every reader: whether the person preparing the output may see the record is <c>RecordAccess</c>'s.</remarks>
public static class PublicOutputRestrictions
{
    /// <summary>Each restriction the public rules know, with how the blotter, the statistics and a release copy treat it.</summary>
    public static readonly IReadOnlyDictionary<RecordRestrictions, PublicRestrictionRules> Classified =
        new Dictionary<RecordRestrictions, PublicRestrictionRules>
        {
            // D39(a): a juvenile's record is left out of the blotter and counted for its preparer, and counted in aggregates
            // (juvenile arrests only as an agency total, D43).
            [RecordRestrictions.Juvenile] = new(BlotterRestrictionRule.LeaveOut, AggregateRestrictionRule.Count, ReleaseRestrictionRule.ClerkDecides),
            // D39(a): a record restricted Sensitive is left out of the blotter; aggregates count it.
            [RecordRestrictions.Sensitive] = new(BlotterRestrictionRule.LeaveOut, AggregateRestrictionRule.Count, ReleaseRestrictionRule.ClerkDecides),
            // 3.3 D15 and D26: a sealed record "cannot be put on a release copy or a public list"; 3.3 D24: sealing changes nothing reported.
            [RecordRestrictions.Sealed] = new(BlotterRestrictionRule.Drop, AggregateRestrictionRule.CountUnlessLeftOut, ReleaseRestrictionRule.Refuse),
            // D37: an Internal record never reaches the blotter; aggregates count it, as the NIBRS submission does.
            [RecordRestrictions.Internal] = new(BlotterRestrictionRule.Drop, AggregateRestrictionRule.CountUnlessLeftOut, ReleaseRestrictionRule.ClerkDecides),
            // 3.3 D29: a court ordered the record destroyed, and only a restored backup has it.
            [RecordRestrictions.HeldForCourtOrder] = new(BlotterRestrictionRule.Drop, AggregateRestrictionRule.NotCounted, ReleaseRestrictionRule.Refuse),
            // 3.3 D15, D24, D26: a court keeps the record from the public (nondisclosure). Nothing public names it or says that
            // something was left out; an aggregate still counts it, as the state's report does.
            [RecordRestrictions.Nondisclosed] = new(BlotterRestrictionRule.Drop, AggregateRestrictionRule.CountUnlessLeftOut, ReleaseRestrictionRule.WithholdPerson),
        };

    /// <summary>Every flag classified above, as the integer the restriction rows store.</summary>
    public static readonly int Known = Classified.Keys.Aggregate(0, (all, flag) => all | (int)flag);

    /// <summary>Flags that keep a record off the blotter silently, every unclassified bit included (fails closed).</summary>
    public static readonly int DropFromBlotter =
        ~Known | Flags(r => r.Blotter == BlotterRestrictionRule.Drop);

    /// <summary>Flags that leave a record out of the blotter, counted for the preparer (D39(a)).</summary>
    public static readonly int LeaveOutOfBlotter = Flags(r => r.Blotter == BlotterRestrictionRule.LeaveOut);

    /// <summary>Flags whose records public statistics leave out when the agency chose to (question 6).</summary>
    public static readonly int LeftOutOfStatisticsOnRequest = Flags(r => r.Aggregate == AggregateRestrictionRule.CountUnlessLeftOut);

    /// <summary>Flags whose records public statistics never count.</summary>
    public static readonly int NeverCounted = Flags(r => r.Aggregate == AggregateRestrictionRule.NotCounted);

    /// <summary>The bits no row above classifies: a record carrying one refuses public statistics.</summary>
    public static int Unknown => ~Known;

    /// <summary>How the blotter treats a record with these flags: null when it may be on it.</summary>
    public static BlotterRestrictionRule? ForBlotter(int flags) =>
        (flags & DropFromBlotter) != 0 ? BlotterRestrictionRule.Drop
        : (flags & LeaveOutOfBlotter) != 0 ? BlotterRestrictionRule.LeaveOut
        : null;

    /// <summary>The flags whose records public statistics do not count, under the agency's choice.</summary>
    public static int NotCountedInStatistics(bool countRestricted) =>
        NeverCounted | (countRestricted ? 0 : LeftOutOfStatisticsOnRequest);

    /// <summary>
    /// What a release copy does with a record that carries these flags, the strictest of its marks deciding: a flag no row
    /// classifies refuses the copy.
    /// </summary>
    public static ReleaseRestrictionRule ForRelease(int flags) =>
        (flags & (~Known | Flags(r => r.Release == ReleaseRestrictionRule.Refuse))) != 0 ? ReleaseRestrictionRule.Refuse
        : (flags & Flags(r => r.Release == ReleaseRestrictionRule.WithholdPerson)) != 0 ? ReleaseRestrictionRule.WithholdPerson
        : ReleaseRestrictionRule.ClerkDecides;

    private static int Flags(Func<PublicRestrictionRules, bool> match) =>
        Classified.Where(c => match(c.Value)).Aggregate(0, (all, c) => all | (int)c.Key);
}

/// <summary>A record carries a restriction the public rules do not classify yet, so public statistics are refused (D37).</summary>
public sealed class UnclassifiedRestrictionException()
    : InvalidOperationException("A record carries a restriction the public rules do not know yet, so public statistics cannot be prepared. " +
                                "It must be classified for public outputs first.")
{
    public const string ErrorCode = "public-output-unclassified-restriction";

    public string Code => ErrorCode;
}
