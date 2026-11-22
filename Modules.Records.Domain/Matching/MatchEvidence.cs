namespace Modules.Records.Domain.Matching;

/// <summary>
/// One reason a candidate was returned, for example "same licence number and state".
/// <see cref="Description"/> always comes from a fixed catalogue (<see cref="NameMatchEvidence"/>)
/// and never contains the compared values, so evidence can be shown, logged or stored
/// without exposing an SSN, licence number or date of birth.
/// </summary>
public sealed record MatchEvidence(string Code, MatchStrength Strength, int Points, string Description);
