using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Audit.Integrity;

/// <summary>
/// What a <see cref="IntegrityActions.Redaction"/> row says (roadmap 1.20 PR 9, D25): which entry lost its content, the digest of
/// that content as it was found, and the digest of what stands there now. Nothing of what it was, or of why it went.
/// </summary>
/// <param name="EntryId">The entry, which is also the row's own subject, so it is found by an index.</param>
/// <param name="ContentDigest">Of the content replaced: what the entry was written with, or what an earlier replacement left.</param>
/// <param name="TombstoneDigest">Of the content left in its place.</param>
internal sealed record AuditRedaction(Guid EntryId, string ContentDigest, string TombstoneDigest)
{
    public string ToPayload() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);

    /// <summary>What the row says, or null when it is not one the application writes.</summary>
    public static AuditRedaction? Of(AuditLogReadModel row)
    {
        try
        {
            return JsonSerializer.Deserialize<AuditRedaction>(row.Payload, JsonSerializerOptions.Web) is
                { ContentDigest.Length: 64, TombstoneDigest.Length: 64 } said && said.EntryId == row.AggregateId && said.EntryId != Guid.Empty
                ? said
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>A row's content, for the checks that hold it against <see cref="AuditLogReadModel.ContentDigest"/>.</summary>
/// <param name="Current">The digest of the content as it stands.</param>
/// <param name="Original">
/// The digest of the content before the application replaced it: <paramref name="Current"/> when it never did, and otherwise what its
/// genuine <see cref="IntegrityActions.Redaction"/> rows lead back to. A row altered before it was replaced leads back to what it was
/// altered to, so replacing content never hides a break.
/// </param>
/// <param name="KeyUnavailable">It would lead back to what was written, but by a row MAC'd with a key that cannot be read now.</param>
internal readonly record struct AuditRowContent(string Current, string Original, bool KeyUnavailable)
{
    /// <summary>Whether the content is what the row was written with, or was replaced by the application since.</summary>
    public bool IsAsWritten(AuditLogReadModel row) => AuditCanonical.Same(Original, row.ContentDigest);
}

/// <summary>What can be said of one row's own content, MAC and chain hash (<see cref="AuditRowContents.StandingAsync"/>).</summary>
internal enum AuditRowStanding
{
    /// <summary>All of them check out.</summary>
    Genuine,

    /// <summary>None is found wrong, and a key it names cannot be read now, or could not be when it was sealed.</summary>
    KeyUnavailable,

    /// <summary>One of them does not, or it names a key this installation does not have: altered, or not written by the application.</summary>
    Altered,
}

/// <summary>
/// The one place that says whether a row's content checks out (roadmap 1.4 PR 5, "unless it is a backed tombstone"; 1.20 PR 9): the
/// verifier, the sealer, retention and the fingerprint of an acknowledged break all ask here, so none calls an entry altered
/// that the application emptied and the others accept.
/// </summary>
/// <remarks>
/// <para>
/// A replacement counts only by a <see cref="IntegrityActions.Redaction"/> row the application wrote: in the never-purged
/// <c>records:</c> chain of the entry's own jurisdiction, naming the entry, its own digest and MAC checking out and, once it is sealed, its
/// chain hash too. The hash matters: the sealer MACs a row it finds without a valid MAC as it found it, and flags it, and
/// the flag is only in the hash; without that check, whoever planted a row and cleared its flag would have it believed. One planted, sealed
/// and then taken out of its chain again leaves a gap there, which the verifier reports.
/// </para>
/// <para>
/// Rows are read before their listed subjects, so a replacement committed in between shows half of each. Such a row does not lead
/// back to what was written and has a genuine redaction: it is read once more.
/// </para>
/// </remarks>
internal static class AuditRowContents
{
    private readonly record struct Edge(string From, string To, AuditRowStanding Backing);

    public static async Task<Dictionary<Guid, AuditRowContent>> ReadAsync(
        AppDbContext db, AuditKeyRing keys, IReadOnlyCollection<AuditLogReadModel> rows,
        IReadOnlyDictionary<Guid, IReadOnlyList<AuditEntrySubjectReadModel>> subjects, CancellationToken cancellationToken)
    {
        var contents = rows.ToDictionary(r => r.Id, r => Unreplaced(r, subjects.GetValueOrDefault(r.Id, [])));
        // Only a row whose content is not what it was written with can have been replaced: as a rule none, and nothing more is read.
        var suspects = rows.Where(r => r.ContentDigest is not null && !contents[r.Id].IsAsWritten(r)).ToDictionary(r => r.Id);
        if (suspects.Count == 0)
            return contents;

        var redactions = await RedactionsAsync(db, keys, suspects, cancellationToken);
        var again = new List<Guid>();
        foreach (var of in redactions)
        {
            contents[of.Key] = LeadBack(contents[of.Key].Current, suspects[of.Key].ContentDigest!, of.ToList());
            if (!contents[of.Key].IsAsWritten(suspects[of.Key]) && !contents[of.Key].KeyUnavailable)
                again.Add(of.Key);
        }
        if (again.Count == 0)
            return contents;

        var (reread, _) = await AuditIntegrityReads.ReadRowsAsync(db, again, cancellationToken);
        var listed = await AuditIntegrityReads.SubjectsAsync(db, reread.Select(r => r.Id).ToList(), cancellationToken);
        foreach (var row in reread)
            contents[row.Id] = LeadBack(
                Unreplaced(row, listed.GetValueOrDefault(row.Id, [])).Current, suspects[row.Id].ContentDigest!, redactions[row.Id].ToList());
        return contents;
    }

    /// <summary>The content as it stands, taken for what it always was.</summary>
    private static AuditRowContent Unreplaced(AuditLogReadModel row, IReadOnlyList<AuditEntrySubjectReadModel> subjects)
    {
        var digest = AuditCanonical.Sha256(AuditCanonical.Content(row, subjects));
        return new AuditRowContent(digest, digest, KeyUnavailable: false);
    }

    /// <summary>
    /// Follows the replacements back from <paramref name="current"/>. An entry can have several, one for each time a record it
    /// named was removed, and the same one twice when a restored backup brought its content back in between.
    /// </summary>
    private static AuditRowContent LeadBack(string current, string written, IReadOnlyList<Edge> replacements)
    {
        bool Reaches(Func<AuditRowStanding, bool> accepted)
        {
            var reached = new HashSet<string>(StringComparer.Ordinal) { current };
            var next = new Queue<string>([current]);
            while (next.TryDequeue(out var at))
                foreach (var edge in replacements.Where(r => accepted(r.Backing) && AuditCanonical.Same(r.To, at)))
                    if (reached.Add(edge.From))
                        next.Enqueue(edge.From);
            return reached.Contains(written);
        }

        if (Reaches(b => b == AuditRowStanding.Genuine))
            return new AuditRowContent(current, written, KeyUnavailable: false);

        // Not to what was written: to what it was altered to before it was replaced, by the earliest replacement at each step.
        var (original, seen) = (current, new HashSet<string>(StringComparer.Ordinal) { current });
        while (replacements.FirstOrDefault(r => r.Backing == AuditRowStanding.Genuine && AuditCanonical.Same(r.To, original) && !seen.Contains(r.From)) is { From: { } from })
        {
            seen.Add(from);
            original = from;
        }
        return new AuditRowContent(current, original, Reaches(b => b != AuditRowStanding.Altered));
    }

    /// <summary>The replacements of each entry, the earliest first, leaving out rows that are not the application's.</summary>
    private static async Task<ILookup<Guid, Edge>> RedactionsAsync(
        AppDbContext db, AuditKeyRing keys, IReadOnlyDictionary<Guid, AuditLogReadModel> entries, CancellationToken cancellationToken)
    {
        var entryIds = entries.Keys.ToList();
        var ids = await db.Set<AuditLogReadModel>().IgnoreQueryFilters().AsNoTracking()
            .Where(r => entryIds.Contains(r.AggregateId) && r.Category == AuditCategories.Integrity && r.ActionType == IntegrityActions.Redaction)
            .Select(r => r.Id).ToListAsync(cancellationToken);
        if (ids.Count == 0)
            return Enumerable.Empty<(Guid, Edge)>().ToLookup(x => x.Item1, x => x.Item2);

        var (rows, _) = await AuditIntegrityReads.ReadRowsAsync(db, ids, cancellationToken);
        var subjects = await AuditIntegrityReads.SubjectsAsync(db, rows.Select(r => r.Id).ToList(), cancellationToken);
        // A key another process made since this one last read the ring is not a forgery (as in the sealer).
        foreach (var keyId in rows.SelectMany(r => new[] { r.RowMacKeyId, r.HashKeyId }).Where(k => k is not null).Distinct())
            if ((await keys.FindAsync(keyId, cancellationToken)).State == AuditKeyState.Unknown)
            {
                await keys.FindAsync(keyId, refreshNow: true, cancellationToken);
                break;
            }

        var found = new List<(Guid Entry, Edge Edge)>();
        foreach (var row in rows.OrderBy(r => r.OccurredOnUtc).ThenBy(r => r.Id))
            if (AuditRedaction.Of(row) is { } said
                && await BackingAsync(keys, row, subjects.GetValueOrDefault(row.Id, []), entries[row.AggregateId], cancellationToken) is var backing and not AuditRowStanding.Altered)
                found.Add((row.AggregateId, new Edge(said.ContentDigest, said.TombstoneDigest, backing)));
        return found.ToLookup(f => f.Entry, f => f.Edge);
    }

    private static async Task<AuditRowStanding> BackingAsync(
        AuditKeyRing keys, AuditLogReadModel row, IReadOnlyList<AuditEntrySubjectReadModel> subjects, AuditLogReadModel entry,
        CancellationToken cancellationToken) =>
        row.JurisdictionId == entry.JurisdictionId
            ? await StandingAsync(keys, row, AuditCanonical.Same(AuditCanonical.Sha256(AuditCanonical.Content(row, subjects)), row.ContentDigest),
                AuditChains.For(AuditCategories.Integrity, entry.JurisdictionId, entry.AgencyId), cancellationToken)
            : AuditRowStanding.Altered;

    /// <summary>
    /// Whether one row is as the application wrote it, for whoever relies on what it says and not on the whole chain: its content is what it was
    /// written with (<paramref name="contentChecksOut"/>, by <see cref="ReadAsync"/> or its own digest), its MAC checks out and, once it is
    /// sealed, so does its chain hash in <paramref name="chain"/>, and the sealer did not find it without a valid MAC.
    /// </summary>
    /// <param name="sealedThisEpochFrom">
    /// The first place of the chain sealed in the current epoch, for a caller that knows it. Every entry from there on names keys this epoch
    /// can read, as the sealer MACs again what it cannot check: one that names another had its key columns changed, as <see cref="AuditChainVerifier"/> has it.
    /// </param>
    internal static async Task<AuditRowStanding> StandingAsync(
        AuditKeyRing keys, AuditLogReadModel row, bool contentChecksOut, string chain, CancellationToken cancellationToken, long? sealedThisEpochFrom = null)
    {
        if (row.SealFlag is not (null or AuditSealFlags.Unverified)
            || !contentChecksOut
            || (row.ChainSequence is null ? row.ChainId is not null || row.SealFlag is not null : !string.Equals(row.ChainId, chain, StringComparison.Ordinal)))
            return AuditRowStanding.Altered;

        var (state, key) = await FindAsync(keys, row.RowMacKeyId, cancellationToken);
        if (state == AuditKeyState.Unknown
            || (state == AuditKeyState.Available && !key!.Verifies(AuditCanonical.Row(row, row.ContentDigest!, row.RowMacKeyId!.Value), row.RowMac)))
            return AuditRowStanding.Altered;
        // Its own MAC could not be checked when it was sealed, and was made again then (Unverified): as little can be said of it now.
        var unavailable = state == AuditKeyState.Unavailable || row.SealFlag == AuditSealFlags.Unverified;
        if (row.ChainSequence is { } sequence)
        {
            var (hashState, hashKey) = await FindAsync(keys, row.HashKeyId, cancellationToken);
            if (hashState == AuditKeyState.Unknown
                || (hashState == AuditKeyState.Available && !hashKey!.Verifies(
                    AuditCanonical.Chain(chain, sequence, row.PreviousHash, row.RowMac, row.RowMacKeyId, row.SealFlag, row.HashKeyId!.Value), row.Hash)))
                return AuditRowStanding.Altered;
            if (sequence >= sealedThisEpochFrom && (state == AuditKeyState.Unavailable || hashState == AuditKeyState.Unavailable))
                return AuditRowStanding.Altered;
            unavailable |= hashState == AuditKeyState.Unavailable;
        }
        return unavailable ? AuditRowStanding.KeyUnavailable : AuditRowStanding.Genuine;
    }

    /// <summary>The key, looked for again at once when this process has not seen it: another may have made it within the last minute.</summary>
    private static async Task<(AuditKeyState State, AuditIntegrityKey? Key)> FindAsync(AuditKeyRing keys, Guid? id, CancellationToken cancellationToken) =>
        await keys.FindAsync(id, cancellationToken) is { State: not AuditKeyState.Unknown } found
            ? found
            : await keys.FindAsync(id, refreshNow: true, cancellationToken);
}
