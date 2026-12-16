namespace Modules.Records.Application.Abstractions.Audit;

/// <summary>
/// The outermost MediatR request in progress on this async flow (roadmap 1.4). <c>AuditBehavior</c> opens it; a request
/// sent from inside a handler sees it and is not audited separately (D4). <c>AppDbContext.SaveChangesAsync</c> stamps the
/// change rows it writes with the scope's correlation id and origin, and marks <see cref="ChangeRowsWritten"/>, so a
/// successful command that recorded its change writes no second, access row (D5).
/// </summary>
public sealed class AuditScope
{
    private static readonly AsyncLocal<AuditScope?> CurrentScope = new();

    private int _changeRowsWritten;
    private int _ownRefusalRecorded;
    private readonly List<Guid> _outputsToConfirm = [];

    internal AuditScope(
        Guid correlationId, string source, string? clientAddress, string? sessionId,
        (Guid? JurisdictionId, Guid? AgencyId, Guid? UserId) actor = default)
    {
        CorrelationId = correlationId;
        Source = source;
        ClientAddress = clientAddress;
        SessionId = sessionId;
        Actor = actor;
    }

    /// <summary>The scope of the request in progress on this flow, or null outside one.</summary>
    public static AuditScope? Current => CurrentScope.Value;

    public Guid CorrelationId { get; }
    public string Source { get; }
    public string? ClientAddress { get; }
    public string? SessionId { get; }

    /// <summary>Who sent the request (D19), read before its handler ran.</summary>
    public (Guid? JurisdictionId, Guid? AgencyId, Guid? UserId) Actor { get; }

    /// <summary>True once a save in this request committed at least one change row.</summary>
    public bool ChangeRowsWritten => Volatile.Read(ref _changeRowsWritten) == 1;

    /// <summary>Called by <c>AppDbContext</c> after a save that committed change rows.</summary>
    public void MarkChangeRowsWritten() => Interlocked.Exchange(ref _changeRowsWritten, 1);

    /// <summary>
    /// True when the request recorded its own refusal as a change row (an export over the agency's cap, logged as
    /// refused, then refused). Its change rows say what was refused, not a change that went through, so its access row
    /// does not say a change was saved.
    /// </summary>
    public bool OwnRefusalRecorded => Volatile.Read(ref _ownRefusalRecorded) == 1;

    /// <summary>Called by <c>RecordOutputLog</c> when it records a refused export.</summary>
    public void MarkOwnRefusalRecorded() => Interlocked.Exchange(ref _ownRefusalRecorded, 1);

    /// <summary>
    /// The outputs (1.7's output log) this request prepared, which its access row confirms as handed over: the audit
    /// writer sets each from <c>Prepared</c> to <c>Completed</c> in the access row's own transaction, and only when the
    /// row says the request succeeded.
    /// </summary>
    public IReadOnlyList<Guid> OutputsToConfirm
    {
        get
        {
            lock (_outputsToConfirm)
                return [.. _outputsToConfirm];
        }
    }

    /// <summary>
    /// Called by <c>RecordOutputLog</c> for an output it writes as <c>Prepared</c>. The request's access row is then
    /// written even where it would otherwise not be (a change whose change rows record it), so the output is confirmed.
    /// </summary>
    public void ConfirmOutput(Guid outputId)
    {
        lock (_outputsToConfirm)
            _outputsToConfirm.Add(outputId);
    }

    private readonly List<AuditSubject> _protectedShown = [];

    /// <summary>
    /// The protected details this request showed the caller because they may see them: each victim pseudonym whose
    /// victim's true name an internal screen showed in its place (roadmap 1.27). The request's access row names each, so
    /// every view of a true name behind a pseudonym is in the trail, and is written even where it otherwise would not be.
    /// </summary>
    public IReadOnlyList<AuditSubject> ProtectedShown
    {
        get
        {
            lock (_protectedShown)
                return [.. _protectedShown];
        }
    }

    /// <summary>Called by a read that showed a protected detail (<see cref="ProtectedShown"/>).</summary>
    public void RecordProtectedShown(AuditSubject subject)
    {
        lock (_protectedShown)
            if (!_protectedShown.Contains(subject))
                _protectedShown.Add(subject);
    }

    private int _typedCriteriaWithheld;

    /// <summary>
    /// True once the request showed a victim's true name behind a pseudonym in answer to what the caller typed (roadmap
    /// 1.14, D16: a holder's name search that found a protected victim). Its row then keeps each text the caller typed only
    /// as its keyed token (<see cref="AuditIdentifier.SearchTerm"/>), so the row, which names the pseudonym, never holds the
    /// true name beside it for an audit reader who may not see it, and an investigator who tokenizes the name still finds it.
    /// </summary>
    public bool TypedCriteriaWithheld => Volatile.Read(ref _typedCriteriaWithheld) == 1;

    /// <summary>Called by a name search that showed a protected victim's true name (<see cref="TypedCriteriaWithheld"/>).</summary>
    public void WithholdTypedCriteria() => Interlocked.Exchange(ref _typedCriteriaWithheld, 1);

    /// <summary>Makes <paramref name="scope"/> current until the returned handle is disposed.</summary>
    internal static IDisposable Enter(AuditScope scope)
    {
        var previous = CurrentScope.Value;
        CurrentScope.Value = scope;
        return new Exit(previous);
    }

    private sealed class Exit(AuditScope? previous) : IDisposable
    {
        public void Dispose() => CurrentScope.Value = previous;
    }
}
