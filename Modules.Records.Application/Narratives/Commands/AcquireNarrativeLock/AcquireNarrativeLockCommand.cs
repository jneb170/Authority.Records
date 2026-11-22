using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record AcquireNarrativeLockCommand(Guid NarrativeId) : IRequest;
