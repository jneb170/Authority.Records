using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Lookups;

/// <summary>Who asks and what about, as the log keeps it (roadmap 1G.1, D9, D11).</summary>
/// <param name="Id">The browser's, made once for each filled-in form (D10).</param>
/// <param name="RecordType">The record it is run for, as <c>AuditSubjects</c> names it; null when the reason was typed, or none was given.</param>
/// <param name="RunForUserId">The colleague it is run for, when they have an account. One without is named inside what was asked, which is encrypted.</param>
/// <param name="RunAgainOfId">The asker's own earlier lookup that this one runs again (D26).</param>
public sealed record LookupAsking(
    Guid Id, Guid JurisdictionId, Guid AgencyId, Guid AskedByUserId, LookupKind Kind, int KindVersion, string? RecordType, Guid? RecordId, Guid? RunForUserId,
    Guid? RunAgainOfId, DateTime AtUtc);

/// <summary>What the ask is sent under (D8, D11, D33): copied to the row as it was sent.</summary>
public sealed record LookupSending(Guid ConnectionId, string ConnectorKey, string Ori, string StateUserId, string? DeviceName)
{
    /// <summary>Never the operator's state ID, wherever this lands.</summary>
    public override string ToString() => $"(sent through {ConnectorKey})";
}

/// <summary>
/// One lookup (roadmap 1G.1, D4, D11): the act of asking, and nothing of what came back. Who asked, under which of the state's IDs and which ORI, when, for whom, why, what was
/// asked (encrypted, and each identifier in it as the audit trail's keyed token) and how each source ended, in words that are the same for a record and for "no record". The answers
/// are held in memory for the person who asked and are never written (D12).
/// </summary>
/// <remarks>
/// It raises one event, <see cref="LookupAskedDomainEvent"/>, whose audit row is written in the save that adds the row (D17). Nothing is ever sent from this table: the ask goes to
/// the connector from memory once <see cref="HandOver"/> is saved, so nothing is sent late. No person edits or deletes a row.
/// </remarks>
public sealed class Lookup : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int KindMaxLength = 32;
    public const int OutcomeMaxLength = 32;
    public const int RefusalMaxLength = 32;
    public const int RecordTypeMaxLength = 64;
    public const int OriMaxLength = 9;
    public const int DeviceNameMaxLength = 30;
    public const int PurposeCodeMaxLength = 8;

    private readonly List<LookupSource> _sources = [];
    private readonly List<LookupToken> _tokens = [];

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid AskedByUserId { get; private set; }
    public LookupKind Kind { get; private set; }
    public int KindVersion { get; private set; }
    public DateTime AskedAtUtc { get; private set; }

    public Guid? ConnectionId { get; private set; }
    public string? ConnectorKey { get; private set; }
    public string? Ori { get; private set; }
    public string? StateUserId { get; private set; }
    public string? DeviceName { get; private set; }

    public string? RecordType { get; private set; }
    public Guid? RecordId { get; private set; }
    public Guid? RunForUserId { get; private set; }
    public Guid? RunAgainOfId { get; private set; }

    /// <summary>For criminal history, when it is built (D9); null for every kind there is.</summary>
    public string? PurposeCode { get; private set; }

    /// <summary>What was asked, the typed reason and whom it was run for, encrypted for this row (<see cref="ProtectionContext"/>); null on a refused one, which keeps none of it.</summary>
    public byte[]? Asked { get; private set; }

    /// <summary>Saved before the ask is given to the connector, so its absence says that nothing was sent (D17, D28).</summary>
    public DateTime? HandedOverAtUtc { get; private set; }

    public DateTime? EndedAtUtc { get; private set; }
    public LookupOutcome Outcome { get; private set; }
    public LookupRefusal Refusal { get; private set; }

    public IReadOnlyCollection<LookupSource> Sources => _sources;
    public IReadOnlyCollection<LookupToken> Tokens => _tokens;

    private Lookup() { } // EF Core materialization.

    /// <summary>What <see cref="Asked"/> is bound to: another row's does not open as this one's.</summary>
    public static string ProtectionContext(Guid lookupId) => $"Lookup:{lookupId:D}";

    /// <summary>A lookup about to be sent, with the sources it asks.</summary>
    /// <param name="tokens">Each identifier asked, as the audit trail's keyed token.</param>
    /// <param name="sources">The keys and names of the sources the connector will ask.</param>
    public static Lookup Ask(
        LookupAsking asking, LookupSending sending, byte[] asked, IEnumerable<string> tokens, IEnumerable<(string Key, string Name)> sources)
    {
        var lookup = Row(asking);
        ArgumentOutOfRangeException.ThrowIfZero(asked.Length, nameof(asked));
        (lookup.ConnectionId, lookup.ConnectorKey, lookup.Ori, lookup.StateUserId, lookup.DeviceName) =
            (sending.ConnectionId, sending.ConnectorKey, sending.Ori, sending.StateUserId, sending.DeviceName);
        lookup.Asked = asked;
        lookup._tokens.AddRange(tokens.Distinct(StringComparer.Ordinal).Select(t => LookupToken.For(lookup, t)));
        lookup._sources.AddRange(sources.Select((s, i) => LookupSource.For(lookup, s.Key, s.Name, i)));
        if (lookup._sources.Count == 0)
            throw new ArgumentException("A lookup asks a source at least.", nameof(sources));
        lookup.AddDomainEvent(new LookupAskedDomainEvent(lookup.Id, lookup.AgencyId, lookup.Kind));
        return lookup;
    }

    /// <summary>
    /// One our own check refused (D17): the person, the kind and why, and not what was asked. It raises no event; the refusal's own audit row is the request's.
    /// </summary>
    public static Lookup Refused(LookupAsking asking, LookupRefusal refusal)
    {
        if (refusal == LookupRefusal.None)
            throw new ArgumentException("A refused lookup says why.", nameof(refusal));
        // Not the record either: that somebody tried to look a person up for a report is what was asked.
        var lookup = Row(asking with { RecordType = null, RecordId = null, RunForUserId = null });
        lookup.Outcome = refusal == LookupRefusal.NotConnected ? LookupOutcome.NotConnected : LookupOutcome.RefusedByUs;
        lookup.Refusal = refusal;
        lookup.EndedAtUtc = asking.AtUtc;
        return lookup;
    }

    /// <summary>Said before the ask is given to the connector, and saved: nothing goes out until it is.</summary>
    public void HandOver(DateTime atUtc)
    {
        if (Outcome != LookupOutcome.Asked || HandedOverAtUtc is not null)
            throw new InvalidOperationException("This lookup has ended or was handed over already.");
        HandedOverAtUtc = atUtc;
    }

    /// <summary>The connection stopped being live between the first save and the hand-over (D33): nothing was sent.</summary>
    public void StoppedBeforeHandOver(DateTime atUtc)
    {
        if (HandedOverAtUtc is not null)
            throw new InvalidOperationException("This lookup was handed over.");
        Refusal = LookupRefusal.NotConnected;
        End(LookupOutcome.NotConnected, atUtc);
    }

    /// <summary>
    /// How it ended. The first ending stands, but for <see cref="LookupOutcome.NotKnownTaken"/>: when an answer or a refusal comes all the same, the switch did take it (D25).
    /// </summary>
    public void End(LookupOutcome outcome, DateTime atUtc)
    {
        if (outcome is LookupOutcome.Asked or LookupOutcome.RefusedByUs)
            throw new ArgumentOutOfRangeException(nameof(outcome));
        if (Outcome == LookupOutcome.Asked
            || (Outcome == LookupOutcome.NotKnownTaken && outcome is LookupOutcome.Ended or LookupOutcome.StateRefusedOperator
                or LookupOutcome.StateRefusedConnection or LookupOutcome.StateRefusedRequest))
            (Outcome, EndedAtUtc) = (outcome, atUtc);
        if (AsksNoSource(Outcome))
            foreach (var source in _sources)
                source.NotAskedAt(atUtc);
    }

    /// <summary>Whether an ask that ends so came to no source: it was not sent, or the switch refused it whole.</summary>
    public static bool AsksNoSource(LookupOutcome outcome) => outcome is LookupOutcome.NotConnected or LookupOutcome.NotLogged or LookupOutcome.RestartedNotSent
        or LookupOutcome.StateRefusedOperator or LookupOutcome.StateRefusedConnection or LookupOutcome.StateRefusedRequest;

    /// <summary>The source with <paramref name="key"/>; one the connector had not named is added, so that nothing it sent goes without a line.</summary>
    public LookupSource Source(string key, string name)
    {
        if (_sources.FirstOrDefault(s => s.SourceKey == key) is { } known)
            return known;
        var added = LookupSource.For(this, key, name, _sources.Count);
        _sources.Add(added);
        return added;
    }

    public override void SoftDelete(Guid userId) =>
        throw new DomainException("lookup.never-deleted", "A lookup's row is never deleted by a person.");

    private static Lookup Row(LookupAsking asking)
    {
        if (asking.Id == Guid.Empty || asking.JurisdictionId == Guid.Empty || asking.AgencyId == Guid.Empty || asking.AskedByUserId == Guid.Empty)
            throw new ArgumentException("A lookup has an id, an agency and a person who asks.", nameof(asking));
        if ((asking.RecordType is null) != (asking.RecordId is null))
            throw new ArgumentException("A record is named by its type and its id.", nameof(asking));
        return new Lookup
        {
            Id = asking.Id,
            JurisdictionId = asking.JurisdictionId,
            AgencyId = asking.AgencyId,
            AskedByUserId = asking.AskedByUserId,
            Kind = asking.Kind,
            KindVersion = asking.KindVersion,
            RecordType = asking.RecordType,
            RecordId = asking.RecordId,
            RunForUserId = asking.RunForUserId,
            RunAgainOfId = asking.RunAgainOfId,
            AskedAtUtc = asking.AtUtc,
        };
    }
}

