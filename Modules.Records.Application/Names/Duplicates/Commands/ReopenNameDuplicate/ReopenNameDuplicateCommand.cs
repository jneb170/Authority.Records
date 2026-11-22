using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Duplicates.Commands.ReopenNameDuplicate;

/// <summary>
/// Puts a pair marked "not the same" back on the duplicate queue, for a decision made in error.
/// </summary>
[RequiresRole(RoleGroups.NameIndexReviewers)]
public sealed record ReopenNameDuplicateCommand(Guid CandidateId) : IRequest;
