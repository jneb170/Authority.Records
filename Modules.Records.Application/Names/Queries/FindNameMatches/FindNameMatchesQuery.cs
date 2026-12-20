using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Organizations;

namespace Modules.Records.Application.Names.Queries.FindNameMatches;

/// <summary>
/// "Search before create" for the Master Name Index (LEITSC section 2): existing names that
/// may be the person or business about to be entered, ranked, each with the evidence for the
/// match. Nothing is merged or linked; the user decides. Provide whatever is known; only the
/// name type and last or business name are required. Existing names are matched on their
/// aliases, other dates of birth and SIDs too, and first names on nicknames.
/// <see cref="IsUnidentified"/> says the name being entered stands for an unidentified person,
/// which is then matched on identifiers only. An organization is matched on its premises
/// (<see cref="LocationId"/>) and its <see cref="Identifiers"/> too (roadmap 1.13, D9), and a closed one
/// is listed after the open ones (D5).
/// </summary>
[RequiresPermission(Permissions.NameRead)]
[Audited(AuditKind.Search)]
public sealed record FindNameMatchesQuery(
    [property: AuditKeep] string NameType,
    [property: AuditRedact(AuditMask.FreeText)] string LastOrBusinessName,
    [property: AuditRedact(AuditMask.FreeText)] string? FirstName = null,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.DateOfBirth)] DateTime? DateOfBirth = null,
    Guid? SexId = null,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.DriversLicenseNumber)] string? DriversLicenseNumber = null,
    Guid? DriversLicenseStateId = null,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.FbiNumber)] string? FbiNumber = null,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.SocialSecurityNumber)] string? SocialSecurityNumber = null,
    [property: AuditRedact(AuditMask.Token, AuditIdentifier.Phone)] string? Phone = null,
    Guid? LocationId = null,
    Guid? ExcludeNameId = null,
    bool IsUnidentified = false,
    int MaxResults = FindNameMatchesQuery.DefaultMaxResults,
    IReadOnlyList<OrganizationIdentifierInput>? Identifiers = null) : IRequest<IReadOnlyList<NameMatchCandidateDto>>
{
    public const int DefaultMaxResults = 25;
    public const int MaxAllowedResults = 100;

    /// <summary>Never prints the SSN, licence or FBI number, so the query is safe in a log or exception message.</summary>
    public override string ToString() =>
        $"{nameof(FindNameMatchesQuery)} {{ NameType = {NameType}, MaxResults = {MaxResults} }}";
}
