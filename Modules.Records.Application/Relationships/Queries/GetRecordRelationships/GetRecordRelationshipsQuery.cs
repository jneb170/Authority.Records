using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Relationships.Queries.GetRecordRelationships;

[RequiresPermission(Permissions.RecordsRead)]
public sealed record GetRecordRelationshipsQuery(string RecordType, long RecordNumber)
    : IRequest<RecordRelationshipsDto?>;
