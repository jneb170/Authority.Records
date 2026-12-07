using System.Text.Json;

namespace Modules.Records.Application.Abstractions.Audit;

/// <summary>
/// A refused attempt's restricted-record row still to be decided (roadmap 1.3, D22; owner decision 7 on #505): an open of a
/// record by id or number answered "not found" is saved with one of these in the same transaction as its 1.4 row, and the
/// background drain (<c>RestrictedRefusalProcessor</c>) later decides whether that record was restricted from the user and, if
/// so, writes its <c>RestrictedRecordRefused</c> row. Deciding after the answer is what makes a hidden restricted record take
/// as long to refuse as a number that does not exist: the request does the same work either way, and the restriction is
/// read only off the response path.
/// </summary>
/// <remarks>
/// <para>
/// It holds what the decision needs and nothing the request could not already see: who asked, from where, the records it
/// named, and the user's permissions as this request was checked with them (<see cref="Grants"/>), so the decision is the
/// one the request would have made, whenever it runs. The row is durable: a process that stops before the drain leaves it
/// for the next start, so the attempt is never left unrecorded (CJIS AU-2, AU-12). Deleted once its row is written, or once
/// it is known that none is due.
/// </para>
/// <para>
/// Not an audit row: it carries no MAC and is never shown. The attempt itself is recorded by the 1.4 row saved with it.
/// </para>
/// </remarks>
public sealed class RestrictedRefusalCheck
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General);

    /// <summary>The check's id, and the id of the refused row it writes, so a retry never writes that row twice.</summary>
    public Guid Id { get; private set; }

    /// <summary>When the attempt was made: its 1.4 row's time, which its refused row keeps.</summary>
    public DateTime OccurredOnUtc { get; private set; }

    public Guid JurisdictionId { get; private set; }

    public Guid AgencyId { get; private set; }

    public Guid UserId { get; private set; }

    /// <summary>The request type's name, as on the 1.4 row.</summary>
    public string RequestName { get; private set; } = string.Empty;

    /// <summary>The request's <see cref="AuditKind"/>, by name: <c>View</c>, <c>Print</c> or <c>Export</c>.</summary>
    public string Kind { get; private set; } = string.Empty;

    public string Source { get; private set; } = string.Empty;

    public string? ClientAddress { get; private set; }

    public string? SessionId { get; private set; }

    public Guid CorrelationId { get; private set; }

    /// <summary>The records the request named, as JSON: what the decision looks up.</summary>
    public string Subjects { get; private set; } = "[]";

    /// <summary>
    /// The permissions the user held when the request was checked, each as a stored grant (<c>restricted.juvenile@unit</c>),
    /// as JSON. The decision builds the user's access from these, not from their roles when it runs.
    /// </summary>
    public string Grants { get; private set; } = "[]";

    /// <summary>How many times deciding or writing has failed.</summary>
    public int Attempts { get; private set; }

    /// <summary>When the drain may next take it: at once when saved, later after a failure.</summary>
    public DateTime NextAttemptUtc { get; private set; }

    private RestrictedRefusalCheck()
    {
    }

    public static RestrictedRefusalCheck Create(
        DateTime occurredOnUtc,
        Guid jurisdictionId,
        Guid agencyId,
        Guid userId,
        string requestName,
        AuditKind kind,
        string source,
        string? clientAddress,
        string? sessionId,
        Guid correlationId,
        IReadOnlyList<AuditSubject> subjects,
        IEnumerable<string> grants) => new()
        {
            Id = Guid.NewGuid(),
            OccurredOnUtc = occurredOnUtc,
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            UserId = userId,
            RequestName = Truncate(requestName, 128)!,
            Kind = kind.ToString(),
            Source = Truncate(source, 16)!,
            // As the 1.4 row keeps them.
            ClientAddress = Truncate(clientAddress, 64),
            SessionId = Truncate(sessionId, 64),
            CorrelationId = correlationId,
            Subjects = JsonSerializer.Serialize(subjects, Json),
            Grants = JsonSerializer.Serialize(grants.ToArray(), Json),
            NextAttemptUtc = occurredOnUtc,
        };

    private static string? Truncate(string? value, int length) => value is null || value.Length <= length ? value : value[..length];

    /// <summary>The records the request named.</summary>
    public IReadOnlyList<AuditSubject> ReadSubjects() => JsonSerializer.Deserialize<AuditSubject[]>(Subjects, Json) ?? [];

    /// <summary>The permissions the user held, each as a stored grant.</summary>
    public IReadOnlyList<string> ReadGrants() => JsonSerializer.Deserialize<string[]>(Grants, Json) ?? [];

    /// <summary>The request's kind; <see cref="AuditKind.View"/> for a name this version does not know.</summary>
    public AuditKind ReadKind() => Enum.TryParse<AuditKind>(Kind, out var kind) ? kind : AuditKind.View;
}
