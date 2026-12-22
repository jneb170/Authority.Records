using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Common.Queries.GetMyLocks;

/// <summary>
/// The record locks the signed-in user holds now, for the home page's "My work" queue (roadmap 2.2): the incidents,
/// arrests, citations, names, locations, narratives, property, vehicles, protection orders, warrants and field contacts they are editing, each with when the lock was taken or last renewed and when it lapses unless they keep
/// working. Only the user's own locks in their current agency; a colleague's lock is never listed, whoever holds
/// what. Releasing one is the type's own release command, which checks ownership.
/// </summary>
/// <remarks>
/// It takes nothing: the user and the agency are the session's. A lock past its timeout is not listed (it is as good as
/// free, and the cleanup sweep clears it). Each record type is read only by holders of its read permission, its module
/// switched on, and record restrictions apply as on the lists. Audited as a list naming exactly the rows it returns.
/// </remarks>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.List)]
public sealed record GetMyLocksQuery : IRequest<MyLocksDto>;
