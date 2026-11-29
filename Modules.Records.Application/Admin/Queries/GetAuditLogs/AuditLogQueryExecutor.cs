using Modules.Records.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.ReadModels;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

internal static class AuditLogQueryExecutor
{
    public static async Task<AuditLogQueryResult> ExecuteAsync(
        IApplicationDbContext db,
        IQueryable<AuditLogReadModel> query,
        AuditLogSearchRequest request,
        IUserLookupService userLookupService,
        CancellationToken cancellationToken,
        RecordAccess? linkAccess = null)
    {
        var pageNumber = Math.Max(1, request.PageNumber);
        var pageSize = Math.Clamp(request.PageSize, 10, 200);

        // Who read the audit log, and what for, is shown only to those who may oversee its readers (D20, CJIS AU-9(4)):
        // holders of audit.manage, which PR 5 of the 1.4 spec adds. Until then no search shows those rows; they are kept.
        query = query.Where(x => x.Category != AuditCategories.AuditRead);

        // The category first, so the filter lists offer only what the chosen view can show (roadmap 1.4).
        query = ApplyCategory(query, request.Category);

        var availableSeverities = await query
            .Select(x => x.Severity)
            .Distinct()
            .OrderBy(x => x)
            .ToListAsync(cancellationToken);

        var availableRecordTypes = await query
            .Select(x => x.RecordType)
            .Distinct()
            .OrderBy(x => x)
            .ToListAsync(cancellationToken);

        var availableActionTypes = await query
            .Select(x => x.ActionType)
            .Distinct()
            .OrderBy(x => x)
            .ToListAsync(cancellationToken);

        query = await ApplyFiltersAsync(db, query, request, linkAccess, cancellationToken);
        query = ApplySorting(query, request);

        var totalCount = await query.CountAsync(cancellationToken);

        var rows = await query
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var actorNames = await userLookupService.GetDisplayNamesAsync(
            rows.Where(x => x.UserId.HasValue).Select(x => x.UserId!.Value),
            cancellationToken);
        // A record is linked only from a change row or an access row that succeeded: a refused or "not found" read may
        // name another agency's record, whose number the reader must not learn from the link (roadmap 1.4).
        static bool Linkable(AuditLogReadModel row) =>
            row.Category == AuditCategories.Change || row.Outcome == AuditOutcomes.Succeeded;
        var recordLinks = await LoadRecordLinksAsync(db, rows.Where(Linkable).ToList(), linkAccess, cancellationToken);

        // An access row is linked only to a record in the actor's own jurisdiction and, for an agency's record, agency:
        // a read that succeeded is not proof the reader may see the record (a query with a looser filter), and the
        // link would show its number. Change rows are linked as they always were.
        bool LinkFor(AuditLogReadModel row, out (long RecordNumber, string NavigationUrl, Guid JurisdictionId, Guid? AgencyId) link) =>
            recordLinks.TryGetValue(row.AggregateId, out link)
            && Linkable(row)
            && (row.Category == AuditCategories.Change
                || (link.JurisdictionId == row.JurisdictionId && (link.AgencyId is null || link.AgencyId == row.AgencyId)));

        var items = rows
            .Select(x => new AuditLogEntryDto(
                x.Id,
                x.OccurredOnUtc,
                x.Severity,
                x.RecordType,
                // An access row may name its record by number only (roadmap 1.4, D17).
                // Per row: a refused row is not linked even when another row on the page names the same record.
                LinkFor(x, out var link) ? link.RecordNumber : x.RecordNumber,
                LinkFor(x, out link) ? link.NavigationUrl : null,
                x.ActionType,
                AuditEventTypeFormatter.Format(x.EventType, x.RecordType),
                x.JurisdictionId,
                x.AggregateId,
                x.AggregateVersion,
                x.UserId,
                ResolveActorDisplayName(x.UserId, x.UserDisplayName, actorNames),
                x.Message,
                x.Payload))
            .ToList();

        return new AuditLogQueryResult(
            items,
            totalCount,
            pageNumber,
            pageSize,
            availableSeverities,
            availableRecordTypes,
            availableActionTypes);
    }

    /// <summary>
    /// Roadmap 1.4: changes to records, the access rows beside them, or both. A refused or failed command's access row is
    /// Category "Command", so it is listed with the refusals, not with the changes that happened.
    /// </summary>
    private static IQueryable<AuditLogReadModel> ApplyCategory(IQueryable<AuditLogReadModel> query, string? category)
    {
        if (category == AuditLogCategoryFilters.Changes)
            return query.Where(x => x.Category == AuditLogCategoryFilters.Changes);
        if (category == AuditLogCategoryFilters.Access)
            return query.Where(x => x.Category != AuditLogCategoryFilters.Changes);
        if (!string.IsNullOrWhiteSpace(category))
            return query.Where(x => x.Category == category);
        return query;
    }

