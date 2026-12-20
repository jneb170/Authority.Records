using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.Commands.SaveNameAddress;

/// <summary>
/// Adds or corrects an address from the Master Location Index, with its type and the dates it applied.
/// Without <see cref="ItemId"/> it adds a row (the same value already on the name is
/// returned instead); with it, it corrects that row. Returns the row's id.
/// <para>
/// An organization's address of the premises type is where it operates (roadmap 1.13, D7), which it is matched on (D9): a
/// change that makes the same name or company-wide number meet another organization at its premises is checked for
/// duplicates the way a create is (issue #128), with <see cref="ReviewedMatchNameIds"/> and <see cref="NotDuplicateReason"/>
/// as on <c>UpdateNameDetailsCommand</c>.
/// </para>
/// </summary>
[RequiresPermission(Permissions.NameWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record SaveNameAddressCommand(
    Guid NameId,
    Guid? ItemId,
    Guid LocationId,
    Guid? AddressTypeId,
    DateTime? FromDate,
    DateTime? ToDate,
    string? SourceOwnerType = null,
    Guid? SourceOwnerId = null,
    IReadOnlyList<Guid>? ReviewedMatchNameIds = null,
    string? NotDuplicateReason = null) : IRequest<Guid>, INameProfileCommand;
