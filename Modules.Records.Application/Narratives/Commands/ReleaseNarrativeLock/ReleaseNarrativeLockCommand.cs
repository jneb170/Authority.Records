using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Commands.ReleaseNarrativeLock;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record ReleaseNarrativeLockCommand(Guid NarrativeId) : IRequest;
