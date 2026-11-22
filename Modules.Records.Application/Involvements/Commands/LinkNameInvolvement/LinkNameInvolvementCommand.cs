using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;

/// <summary>
/// Links a Master Name Index entry to a report in a role (Victim, Suspect, Witness, ...).
/// Returns the involvement id; linking the same name in the same role again returns the
/// existing one. Like the other report links, it does not require the report's lock.
/// </summary>
[RequiresRole(RoleGroups.RecordWriters)]
public sealed record LinkNameInvolvementCommand(
    string OwnerType,
    Guid OwnerId,
    Guid NameId,
    Guid RoleId,
    DateTime? InvolvedOn = null) : IRequest<Guid>;