    private static async Task<IQueryable<AuditLogReadModel>> ApplyFiltersAsync(
        IApplicationDbContext db,
        IQueryable<AuditLogReadModel> query,
        AuditLogSearchRequest request,
        RecordAccess? access,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(request.Severity))
        {
            query = query.Where(x => x.Severity == request.Severity);
        }

        if (!string.IsNullOrWhiteSpace(request.RecordType))
        {
            query = query.Where(x => x.RecordType == request.RecordType);
        }

        if (request.RecordNumber.HasValue)
        {
            var aggregateIds = await FindAggregateIdsByRecordNumberAsync(db, request.RecordNumber.Value, access, cancellationToken);

            // A change row names its record by id; an access row may name it by number instead (roadmap 1.4, D17).
            var recordNumber = request.RecordNumber.Value;
            query = aggregateIds.Count == 0
                ? query.Where(x => x.RecordNumber == recordNumber)
                : query.Where(x => aggregateIds.Contains(x.AggregateId) || x.RecordNumber == recordNumber);
        }

        if (!string.IsNullOrWhiteSpace(request.ActionType))
        {
            query = query.Where(x => x.ActionType == request.ActionType);
        }

        if (request.UserId.HasValue)
        {
            query = query.Where(x => x.UserId == request.UserId);
        }

        if (request.FromUtc.HasValue)
        {
            query = query.Where(x => x.OccurredOnUtc >= request.FromUtc.Value);
        }

        if (request.ToUtc.HasValue)
        {
            query = query.Where(x => x.OccurredOnUtc <= request.ToUtc.Value);
        }

        if (string.IsNullOrWhiteSpace(request.SearchText))
            return query;

        var searchText = request.SearchText.Trim();

