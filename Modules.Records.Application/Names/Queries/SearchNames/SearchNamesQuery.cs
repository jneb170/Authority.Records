using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

using Modules.Records.Application.Names.Matching;

namespace Modules.Records.Application.Names.Queries.SearchNames;

/// <summary>
/// Flexible MNI search. All filter parameters are optional — provide any combination.
/// The name is matched as the search box matches it (<see cref="NameSearchCriteria"/>, roadmap 1.14, A8).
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
    Guid?   DriversLicenseStateId = null,
    [property: AuditKeep] string? OrganizationType = null,
    bool    OrganizationTypeNotRecorded = false,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.OrganizationIdentifier)] string? IdentifierValue = null)
    : IRequest<IReadOnlyList<NameDto>>
{
    /// <summary>The date of birth typed in <see cref="NameContains"/> (roadmap 1.14, A8), for the audit's lookup.</summary>
    [AuditRedact(AuditMask.Token, AuditIdentifier.DateOfBirth)]
    public DateTime? NameContainsDateOfBirthToken => NameSearchTerm.DateOfBirthToken(NameContains);
}
