using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Names.Organizations.SaveOrganizationDetails;

/// <summary>
/// Sets an organization's type and closed date (roadmap 1.13, D2, D5), under the name's lock and against the version it was
/// read at. Both are replaced: null clears. Only this command changes them, so the classic details save
/// (<c>UpdateNameDetailsCommand</c>), which never sends them, cannot clear them. With <see cref="CheckOrganizationFields"/>
/// the agency's <c>OrganizationRequiredFields</c> refuse clearing a required type (D18); nothing else is checked on a save.
/// </summary>
[RequiresPermission(Permissions.NameWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record SaveOrganizationDetailsCommand(
    Guid NameId,
    string? OrganizationType,
    DateOnly? ClosedOn,
    Guid? ExpectedVersion,
    bool CheckOrganizationFields = false) : IRequest;
