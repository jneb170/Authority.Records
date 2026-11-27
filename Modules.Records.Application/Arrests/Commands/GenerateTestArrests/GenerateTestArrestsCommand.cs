using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.GenerateTestArrests;

[DemoOnly]
[RequiresPermission(Permissions.DemoTestData)]
[Audited(AuditKind.Change)]
public sealed record GenerateTestArrestsCommand(
    int Count,
    DateTime ArrestedFrom,
    DateTime ArrestedTo,
    TestDataRecordLinkStrategy NameStrategy,
    TestDataRecordLinkStrategy LocationStrategy,
    int NameMaxUses = 1,
    int LocationMaxUses = 1,
    string? LocationKeyword = null,
    [property: AuditRedact(AuditMask.Omit)] string? LocationApiKey = null) : IRequest<GenerateTestArrestsResult>;
