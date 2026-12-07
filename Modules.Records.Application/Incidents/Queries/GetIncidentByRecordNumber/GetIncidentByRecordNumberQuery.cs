using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;

[RequiresPermission(Permissions.IncidentRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Incident, SubjectKey = nameof(RecordNumber), OpensRecord = true)]
public sealed record GetIncidentByRecordNumberQuery(long RecordNumber) : IRequest<IncidentDto?>
{
    /// <summary>
    /// For an internal caller that substitutes victim pseudonyms itself (a print, a release copy): the incident as recorded,
    /// nothing screened (roadmap 1.27). Not settable from outside the application.
    /// </summary>
    internal bool AsRecorded { get; init; }
}
