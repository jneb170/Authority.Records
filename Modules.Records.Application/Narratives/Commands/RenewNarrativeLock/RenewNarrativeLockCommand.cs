using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.RenewNarrativeLock;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record RenewNarrativeLockCommand(Guid NarrativeId) : IRequest;
