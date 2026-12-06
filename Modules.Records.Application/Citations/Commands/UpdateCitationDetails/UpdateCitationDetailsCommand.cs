using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.Application.DTOs;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.UpdateCitationDetails;

[RequiresPermission(Permissions.CitationWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Citation, SubjectKey = nameof(CitationId))]
public sealed record UpdateCitationDetailsCommand(
    Guid     CitationId,
    Guid?    DefendantNameId,
    string   Description,
    DateTime IssueDate,
    Guid?    CourtId,
    string   CitationNum = "",
    Guid?    LocationId  = null,
    NameSnapshotInput? AtTimeOfName = null,
    CitationOfficerProfileInput? OfficerProfile = null,
    CitationTexasDetailsInput? TexasDetails = null,
    CitationVehicleInput? Vehicle = null,
    // #134 step 4: see SaveCitationPageCommand.
    string? EntryTimeZoneId = null,
    AmbiguousTimeChoice? IssueDateChoice = null,
    // Why an issued citation is being changed: see SaveCitationPageCommand.
    [property: AuditRedact(AuditMask.FreeText)] string? CorrectionReason = null) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Citation(CitationId)];
}
