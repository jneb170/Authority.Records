using CitationEntity = Modules.Records.Domain.Entities.Citation;

namespace Modules.Records.Domain.Common.Specifications.Citation;

/// <summary>
/// The citation's issue instant is not after <paramref name="utcNow"/>. Compared as UTC instants (#134 step 4): the
/// citation's <see cref="CitationEntity.IssuedAtUtc"/>, or, for a row the startup backfill has not reached, its
/// wall-clock time read in <paramref name="fallbackZone"/> (the agency's zone).
/// </summary>
public sealed class IssueDateNotFutureSpecification(DateTime utcNow, TimeZoneInfo fallbackZone) : Specification<CitationEntity>
{
    public override bool IsSatisfiedBy(CitationEntity entity) =>
        (entity.IssuedAtUtc ?? AgencyLocalTime.FromLocal(entity.IssueDate, fallbackZone).Utc) <= utcNow;

    public override string ErrorCode => "citation.date.invalid";
    public override string Reason => "Citation Issue Date cannot be in the future.";
}
