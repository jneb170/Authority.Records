using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;

namespace Modules.Records.Application.Names.Queries.SearchNames;

/// <summary>
/// The MNI search filters shared by <see cref="SearchNamesQuery"/> and the paged Names list.
/// Every filter is optional. The name filter is a case-insensitive contains on the last or
/// business name, first name and middle name.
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
    Guid?   DriversLicenseStateId = null);

internal static class NameSearchFilter
{
    public static IQueryable<NameReadModel> ApplySearch(this IQueryable<NameReadModel> query, NameSearchCriteria? criteria)
    {
        if (criteria is null)
            return query;

        if (!string.IsNullOrWhiteSpace(criteria.NameType))
            query = query.Where(n => n.NameType == criteria.NameType);

        if (!string.IsNullOrWhiteSpace(criteria.NameContains))
        {
            var term = criteria.NameContains.Trim().ToLower();
            query = query.Where(n =>
                n.LastOrBusinessName.ToLower().Contains(term) ||
                (n.FirstName != null && n.FirstName.ToLower().Contains(term)) ||
                (n.MiddleName != null && n.MiddleName.ToLower().Contains(term)));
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

        return query;
    }
}
