using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.SoftDeleteCitation;

[RequiresRole(RoleGroups.AdminOrSupervisor)]
public sealed record SoftDeleteCitationCommand(Guid CitationId) : IRequest;