/// <summary>
/// One source a lookup asked (D11): when it answered and when that was first shown to the person who asked, or that it did not answer. Never what it answered, how many answers it
/// sent, or whether it said "record" or "no record".
/// </summary>
public sealed class LookupSource : IMultiTenant
{
    public const int KeyMaxLength = 40;
    public const int NameMaxLength = 60;
    public const int StateMaxLength = 16;

    public Guid Id { get; private set; }
    public Guid LookupId { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The connector's own key for it (<c>national</c>, <c>state</c>, <c>vehicle-records</c>).</summary>
    public string SourceKey { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public int Position { get; private set; }
    public LookupSourceState State { get; private set; }

    /// <summary>When it answered first, failed, or its time was up.</summary>
    public DateTime? EndedAtUtc { get; private set; }

    /// <summary>When its answer was first handed to the browser of the person who asked. An answered source without it was never seen (D35).</summary>
    public DateTime? ShownAtUtc { get; private set; }

    /// <summary>When something of it arrived after the answers were dropped (D35): discarded unread.</summary>
    public DateTime? ArrivedAfterUtc { get; private set; }

    private LookupSource() { } // EF Core materialization.

    internal static LookupSource For(Lookup lookup, string key, string name, int position)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > KeyMaxLength || string.IsNullOrWhiteSpace(name) || name.Length > NameMaxLength)
            throw new ArgumentException("A source has a key and a name.", nameof(key));
        return new LookupSource
        {
            Id = Guid.NewGuid(),
            LookupId = lookup.Id,
            JurisdictionId = lookup.JurisdictionId,
            AgencyId = lookup.AgencyId,
            SourceKey = key,
            Name = name,
            Position = position,
        };
    }

