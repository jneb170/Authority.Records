using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.Commands.SaveNameEmployer;

/// <summary>
/// Adds or corrects where the person works or worked. The employer may link to a business in the name index.
/// Without <see cref="ItemId"/> it adds a row (the same value already on the name is
/// returned instead); with it, it corrects that row. Returns the row's id.
/// </summary>
[RequiresPermission(Permissions.NameWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record SaveNameEmployerCommand(
    Guid NameId,
    Guid? ItemId,
    string EmployerName,
    Guid? EmployerNameId,
    string? Occupation,
    DateTime? FromDate,
    DateTime? ToDate,
    string? SourceOwnerType = null,
    Guid? SourceOwnerId = null) : IRequest<Guid>, INameProfileCommand;
