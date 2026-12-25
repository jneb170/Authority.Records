using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

/// <summary>What the audit log can be filtered by: the severities, record types and actions of the rows this reader may see, each in the database's order.</summary>
internal sealed record AuditLogFilterLists(List<string> Severities, List<string> RecordTypes, List<string> ActionTypes)
{
    /// <summary>
    /// How many rows are read first: of the newest, of those of a week before and of those of a month before. Nearly every value a reader is offered
    /// is on one of them. Not of the newest alone, since one piece of work can write more rows at once than these, all with the same few values (a
    /// month's reports to the state, an import).
    /// </summary>
    internal const int Sample = 2_000;

    /// <summary>
    /// The lists of <paramref name="rows"/>, the same as each column's distinct values, without reading every row for each: that took seconds in a
    /// log of a million, on every look at it. Some recent rows are read first. Then, of the values that the log holds and those rows did not show,
    /// only the rows that hold one are read, found by the columns' indexes: rare ones, and those whose every row is left out for this reader. When
    /// they are most of the log (one category is looked at), or the agency has few rows of a long log, the database reads what is least, once, or twice
    /// for a severity not seen yet where some rows are shown without their type.
    /// </summary>
    /// <param name="rows">The rows the reader may see, in the view they chose.</param>
    /// <param name="sayingTheirType">
    /// Those of <paramref name="rows"/> that the page shows with their type and action; <paramref name="rows"/> itself when it shows all so.
    /// </param>
    /// <param name="sample">How many rows are read first of each moment; it decides how long this takes, never what is found.</param>
    public static async Task<AuditLogFilterLists> OfAsync(
        IApplicationDbContext db, IQueryable<AuditLogReadModel> rows, IQueryable<AuditLogReadModel> sayingTheirType,
        CancellationToken cancellationToken, int sample = Sample)
    {
        var (severities, types, actions) = (new HashSet<string>(), new HashSet<string>(), new HashSet<string>());

        var log = db.AuditLogReadModels.AsNoTracking();
        var newest = await log.MaxAsync(x => (DateTime?)x.OccurredOnUtc, cancellationToken);
        if (newest is null)
            return new AuditLogFilterLists([], [], []);
        var ((from, to), (weekFrom, weekTo), (monthFrom, monthTo)) = (await UpToAsync(0), await UpToAsync(7), await UpToAsync(30));
        Expression<Func<AuditLogReadModel, bool>> recent = x =>
            (x.OccurredOnUtc >= from && x.OccurredOnUtc <= to)
            || (x.OccurredOnUtc >= weekFrom && x.OccurredOnUtc <= weekTo)
            || (x.OccurredOnUtc >= monthFrom && x.OccurredOnUtc <= monthTo);
        // Where every row says its type, one statement asks for all three columns.
        var allSayTheirType = ReferenceEquals(rows, sayingTheirType);
        if (!allSayTheirType)
            await AddSeveritiesAsync(rows.Where(recent));
        await AddAsync(sayingTheirType.Where(recent));

        // Read after those rows, so each of their values is among them.
        var allSeverities = await db.AuditLogValuesAsync(x => x.Severity, cancellationToken);
        var allTypes = await db.AuditLogValuesAsync(x => x.RecordType, cancellationToken);
        var allActions = await db.AuditLogValuesAsync(x => x.ActionType, cancellationToken);
        var otherSeverities = allSeverities.Where(v => !severities.Contains(v)).ToList();
        var otherTypes = allTypes.Where(v => !types.Contains(v)).ToList();
        var otherActions = allActions.Where(v => !actions.Contains(v)).ToList();
        if (!allSayTheirType && otherSeverities.Count > 0)
        {
            await AddSeveritiesAsync(rows.Where(x => otherSeverities.Contains(x.Severity)));
            otherSeverities = [];
        }
        if (otherSeverities.Count + otherTypes.Count + otherActions.Count > 0)
            await AddAsync(sayingTheirType.Where(x => otherSeverities.Contains(x.Severity) || otherTypes.Contains(x.RecordType) || otherActions.Contains(x.ActionType)));

        return new AuditLogFilterLists(
            allSeverities.Where(severities.Contains).ToList(), allTypes.Where(types.Contains).ToList(), allActions.Where(actions.Contains).ToList());

        // The rows at some days before the newest, as the times of the first and the last of them.
        async Task<(DateTime From, DateTime To)> UpToAsync(int daysBack)
        {
            var last = newest.Value.AddDays(-daysBack);
            var first = await log.Where(x => x.OccurredOnUtc <= last).OrderByDescending(x => x.OccurredOnUtc).Select(x => (DateTime?)x.OccurredOnUtc)
                .Skip(sample).FirstOrDefaultAsync(cancellationToken);
            return (first ?? DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc), last); // all of them, when there are no more
        }

        async Task AddSeveritiesAsync(IQueryable<AuditLogReadModel> some) =>
            severities.UnionWith(await some.Select(x => x.Severity).Distinct().ToListAsync(cancellationToken));

        async Task AddAsync(IQueryable<AuditLogReadModel> some)
        {
            // A read of the location review queue has a type only where it listed a place, which the log tells nobody (AuditLogLocationReviews), so it offers none.
            foreach (var row in await some
                .Select(x => new
                {
                    x.Severity,
                    RecordType = x.EventType == AuditLogLocationReviews.Request && x.Outcome == AuditOutcomes.Succeeded ? string.Empty : x.RecordType,
                    x.ActionType,
                })
                .Distinct().ToListAsync(cancellationToken))
            {
                severities.Add(row.Severity);
                types.Add(row.RecordType);
                actions.Add(row.ActionType);
            }
        }
    }
}