    /// <summary>It answered: the first answer's time stands. One that had run out of time and answers while the answers are held did answer (D25).</summary>
    public void Answered(DateTime atUtc)
    {
        if (State != LookupSourceState.Answered)
            (State, EndedAtUtc) = (LookupSourceState.Answered, atUtc);
    }

    public void SilentAt(DateTime atUtc)
    {
        if (State == LookupSourceState.Waiting)
            (State, EndedAtUtc) = (LookupSourceState.NoAnswer, atUtc);
    }

    public void FailedAt(DateTime atUtc)
    {
        if (State is LookupSourceState.Waiting or LookupSourceState.NoAnswer)
            (State, EndedAtUtc) = (LookupSourceState.Failed, atUtc);
    }

    /// <summary>The ask never came to it (<see cref="Lookup.AsksNoSource"/>).</summary>
    public void NotAskedAt(DateTime atUtc)
    {
        if (State == LookupSourceState.Waiting)
            (State, EndedAtUtc) = (LookupSourceState.NotAsked, atUtc);
    }

    public void ShownAt(DateTime atUtc) => ShownAtUtc ??= atUtc;

    public void ArrivedAfter(DateTime atUtc) => ArrivedAfterUtc ??= atUtc;
}

/// <summary>
/// One identifier a lookup asked by, as the audit trail's keyed token (D11): how the log is searched for "who ran this plate". It finds what was typed, normalised as the indices
/// normalise it, and nothing else.
/// </summary>
public sealed class LookupToken : IMultiTenant
{
    public const int TokenMaxLength = 64;

    public Guid Id { get; private set; }
    public Guid LookupId { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public string Token { get; private set; } = string.Empty;

    private LookupToken() { } // EF Core materialization.

    internal static LookupToken For(Lookup lookup, string token) => new()
    {
        Id = Guid.NewGuid(),
        LookupId = lookup.Id,
        JurisdictionId = lookup.JurisdictionId,
        AgencyId = lookup.AgencyId,
        Token = token is { Length: > 0 and <= TokenMaxLength } ? token : throw new ArgumentException("A token has 1 to 64 characters.", nameof(token)),
    };
}
