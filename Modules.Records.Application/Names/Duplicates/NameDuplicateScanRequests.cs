using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Duplicates;

/// <summary>
/// Asks for the next duplicate scan to look at every name, because something every match depends
/// on changed (the nickname table, or the match keys after a read-model rebuild).
/// <para>
/// The request is stored on the scan state, and also counted in this process: a scan that is
/// running when the request comes saves its own start time at the end, over the stored request,
/// so it checks the count and asks again itself when it changed.
/// </para>
/// </summary>
internal static class NameDuplicateScanRequests
{
    private static readonly ConcurrentDictionary<Guid, long> Requests = new();

    /// <summary>How many full scans have been asked for in this process; compared before and after a scan.</summary>
    public static long CountFor(Guid jurisdictionId) => Requests.GetValueOrDefault(jurisdictionId);

    /// <summary>Asks for a full scan. The caller saves the change.</summary>
    public static async Task RequestFullScanAsync(IApplicationDbContext db, Guid jurisdictionId, CancellationToken cancellationToken)
    {
        Requests.AddOrUpdate(jurisdictionId, 1, (_, count) => count + 1);

        var state = await db.NameDuplicateScanStates.FirstOrDefaultAsync(s => s.JurisdictionId == jurisdictionId, cancellationToken);
        state?.RequestFullScan();
    }

    /// <summary>
    /// Asks for a full scan and stores the request at once, whatever <paramref name="db"/> holds of the scan state.
    /// For a caller that asked before on the same context (the read-model rebuild): the state it still tracks
    /// carries its earlier request, so asking through it again would change nothing and save nothing, although a
    /// scan that finished in between has written over the stored request.
    /// </summary>
    public static async Task RequestFullScanNowAsync(IApplicationDbContext db, Guid jurisdictionId, CancellationToken cancellationToken)
    {
        Requests.AddOrUpdate(jurisdictionId, 1, (_, count) => count + 1);

        await db.NameDuplicateScanStates
            .Where(s => s.JurisdictionId == jurisdictionId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastScanStartedAtUtc, (DateTime?)null), cancellationToken);
    }
}
