using MediatR;
using Modules.Records.Application.Common;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.CreateCitation;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record CreateCitationCommand(
    string Description,
    DateTime IssueDate,
    IReadOnlyList<long> IncidentRecordNumbers,
    string CitationNum = "") : IRequest<long>, IRateLimitedCommand;
