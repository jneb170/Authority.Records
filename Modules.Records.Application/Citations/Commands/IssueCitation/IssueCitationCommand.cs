using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.IssueCitation;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record IssueCitationCommand(Guid CitationId) : IRequest;
