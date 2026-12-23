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

    /// <summary>Calls of one key that may be under way at once; the next answers 429 <c>rate-limited</c>.</summary>
    public int CallsAtOnce { get; init; } = 10;

    /// <summary>How long a message has to arrive once its call began; then 408 <c>message-timeout</c>, and its place is free.</summary>
    public int MessageTimeoutSeconds { get; init; } = 30;

    /// <summary>
    /// What one connection's system may hand in over a day, in megabytes (at least 2), each message counted with 2 KB for its rows;
    /// more answers 429 <c>rate-limited</c>.
    /// </summary>
    /// <remarks>A busy dispatch center sends some tens a day: thousands of messages of a few KB each.</remarks>
    public int MegabytesPerDay { get; init; } = 256;

    /// <summary>
    /// Refused calls a minute from one address that are told their key is not valid; the next answer 429 <c>rate-limited</c>.
    /// A good key from the same address is let in whatever the others did.
    /// </summary>
    public int RefusedPerMinute { get; init; } = 30;
}
