using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.Commands.RecordNameDescriptors;

/// <summary>
/// Records a person's description as of a date, usually from a report. Values left empty are
/// not recorded, and the name keeps what it says of them. A value is kept in the history without
/// replacing a newer one of the same field. Returns the id of the first value recorded, or null
/// when the history said it all already.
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
