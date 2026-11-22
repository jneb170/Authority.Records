using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;

/// <summary>
/// Links a Master Name Index entry to a report in a role (Victim, Suspect, Witness, ...).
/// Returns the involvement id; linking the same name in the same role again returns the
/// existing one. Like the other report links, it does not require the report's lock. The
/// report keeps a copy of the person as the name record describes them when linked (no SSN or
/// other identifiers), and <paramref name="InvolvedOn"/> defaults to the report's own date.
/// </summary>
[RequiresRole(RoleGroups.RecordWriters)]
public sealed record LinkNameInvolvementCommand(
    string OwnerType,
    Guid OwnerId,
    Guid NameId,
    Guid RoleId,
    DateTime? InvolvedOn = null) : IRequest<Guid>;
