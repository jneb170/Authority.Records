using MediatR;
using Modules.Records.Application.Common;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.CreateArrest;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record CreateArrestCommand(
    Guid NameId,
    DateTime ArrestedAt,
    IReadOnlyList<long> IncidentRecordNumbers,
    string ArrestNum = "",
    Guid? PrimaryIncidentId = null,
    Guid? LocationId = null) : IRequest<long>, IRateLimitedCommand;
