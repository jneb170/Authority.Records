using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// Where the background duplicate scan has got to in one jurisdiction. Each scan looks at the
/// names created or changed since the previous scan started, so it stays quick on a large index.
/// </summary>
public sealed class NameDuplicateScanState : Entity, IMultiTenant
{
    public Guid JurisdictionId { get; private set; }

    /// <summary>When the last completed scan started; names changed since then are scanned next.</summary>
    public DateTime? LastScanStartedAtUtc { get; private set; }
    public DateTime? LastScanCompletedAtUtc { get; private set; }
    public int LastNamesScanned { get; private set; }
    public int LastPairsFound { get; private set; }
    public int LastPairsClosed { get; private set; }

    private NameDuplicateScanState()
    {
    }

    public static NameDuplicateScanState For(Guid jurisdictionId) => new()
    {
        Id = Guid.NewGuid(),
        JurisdictionId = jurisdictionId
    };

    /// <summary>
    /// The next scan looks at every name, because something every match depends on changed
    /// (the nickname table).
    /// </summary>
    public void RequestFullScan() => LastScanStartedAtUtc = null;

    public void Completed(DateTime startedAtUtc, DateTime completedAtUtc, int namesScanned, int pairsFound, int pairsClosed)
    {
        LastScanStartedAtUtc = startedAtUtc;
        LastScanCompletedAtUtc = completedAtUtc;
        LastNamesScanned = namesScanned;
        LastPairsFound = pairsFound;
        LastPairsClosed = pairsClosed;
    }
}
