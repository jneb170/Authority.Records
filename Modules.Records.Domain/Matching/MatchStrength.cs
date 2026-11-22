namespace Modules.Records.Domain.Matching;

/// <summary>
/// How much a piece of match evidence says about two records being the same, from the signal
/// table in the rms-data-entry skill (references/master-indices.md). Only a fingerprint-backed
/// identifier is <see cref="Definitive"/>; everything else is evidence for a person to weigh.
/// </summary>
public enum MatchStrength
{
    /// <summary>Evidence against the match, such as dates of birth that clearly differ.</summary>
    Conflict = 0,
    Supporting = 1,
    Moderate = 2,
    Strong = 3,
    VeryStrong = 4,
    Definitive = 5
}
