using Microsoft.EntityFrameworkCore;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Audit.Integrity;

/// <summary>
/// The checkpoint a chain continues from (roadmap 1.4 PR 5d): the latest that retention left over the same records
/// database, read by the verifier, the sealer and retention alike.
/// </summary>
internal static class AuditCheckpoints
{
    /// <summary>One that cannot be trusted, with the break it is reported as and why.</summary>
    public sealed record Untrusted(AuditChainCheckpoint Checkpoint, string Kind, string Detail);

    /// <summary>
    /// The latest checkpoint of <paramref name="chainId"/> written in an epoch from <paramref name="lineageStart"/> to
    /// <paramref name="epoch"/> whose MAC checks out with a key that can be read now. Only an <c>access:</c> chain can have
    /// one: retention never removes from any other. Any other checkpoint met on the way (one that fails its MAC, names a key
    /// the installation never had or one that can no longer be read, or is on a chain retention never touches) is passed to
    /// <paramref name="untrusted"/> and passed over, so the rows it would cover are missing rows. A checkpoint is never
    /// taken by its values, as an earlier epoch's head is: a head only adds checks, while a checkpoint says rows may be
    /// gone, so one planted under a key nobody can read would hide their deletion (security review).
    /// </summary>
    public static async Task<AuditChainCheckpoint?> TrustedAsync(
        AuthDbContext auth, AuditKeyRing keys, string chainId, int epoch, int lineageStart,
        Func<Untrusted, Task>? untrusted, CancellationToken cancellationToken)
    {
        var retainable = chainId.StartsWith(AccessPrefix, StringComparison.Ordinal);
        // A chain gains a checkpoint per page retention removes, and the sealer, retention and the verifier each ask for the
        // latest, so they are read newest first a few at a time: normally the first one read is the answer.
        var query = auth.AuditChainCheckpoints.AsNoTracking()
            .Where(c => c.ChainId == chainId && c.Epoch >= lineageStart && c.Epoch <= epoch)
            .OrderByDescending(c => c.PurgedThroughSequence).ThenByDescending(c => c.Epoch);
        for (var skip = 0; ; skip += ReadAtATime)
        {
            var checkpoints = await query.Skip(skip).Take(ReadAtATime).ToListAsync(cancellationToken);
            foreach (var checkpoint in checkpoints)
            {
                var (state, key) = await keys.FindAsync(checkpoint.KeyId, cancellationToken);
                if (retainable && state == AuditKeyState.Available && key!.Verifies(checkpoint.Canonical(checkpoint.KeyId), checkpoint.Mac))
                    return checkpoint;
                if (untrusted is null)
                    continue;

                var at = checkpoint.PurgedThroughSequence;
                await untrusted(!retainable
                    ? new Untrusted(checkpoint, AuditBreakKinds.AlteredHead,
                        $"A retention checkpoint at entry {at} names a chain retention never removes from: it was placed in the accounts database by hand.")
                    : state == AuditKeyState.Unavailable
                        ? new Untrusted(checkpoint, AuditBreakKinds.KeyUnavailable,
                            $"The retention checkpoint at entry {at} was MAC'd with a key that cannot be read now, so it cannot be checked: the entries before it are counted as missing.")
                        : new Untrusted(checkpoint, AuditBreakKinds.AlteredHead,
                            $"A retention checkpoint at entry {at} in the accounts database does not match its MAC."));
            }
            if (checkpoints.Count < ReadAtATime)
                return null;
        }
    }

    /// <summary>Whether any checkpoint of the chain was written over the same records database: retention has removed from it.</summary>
    public static Task<bool> AnyAsync(AuthDbContext auth, string chainId, int epoch, int lineageStart, CancellationToken cancellationToken) =>
        auth.AuditChainCheckpoints.AnyAsync(c => c.ChainId == chainId && c.Epoch >= lineageStart && c.Epoch <= epoch, cancellationToken);

    private const string AccessPrefix = "access:";

    private const int ReadAtATime = 8;
}
