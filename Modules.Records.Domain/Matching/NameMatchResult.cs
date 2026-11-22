namespace Modules.Records.Domain.Matching;

/// <summary>
/// The outcome of comparing a probe with one candidate. A candidate is worth showing when it
/// has positive evidence and a score above zero; conflicts lower the score and are shown too,
/// so the user sees why a strong-looking candidate may be someone else.
/// </summary>
public sealed record NameMatchResult(
    int Score,
    MatchStrength Strength,
    IReadOnlyList<MatchEvidence> Evidence)
{
    public static NameMatchResult None { get; } = new(0, MatchStrength.Conflict, []);

    public bool HasConflicts => Evidence.Any(e => e.Strength == MatchStrength.Conflict);

    public bool IsCandidate => Score > 0 && Evidence.Any(e => e.Points > 0);
}
