using ArrestEntity = Modules.Records.Domain.Entities.Arrest;

namespace Modules.Records.Domain.Common.Specifications.Arrest;

/// <summary>
/// The arrest time is not after <c>agencyNow</c>. <see cref="ArrestEntity.ArrestedAt"/> is agency
/// wall-clock time, so "now" must be too: comparing it with UTC let a US agency save an arrest
/// hours in the future (#134).
/// </summary>
/// <param name="agencyNow">The current wall-clock time in the arrest's agency time zone.</param>
public sealed class ArrestDateNotFutureSpecification(DateTime agencyNow) : Specification<ArrestEntity>
{
    public override bool IsSatisfiedBy(ArrestEntity entity) =>
        entity.ArrestedAt <= agencyNow;

    public override string ErrorCode => "arrest.date.invalid";
    public override string Reason => "Arrest date cannot be in the future.";
}