        return query.Where(x =>
            x.Message.Contains(searchText) ||
            x.EventType.Contains(searchText) ||
            x.RecordType.Contains(searchText) ||
            x.ActionType.Contains(searchText) ||
            x.Payload.Contains(searchText));
    }

    private static async Task<HashSet<Guid>> FindAggregateIdsByRecordNumberAsync(
        IApplicationDbContext db,
        long recordNumber,
        RecordAccess? access,
        CancellationToken cancellationToken)
    {
        var ids = new HashSet<Guid>();

        await AddAggregateIdsAsync(
            db.IncidentReadModels.Where(x => x.RecordNumber == recordNumber).Select(x => x.Id),
            ids,
            cancellationToken);

        await AddAggregateIdsAsync(
            db.ArrestReadModels.Where(x => x.RecordNumber == recordNumber).Select(x => x.Id),
            ids,
            cancellationToken);

        await AddAggregateIdsAsync(
            db.CitationReadModels.Where(x => x.RecordNumber == recordNumber).Select(x => x.Id),
            ids,
            cancellationToken);

        await AddAggregateIdsAsync(
            db.NameReadModels.Where(x => x.RecordNumber == recordNumber).Select(x => x.Id),
            ids,
            cancellationToken);

        await AddAggregateIdsAsync(
            db.LocationReadModels.Where(x => x.RecordNumber == recordNumber).Select(x => x.Id),
            ids,
            cancellationToken);

        // Property items (roadmap 1.10). No record link yet: the item's screen comes with the React
        // front end. The read model's filters keep another agency's hidden items out.
        await AddAggregateIdsAsync(
            db.PropertyItemReadModels.Where(x => x.RecordNumber == recordNumber).Select(x => x.Id),
            ids,
            cancellationToken);

        // Vehicles (roadmap 1.9), from the aggregate so a deleted vehicle's history (its delete included) is still
        // found; a deleted vehicle has no read-model row. Only the soft-delete filter is lifted: the agency filter
        // still keeps another agency's unidentified vehicles out.
        await AddAggregateIdsAsync(
            db.Vehicles.IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(x => x.RecordNumber == recordNumber).Select(x => x.Id),
            ids,
            cancellationToken);

        // Protection orders (roadmap 1.18): an agency record, so the agency filter keeps another agency's out, and the
        // soft-delete filter a deleted one: a deleted order is for holders of protection-order.delete only (1.3, D30),
        // whom this search cannot yet tell apart. Its rows are still found by type, user and date.
        await AddAggregateIdsAsync(
            db.ProtectionOrders
                .Where(x => x.RecordNumber == recordNumber).Select(x => x.Id),
            ids,
            cancellationToken);

        // Warrants (roadmap 1.16): an agency record, so the agency filter keeps another agency's out, and, as for orders,
        // the soft-delete filter a deleted one (its rows are still found by type, user and date). Found by its number only
        // for a reader of warrants, and a sealed one only for a reader who may see sealed warrants (D21). A platform reader
        // (no access given) reads every jurisdiction and so has no tenant for the tenant filters: they are lifted for it.
        if (access is null || access.CanReadWarrants)
        {
            var sealedToo = access is null || access.CanReadSealedWarrants;
            var warrants = access is null
                ? db.Warrants.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
                : db.Warrants;
            await AddAggregateIdsAsync(
                warrants.Where(x => x.RecordNumber == recordNumber && (sealedToo || !x.IsSealed)).Select(x => x.Id),
                ids,
                cancellationToken);
        }

        return ids;
    }

    private static async Task AddAggregateIdsAsync(
        IQueryable<Guid> query,
        ISet<Guid> ids,
        CancellationToken cancellationToken)
    {
        foreach (var id in await query.ToListAsync(cancellationToken))
        {
            ids.Add(id);
        }
    }

    private static IQueryable<AuditLogReadModel> ApplySorting(
        IQueryable<AuditLogReadModel> query,
        AuditLogSearchRequest request)
    {
        return (request.SortField, request.SortDescending) switch
        {
            (AuditLogSortFields.Severity, false) => query.OrderBy(x => x.Severity).ThenByDescending(x => x.OccurredOnUtc),
            (AuditLogSortFields.Severity, true) => query.OrderByDescending(x => x.Severity).ThenByDescending(x => x.OccurredOnUtc),
            (AuditLogSortFields.RecordType, false) => query.OrderBy(x => x.RecordType).ThenByDescending(x => x.OccurredOnUtc),
            (AuditLogSortFields.RecordType, true) => query.OrderByDescending(x => x.RecordType).ThenByDescending(x => x.OccurredOnUtc),
            (AuditLogSortFields.ActionType, false) => query.OrderBy(x => x.ActionType).ThenByDescending(x => x.OccurredOnUtc),
            (AuditLogSortFields.ActionType, true) => query.OrderByDescending(x => x.ActionType).ThenByDescending(x => x.OccurredOnUtc),
            (AuditLogSortFields.EventType, false) => query.OrderBy(x => x.EventType).ThenByDescending(x => x.OccurredOnUtc),
            (AuditLogSortFields.EventType, true) => query.OrderByDescending(x => x.EventType).ThenByDescending(x => x.OccurredOnUtc),
            (AuditLogSortFields.OccurredOnUtc, false) => query.OrderBy(x => x.OccurredOnUtc),
            _ => query.OrderByDescending(x => x.OccurredOnUtc)
        };
    }

    private static string ResolveActorDisplayName(
        Guid? userId,
        string? storedDisplayName,
        IReadOnlyDictionary<Guid, string> actorNames)
    {
        if (!userId.HasValue || userId.Value == Guid.Empty)
            return "System";

        // Current name first; the name stored when the row was written keeps the log readable
        // after the account is deleted (issue #119).
        if (actorNames.TryGetValue(userId.Value, out var displayName))
            return displayName;

        return string.IsNullOrWhiteSpace(storedDisplayName)
            ? userId.Value.ToString()
            : storedDisplayName;
    }

    private static async Task<Dictionary<Guid, (long RecordNumber, string NavigationUrl, Guid JurisdictionId, Guid? AgencyId)>> LoadRecordLinksAsync(
        IApplicationDbContext db,
        IReadOnlyList<AuditLogReadModel> rows,
        RecordAccess? access,
        CancellationToken cancellationToken)
    {
        var links = new Dictionary<Guid, (long RecordNumber, string NavigationUrl, Guid JurisdictionId, Guid? AgencyId)>();

        // A reader is linked only to records they may read (roadmap 1.3: its module on, its read permission held);
        // Super's search passes no access and links every record.
        IQueryable<T> Visible<T>(IQueryable<T> query, Func<IQueryable<T>, RecordAccess, IQueryable<T>> filter) =>
            access is null ? query : filter(query, access);

        // Orders and warrants are read from their aggregate tables, whose tenant filters need the caller's jurisdiction.
        // The Super log (no access) reads every jurisdiction and has none, so it lifts those two filters, as it reads
        // the read models unfiltered; deleted records stay out.
        IQueryable<T> VisibleAggregate<T>(IQueryable<T> query, Func<IQueryable<T>, RecordAccess, IQueryable<T>> filter) where T : class =>
            access is null
                ? query.IgnoreQueryFilters([QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
                : filter(query, access);

        await AddLinksAsync(
            rows, "Incident",
            ids => Visible(db.IncidentReadModels, static (q, a) => q.WhereVisibleTo(a))
                .Where(x => ids.Contains(x.Id))
                .Select(x => new RecordLinkProjection(x.Id, x.RecordNumber, x.JurisdictionId, (Guid?)x.AgencyId)),
            "/incidents/",
            links,
            cancellationToken);

        await AddLinksAsync(
            rows, "Arrest",
            ids => Visible(db.ArrestReadModels, static (q, a) => q.WhereVisibleTo(a))
                .Where(x => ids.Contains(x.Id))
                .Select(x => new RecordLinkProjection(x.Id, x.RecordNumber, x.JurisdictionId, (Guid?)x.AgencyId)),
            "/arrests/",
            links,
            cancellationToken);

        await AddLinksAsync(
            rows, "Citation",
            ids => Visible(db.CitationReadModels, static (q, a) => q.WhereVisibleTo(a))
                .Where(x => ids.Contains(x.Id))
                .Select(x => new RecordLinkProjection(x.Id, x.RecordNumber, x.JurisdictionId, (Guid?)x.AgencyId)),
            "/citations/",
            links,
            cancellationToken);

        await AddLinksAsync(
            rows, "Name",
            ids => Visible(db.NameReadModels, static (q, a) => q.WhereVisibleTo(a))
                .Where(x => ids.Contains(x.Id))
                .Select(x => new RecordLinkProjection(x.Id, x.RecordNumber, x.JurisdictionId, null)),
            "/names/",
            links,
            cancellationToken);

        await AddLinksAsync(
            rows, "Location",
            ids => Visible(db.LocationReadModels, static (q, a) => q.WhereVisibleTo(a))
                .Where(x => ids.Contains(x.Id))
                .Select(x => new RecordLinkProjection(x.Id, x.RecordNumber, x.JurisdictionId, null)),
            "/locations/",
            links,
            cancellationToken);

        // Roadmap 1.18: orders have no read model and no Blazor page; the link goes to the React app.
        await AddLinksAsync(
            rows, "ProtectionOrder",
            ids => VisibleAggregate(db.ProtectionOrders, static (q, a) => q.WhereVisibleTo(a))
                .Where(x => ids.Contains(x.Id))
                .Select(x => new RecordLinkProjection(x.Id, x.RecordNumber, x.JurisdictionId, (Guid?)x.AgencyId)),
            "/app/protection-orders/by-number/",
            links,
            cancellationToken);

        // Roadmap 1.16: warrants have no read model and no Blazor page; the link goes to the React app, and a sealed
        // warrant is linked only for a reader who may see it (D21).
        await AddLinksAsync(
            rows, "Warrant",
            ids => VisibleAggregate(db.Warrants, static (q, a) => q.WhereVisibleTo(a))
                .Where(x => ids.Contains(x.Id))
                .Select(x => new RecordLinkProjection(x.Id, x.RecordNumber, x.JurisdictionId, (Guid?)x.AgencyId)),
            "/app/warrants/",
            links,
            cancellationToken);

        return links;
    }

    private static async Task AddLinksAsync(
        IReadOnlyList<AuditLogReadModel> rows,
        string recordType,
        Func<List<Guid>, IQueryable<RecordLinkProjection>> queryFactory,
        string routePrefix,
        IDictionary<Guid, (long RecordNumber, string NavigationUrl, Guid JurisdictionId, Guid? AgencyId)> links,
        CancellationToken cancellationToken)
    {
        var ids = rows
            .Where(x => x.RecordType == recordType)
            .Select(x => x.AggregateId)
            .Distinct()
            .ToList();

        if (ids.Count == 0)
            return;

        var matches = await queryFactory(ids).ToListAsync(cancellationToken);
        foreach (var match in matches)
        {
            links[match.Id] = (match.RecordNumber, $"{routePrefix}{match.RecordNumber}", match.JurisdictionId, match.AgencyId);
        }
    }

    private sealed record RecordLinkProjection(Guid Id, long RecordNumber, Guid JurisdictionId, Guid? AgencyId);
}
