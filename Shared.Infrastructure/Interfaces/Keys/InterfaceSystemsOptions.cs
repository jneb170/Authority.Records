namespace Shared.Infrastructure.Interfaces.Keys;

/// <summary>
/// The limits of the systems routes, section <c>Interfaces:Systems</c> (roadmap 1G.0, D28; CJIS SC-5). Host configuration, as
/// every limit that protects the server is.
/// </summary>
public sealed class InterfaceSystemsOptions
{
    public const string SectionName = "Interfaces:Systems";

    /// <summary>Calls a minute one key may make; the next answers 429 <c>rate-limited</c>.</summary>
    public int RequestsPerMinute { get; init; } = 600;

    /// <summary>
    /// Refused calls a minute from one address that are told their key is not valid; the next answer 429 <c>rate-limited</c>.
    /// A good key from the same address is let in whatever the others did.
    /// </summary>
    public int RefusedPerMinute { get; init; } = 30;
}
