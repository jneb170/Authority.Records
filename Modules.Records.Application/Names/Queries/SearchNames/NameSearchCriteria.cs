using System.Linq.Expressions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.ReadModels;

namespace Modules.Records.Application.Names.Queries.SearchNames;

/// <summary>
/// The MNI search filters shared by <see cref="SearchNamesQuery"/> and the paged Names list.
/// Every filter is optional. The name filter is the search box's name matcher (roadmap 1.14, D4, D5, A8): every word
/// the start of a word of the name or of one of its keys (an alias, a compound surname's part, an accent-free form),
/// words before a comma the surname, a date or a year of birth beside the name, digits alone the record number, and
/// with the agency's sounds-like setting on, a person whose name sounds like it. <see cref="OrganizationType"/> keeps the
/// organizations of that type, <see cref="OrganizationTypeNotRecorded"/> those whose type is not recorded (roadmap 1.13, D20),
/// and <see cref="IdentifierValue"/> the organizations holding that identifier (D8), its letters and digits matched exactly
/// (<see cref="OrganizationIdentifierSearch"/>): tokenized in the audit, and taken only from a body, never a URL.
/// </summary>
public sealed record NameSearchCriteria(
    [property: AuditKeep] string? NameType             = null,
    [property: AuditRedact(AuditMask.FreeText)] string? NameContains = null,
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
{
    /// <summary>The date of birth typed in <see cref="NameContains"/> (roadmap 1.14, A8), for the audit's lookup.</summary>
    [AuditRedact(AuditMask.Token, AuditIdentifier.DateOfBirth)]
    public DateTime? NameContainsDateOfBirthToken => NameSearchTerm.DateOfBirthToken(NameContains);
}

internal static class NameSearchFilter
{
    /// <summary>Whether the criteria hold a name to match, so the caller reads the matcher's context first.</summary>
    public static bool NeedsMatcher(this NameSearchCriteria? criteria) => !string.IsNullOrWhiteSpace(criteria?.NameContains);

    /// <summary>
    /// The organizations holding the criteria's identifier (roadmap 1.13, D8), for <see cref="ApplySearch"/>; null when the
    /// criteria hold none.
    /// </summary>
    public static async Task<IReadOnlyCollection<Guid>?> IdentifierNameIdsAsync(
        this NameSearchCriteria? criteria, IApplicationDbContext db, Guid jurisdictionId, CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(criteria?.IdentifierValue)
            ? null
            : await OrganizationIdentifierSearch.NameIdsAsync(db, jurisdictionId, criteria.IdentifierValue, cancellationToken);

    /// <summary>
    /// Whether a matched name is a sounds-like match only (D5), so the Names search and list put it after the names that
    /// match as typed, each part in the chosen order; null when the criteria hold no name term or none can be.
    /// </summary>
    public static Expression<Func<NameReadModel, bool>>? SoundsLikeOnly(this NameSearchCriteria? criteria, NameMatchContext? match)
    {
        if (match is null || criteria is null || !criteria.NeedsMatcher())
            return null;
        var term = NameSearchTerm.Read(criteria.NameContains, match.Today);
        return term.IsEmpty
            ? null
            : NameSearchMatcher.IsSoundsLikeOnly(match, term, criteria.MatchedNameType());
    }

    /// <summary>
    /// The name type the term is read for: the criteria's own, or, without one, an organization's where a filter keeps
    /// organizations alone (a type, "type not recorded", an identifier), so the term is read as an organization's name
    /// wherever only organizations are searched (1.14 PR 6). Null, a name of any type, otherwise.
    /// </summary>
    private static string? MatchedNameType(this NameSearchCriteria criteria) =>
        !string.IsNullOrWhiteSpace(criteria.NameType) ? criteria.NameType
        : !string.IsNullOrWhiteSpace(criteria.OrganizationType) || criteria.OrganizationTypeNotRecorded
            || !string.IsNullOrWhiteSpace(criteria.IdentifierValue)
            ? Domain.Common.NameTypes.Business
            : null;

    /// <param name="match">The matcher's context; required when <see cref="NeedsMatcher"/> is true.</param>
    /// <param name="identifierNameIds">The organizations holding the criteria's identifier
    /// (<see cref="IdentifierNameIdsAsync"/>); required when the criteria hold one.</param>
    public static IQueryable<NameReadModel> ApplySearch(
        this IQueryable<NameReadModel> query, NameSearchCriteria? criteria, NameMatchContext? match,
        IReadOnlyCollection<Guid>? identifierNameIds = null)
    {
        if (criteria is null)
            return query;

        var nameType = string.IsNullOrWhiteSpace(criteria.NameType) ? null : criteria.NameType;
        if (nameType is not null)
            query = query.Where(n => n.NameType == nameType);

        if (criteria.NeedsMatcher())
        {
            ArgumentNullException.ThrowIfNull(match);
            var term = NameSearchTerm.Read(criteria.NameContains, match.Today);
            query = term.IsEmpty ? query.Where(_ => false) : query.Matching(match, term, criteria.MatchedNameType());
        }

        if (criteria.SexId.HasValue)
            query = query.Where(n => n.SexId == criteria.SexId);

        if (criteria.RaceId.HasValue)
            query = query.Where(n => n.RaceId == criteria.RaceId);

        if (criteria.DateOfBirthFrom.HasValue)
            query = query.Where(n => n.DateOfBirth >= criteria.DateOfBirthFrom);

        if (criteria.DateOfBirthTo.HasValue)
            query = query.Where(n => n.DateOfBirth <= criteria.DateOfBirthTo);

        if (criteria.HeightInchesMin.HasValue)
            query = query.Where(n => n.HeightInches >= criteria.HeightInchesMin);

        if (criteria.HeightInchesMax.HasValue)
            query = query.Where(n => n.HeightInches <= criteria.HeightInchesMax);

        if (criteria.WeightLbsMin.HasValue)
            query = query.Where(n => n.WeightLbs >= criteria.WeightLbsMin);

        if (criteria.WeightLbsMax.HasValue)
            query = query.Where(n => n.WeightLbs <= criteria.WeightLbsMax);

        if (criteria.HairColorId.HasValue)
            query = query.Where(n => n.HairColorId == criteria.HairColorId);

        if (criteria.EyeColorId.HasValue)
            query = query.Where(n => n.EyeColorId == criteria.EyeColorId);

        if (!string.IsNullOrWhiteSpace(criteria.DriversLicenseNumber))
        {
            // Both sides lower-cased: PostgreSQL compares case-sensitively, and licence numbers are stored in capitals
            // since the forms upper-case them, so a lowercase search must still find them.
            var licence = criteria.DriversLicenseNumber.Trim().ToLower();
            query = query.Where(n => n.DriversLicenseNumber != null && n.DriversLicenseNumber.ToLower() == licence);
        }

        if (criteria.DriversLicenseStateId.HasValue)
            query = query.Where(n => n.DriversLicenseStateId == criteria.DriversLicenseStateId);

        // An organization's type (roadmap 1.13, D20). The code is matched as stored, so a code in another letter case is
        // read as the stored one first; one that is no type finds nothing (the validators refuse it before this).
        if (!string.IsNullOrWhiteSpace(criteria.OrganizationType))
        {
            var type = Domain.Common.OrganizationTypes.Find(criteria.OrganizationType);
            query = type is null
                ? query.Where(_ => false)
                : query.Where(n => n.NameType == Domain.Common.NameTypes.Business && n.OrganizationTypeCode == type);
        }

        if (criteria.OrganizationTypeNotRecorded)
            query = query.Where(n => n.NameType == Domain.Common.NameTypes.Business && n.OrganizationTypeCode == null);

        // An organization's identifier (roadmap 1.13, D8): organizations only.
        if (!string.IsNullOrWhiteSpace(criteria.IdentifierValue))
        {
            ArgumentNullException.ThrowIfNull(identifierNameIds);
            query = query.Where(n => n.NameType == Domain.Common.NameTypes.Business && identifierNameIds.Contains(n.Id));
        }

        return query;
    }
}
