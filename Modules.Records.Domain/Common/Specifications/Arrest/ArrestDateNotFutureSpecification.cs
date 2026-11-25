using ArrestEntity = Modules.Records.Domain.Entities.Arrest;

namespace Modules.Records.Domain.Common.Specifications.Arrest;

/// <summary>
/// The arrest's instant is not after <paramref name="utcNow"/>. Compared as UTC instants (#134 step 4): the arrest's
/// <see cref="ArrestEntity.ArrestedAtUtc"/>, or, for a row the startup backfill has not reached, its wall-clock time
/// read in <paramref name="fallbackZone"/> (the agency's zone).
/// </summary>
public sealed class ArrestDateNotFutureSpecification(DateTime utcNow, TimeZoneInfo fallbackZone) : Specification<ArrestEntity>
{
    public override bool IsSatisfiedBy(ArrestEntity entity) =>
        (entity.ArrestedAtUtc ?? AgencyLocalTime.FromLocal(entity.ArrestedAt, fallbackZone).Utc) <= utcNow;

    public override string ErrorCode => "arrest.date.invalid";
    public override string Reason => "Arrest date cannot be in the future.";
}
