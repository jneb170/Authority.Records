using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.RestoreCitation;

[RequiresRole(RoleGroups.AdminOrSupervisor)]
public sealed record RestoreCitationCommand(Guid CitationId) : IRequest;
