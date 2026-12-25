using System.Linq.Expressions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Locations.Queries.GetLocationReviewQueue;
using Modules.Records.Application.ReadModels;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

/// <summary>
/// The audit log's rows of the location review queue (roadmap 1.12, D26). A location is in the queue of whoever may open a report that used it, so that it
/// was listed would tell a reader of the log, who may not open the report, that there is one at the place: a sealed one, a juvenile's, or one marked
/// Sensitive. The log tells nobody which locations were listed, or how many; that somebody read the queue, when, and what they asked for, it does. What was
/// listed stays on the row (its subjects), as every list's does.
/// </summary>
internal static class AuditLogLocationReviews
{
    /// <summary>The text shown instead of such a row's own.</summary>
    public const string WithheldMessage =
        "Listed locations to review. Which ones is not shown: a location can be listed because of a report that not every reader of this log may open.";

    private static readonly Expression<Func<AuditLogReadModel, bool>> Lists = x =>
        x.EventType == nameof(GetLocationReviewQueueQuery) && x.Outcome == AuditOutcomes.Succeeded;

    private static readonly Func<AuditLogReadModel, bool> IsAList = Lists.Compile();

    /// <summary>Whether <paramref name="row"/> lists locations of the queue; one that was refused lists none.</summary>
    public static bool ListsPlaces(AuditLogReadModel row) => IsAList(row);

    /// <summary><paramref name="query"/> without such rows: neither a location's number nor their own text finds one.</summary>
    public static IQueryable<AuditLogReadModel> WithoutThoseThatListPlaces(IQueryable<AuditLogReadModel> query) =>
        query.Where(Expression.Lambda<Func<AuditLogReadModel, bool>>(Expression.Not(Lists.Body), Lists.Parameters));
}
