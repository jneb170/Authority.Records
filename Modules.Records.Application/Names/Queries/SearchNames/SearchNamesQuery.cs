using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Queries.SearchNames;

/// <summary>
/// Flexible MNI search. All filter parameters are optional — provide any combination.
/// Name search uses case-insensitive contains on LastOrBusinessName, FirstName, and MiddleName.
/// </summary>
[RequiresPermission(Permissions.NameRead)]
[Audited(AuditKind.Search)]
public sealed record SearchNamesQuery(
    [property: AuditKeep] string? NameType             = null,
    [property: AuditRedact(AuditMask.FreeText)] string? NameContains         = null,
    Guid?   SexId                = null,
    Guid?   RaceId               = null,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.DateOfBirth)] DateTime? DateOfBirthFrom    = null,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.DateOfBirth)] DateTime? DateOfBirthTo      = null,
    int?    HeightInchesMin      = null,
    int?    HeightInchesMax      = null,
    int?    WeightLbsMin         = null,
    int?    WeightLbsMax         = null,
    Guid?   HairColorId          = null,
    Guid?   EyeColorId           = null,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.DriversLicenseNumber)] string? DriversLicenseNumber = null,
    Guid?   DriversLicenseStateId = null)
    : IRequest<IReadOnlyList<NameDto>>;
