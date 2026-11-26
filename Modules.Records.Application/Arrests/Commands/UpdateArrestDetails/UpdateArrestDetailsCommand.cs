using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.Application.DTOs;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.UpdateArrestDetails;

[RequiresPermission(Permissions.ArrestWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record UpdateArrestDetailsCommand(
    Guid     ArrestId,
    Guid     NameId,
    DateTime ArrestedAt,
    Guid?    ArrestTypeId,
    string   ArrestNum   = "",
    Guid?    LocationId  = null,
    Guid?    PrimaryIncidentId = null,
    NameSnapshotInput? AtTimeOfName = null,
    // #134 step 4: see SaveArrestPageCommand.
    string? EntryTimeZoneId = null,
    AmbiguousTimeChoice? ArrestedAtChoice = null) : IRequest;
