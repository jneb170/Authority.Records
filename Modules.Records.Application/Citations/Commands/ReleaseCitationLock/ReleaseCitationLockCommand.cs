using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.ReleaseCitationLock;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record ReleaseCitationLockCommand(Guid CitationId) : IRequest;
