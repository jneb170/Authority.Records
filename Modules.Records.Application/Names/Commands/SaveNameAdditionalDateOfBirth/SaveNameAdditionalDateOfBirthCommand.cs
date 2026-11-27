using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.Commands.SaveNameAdditionalDateOfBirth;

/// <summary>
/// Adds or corrects a date of birth the person has given besides the primary one.
/// Without <see cref="ItemId"/> it adds a row (the same value already on the name is
/// returned instead); with it, it corrects that row. Returns the row's id.
/// </summary>
[RequiresPermission(Permissions.NameWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record SaveNameAdditionalDateOfBirthCommand(
    Guid NameId,
    Guid? ItemId,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.DateOfBirth)] DateTime DateOfBirth,
    string? SourceOwnerType = null,
    Guid? SourceOwnerId = null) : IRequest<Guid>, INameProfileCommand;
