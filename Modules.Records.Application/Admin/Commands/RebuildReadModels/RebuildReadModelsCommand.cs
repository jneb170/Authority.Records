using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Admin.Commands.RebuildReadModels;

/// <summary>
/// Compares every read model of the jurisdiction with its records and puts right the rows that are missing, wrong or left
/// over; the right ones stay in place while it runs. Admin only (#125); the automatic rebuild runs the handler directly as
/// system maintenance, not through this request.
/// </summary>
[RequiresPermission(Permissions.AdminMaintenance)]
[Audited(AuditKind.Admin)]
public sealed record RebuildReadModelsCommand : IRequest<RebuildReadModelsResult>;
