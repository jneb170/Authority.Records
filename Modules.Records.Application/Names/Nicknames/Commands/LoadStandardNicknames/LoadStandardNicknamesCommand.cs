using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Nicknames.Commands.LoadStandardNicknames;

/// <summary>
/// Adds the pairs of the standard nickname list (<see cref="StandardNicknameList"/>) that the
/// jurisdiction's table does not hold yet, active or not, so a pair an administrator switched
/// off stays off. Returns how many were added. Safe to repeat.
/// <para>
/// Name searches send it with <see cref="OnlyWhenEmpty"/> the first time a jurisdiction
/// searches, the way picklist defaults are seeded when first read, which is why every agency
/// role may send it. It only ever adds the published list.
/// </para>
/// </summary>
[RequiresPermission(Permissions.NameRead)]
[Audited(AuditKind.Admin)]
public sealed record LoadStandardNicknamesCommand(bool OnlyWhenEmpty = false) : IRequest<int>;
