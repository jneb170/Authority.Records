using MediatR;
using System;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.RenewCitationLock
{
    [RequiresRole(RoleGroups.RecordWriters)]
    public sealed record RenewCitationLockCommand(Guid CitationId) : IRequest;
}
