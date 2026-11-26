using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.Commands.RecordNameDescriptors;

/// <summary>
/// Records a person's description as of a date, usually from a report. Values left empty are
/// taken from the description in effect on that date. A backdated description is kept in the
/// history without replacing a newer one. Returns the history entry's id, or null when the
/// description in effect was already the same.
/// </summary>
[RequiresPermission(Permissions.NameWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record RecordNameDescriptorsCommand(
    Guid NameId,
    DateTime EffectiveDate,
    int? HeightInches,
    int? WeightLbs,
    Guid? HairColorId,
    Guid? EyeColorId,
    Guid? SkinToneId,
    string? SourceOwnerType = null,
    Guid? SourceOwnerId = null) : IRequest<Guid?>, INameProfileCommand;
