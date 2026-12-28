using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Common;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Organizations;

namespace Modules.Records.Application.Names.Commands.CreateName;

/// <summary>
/// Creates a name in the Master Name Index, after checking the index for the same person or
/// business (issue #128). A strong existing match stops the create with a
/// <see cref="PossibleDuplicateNameException"/> that lists the candidates. To create anyway, send
/// the command again with the candidates the user reviewed in <see cref="ReviewedMatchNameIds"/>
/// and, where the agency's settings ask for one, <see cref="NotDuplicateReason"/>. A match on an
/// identifier (FBI number, SID, or driver licence number and state) with the same name blocks by
/// default and cannot be overridden unless the agency allows it.
/// <para>
/// An organization (a name of type <c>Business</c>, roadmap 1.13) may carry its type (<see cref="OrganizationType"/>,
/// D2) and its premises (<see cref="PremisesLocationId"/>, D7: its primary location). With
/// <see cref="CheckOrganizationFields"/> the agency's <c>OrganizationRequiredFields</c> are checked (D18); a caller that
/// does not send it, as the classic page never did, is not. Its <see cref="Identifiers"/> (D8) are saved on it and, with its
/// premises, matched on (D9): the same name, or the same federal employer identification number or state taxpayer number, at
/// the same premises is a strong match, confirmed as a person's is.
/// </para>
/// </summary>
[RequiresPermission(Permissions.NameWrite)]
[Audited(AuditKind.Change)]
public sealed record CreateNameCommand(
    string NameType,
    string LastOrBusinessName,
    string? FirstName,
    string? MiddleName,
    Guid? SexId,
    Guid? RaceId,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.DateOfBirth)] DateTime? DateOfBirth,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.DriversLicenseNumber)] string? DriversLicenseNumber,
    Guid? DriversLicenseStateId,
    int? HeightInches,
    int? WeightLbs,
    Guid? HairColorId,
    Guid? EyeColorId,
    Guid? SuffixId,
    [property: AuditRedact(AuditMask.Omit)] string? PlaceOfBirth,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.FbiNumber)] string? FbiNumber,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.MiscellaneousNumber)] string? LocalNumber,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.SocialSecurityNumber)] string? SocialSecurityNumber,
    bool IsCitizen,
    DateTime? DeceasedDate,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.Phone)] string? PrimaryPhone = null,
    [property: AuditRedact(AuditMask.Omit)] string? PrimaryPhoneExtension = null,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.Phone)] string? WorkPhone = null,
    [property: AuditRedact(AuditMask.Omit)] string? WorkPhoneExtension = null,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.Phone)] string? OtherPhone = null,
    [property: AuditRedact(AuditMask.Omit)] string? OtherPhoneExtension = null,
    Guid? EthnicityId = null,
    Guid? SkinToneId = null,
    bool IsUnidentified = false,
    [property: AuditRedact(AuditMask.Omit)] string? FingerprintClassification = null,
    string? ModusOperandi = null,
    IReadOnlyList<Guid>? ReviewedMatchNameIds = null,
    string? NotDuplicateReason = null,
    string? OrganizationType = null,
    Guid? PremisesLocationId = null,
    bool CheckOrganizationFields = false,
    IReadOnlyList<OrganizationIdentifierInput>? Identifiers = null) : IRequest<CreateNameResult>, IRateLimitedCommand
{
    public const int MaxNotDuplicateReasonLength = 500;
}
