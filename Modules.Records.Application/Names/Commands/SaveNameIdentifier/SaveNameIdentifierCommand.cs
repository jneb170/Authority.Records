using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.Commands.SaveNameIdentifier;

/// <summary>
/// Adds or corrects an identifier other than the name's own fields: a state identification number, a second licence, a passport, an MNU number. Social Security Numbers are refused: they go in the name's protected SSN field.
/// Without <see cref="ItemId"/> it adds a row (the same value already on the name is
/// returned instead); with it, it corrects that row. Returns the row's id.
/// <para>
/// A state identification number (SID) is matched like an FBI number, and an organization's identifier of the four
/// organization types (roadmap 1.13, D9) like the same number at its premises, so adding or correcting one is checked for
/// duplicates the way a create is (issue #128), with <see cref="ReviewedMatchNameIds"/> and <see cref="NotDuplicateReason"/>
/// as on <c>UpdateNameDetailsCommand</c>.
/// </para>
/// </summary>
[RequiresPermission(Permissions.NameWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record SaveNameIdentifierCommand(
    Guid NameId,
    Guid? ItemId,
    Guid IdentifierTypeId,
    [property: AuditRedact(AuditMask.Omit)] string Value,
    string? IssuingAuthority,
    string? SourceOwnerType = null,
    Guid? SourceOwnerId = null,
    IReadOnlyList<Guid>? ReviewedMatchNameIds = null,
    string? NotDuplicateReason = null) : IRequest<Guid>, INameProfileCommand;
