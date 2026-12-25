using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Locations.Queries.GetLocationReviewQueue;

/// <summary>
/// The locations somebody should look at (roadmap 1.12, D26), each with every reason why (<see cref="LocationReviewReasons"/>): a place with a hazard
/// note of the agency that is out of date first, then the newest location. What "a report of the agency used it" means is a report the caller may
/// open: a location is not listed because of one they may not, and no row says that a report is why, or which.
/// </summary>
/// <param name="Reasons">Only the locations with one of these; null or none for all.</param>
[RequiresPermission(Permissions.LocationWrite)]
[Audited(AuditKind.List)]
public sealed record GetLocationReviewQueueQuery(
    [property: AuditKeep] IReadOnlyList<string>? Reasons = null, int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize)
    : IRequest<PagedResult<LocationReviewQueueItemDto>>;

/// <summary>Why a location is in the review queue.</summary>
public static class LocationReviewReasons
{
    /// <summary>The agency's hazard note there was not reviewed in time and is out of view.</summary>
    public const string NoteLapsed = "NoteLapsed";

    /// <summary>The agency's hazard note there is past its review day.</summary>
    public const string NoteDue = "NoteDue";

    /// <summary>Nobody verified it and it is in none of the agency's address ranges, and a report entered in the last <see cref="RecentDays"/> days used it.</summary>
    public const string Unverified = "Unverified";

    /// <summary>Its coordinate text is not a point (<see cref="LocationDto.CoordinatesUnreadable"/>).</summary>
    public const string CoordinatesUnreadable = "CoordinatesUnreadable";

    /// <summary>Nobody verified it and it is recorded as a street address with no number, on what reads as two streets: older data had no other way to enter an intersection.</summary>
    public const string PossibleIntersection = "PossibleIntersection";

    /// <summary>A report used it, and the beat or other area it is in is not known, because it has no coordinates.</summary>
    public const string NoCoordinates = "NoCoordinates";

    /// <summary>A report used it, nobody verified it, and its point is in no area of any of the agency's layers.</summary>
    public const string OutsideAreas = "OutsideAreas";

    /// <summary>How long after a report was entered its location is still asked about.</summary>
    public const int RecentDays = 90;

    /// <summary>In the order a row gives them.</summary>
    public static readonly IReadOnlyList<string> All =
        [NoteLapsed, NoteDue, Unverified, CoordinatesUnreadable, PossibleIntersection, NoCoordinates, OutsideAreas];
}

/// <summary>One location of the review queue.</summary>
/// <param name="Location">As any read of it gives it to this caller, with the version to verify it at.</param>
/// <param name="Reasons">Every reason it is there, also those that were not asked for.</param>
public sealed record LocationReviewQueueItemDto(LocationDto Location, IReadOnlyList<string> Reasons) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => Location.GetAuditSubject();
}

public sealed class GetLocationReviewQueueValidator : AbstractValidator<GetLocationReviewQueueQuery>
{
    public GetLocationReviewQueueValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.Reasons)
            .Must(reasons => reasons is null || (reasons.Count <= LocationReviewReasons.All.Count && reasons.All(LocationReviewReasons.All.Contains)))
            .WithMessage($"Choose reasons from: {string.Join(", ", LocationReviewReasons.All)}.");
    }
}
