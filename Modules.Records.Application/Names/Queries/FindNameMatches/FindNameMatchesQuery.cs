using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Names.Queries.FindNameMatches;

/// <summary>
/// "Search before create" for the Master Name Index (LEITSC section 2): existing names that
/// may be the person or business about to be entered, ranked, each with the evidence for the
/// match. Nothing is merged or linked; the user decides. Provide whatever is known; only the
/// name type and last or business name are required.
/// </summary>
[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record FindNameMatchesQuery(
    string NameType,
    string LastOrBusinessName,
    string? FirstName = null,
    DateTime? DateOfBirth = null,
    Guid? SexId = null,
    string? DriversLicenseNumber = null,
    Guid? DriversLicenseStateId = null,
    string? FbiNumber = null,
    string? SocialSecurityNumber = null,
    string? Phone = null,
    Guid? LocationId = null,
    Guid? ExcludeNameId = null,
    int MaxResults = FindNameMatchesQuery.DefaultMaxResults) : IRequest<IReadOnlyList<NameMatchCandidateDto>>
{
    public const int DefaultMaxResults = 25;
    public const int MaxAllowedResults = 100;

    /// <summary>Never prints the SSN, licence or FBI number, so the query is safe in a log or exception message.</summary>
    public override string ToString() =>
        $"{nameof(FindNameMatchesQuery)} {{ NameType = {NameType}, MaxResults = {MaxResults} }}";
}
