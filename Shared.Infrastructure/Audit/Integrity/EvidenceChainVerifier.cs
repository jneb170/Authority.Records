using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Evidence;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Audit.Integrity;

/// <inheritdoc cref="IEvidenceChainVerification"/>
/// <remarks>
/// <para>
/// An entry is believed only once it checks out itself (<see cref="AuditRowContents.StandingAsync"/>): its content, its MAC and, once it is
/// sealed, its chain hash. So an event whose entry fails is failed, whatever the custody digest in it says, and an unknown custody key or
/// form is "could not be checked" only in an entry the trail vouches for (review of #685). An entry sealed in this epoch that names a key
/// that cannot be read was changed to name it, and so was any entry written after that key was replaced, sealed or not.
/// </para>
/// <para>
/// An event and its entry deleted together leave nothing here to compare. The place the entry had is then missing from its log, which 1.4's
/// daily check finds, so what that check has open there is part of the answer (<see cref="EvidenceTrailState"/>).
/// </para>
/// <para>
/// An entry the application emptied (<see cref="AuditTombstoner"/>) does not say any more which event it was about. As many events with no
/// other entry as the item has such entries could not be checked; where there are more of either, one is missing. A court order that
/// removes an item whole (roadmap 1.20 PR 4d-1) leaves nothing of it here to compare. One that takes a person out of what was typed of an item on a report
/// that stays, in its notes, its chain, what was recorded of it at intake, or a hold or a disposal of it (PR 4d-2), empties what was said of the item before.
/// </para>
/// <para>
/// The chain is read first and the entries after, and an event and its entry are saved together. So every event read has its entry, and an entry
/// whose event was not read is looked for once more: it was recorded in between, or it is gone.
/// </para>
/// </remarks>
public sealed class EvidenceChainVerifier(AuditKeyRing keys, AuditCustodyKeyRing custodyKeys, IServiceScopeFactory scopes) : IEvidenceChainVerification
{
    private static readonly string EntryType = AuditEventTypeFormatter.FromType(typeof(EvidenceCustodyEventRecordedDomainEvent));

    public async Task<EvidenceChainCheck> CheckAsync(
        IApplicationDbContext db, EvidenceItem item, IReadOnlyList<EvidenceCustodyEvent> chain, CancellationToken cancellationToken)
    {
        var context = db as AppDbContext ?? throw new InvalidOperationException("The audit trail is in the records database's own context.");
        var log = AuditChains.For(AuditCategories.Change, item.JurisdictionId, item.AgencyId);
        var (trail, keysOf) = await TrailAsync(log, cancellationToken);
        var ids = await context.Set<AuditLogReadModel>().IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.AggregateId == item.Id && r.EventType == EntryType)
            .Select(r => r.Id).ToListAsync(cancellationToken);
        var (rows, unreadable) = await AuditIntegrityReads.ReadRowsAsync(context, ids, cancellationToken);
        var subjects = await AuditIntegrityReads.SubjectsAsync(context, rows.Select(r => r.Id).ToList(), cancellationToken);
        var contents = await AuditRowContents.ReadAsync(context, keys, rows, subjects, cancellationToken);

        var events = chain.ToDictionary(e => e.Id);
        // An act is recorded after those before it in the chain, whatever its own row says.
        var recordedAt = new Dictionary<Guid, DateTime>();
        var latest = DateTime.MinValue;
        foreach (var e in chain.OrderBy(e => e.Sequence))
            recordedAt[e.Id] = latest = e.RecordedAtUtc > latest ? e.RecordedAtUtc : latest;
        var found = new Dictionary<Guid, EvidenceEventCheck>();
        var without = unreadable.Select(_ => new EvidenceEntryWithoutEvent(EntryAltered: true)).ToList();
        var unanswered = new List<(Guid EventId, AuditLogReadModel Row)>();
        var emptied = new List<AuditLogReadModel>();
        foreach (var row in rows.OrderBy(r => r.OccurredOnUtc).ThenBy(r => r.Id))
        {
            var content = contents[row.Id];
            var eventId = CustodyDigest.EventIdOf(row.Payload);
            var standing = await StandingAsync(row, content, item, log, keysOf, eventId is { } named && recordedAt.TryGetValue(named, out var at) ? at : null, cancellationToken);
            if (eventId is { } id && events.TryGetValue(id, out var custodyEvent))
            {
                var check = standing == AuditRowStanding.Altered
                    ? EvidenceEventCheck.EntryAltered
                    : await CheckAsync(custodyEvent, item, row, standing, cancellationToken);
                // One entry an event. Were there two, neither would be believed over the other.
                found[id] = found.TryGetValue(id, out var before) && before > check ? before : check;
            }
            else if (standing == AuditRowStanding.Altered)
                without.Add(new EvidenceEntryWithoutEvent(EntryAltered: true, WrittenAtUtc: row.OccurredOnUtc));
            else if (eventId is { } gone)
                unanswered.Add((gone, row));
            else
                emptied.Add(row);
        }

