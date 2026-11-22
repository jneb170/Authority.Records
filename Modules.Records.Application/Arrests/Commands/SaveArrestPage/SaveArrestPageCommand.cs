using Modules.Records.Application.DTOs;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.SaveArrestPage;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record SaveArrestPageCommand(
    Guid ArrestId,
    Guid NameId,
    DateTime ArrestedAt,
    Guid? ArrestTypeId,
    string ArrestNum,
    Guid? LocationId = null,
    Guid? PrimaryIncidentId = null,
    IReadOnlyCollection<Guid>? IncidentIdsToAdd = null,
    IReadOnlyCollection<Guid>? IncidentIdsToRemove = null,
    IReadOnlyCollection<Guid>? ChargeIdsToAdd = null,
    IReadOnlyCollection<Guid>? ChargeIdsToRemove = null,
    NameSnapshotInput? AtTimeOfName = null) : IRequest;
