using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.Application.DTOs;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.SaveArrestPage;

[RequiresPermission(Permissions.ArrestWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record SaveArrestPageCommand(
    Guid ArrestId,
    Guid NameId,
    DateTime ArrestedAt,
    Guid? ArrestTypeId,
    string ArrestNum,
    Guid? LocationId = null,
    Guid? PrimaryIncidentId = null,
    IReadOnlyCollection<Guid>? IncidentIdsToAdd = null,
    IReadOnlyCollection<Guid>? IncidentIdsToRemove = null,
    IReadOnlyCollection<Guid>? ChargeIdsToAdd = null,
    IReadOnlyCollection<Guid>? ChargeIdsToRemove = null,
    NameSnapshotInput? AtTimeOfName = null,
    // #134: the zone the screen showed the arrest time in (an IANA id). A time entered in this save is read in it
    // and the arrest is tagged with it, even if the agency's setting changed while the page was open. Null: the
    // agency's current zone.
    string? EntryTimeZoneId = null,
    // #134 step 4: the user's answer when the entered arrest time happened twice as the clocks went back.
    AmbiguousTimeChoice? ArrestedAtChoice = null,
    // 1.25 PR 5: the version of the arrest the screen read; a save over a newer one is refused. Null: not checked.
    Guid? ExpectedVersion = null) : IRequest;
