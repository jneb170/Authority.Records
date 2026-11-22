using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Duplicates.Commands.DismissNameDuplicate;

/// <summary>
/// Marks a possible duplicate pair as two different people or businesses. The pair leaves the
/// queue and later scans leave it alone.
/// </summary>
[RequiresRole(RoleGroups.NameIndexReviewers)]
public sealed record DismissNameDuplicateCommand(Guid CandidateId) : IRequest;
