using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.Application.DTOs;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.UpdateArrestDetails;

/// <summary>
/// An older details-only save that nothing in the app sends any more: the arrest page and <c>PUT /api/v1/arrests/{id}</c>
/// save through <see cref="SaveArrestPage.SaveArrestPageCommand"/>. It lacks that command's checks (the read permission of
/// a newly linked name or location, the location's jurisdiction, the arrest type and snapshot picklists, the record
/// version), so do not give it a caller or a route. It is kept only for integration tests of other areas, and is to be
/// deleted once they save through <c>SaveArrestPageCommand</c> (a 1.25 follow-up).
/// </summary>
[RequiresPermission(Permissions.ArrestWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record UpdateArrestDetailsCommand(
    Guid     ArrestId,
    Guid     NameId,
    DateTime ArrestedAt,
    Guid?    ArrestTypeId,
    string   ArrestNum   = "",
    Guid?    LocationId  = null,
    Guid?    PrimaryIncidentId = null,
    NameSnapshotInput? AtTimeOfName = null,
    // #134 step 4: see SaveArrestPageCommand.
    string? EntryTimeZoneId = null,
    AmbiguousTimeChoice? ArrestedAtChoice = null) : IRequest, ITargetsRecords
{
    /// <summary>
    /// The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5). Not the primary incident, sent
    /// with every save: an unchanged one is kept as it is, and the handler reads one chosen in this save, which is enough for
    /// the incident an arrest is linked to (the owner's decision of 8 December 2026).
    /// </summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(ArrestId)];
}
