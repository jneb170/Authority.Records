using CitationEntity = Modules.Records.Domain.Entities.Citation;

namespace Modules.Records.Domain.Common.Specifications.Citation;

/// <summary>
/// The issue date is not after <c>agencyNow</c>. <see cref="CitationEntity.IssueDate"/> is agency
/// wall-clock time, so "now" must be too: comparing it with UTC let a US agency save a citation
/// hours in the future (#134).
/// </summary>
/// <param name="agencyNow">The current wall-clock time in the citation's agency time zone.</param>
public sealed class IssueDateNotFutureSpecification(DateTime agencyNow) : Specification<CitationEntity>
{
    public override bool IsSatisfiedBy(CitationEntity entity) =>
        entity.IssueDate <= agencyNow;

    public override string ErrorCode => "citation.date.invalid";
    public override string Reason => "Citation Issue Date cannot be in the future.";
}
