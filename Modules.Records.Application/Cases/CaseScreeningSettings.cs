using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Cases;

/// <summary>
/// How an agency scores solvability: optional weights (unweighted counts each factor present
/// once) and an optional threshold (0 for none). The score sorts the screening queue and marks
/// cases under the threshold; it never screens a case out by itself.
/// </summary>
public sealed record CaseScreeningSettings(SolvabilityWeights Weights, int Threshold)
{
    public static readonly CaseScreeningSettings Default = new(SolvabilityWeights.Unweighted, 0);

    /// <summary>The score of a stored factor list; null when the factors were never recorded.</summary>
    public int? Score(string? storedFactors) =>
        storedFactors is null ? null : Weights.Score(SolvabilityFactors.Split(storedFactors));

    /// <summary>Recorded, with a threshold set, and scoring under it.</summary>
    public bool IsBelowThreshold(int? score) => Threshold > 0 && score is { } s && s < Threshold;
}