        foreach (var row in await UnansweredAsync(context, item, chain, unanswered, cancellationToken))
        {
            var (sequence, kind) = CustodyDigest.PlaceOf(row.Payload);
            without.Add(new EvidenceEntryWithoutEvent(EntryAltered: false, sequence, kind, row.OccurredOnUtc));
        }

        var noEntry = chain.Where(e => !found.ContainsKey(e.Id)).ToList();
        foreach (var e in noEntry)
            found[e.Id] = noEntry.Count <= emptied.Count ? EvidenceEventCheck.NotChecked : EvidenceEventCheck.NoEntry;
        without.AddRange(emptied.Skip(noEntry.Count).Select(row => new EvidenceEntryWithoutEvent(EntryAltered: false, WrittenAtUtc: row.OccurredOnUtc)));
        return new EvidenceChainCheck(found, without, trail);
    }

    /// <summary>Which entries of the log can honestly name a key that cannot be read.</summary>
    /// <param name="SealedThisEpochFrom">None from this place on, the first that the current epoch sealed; null when it sealed none, or its head is not genuine.</param>
    /// <param name="Integrity">From when to when each integrity key was the one entries were written with.</param>
    private sealed record KeysOfLog(long? SealedThisEpochFrom, IReadOnlyDictionary<Guid, (DateTime CreatedUtc, DateTime? RetiredUtc)> Integrity)
    {
        /// <summary>
        /// Whether an entry that nothing vouches for says of itself, or its event says, that it was written when its key was no longer in use. One
        /// the sealer could not check carries a MAC made with the key that replaced the one it had, or with a later one.
        /// </summary>
        public bool NamesOneOfAnotherTime(AuditLogReadModel row, DateTime? recordedAt)
        {
            if (row.RowMacKeyId is not { } id || !Integrity.TryGetValue(id, out var key))
                return false;
            var until = row.SealFlag == AuditSealFlags.Unverified ? key.CreatedUtc : key.RetiredUtc;
            return row.OccurredOnUtc >= until || recordedAt >= until;
        }
    }

    /// <summary>What 1.4 says of <paramref name="log"/> in the current epoch.</summary>
    private async Task<(EvidenceTrailState State, KeysOfLog Keys)> TrailAsync(string log, CancellationToken cancellationToken)
    {
        async Task<bool> IsGenuineAsync(Guid keyId, Func<Guid, byte[]> canonical, string mac) =>
            await keys.FindAsync(keyId, cancellationToken) is { State: AuditKeyState.Available, Key: { } key } && key.Verifies(canonical(keyId), mac);

        await using var scope = scopes.CreateAsyncScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var epoch = await auth.AuditEpochs.MaxAsync(e => (int?)e.Number, cancellationToken) ?? 0;
        var head = await auth.AuditChainHeads.AsNoTracking().FirstOrDefaultAsync(h => h.ChainId == log && h.Epoch == epoch, cancellationToken);
        var isHeadGenuine = head is null || await IsGenuineAsync(head.KeyId, head.Canonical, head.Mac);

        var found = auth.AuditChainBreaks.AsNoTracking().Where(b => b.ChainId == log);
        var breaks = found.Where(b => b.Epoch == epoch);
        var open = !isHeadGenuine || await breaks.AnyAsync(b => b.AcknowledgedUtc == null, cancellationToken);
        // Settled by the application, and not by whoever can write to the table.
        if (!open)
            foreach (var settled in await breaks.OrderByDescending(b => b.DetectedUtc).Take(AuditIntegrityService.BreaksRead).ToListAsync(cancellationToken))
                open |= !await AuditBreakReporter.ChecksOutAsync(keys, settled, cancellationToken);
        // Settled, or of an epoch before this one, whose check finds again what is still wrong.
        var before = await found.Where(b => b.Epoch != epoch || b.AcknowledgedUtc != null).GroupBy(b => b.ChainId)
            .Select(g => new { Count = g.Count(), LastFound = g.Max(b => b.DetectedUtc), Accepted = g.Count(b => b.AcknowledgedUtc != null), LastAccepted = g.Max(b => b.AcknowledgedUtc) })
            .FirstOrDefaultAsync(cancellationToken);
        var progress = await auth.AuditChainVerifications.AsNoTracking().FirstOrDefaultAsync(v => v.ChainId == log && v.Epoch == epoch, cancellationToken);
        var readInFull = progress is not null && progress.FullVerifiedUtc != default && await IsGenuineAsync(progress.KeyId, progress.Canonical, progress.Mac)
            ? progress.FullVerifiedUtc
            : (DateTime?)null;

        var state = new EvidenceTrailState(open, await AuditVerifierRuns.LastCompletedAsync(scopes, keys, cancellationToken), readInFull,
            before is null ? null : new EvidenceTrailFindings(before.Count, before.LastFound, before.Accepted, before.LastAccepted));
        var integrity = await auth.AuditKeys.AsNoTracking().Where(k => k.Purpose == AuditKeyPurposes.Integrity)
            .Select(k => new { k.Id, k.CreatedUtc, k.RetiredUtc }).ToDictionaryAsync(k => k.Id, k => (k.CreatedUtc, k.RetiredUtc), cancellationToken);
        return (state, new KeysOfLog(isHeadGenuine ? head?.FirstSequence : null, integrity));
    }

    /// <param name="recordedAt">When the event the row is about was recorded, at the earliest; null when it has none here.</param>
    private async Task<AuditRowStanding> StandingAsync(
        AuditLogReadModel row, AuditRowContent content, EvidenceItem item, string log, KeysOfLog keysOf, DateTime? recordedAt, CancellationToken cancellationToken)
    {
        // Emptied, by what the trail says of it with a key that is gone: as little can be said of the entry itself. One sealed in this epoch was
        // emptied after that, under keys this epoch reads.
        var believed = content.IsAsWritten(row) || (content.KeyUnavailable && !(row.ChainSequence >= keysOf.SealedThisEpochFrom));
        var standing = row.Category == AuditCategories.Change && row.JurisdictionId == item.JurisdictionId
            ? await AuditRowContents.StandingAsync(keys, row, believed, log, cancellationToken, keysOf.SealedThisEpochFrom)
            : AuditRowStanding.Altered;
        if (standing == AuditRowStanding.Genuine && !content.IsAsWritten(row))
            standing = AuditRowStanding.KeyUnavailable;
        // Taken out of its place in the log, an entry is not one that this epoch sealed any more, but it is still one of its time: by its own word or,
        // as nothing vouches for that now, by its event's or that of any event before it.
        return standing == AuditRowStanding.KeyUnavailable && keysOf.NamesOneOfAnotherTime(row, recordedAt) ? AuditRowStanding.Altered : standing;
    }

    private async Task<EvidenceEventCheck> CheckAsync(
        EvidenceCustodyEvent custodyEvent, EvidenceItem item, AuditLogReadModel row, AuditRowStanding standing, CancellationToken cancellationToken) =>
        await CustodyDigest.CheckAsync(custodyKeys, custodyEvent, item, row, cancellationToken) switch
        {
            CustodyDigestCheck.Matches when standing == AuditRowStanding.Genuine => EvidenceEventCheck.Verified,
            CustodyDigestCheck.Differs => EvidenceEventCheck.Differs,
            CustodyDigestCheck.KeyOrFormUnknown when standing != AuditRowStanding.Genuine => EvidenceEventCheck.EntryAltered,
            _ => EvidenceEventCheck.NotChecked,
        };

    /// <summary>
    /// The entries whose event is gone: not one recorded since the chain was read, which stands after its last event in the same item and agency.
    /// </summary>
    private static async Task<IEnumerable<AuditLogReadModel>> UnansweredAsync(
        AppDbContext db, EvidenceItem item, IReadOnlyList<EvidenceCustodyEvent> chain, List<(Guid EventId, AuditLogReadModel Row)> entries,
        CancellationToken cancellationToken)
    {
        if (entries.Count == 0)
            return [];
        var ids = entries.Select(e => e.EventId).ToList();
        var last = chain.Count == 0 ? 0 : chain.Max(e => e.Sequence);
        var since = (await db.Set<EvidenceCustodyEvent>().IgnoreQueryFilters().AsNoTracking()
            .Where(e => ids.Contains(e.Id) && e.EvidenceItemId == item.Id && e.AgencyId == item.AgencyId && e.JurisdictionId == item.JurisdictionId && e.Sequence > last)
            .Select(e => e.Id).ToListAsync(cancellationToken)).ToHashSet();
        return entries.Where(e => !since.Contains(e.EventId)).Select(e => e.Row);
    }
}
