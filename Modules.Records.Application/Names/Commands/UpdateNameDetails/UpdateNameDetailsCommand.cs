using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Commands.UpdateNameDetails;

/// <summary>
/// Saves the details of a name. An edit that changes an identifier, the name or the date of birth so
/// that the record matches another name is checked the way a create is (issue #128): a match it makes
/// stops the save with a <c>PossibleDuplicateNameException</c>. To save anyway, send the command again
/// with the candidates the user reviewed in <see cref="ReviewedMatchNameIds"/> and, where asked for,
/// <see cref="NotDuplicateReason"/>. A blocking match cannot be saved past.
/// <para>
/// <see cref="KeepPriorNameUntil"/> (roadmap 1.13, D6): for an organization the save renames, its present name is kept in the
/// same save as a prior name ending on that date. Null keeps nothing, as the classic page and older callers send; ignored
/// when the name does not change; refused for a person. An organization holding an organization identifier (D8) cannot be
/// made a person.
/// </para>
/// </summary>
[RequiresPermission(Permissions.NameWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record UpdateNameDetailsCommand(
    Guid NameId,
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
    Guid? PrimaryLocationId   = null,
    Guid? SecondaryLocationId = null,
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
    // 1.25 PR 5: the version of the name the screen read; a save over a newer one is refused. Required by the validator
    // (RecordVersionRules, 1.25 cleanup B).
    Guid? ExpectedVersion = null,
    DateOnly? KeepPriorNameUntil = null) : IRequest;
