using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Configurations.Commands.GenerateArrestNum;

/// <summary>
/// Atomically reserves the next ArrestNum for the current agency using the configured ArrestFormat.
/// The sequence slot is permanently consumed even if the arrest is not saved (gaps are acceptable).
/// </summary>
[CreatesRecord]
[RequiresPermission(Permissions.ArrestWrite)]
[Audited(AuditKind.Reference)]
public sealed record GenerateArrestNumCommand : IRequest<string>;
