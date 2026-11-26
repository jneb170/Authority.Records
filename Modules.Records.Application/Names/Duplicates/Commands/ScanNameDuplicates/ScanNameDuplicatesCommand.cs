using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;

/// <summary>
/// Looks for possible duplicate names in the current jurisdiction and keeps the review queue up
/// to date. A scan looks at the names created or changed since the previous scan started, unless
/// <see cref="FullScan"/> asks for every name. The background scan runs the handler directly; a
/// reviewer can send this to scan now.
/// </summary>
[RequiresPermission(Permissions.NameMerge)]
[Audited(AuditKind.Change)]
public sealed record ScanNameDuplicatesCommand(bool FullScan = false) : IRequest<NameDuplicateScanResult>;

/// <param name="NamesScanned">Names compared with the rest of the index.</param>
/// <param name="PairsFound">Pairs added to the queue, or put back on it because they match again.</param>
/// <param name="PairsClosed">Open pairs taken off the queue because they no longer match or a name was deleted.</param>
/// <param name="AlreadyRunning">True when another scan was running, so this one did nothing.</param>
public sealed record NameDuplicateScanResult(int NamesScanned, int PairsFound, int PairsClosed, bool AlreadyRunning = false);
