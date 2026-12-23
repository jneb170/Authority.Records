using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Application.Abstractions.Audit;

/// <summary>What checking one custody event against the audit trail found (roadmap 1.11, D21).</summary>
public enum EvidenceEventCheck
{
    /// <summary>The event is as its entry in the audit trail says, and that entry is as it was written.</summary>
    Verified = 0,

    /// <summary>
    /// Neither verified nor failed: a key the check needs cannot be read here, the entry was made in a form this build does not know, or what the
    /// entry said was taken out of the trail by the application itself (<see cref="AuditTombstone"/>).
    /// </summary>
    NotChecked = 1,

    /// <summary>Failed: the event is not as its entry says.</summary>
    Differs = 2,

    /// <summary>Failed: its entry was altered, or was not written by the application.</summary>
    EntryAltered = 3,

    /// <summary>Failed: it has no entry.</summary>
    NoEntry = 4,
}

/// <summary>An entry of the audit trail about the item that no event of its chain answers to: the event was deleted, or the entry altered.</summary>
/// <param name="EntryAltered">The entry does not check out, so what it says is not said here.</param>
/// <param name="Sequence">The place its event had in the chain, as the entry says; null when it does not say.</param>
/// <param name="Kind">What the event recorded (<see cref="EvidenceCustodyKind"/>), likewise.</param>
/// <param name="WrittenAtUtc">When the entry was written; null when it cannot be read.</param>
public sealed record EvidenceEntryWithoutEvent(bool EntryAltered, int? Sequence = null, string? Kind = null, DateTime? WrittenAtUtc = null);

/// <summary>The check of an item's whole chain, both ways: each event has its entry, and each entry its event.</summary>
/// <param name="Events">What was found of each event of the chain, by its id.</param>
/// <param name="EntriesWithoutEvent">Each is a failure.</param>
public sealed record EvidenceChainCheck(
    IReadOnlyDictionary<Guid, EvidenceEventCheck> Events, IReadOnlyList<EvidenceEntryWithoutEvent> EntriesWithoutEvent)
{
    /// <summary>Whether <paramref name="check"/> found something wrong, rather than nothing or nothing that could be said.</summary>
    public static bool IsFailure(EvidenceEventCheck check) => check is EvidenceEventCheck.Differs or EvidenceEventCheck.EntryAltered or EvidenceEventCheck.NoEntry;
}

/// <summary>
/// Checks an evidence item's chain of custody against the tamper-evident audit trail (roadmap 1.11, D21), for the document printed for court.
/// The host implements it over the records database and the audit keys (Shared.Infrastructure); without one nothing can be checked, and every
/// event says so.
/// </summary>
public interface IEvidenceChainVerification
{
    /// <summary>
    /// Checks <paramref name="chain"/>, every event of <paramref name="item"/> as read a moment ago, against the entries the trail has of it now.
    /// An event recorded since is no failure. Changes nothing.
    /// </summary>
    Task<EvidenceChainCheck> CheckAsync(
        IApplicationDbContext db, EvidenceItem item, IReadOnlyList<EvidenceCustodyEvent> chain, CancellationToken cancellationToken);
}

/// <summary>The default when no host provides the audit integrity services (tests, a host without Shared.Infrastructure): nothing is checked.</summary>
public sealed class NoEvidenceChainVerification : IEvidenceChainVerification
{
    public Task<EvidenceChainCheck> CheckAsync(
        IApplicationDbContext db, EvidenceItem item, IReadOnlyList<EvidenceCustodyEvent> chain, CancellationToken cancellationToken) =>
        Task.FromResult(new EvidenceChainCheck(chain.ToDictionary(e => e.Id, _ => EvidenceEventCheck.NotChecked), []));
}
