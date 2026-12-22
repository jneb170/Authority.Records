using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Reports.Public;

/// <summary>How a record carrying a restriction is treated on the media blotter (D37, D39).</summary>
public enum BlotterRestrictionRule
{
    /// <summary>Left out of the blotter, and counted for its preparer only (D39(a)): Juvenile, Sensitive.</summary>
    LeaveOut,

    /// <summary>Never enters the blotter, and is never shown, counted, or counted as left out (D37): Sealed, Internal.</summary>
    Drop,
}

/// <summary>How a record carrying a restriction is treated in public statistics (D37, the owner's ruling on question 6).</summary>
public enum AggregateRestrictionRule
{
    /// <summary>Counted, as the NIBRS submission counts it: Juvenile, Sensitive.</summary>
    Count,

    /// <summary>
    /// Counted unless the agency chose to leave such records out (<c>PublicStatisticsRestrictedRecords</c>): Sealed,
    /// Internal, and 3.3's nondisclosure mark when it is added.
    /// </summary>
    CountUnlessLeftOut,

    /// <summary>Never counted: 3.3's mark for a record held for a court order.</summary>
    NotCounted,
}

/// <summary>
/// The allow-list of record restrictions for outputs that leave the agency (roadmap 1.21, D37): every
/// <see cref="RecordRestrictions"/> value is classified here for the media blotter and for public statistics, and a value not
/// classified fails closed. A record carrying one is dropped from the blotter, and public statistics that would count it are
/// refused ("a restriction the public rules do not know"). <c>PublicOutputRestrictionCoverageTests</c> fails when a value is
/// added without its row, so this item does not wait for 3.3's court-order marks: they fail closed until they are classified.
/// </summary>
public static class PublicOutputRestrictions
{
    /// <summary>Each restriction the public rules know, with how the blotter and the statistics treat it.</summary>
    public static readonly IReadOnlyDictionary<RecordRestrictions, (BlotterRestrictionRule Blotter, AggregateRestrictionRule Aggregate)> Classified =
        new Dictionary<RecordRestrictions, (BlotterRestrictionRule, AggregateRestrictionRule)>
        {
            // D39(a): a juvenile's record is left out of the blotter and counted for its preparer, and counted in aggregates
            // (juvenile arrests only as an agency total, D43).
            [RecordRestrictions.Juvenile] = (BlotterRestrictionRule.LeaveOut, AggregateRestrictionRule.Count),
            // D39(a): a record restricted Sensitive is left out of the blotter; aggregates count it.
            [RecordRestrictions.Sensitive] = (BlotterRestrictionRule.LeaveOut, AggregateRestrictionRule.Count),
            // 3.3 D15: a sealed record "cannot be put on ... a public list"; 3.3 D24: sealing changes nothing reported.
            [RecordRestrictions.Sealed] = (BlotterRestrictionRule.Drop, AggregateRestrictionRule.CountUnlessLeftOut),
            // D37: an Internal record never reaches the blotter; aggregates count it, as the NIBRS submission does.
            [RecordRestrictions.Internal] = (BlotterRestrictionRule.Drop, AggregateRestrictionRule.CountUnlessLeftOut),
            // 3.3 D29: a court ordered the record destroyed, and only a restored backup has it.
            [RecordRestrictions.HeldForCourtOrder] = (BlotterRestrictionRule.Drop, AggregateRestrictionRule.NotCounted),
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

    private static int Flags(Func<(BlotterRestrictionRule Blotter, AggregateRestrictionRule Aggregate), bool> match) =>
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
