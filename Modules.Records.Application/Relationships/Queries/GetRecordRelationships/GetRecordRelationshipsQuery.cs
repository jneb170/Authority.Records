using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Relationships.Queries.GetRecordRelationships;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record GetRecordRelationshipsQuery(string RecordType, long RecordNumber)
    : IRequest<RecordRelationshipsDto?>;
