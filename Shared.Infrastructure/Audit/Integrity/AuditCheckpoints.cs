using Microsoft.EntityFrameworkCore;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Audit.Integrity;

/// <summary>
/// The checkpoint a chain continues from (roadmap 1.4 PR 5d): the latest that retention left over the same records
/// database, read by the verifier, the sealer and retention alike.
/// </summary>
internal static class AuditCheckpoints
{
    /// <summary>
    /// The latest checkpoint of <paramref name="chainId"/> written in an epoch from <paramref name="lineageStart"/> to
    /// <paramref name="epoch"/> that can be trusted: its MAC checks out, or, written in an earlier epoch, its key can no
    /// longer be read (the Data Protection keys were lost), when it is taken by its values as an earlier epoch's head is,
    /// since nobody without the accounts database can have changed it. One that fails its MAC, names a key the
    /// installation never had, or was written in this epoch with a key it cannot read, is passed to
    /// <paramref name="untrusted"/> and passed over, so the rows it would cover are missing rows.
    /// </summary>
    public static async Task<AuditChainCheckpoint?> TrustedAsync(
        AuthDbContext auth, AuditKeyRing keys, string chainId, int epoch, int lineageStart,
        Func<AuditChainCheckpoint, Task>? untrusted, CancellationToken cancellationToken)
    {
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
                if (state == AuditKeyState.Available && key!.Verifies(checkpoint.Canonical(checkpoint.KeyId), checkpoint.Mac))
                    return checkpoint;
                if (state == AuditKeyState.Unavailable && checkpoint.Epoch < epoch)
                    return checkpoint;
                if (untrusted is not null)
                    await untrusted(checkpoint);
            }
            if (checkpoints.Count < ReadAtATime)
                return null;
        }
    }

    private const int ReadAtATime = 8;
}
