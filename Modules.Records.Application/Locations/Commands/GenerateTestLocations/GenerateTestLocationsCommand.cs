using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Commands.GenerateTestLocations;

[DemoOnly]
[RequiresPermission(Permissions.DemoTestData)]
[Audited(AuditKind.Change)]
public sealed record GenerateTestLocationsCommand(
    string Keyword,
    int    Count,
    [property: AuditRedact(AuditMask.Omit)] string ApiKey) : IRequest<GenerateTestLocationsResult>;
