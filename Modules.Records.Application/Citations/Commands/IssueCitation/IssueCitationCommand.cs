using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.IssueCitation;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record IssueCitationCommand(Guid CitationId) : IRequest;
