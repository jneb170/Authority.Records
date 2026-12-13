namespace Modules.Records.Application.Abstractions.Audit;

/// <summary>
/// One access row for <see cref="IAuditWriter"/> to write: who did what, from where, about which records, and how it
/// ended (CJIS AU-3). Built by <c>AuditBehavior</c>, and by the sign-in and account auditing outside MediatR.
/// </summary>
public sealed record AuditAccessEntry
{
    /// <summary>The audit row's id, chosen by the writer's caller so a retry never writes the row twice.</summary>
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>An access kind, <see cref="AuditCategories.Authentication"/> or <see cref="AuditCategories.Account"/>.</summary>
    public required string Category { get; init; }

    /// <summary>What was attempted: the kind (<c>View</c>, <c>Search</c>, ...) or the sign-in or account action.</summary>
    public required string ActionType { get; init; }

    /// <summary>The request type's name (<c>SearchNamesQuery</c>), or the sign-in or account event's name.</summary>
    public required string EventType { get; init; }

    public required string Outcome { get; init; }

    /// <summary><c>Information</c>, or <c>Warning</c> for a refused or failed attempt.</summary>
    public required string Severity { get; init; }

    public required DateTime OccurredOnUtc { get; init; }

    /// <summary>Null, with <see cref="AgencyId"/>, for unknown users, Super and background work (D19).</summary>
    public Guid? JurisdictionId { get; init; }

    public Guid? AgencyId { get; init; }

    public Guid? UserId { get; init; }

    public required string Source { get; init; }

    public string? ClientAddress { get; init; }

    public string? SessionId { get; init; }

    public Guid? CorrelationId { get; init; }

    public string? RequestName { get; init; }

    public int? DurationMs { get; init; }

    public long? ResponseBytes { get; init; }

    /// <summary>The records the attempt was about or returned. The first is also kept on the row itself.</summary>
    public IReadOnlyList<AuditSubject> Subjects { get; init; } = [];

    /// <summary>The number of records a search or list returned, when it is not the number of subjects.</summary>
    public int? ResultCount { get; init; }

    /// <summary>A short sentence with no identifiers in it.</summary>
    public required string Message { get; init; }

    /// <summary>The redacted criteria, or the failure's type and codes, as JSON. Never an identifier or a secret.</summary>
    public string Payload { get; init; } = "{}";

    /// <summary>
    /// The outputs (1.7's output log) this row confirms as handed over: the writer sets each from <c>Prepared</c> to
    /// <c>Completed</c> in the same transaction as the row. Only a row whose outcome is <c>Succeeded</c> carries any.
    /// </summary>
    public IReadOnlyList<Guid> ConfirmsOutputs { get; init; } = [];

    /// <summary>
    /// A refused attempt's restricted-record row still to be decided (roadmap 1.3, D22; #505): the writer saves it in the
    /// same transaction as this row, so the attempt and its pending check are recorded together or not at all, and the
    /// background drain decides it after the answer. Only a "not found" row of a request that opens records carries one.
    /// </summary>
    public RestrictedRefusalCheck? QueuesRefusalCheck { get; init; }
}

/// <summary>
/// Writes access rows to the audit trail (roadmap 1.4). Each write uses its own short-lived context, never the request's,
/// so it can never save a failed command's unsaved changes. A write that throws is reported to the caller, which decides:
/// a read is refused (D9), a write still returns its result (D10).
/// </summary>
public interface IAuditWriter
{
    Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken);
}

/// <summary>How long a caller lets <see cref="IAuditWriter.WriteAsync"/> take before it gives up on the row.</summary>
public static class AuditWriteLimits
{
    /// <summary>Two of the writer's bounded attempts and the pause between them fit inside it.</summary>
    public static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);
}

/// <summary>
/// Turns an identifier a request carried into a keyed token (<see cref="AuditIdentifierTokens"/>), so the audit trail can
/// be searched for it without holding it (D11). The host's tokenizer (<c>Shared.Infrastructure</c>) uses the installation's
/// identifier key, and a key of its own for <see cref="AuditIdentifier.UserName"/>; it never returns the value, nor any
/// part of it, and throws when it has no key rather than writing one. Only a host with no key ring at all
/// (<see cref="NoAuditIdentifierTokenizer"/>) returns null, and the value is then recorded only as "provided".
/// </summary>
public interface IAuditIdentifierTokenizer
{
    string? Tokenize(AuditIdentifier identifier, string value);
}

/// <summary>
/// The tokenizer of a host with no audit key ring (the Application layer's own tests, a host without
/// <c>Shared.Infrastructure</c>): identifiers are only recorded as given.
/// </summary>
public sealed class NoAuditIdentifierTokenizer : IAuditIdentifierTokenizer
{
    public string? Tokenize(AuditIdentifier identifier, string value) => null;
}

/// <summary>
/// The audit row for a read could not be written, so the read is refused (D9): showing a record whose access was not
/// recorded is the unlogged access CJIS AU-2 and AU-12 forbid. <c>/api/v1</c> answers 503, code <c>audit-unavailable</c>.
/// </summary>
public sealed class AuditUnavailableException : Exception
{
    public AuditUnavailableException(Exception inner)
        : base("The audit log could not record this, so it was not shown. Try again in a moment; the administrator has been alerted.", inner)
    {
    }

    /// <summary>
    /// A change refused because a row it must write before it is made could not be written (a grant of restricted access
    /// under D27's Warn mode, classic B1a), with the refusal's own text: nothing was changed.
    /// </summary>
    public AuditUnavailableException(string message)
        : base(message)
    {
    }
}
