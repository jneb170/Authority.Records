using System.Linq.Expressions;
using System.Text.Json;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Names;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

internal static class AuditLogQueryExecutor
{
    public static async Task<AuditLogQueryResult> ExecuteAsync(
        IApplicationDbContext db,
        IQueryable<AuditLogReadModel> query,
        AuditLogSearchRequest request,
        IUserLookupService userLookupService,
        bool managesAudit,
        CancellationToken cancellationToken,
        RecordAccess? linkAccess = null,
        ICurrentUserContext? currentUser = null,
        IReadOnlyList<string>? identifierTokens = null,
        IInterfaceConnectorRegistry? connectors = null)
    {
        var pageSize = Math.Clamp(request.PageSize, 1, ListPaging.MaxPageSize);

        if (!managesAudit)
            query = WithoutAuditManagement(db, query);
        // Who looked whom up in the state system, which the lookup log tells only to who holds its permission.
        if (!AuditLogLookups.MayBeToldWhoAsked(currentUser))
            query = AuditLogLookups.WithoutThem(query);

        // Victim pseudonyms (roadmap 1.27 PR 3): rows tied to an incident with one in force, for a reader who may not see the
        // victim's name there, are withheld from the page and the text search, and so are the rows about name records, every
        // name's alike, from a reader who may not see every protected victim's name.
        var reader = linkAccess ?? db.Access;
        var pseudonyms = await AuditLogPseudonyms.ForAsync(
            db, reader, currentUser, request.Scope == AuditLogScopes.Jurisdiction ? request.JurisdictionId : null,
            ownAgency: linkAccess is not null, cancellationToken);
        // Not only withheld: that a row is there at all would say it of the name.
        if (pseudonyms.WithholdsNameRows)
            query = AuditLogNameRows.WithoutThoseOnlyAProtectedNameGets(db, query);
        // Read first rather than joined in: there are few, and lifting a filter to find them would lift it for the whole query.
        var seals = reader.SeesEverySeal ? [] : await db.RestrictedRecords.SealsClosedTo(reader).ToListAsync(cancellationToken);
        query = WithoutTheReadersOpensOf(seals, query, reader.UserId);
        var closed = await SealedNamesAsync(db, query, seals, reader, cancellationToken);
        query = await WithoutTheReadersChangesOfAsync(db, query, closed, pseudonyms, cancellationToken);
        // Who marked a record Sensitive or Internal and who else may open it, which the record's own screen keeps from who took part in it.
        query = await AuditLogRestrictionRows.WithoutThoseOfTheirRecordsAsync(db, query, reader, cancellationToken);
        // What a jail says of our arrests, which the interface's own pages keep from who is not told of court orders.
        query = await AuditLogInterfaceCalls.WithoutThoseAboutOurRecordsAsync(db, query, reader, connectors, cancellationToken);
        // How many reports the agency sends the state, which a submission's own page tells only to who works on them.
        var toldHowMany = AuditLogStateReports.MayBeToldHowMany(currentUser);
        if (!toldHowMany)
            query = AuditLogStateReports.WithoutThoseToCount(query);

        // Every row this reader may see, before any filter: where a change row's request is looked up (AccessOutcome), so
        // what is shown beside a row never comes from a row the reader could not list (D20).
        var visible = query;

        // The category first, so the filter lists offer only what the chosen view can show (roadmap 1.4).
        query = ApplyCategory(query, request.Category);

        // A row shown as about "a sealed record" (3.3 D25) does not put its record's type, or the act on it, among those to filter by.
        var lists = await AuditLogFilterLists.OfAsync(db, query, WithoutSealed(db, query, closed, pseudonyms, withPayload: false), cancellationToken);

        // What the page withholds is found by no search of the text.
        if (!toldHowMany && (identifierTokens is not null || !string.IsNullOrWhiteSpace(request.SearchText)))
            query = AuditLogStateReports.WithoutThoseWithheld(query, ofThePayload: identifierTokens is not null);

        query = await ApplyFiltersAsync(db, query, request, linkAccess, reader, pseudonyms, closed, toldHowMany, identifierTokens, currentUser, cancellationToken);
        // A page past the last reads the last (ListPaging), in an order that ends with the row's id, so paging neither
        // repeats nor skips a row.
        var (rows, totalCount, pageNumber) = await ApplySorting(query, request)
            .ReadPageAsync(Math.Max(1, request.PageNumber), pageSize, cancellationToken);

        var actorNames = await userLookupService.GetDisplayNamesAsync(
            rows.Where(x => x.UserId.HasValue).Select(x => x.UserId!.Value),
            cancellationToken);
        var shownAs = await ShownAsync(db, rows, linkAccess, reader, pseudonyms, cancellationToken);
        var accessOutcomes = await AccessOutcomesAsync(visible, rows, cancellationToken);
        var texts = await TextsAsync(db, rows.Where(x => !shownAs[x.Id].TextWithheld), linkAccess, currentUser, pseudonyms, cancellationToken);

        var items = rows
            .Select(x =>
            {
                var (linked, link, withheld, restricted, pseudonym, aboutName, isSealed, foundWithheld, whoMayOpen) = shownAs[x.Id];
                if (isSealed)
                    return AsSealed(x, ResolveActorDisplayName(x.UserId, x.UserDisplayName, actorNames));
                // Filed under one of the reports to the state: every such row reads alike. The record's number beside the request would say that it is
                // in the month's file, and what is marked on it (deleted, restricted, a victim's pseudonym) would narrow which it is.
                var underAReport = !toldHowMany && AuditLogStateReports.FiledUnderAReport(x);
                // Filed under the first location of a review queue, which can be there because of a report the reader may not open.
                var notWhichPlaces = AuditLogLocationReviews.ListsPlaces(x);
                if (underAReport || notWhichPlaces)
                    linked = withheld = restricted = pseudonym = foundWithheld = whoMayOpen = false;
                // Filed under the first name it found, which is never a protected victim where they were left out.
                var filedUnderAFind = aboutName && AuditLogNameRows.FiledUnderWhatTheyFound.Contains(x.EventType);
                var notHowMany = toldHowMany ? null : AuditLogStateReports.InPlaceOfTheText(x);
                var notWhy = !toldHowMany && AuditLogStateReports.SaysWhyRefused(x);
                var underNone = filedUnderAFind || underAReport || notWhichPlaces;
                var text = texts.GetValueOrDefault(x.Id, new(x.Message, x.Payload));
                return new AuditLogEntryDto(
                    x.Id,
                    x.OccurredOnUtc,
                    x.Severity,
                    notWhichPlaces ? AuditLogLocationReviews.ShownRecordType : x.RecordType,
                    withheld || underNone ? null : linked ? link!.RecordNumber : x.RecordNumber,
                    withheld || underNone || restricted || !linked ? null : link!.NavigationUrl,
                    x.ActionType,
                    AuditEventTypeFormatter.Format(x.EventType, notWhichPlaces ? AuditLogLocationReviews.ShownRecordType : x.RecordType),
                    x.JurisdictionId,
                    underNone ? Guid.Empty : x.AggregateId,
                    notHowMany is null ? x.AggregateVersion : 0,
                    x.UserId,
                    ResolveActorDisplayName(x.UserId, x.UserDisplayName, actorNames),
                    withheld ? WithheldMessage : aboutName ? AuditLogNameRows.WithheldMessage : restricted ? RestrictedMessage
                        : pseudonym ? AuditLogPseudonyms.WithheldMessage : foundWithheld ? x.Category == AuditCategories.Search ? FoundWithheldMessage : ShowedWithheldMessage
                        : whoMayOpen ? AuditLogRestrictionRows.WithheldMessage : notWhichPlaces ? AuditLogLocationReviews.WithheldMessage : notHowMany ?? text.Message,
                    shownAs[x.Id].TextWithheld || notHowMany is not null || notWhy || HoldsDigests(x) ? string.Empty : text.Payload,
                    withheld || (linked && link!.Deleted),
                    restricted || foundWithheld || whoMayOpen,
                    pseudonym,
                    x.Category,
                    x.Outcome,
                    x.Source,
                    x.ClientAddress,
                    x.SessionId,
                    aboutName ? null : x.CorrelationId,
                    x.Category == AuditCategories.Change && x.CorrelationId is { } correlation
                        ? accessOutcomes.GetValueOrDefault(correlation)
                        : null,
                    aboutName);
            })
            .ToList();

        return new AuditLogQueryResult(
            items,
            totalCount,
            pageNumber,
            pageSize,
            lists.Severities,
            // Not the blank of the rows about no record (a list that found nothing, say), which filters nothing.
            lists.RecordTypes.Where(type => type.Length > 0).ToList(),
            lists.ActionTypes);
    }

    /// <summary>
    /// How the page shows a row (roadmap 1.4): its record's number and link, and whether its text (message and payload) is
    /// withheld and why. Withheld text is never matched by a search either (<see cref="MatchingTextAsync"/>).
    /// </summary>
    /// <param name="Linked">The row links to its record.</param>
    /// <param name="Link">Its record's number and link, when linked.</param>
    /// <param name="Deleted">Its record was deleted and the reader may not see deleted records (D30).</param>
    /// <param name="Restricted">Its record is restricted and the reader does not qualify (PR 4c).</param>
    /// <param name="Pseudonym">It is tied to an incident whose victim's pseudonym the reader may not see past (1.27 PR 3).</param>
    /// <param name="AboutName">It is about a name record or a change to a location, and the reader may not see every protected victim's true name
    /// (<see cref="AuditLogNameRows"/>).</param>
    /// <param name="Sealed">It names a record a court sealed and the reader is no custodian of records (3.3 D25): nothing of the
    /// record is shown, not even its type or number (<see cref="AsSealed"/>). For a search, any record it found; for a list or an export, any
    /// that was sealed when it was read (<see cref="ListingSealedAsync"/>); for a read of this log, the one whose number it was filtered by
    /// (<see cref="FilteredByOneOf"/>). Never for what the reader asked for themselves (<see cref="AskedBy"/>).</param>
    /// <param name="FoundWithheld">It is a search that found, or says that it showed (<see cref="TellsOfFinds"/>), beside the record it is filed under, one a row
    /// about which would have its text withheld (<see cref="FindsAsync"/>).</param>
    /// <param name="WhoMayOpen">It says who may open a marked record that the reader opens only by what others gave them
    /// (<see cref="AuditLogRestrictionRows.OpenedByOthersAsync"/>).</param>
    private sealed record RowShown(
        bool Linked, RecordLink? Link, bool Deleted, bool Restricted, bool Pseudonym, bool AboutName, bool Sealed, bool FoundWithheld, bool WhoMayOpen)
    {
        public bool TextWithheld => Deleted || Restricted || Pseudonym || AboutName || Sealed || FoundWithheld || WhoMayOpen;
    }

    /// <summary>What stands in place of a sealed record's type, for a reader who may not open it.</summary>
    public const string SealedRecordType = "Sealed record";

    /// <summary>The text shown instead of a row's own when it names a sealed record the reader may not open (3.3 D25).</summary>
    public const string SealedMessage = "Somebody acted on a sealed record. Its details are shown only to the custodian of records.";

    /// <summary>
    /// The row as somebody who may not open the sealed record it names reads it (roadmap 1.20; 3.3 D25): who did what kind of thing
    /// (the category), when, from where and with what outcome, so that the custodian's work can be reviewed by someone else; never
    /// the record's type, id or number, the act by its name (which says the type), the text, or the request it was part of.
    /// </summary>
    private static AuditLogEntryDto AsSealed(AuditLogReadModel x, string actor) => new(
        x.Id, x.OccurredOnUtc, x.Severity, SealedRecordType, null, null, x.Category, SealedRecordType, x.JurisdictionId, Guid.Empty, 0,
        x.UserId, actor, SealedMessage, string.Empty, RecordRestricted: true, Category: x.Category, Outcome: x.Outcome, Source: x.Source,
        ClientAddress: x.ClientAddress, SessionId: x.SessionId);

    /// <summary>A record is linked only from a change row or an access row that succeeded: a refused or "not found" read may
    /// name another agency's record, whose number the reader must not learn from the link (roadmap 1.4).</summary>
    private static bool Linkable(AuditLogReadModel row) =>
        row.Category == AuditCategories.Change || row.Outcome == AuditOutcomes.Succeeded;

    /// <summary>How each of <paramref name="rows"/> is shown to <paramref name="reader"/> (<see cref="RowShown"/>), by row id.</summary>
    private static async Task<Dictionary<Guid, RowShown>> ShownAsync(
        IApplicationDbContext db, IReadOnlyList<AuditLogReadModel> rows, RecordAccess? linkAccess, RecordAccess reader,
        AuditLogPseudonyms pseudonyms, CancellationToken cancellationToken)
    {
        var recordLinks = await LoadRecordLinksAsync(db, rows, linkAccess, cancellationToken);

        // An access row is linked only to a record in the actor's own jurisdiction and, for an agency's record, agency:
        // a read that succeeded is not proof the reader may see the record (a query with a looser filter), and the
        // link would show its number. Change rows are linked as they always were.
        bool LinkFor(AuditLogReadModel row, out RecordLink? link) =>
            recordLinks.TryGetValue(row.AggregateId, out link)
            && Linkable(row)
            && (row.Category == AuditCategories.Change
                || (link!.JurisdictionId == row.JurisdictionId && (link.AgencyId is null || link.AgencyId == row.AgencyId)));

        // A row that does not link, of an attempt that was refused, reads as those that do once its record is deleted: they have the record's id too.
        bool OfADeletedOne(AuditLogReadModel row) =>
            recordLinks.TryGetValue(row.AggregateId, out var own) && own.Deleted && own.RecordNumber is null && own.AgencyId == (row.AgencyId ?? reader.AgencyId);

        // A row may name an incident or a field contact by number only (an access row, D17), so it never links; a deleted one's
        // number is withheld from it too (D30), as from the rows that link.
        var deletedNumbers = await DeletedNumbersAsync(db, rows, reader, cancellationToken);
        var named = await NamedRecordsAsync(db, rows, reader, pseudonyms, cancellationToken);
        var sealedRecords = await SealedAmongAsync(db, named, reader, cancellationToken);
        var sealedRows = named.Of.Where(row => row.Value.Overlaps(sealedRecords)).Select(row => row.Key).ToHashSet();
        // What the reader asked for themselves reads as if there were no such record: neither the seal nor anything else about it (another
        // mark, a victim's pseudonym on it, that it was deleted) says that there is one.
        var asIfNone = rows.Where(r => sealedRows.Contains(r.Id) && IsAskedBy(reader.UserId, r)).Select(r => r.Id).ToHashSet();
        sealedRows.ExceptWith(asIfNone);
        // A name that sealed records alone are of is among them, by its own rows too, which show its number: of those, every name's are not shown alike.
        bool OfASealedName(AuditLogReadModel row) => row.RecordType == AuditSubjects.Name
            && (row.AggregateId == Guid.Empty ? named.Of.TryGetValue(row.Id, out var byNumber) && byNumber.Overlaps(sealedRecords) : sealedRecords.Contains(row.AggregateId));
        var ofSealedNames = rows.Where(r => sealedRows.Contains(r.Id) && OfASealedName(r)).Select(r => r.Id).ToHashSet();
        named = named.Without(sealedRecords, asIfNone);
        var restrictedRows = await RestrictedRowsAsync(db, named, reader, cancellationToken);
        sealedRows.UnionWith(await ListingSealedAsync(db, rows, reader, cancellationToken));
        sealedRows.UnionWith(await SayingSealedNumberAsync(db, rows, reader, cancellationToken));
        var pseudonymRows = await pseudonyms.WithheldRowsAsync(db, rows, named, cancellationToken);
        // A row about a name is shown as every name's is, not as one that names a restricted report, or one whose victim has a
        // pseudonym (a detail taken from it, a photo), which would say it of this one. A name restricted itself (held for a
        // court order, only a juvenile subject) stays marked and unlinked, by its own record alone.
        var nameRows = pseudonyms.WithholdsNameRows ? await AuditLogNameRows.AmongAsync(db, rows, cancellationToken) : [];
        bool FiledUnderNone(AuditLogReadModel row) => asIfNone.Contains(row.Id) && sealedRecords.Contains(row.AggregateId);
        var onlyTheirOwn = rows.Where(r => nameRows.Contains(r.Id) && !FiledUnderNone(r)).ToDictionary(r => r.Id, r => new HashSet<Guid> { r.AggregateId });
        var restrictedNames = await RestrictedRowsAsync(db, AuditRowRecords.None with { Of = onlyTheirOwn }, reader, cancellationToken);
        var whoMayOpen = await AuditLogRestrictionRows.OpenedByOthersAsync(db, rows, reader, cancellationToken);
        var finds = await FindsAsync(db, rows, linkAccess, reader, pseudonyms, cancellationToken);

        var shown = new Dictionary<Guid, RowShown>(rows.Count);
        foreach (var x in rows)
        {
            // An access row may name its record by number only (roadmap 1.4, D17).
            // Per row: a refused row is not linked even when another row on the page names the same record.
            // A deleted record's number is withheld from a reader who may not see deleted records (D30), and so is the
            // row's text, which may name it (a record's free text goes with the record, D39): what was done, by whom
            // and when stay.
            var linked = LinkFor(x, out var link) && !FiledUnderNone(x);
            var withheld = linked
                ? link!.Deleted && link.RecordNumber is null
                : !asIfNone.Contains(x.Id)
                  && ((x.RecordNumber is { } number && deletedNumbers.Contains((x.RecordType, x.AgencyId ?? Guid.Empty, number))) || OfADeletedOne(x));
            var aboutName = nameRows.Contains(x.Id);
            // A restricted record the reader may not see (PR 4c): its number stays, its text, payload and link do not.
            var restricted = !withheld && (aboutName ? restrictedNames : restrictedRows).Contains(x.Id);
            // Tied to an incident with a victim pseudonym in force whose victim's name the reader may not see (roadmap
            // 1.27 PR 3): its number and link stay (the incident screens itself), its text and payload do not.
            var pseudonym = !withheld && !aboutName && !restricted && pseudonymRows.Contains(x.Id);
            // Sealed (3.3 D25): before every other reason, since each of the others says something of the record. A search is, whichever of
            // the records it found is sealed, though it is a row about names too: it shows no name's number, so this says nothing of one.
            var isSealed = (sealedRows.Contains(x.Id) && (!aboutName || AuditLogNameRows.FiledUnderWhatTheyFound.Contains(x.EventType) || ofSealedNames.Contains(x.Id)))
                || finds[x.Id].Any(f => f.Sealed);
            var foundWithheld = !withheld && !aboutName && !restricted && !pseudonym && finds[x.Id].Any(f => f.TextWithheld);
            shown[x.Id] = new RowShown(linked && !isSealed, link, withheld, restricted, pseudonym, aboutName, isSealed, foundWithheld,
                !withheld && !aboutName && !restricted && !pseudonym && !foundWithheld && whoMayOpen.Contains(x.Id));
        }
        return shown;
    }

    /// <summary>
    /// How a row about each record a search found, or a change showed (<see cref="TellsOfFinds"/>), beside the first, which is the row's own, would be shown to <paramref name="reader"/>
    /// (<see cref="ShownAsync"/>), by the search's row. What was typed and how many it found are about all of them, so each is put to every rule
    /// of the page. A list's row and an export's are decided by their own record, and by the seals there were when it was read
    /// (<see cref="ListingSealedAsync"/>): a page of a list says little of any one restricted record on it, and most rows of lists would lose
    /// their filters to an auditor who opens no restricted record. The reader's own search is theirs in this too (<see cref="AskedBy"/>).
    /// </summary>
    private static async Task<ILookup<Guid, RowShown>> FindsAsync(
        IApplicationDbContext db, IReadOnlyList<AuditLogReadModel> rows, RecordAccess? linkAccess, RecordAccess reader,
        AuditLogPseudonyms pseudonyms, CancellationToken cancellationToken)
    {
        var searches = rows.Where(DoesTellOfFinds).ToDictionary(r => r.Id);
        var ids = searches.Keys.ToList();
        var listed = db.AuditLogReadModels.AsNoTracking().Where(r => ids.Contains(r.Id)).SelectMany(r => r.Subjects)
            .Where(s => s.Ordinal > 0 && (s.RecordId != null || s.RecordNumber != null));
        var found = searches.Count == 0 ? []
            : await listed.Where(s => s.RecordType != AuditSubjects.Name && !NotDecidedByAFind.Contains(s.RecordType)).ToListAsync(cancellationToken);
        // A name picker's search lists every name it found, so only those with a mark of their own, or on closed records alone, are read.
        if (searches.Count > 0 && !reader.SeesEveryName)
        {
            var (onClosedRecords, marked) = (db.JuvenileOnlyNameRecords.Select(n => n.NameId), db.RestrictedRecords.Select(r => r.RecordId));
            found.AddRange(await listed
                .Where(s => s.RecordType == AuditSubjects.Name && s.RecordId != null
                            && (onClosedRecords.Contains(s.RecordId.Value) || marked.Contains(s.RecordId.Value)))
                .ToListAsync(cancellationToken));
        }
        if (found.Count == 0)
            return Enumerable.Empty<(Guid, RowShown)>().ToLookup(f => f.Item1, f => f.Item2);

        // One row for each record, whichever of the searches found it: a view of it, by the same agency.
        var views = found
            .Select(s => (Search: s.AuditEntryId, Of: new AuditSubject(s.RecordType, s.RecordId, s.RecordNumber)))
            .GroupBy(s => (s.Of, searches[s.Search].JurisdictionId, searches[s.Search].AgencyId,
                By: IsAskedBy(reader.UserId, searches[s.Search]) ? reader.UserId : (Guid?)null), s => s.Search)
            .Select(g => (Searches: g.ToList(), Row: AuditLogReadModel.CreateAccess(new AuditAccessEntry
            {
                Category = AuditCategories.Of(AuditKind.View), ActionType = nameof(AuditKind.View), EventType = string.Empty,
                Outcome = AuditOutcomes.Succeeded, Severity = AuditLogSeverities.Information, OccurredOnUtc = DateTime.UtcNow,
                JurisdictionId = g.Key.JurisdictionId, AgencyId = g.Key.AgencyId, UserId = g.Key.By, Source = AuditSources.System, Message = string.Empty,
                Subjects = [g.Key.Of],
            }, null)))
            .ToList();
        var shown = await ShownAsync(db, views.Select(v => v.Row).ToList(), linkAccess, reader, pseudonyms, cancellationToken);
        return views.SelectMany(v => v.Searches, (v, search) => (search, Shown: shown[v.Row.Id])).ToLookup(f => f.search, f => f.Shown);
    }

    /// <summary>
    /// The rows that tell of what was found, and not only of what was asked for: a search's, and that of a change which showed records, the possible duplicates it was
    /// refused for or the report it answered with. Its message has the number of the first of them, which can be another than the row's own (<see cref="AuditMessages.Shown"/>).
    /// </summary>
    private static readonly Expression<Func<AuditLogReadModel, bool>> TellsOfFinds =
        r => r.Category == AuditCategories.Search || (r.Category != AuditCategories.Change && r.Message.Contains(AuditMessages.Showed));

    /// <summary><see cref="TellsOfFinds"/>, of a row already read.</summary>
    private static bool DoesTellOfFinds(AuditLogReadModel row) =>
        row.Category == AuditCategories.Search || (row.Category != AuditCategories.Change && row.Message.Contains(AuditMessages.Showed, StringComparison.Ordinal));

    /// <summary>
    /// What a search's row lists that <see cref="FindsAsync"/> does not ask about. The shared index records, which a search finds many of and no
    /// rule withholds the reading of (the changes to a location are withheld: <see cref="AuditLogNameRows"/>). And a victim's pseudonym, which is on the row because the search showed the true name behind it
    /// (<see cref="IAuditScope.ProtectedShown"/>) and not because it was found: its report may be one that the searcher and the reader cannot
    /// open, and a mark for that would tell them that the person they looked up is on such a report.
    /// </summary>
    private static readonly string[] NotDecidedByAFind =
        [AuditSubjects.Location, AuditSubjects.Vehicle, AuditSubjects.PropertyItem, AuditSubjects.VictimPseudonym];

    /// <summary>
    /// The outcome of the access row each change row's request wrote (roadmap 1.4 PR 6b, from PR 4b part 1's access review),
    /// by correlation id, from the rows the reader may see only. A print or export writes its output "prepared" with its
    /// change row, and its access row, always written, says whether the copy was handed over: a refused, failed or cancelled
    /// request leaves it prepared. One access row is written for each outermost request (D4); were there several, the first
    /// that did not succeed is taken, so a copy is never shown as handed over when part of its request was not. An
    /// integrity row that names the request (an acknowledgement's) is not its access row.
    /// </summary>
    private static async Task<IReadOnlyDictionary<Guid, string>> AccessOutcomesAsync(
        IQueryable<AuditLogReadModel> visible, IReadOnlyList<AuditLogReadModel> rows, CancellationToken cancellationToken)
    {
        var correlations = rows
            .Where(r => r.Category == AuditCategories.Change && r.CorrelationId is not null)
            .Select(r => r.CorrelationId!.Value)
            .Distinct()
            .ToList();
        if (correlations.Count == 0)
            return new Dictionary<Guid, string>();

        var access = await visible
            .Where(x => x.CorrelationId != null && correlations.Contains(x.CorrelationId.Value)
                        && x.Category != AuditCategories.Change && x.Category != AuditCategories.Integrity)
            .Select(x => new { CorrelationId = x.CorrelationId!.Value, x.Outcome, x.OccurredOnUtc })
            .ToListAsync(cancellationToken);
        return access
            .GroupBy(x => x.CorrelationId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(x => x.Outcome == AuditOutcomes.Succeeded).ThenBy(x => x.OccurredOnUtc).First().Outcome);
    }

    /// <summary>
    /// The rows only those who manage the audit log see (roadmap 1.4, D20; CJIS AU-9(4)): who read the log and what for
    /// (<see cref="AuditCategories.AuditRead"/>, refused attempts and changes of the audit settings included), what the
    /// trail's own protection found (<see cref="AuditCategories.Integrity"/>), and the change rows of the audit settings
    /// themselves (<see cref="AuditSettings"/>), whose history would tell a reader that removing entries was suspended. A
    /// reader of the log whose use of the system is looked into does not learn from it who looks, or that anyone does.
    /// </summary>
    private static IQueryable<AuditLogReadModel> WithoutAuditManagement(IApplicationDbContext db, IQueryable<AuditLogReadModel> query)
    {
        var keys = AuditSettings.Keys.ToList();
        // Every jurisdiction's audit setting rows, reset ones included: the Super log reads across jurisdictions, and a row's
        // change history stays with it after a reset. Only their ids are read.
        var auditSettingRows = db.AgencyConfigurations
            .IgnoreQueryFilters([QueryFilterNames.Jurisdiction, QueryFilterNames.SoftDelete])
            .Where(c => keys.Contains(c.Key))
            .Select(c => c.Id);
        return query.Where(x => x.Category != AuditCategories.AuditRead
            && x.Category != AuditCategories.Integrity
            && !(x.Category == AuditCategories.Change && auditSettingRows.Contains(x.AggregateId)));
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
        RecordAccess reader,
        AuditLogPseudonyms pseudonyms,
        SealedNames? closed,
        bool toldHowMany,
        IReadOnlyList<string>? identifierTokens,
        ICurrentUserContext? currentUser,
        CancellationToken cancellationToken)
    {
        // A row the page shows as about "a sealed record" (3.3 D25) is found by nothing the page leaves out of it: not its record's
        // type or number, the act's name or the request it was part of. (Its text is MatchingTextAsync's.) Nor is it put in order by
        // one, since the rows beside it would say which it has.
        var narrow = request.RecordNumber.HasValue || request.CorrelationId.HasValue;
        if (narrow || !string.IsNullOrWhiteSpace(request.RecordType) || !string.IsNullOrWhiteSpace(request.ActionType)
            || request.SortField is AuditLogSortFields.RecordType or AuditLogSortFields.ActionType or AuditLogSortFields.EventType)
            query = WithoutSealed(db, query, closed, pseudonyms, withPayload: narrow);

        if (!string.IsNullOrWhiteSpace(request.Severity))
        {
            query = query.Where(x => x.Severity == request.Severity);
        }

        if (!string.IsNullOrWhiteSpace(request.RecordType) || request.SortField is AuditLogSortFields.RecordType)
            query = AuditLogLocationReviews.WithoutThoseThatListPlaces(query);
        if (!string.IsNullOrWhiteSpace(request.RecordType))
        {
            query = query.Where(x => x.RecordType == request.RecordType);
        }

        // Roadmap 1.4 PR 6b: how the attempt ended, where it came from, and the session, request and address it was made
        // in, each as the rows hold it.
        if (!string.IsNullOrWhiteSpace(request.Outcome))
            query = query.Where(x => x.Outcome == request.Outcome);

        if (!string.IsNullOrWhiteSpace(request.Source))
            query = query.Where(x => x.Source == request.Source);

        if (!string.IsNullOrWhiteSpace(request.SessionId))
            query = query.Where(x => x.SessionId == request.SessionId);

        if (request.CorrelationId.HasValue)
        {
            query = query.Where(x => x.CorrelationId == request.CorrelationId);
            // A name's row does not say which request it was written in: that would lead to the report the person was entered on.
            if (pseudonyms.WithholdsNameRows)
                query = AuditLogNameRows.LeftOutOf(db, query);
        }

        if (!string.IsNullOrWhiteSpace(request.ClientAddress))
            query = query.Where(x => x.ClientAddress == request.ClientAddress);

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

        // After the filters above, which leave fewer rows to put to the page's rules.
        if (request.RecordNumber.HasValue)
        {
            query = AuditLogLocationReviews.WithoutThoseThatListPlaces(query);
            // Nor does a number find a row that does not show it.
            if (!toldHowMany)
                query = AuditLogStateReports.WithoutThoseFiledUnderAReport(query);
            var recordNumber = request.RecordNumber.Value;
            var subjectType = string.IsNullOrWhiteSpace(request.SubjectRecordType) ? null : request.SubjectRecordType;
            var records = await FindAggregateIdsByRecordNumberAsync(db, recordNumber, subjectType, access, cancellationToken);
            // A sealed record's number is no record's to them. It finds the rows that hold it, typed or as they were answered, and none that names the record by its id alone.
            records.RemoveAll(r => closed?.Ids.Contains(r.Id) == true);
            var aggregateIds = records.Select(r => r.Id).Distinct().ToList();

            // A change row names its record by id; an access row may name it by number instead (roadmap 1.4, D17). A deleted
            // incident's or field contact's number finds none of its rows for a reader who may not see deleted ones (D30),
            // those that name it by number included.
            var withheldTypes = await DeletedTypesNumberedAsync(db, recordNumber, subjectType, cancellationToken);
            withheldTypes.RemoveAll(type => closed?.Numbers[type].Contains(recordNumber) == true);

            // The records a search returned, an export contained or a request named are listed beside the row (D12): a row
            // listing the record is about it too (roadmap 1.4 PR 6b), so "who searched for it and got it back" is this filter.
            // Only a record the reader may see in full is matched there: the number lookup's rules (a deleted incident, a
            // sealed warrant, another agency's record) and the page's (a restriction, a juvenile-only name, a victim's
            // pseudonym) decide it, so no row is ever found because it listed a record withheld from the reader. Nor is one that is withheld itself (below).
            var seen = await SeenInFullAsync(db, records, reader, pseudonyms, cancellationToken);
            // To a reader who may not see past every victim's pseudonym, a name's number finds the rows about that name and none
            // that lists it: a report's (its people) would tie the number to the report, and a search or list by a user from
            // whom a protected victim is left out lists every other name. Nor does any number find a search of names.
            if (pseudonyms.WithholdsNameRows)
            {
                seen.RemoveAll(r => r.Type == AuditSubjects.Name);
                var filedUnderAFind = AuditLogNameRows.FiledUnderWhatTheyFound;
                query = query.Where(x => !filedUnderAFind.Contains(x.EventType));
            }
            // In the super-user's log (no access given) a vehicle's number, a property item's or a protection order's finds no row that only lists it, whichever it is.
            if (access is null)
                seen.RemoveAll(r => AuditLogNameRows.FoundOnlyByTheirOwnRows.Contains(r.Type));
            // Nor, where names are withheld, does it find the row of any other kind of record that lists it.
            var ownRowsOnly = pseudonyms.WithholdsNameRows ? AuditLogNameRows.FoundOnlyByTheirOwnRows : [];
            var ofOthers = seen.Where(r => !ownRowsOnly.Contains(r.Type)).ToList();
            var ofTheirOwn = seen.Where(r => ownRowsOnly.Contains(r.Type)).ToList();
            var ofAnyRow = db.AuditLogReadModels.SelectMany(r => r.Subjects).Where(Listing(recordNumber, ofOthers)).Select(s => s.AuditEntryId);
            var ofOwnRow = db.AuditLogReadModels.Where(r => ownRowsOnly.Contains(r.RecordType))
                .SelectMany(r => r.Subjects).Where(Listing(recordNumber, ofTheirOwn)).Select(s => s.AuditEntryId);
            var listingRows = ofTheirOwn.Count == 0 ? ofAnyRow : ofOthers.Count == 0 ? ofOwnRow : ofAnyRow.Concat(ofOwnRow);
            // Nor does a report's number find the state's file it was in, to who is not told how many were: SeenInFullAsync asks
            // what is restricted, not what the reader's role may read, so somebody who may open no report could try every number.
            string[] notByWhatTheyList = toldHowMany ? [] : AuditLogStateReports.OfManyReports;
            Expression<Func<AuditLogReadModel, bool>> about = subjectType is null
                ? x => aggregateIds.Contains(x.AggregateId) || (x.RecordNumber == recordNumber && !withheldTypes.Contains(x.RecordType))
                : x => aggregateIds.Contains(x.AggregateId)
                       || (x.RecordType == subjectType && x.RecordNumber == recordNumber && !withheldTypes.Contains(x.RecordType));
            Expression<Func<AuditLogReadModel, bool>> listing = x => !notByWhatTheyList.Contains(x.EventType) && listingRows.Contains(x.Id);
            // Nor does it find a row that only lists it and whose text the page withholds: being found would say that the restricted report, or the hidden
            // name, that the row is about has to do with this record. A row about the record itself is found, withheld or not: it says whose it is.
            // Asked for every reader, those who hold everything among them: which rows are withheld is the page's to say alone.
            if (seen.Count > 0)
            {
                var inFull = await ShownInFullAsync(db, query.Where(Both(Not(about), listing)), access, reader, pseudonyms, cancellationToken);
                about = Either(about, x => inFull.Contains(x.Id));
            }
            query = query.Where(about);
        }

        // The identifier lookup (roadmap 1.4 PR 6b2): the rows holding the identifier's token under any readable key, in their
        // message (a reason typed into a change, scrubbed) or their payload (a search's criteria, an account's details).
        if (identifierTokens is not null)
        {
            const string values = AuditLogValues.Marker;
            var saying = AuditLogEventTexts.EventTypes;
            query = await WithoutThoseFoundByWhatIsLeftOutAsync(
                db, query, Both(HoldsAny(identifierTokens), x => x.Payload.Contains(values) || saying.Contains(x.EventType)),
                text => identifierTokens.Any(t => text.Said.Contains(t, StringComparison.Ordinal) || text.Payload.Contains(t, StringComparison.Ordinal)),
                access, currentUser, pseudonyms, cancellationToken);
            query = await MatchingTextAsync(db, query, HoldsAny(identifierTokens), access, reader, pseudonyms, cancellationToken);
        }

        // Nor does a search of the text find how many places such a row says it listed, or the number of the first.
        if (!string.IsNullOrWhiteSpace(request.SearchText))
            query = AuditLogLocationReviews.WithoutThoseThatListPlaces(query);

        // Free text matches the message only, in any letter case (roadmap 1.4 PR 6b2), within the range the validator bounds.
        if (!string.IsNullOrWhiteSpace(request.SearchText))
        {
            // Both sides lower-cased in the query, by the database's own rule (CLAUDE.md).
            var searchText = request.SearchText.Trim();
            Expression<Func<AuditLogReadModel, bool>> saysIt = x => x.Message.ToLower().Contains(searchText.ToLower());
            var saying = AuditLogEventTexts.EventTypesSayingThemInTheMessage;
            query = await WithoutThoseFoundByWhatIsLeftOutAsync(db, query, Both(saysIt, x => saying.Contains(x.EventType)),
                text => !text.IsCut || text.Said.Contains(searchText, StringComparison.OrdinalIgnoreCase),
                access, currentUser, pseudonyms, cancellationToken);
            query = await MatchingTextAsync(db, query, saysIt, access, reader, pseudonyms, cancellationToken);
        }

        return query;
    }

    /// <summary>
    /// The rows of <paramref name="query"/> whose text <paramref name="matches"/>, among those whose text the page shows the
    /// reader (<see cref="ShownAsync"/>): a row whose message and payload are withheld from them (its record deleted,
    /// restricted, tied to a victim's pseudonym they may not see past, or about a name) is never found by its text, so a match
    /// never tells them what a withheld row says (roadmap 1.3 PR 4c, D39; roadmap 1.27 PR 3; D30). For a reader from whom nothing can be
    /// withheld, the match is the query's own. Otherwise the newest <see cref="SearchCheckLimit"/> matching rows are put to
    /// the page's rules; older ones are not found, and the reader narrows the dates to reach them.
    /// </summary>
    private static async Task<IQueryable<AuditLogReadModel>> MatchingTextAsync(
        IApplicationDbContext db,
        IQueryable<AuditLogReadModel> query,
        Expression<Func<AuditLogReadModel, bool>> matches,
        RecordAccess? linkAccess,
        RecordAccess reader,
        AuditLogPseudonyms pseudonyms,
        CancellationToken cancellationToken)
    {
        if (!await MayWithholdTextAsync(db, reader, pseudonyms, cancellationToken))
            return query.Where(matches);

        // Rows about names are left out before the newest are taken, so that they do not use up the places of rows it may find.
        if (pseudonyms.WithholdsNameRows)
            query = AuditLogNameRows.LeftOutOf(db, query);
        var candidates = await query
            .Where(matches)
            .OrderByDescending(x => x.OccurredOnUtc)
            .ThenByDescending(x => x.Id)
            .Take(SearchCheckLimit)
            .ToListAsync(cancellationToken);
        var shown = await ShownAsync(db, candidates, linkAccess, reader, pseudonyms, cancellationToken);
        var allowed = candidates.Where(c => !shown[c.Id].TextWithheld).Select(c => c.Id).ToList();
        return query.Where(x => allowed.Contains(x.Id));
    }

    /// <summary>
    /// Whether the page may withhold the text of any row from <paramref name="reader"/>: where it withholds none, a search of the text need not stop at the
    /// newest. A new reason for <see cref="ShownAsync"/> to withhold a text is one here too. The page judges by the marks of every agency, and so does this.
    /// </summary>
    private static async Task<bool> MayWithholdTextAsync(
        IApplicationDbContext db, RecordAccess reader, AuditLogPseudonyms pseudonyms, CancellationToken cancellationToken)
    {
        if (!reader.CanSeeDeletedIncidents || pseudonyms.MayHide)
            return true;
        // A deleted field contact hides text only where there is one: a reader whose agency does not use the module, or whose
        // role holds no fieldcontact.delete, still searches every row until then. The same for a record held for a court order
        // (roadmap 1.20, D29) or sealed, by any agency (3.3 D18), which there hardly ever is.
        var agencyId = reader.AgencyId;
        var closedToThem = reader.HiddenWhateverTheirPart;
        var seals = db.RestrictedRecords.SealsClosedTo(reader);
        if (!reader.SeesEverySeal
            && (!reader.QualifiesForEveryCategory || await db.RestrictedRecords.AsNoTracking()
                .AnyAsync(r => seals.Contains(r.RecordId) || (r.Restrictions & closedToThem) != 0, cancellationToken)))
            return true;
        // A name can be hidden where no mark above closes a record: one on nothing but a report that the reader is the custodian of, sealed, and deleted or of a type they do not read.
        if (!reader.SeesEveryName && reader.RestrictedRecords is { } marks)
        {
            var closing = reader.NameClosingRestrictions;
            var onClosed = await db.JuvenileOnlyNameRecords.AsNoTracking()
                .Where(j => marks.Any(r => r.RecordId == j.RecordId && (r.Restrictions & closing) != 0))
                .Select(j => j.NameId).Distinct().ToListAsync(cancellationToken);
            if ((await AgencyScopeExtensions.HiddenNamesAsync(db.JuvenileOnlyNameRecords, reader, onClosed, cancellationToken)).Count > 0)
                return true;
        }
        return !reader.CanSeeDeletedFieldContacts && await db.FieldContactReadModels.AsNoTracking()
            .AnyAsync(c => c.IsDeleted && (agencyId == Guid.Empty || c.AgencyId == agencyId), cancellationToken);
    }

    /// <summary>
    /// The text of each of <paramref name="rows"/> as the reader is shown it, by row id: without the old and new values (<see cref="AuditLogValues"/>) and the
    /// words (<see cref="AuditLogEventTexts"/>) that the record's own screen keeps from them.
    /// </summary>
    /// <param name="rows">Rows whose own text the reader is shown: one that names a sealed or a restricted record in its values has none (<see cref="ShownAsync"/>).</param>
    private static async Task<Dictionary<Guid, AuditLogEventTexts.Text>> TextsAsync(
        IApplicationDbContext db, IEnumerable<AuditLogReadModel> rows, RecordAccess? linkAccess, ICurrentUserContext? currentUser,
        AuditLogPseudonyms pseudonyms, CancellationToken cancellationToken)
    {
        var read = rows.ToList();
        var payloads = await AuditLogValues.ShownAsync(db, read, linkAccess, currentUser, aNameIsProtected: pseudonyms.WithholdsNameRows, cancellationToken);
        var leftOut = await AuditLogEventTexts.ShownAsync(db, read, PayloadOf, linkAccess, currentUser, cancellationToken);
        return read.ToDictionary(x => x.Id, x => leftOut.TryGetValue(x.Id, out var text) ? text : new(x.Message, PayloadOf(x)));

        string PayloadOf(AuditLogReadModel row) => payloads.GetValueOrDefault(row.Id, row.Payload);
    }

    /// <summary>
    /// <paramref name="query"/> without the rows that a search of their text would find only by words, or by an old or new value, that the reader is not shown:
    /// being found would say what they are. Asked before the search itself (<see cref="MatchingTextAsync"/>), so that they use up none of the newest it looks
    /// at. All of them are asked about, however old: few rows hold one number, and few say why something was taken off a record.
    /// </summary>
    /// <param name="found">The rows the search finds that can have something left out (<see cref="TextsAsync"/>).</param>
    /// <param name="isFoundBy">Whether it finds one of them by its text as the reader is shown it.</param>
    private static async Task<IQueryable<AuditLogReadModel>> WithoutThoseFoundByWhatIsLeftOutAsync(
        IApplicationDbContext db, IQueryable<AuditLogReadModel> query, Expression<Func<AuditLogReadModel, bool>> found,
        Func<AuditLogEventTexts.Text, bool> isFoundBy, RecordAccess? linkAccess, ICurrentUserContext? currentUser,
        AuditLogPseudonyms pseudonyms, CancellationToken cancellationToken)
    {
        var leftOut = new List<Guid>();
        foreach (var ids in (await query.Where(found).Select(x => x.Id).ToListAsync(cancellationToken)).Chunk(ListingCheckSize))
        {
            var read = await db.AuditLogReadModels.AsNoTracking().Where(x => ids.Contains(x.Id)).ToListAsync(cancellationToken);
            var texts = await TextsAsync(db, read, linkAccess, currentUser, pseudonyms, cancellationToken);
            leftOut.AddRange(ids.Where(id => texts.TryGetValue(id, out var text) && !isFoundBy(text)));
        }
        return leftOut.Count == 0 ? query : query.Where(x => !leftOut.Contains(x.Id));
    }

    /// <summary>How many rows that list a record are put to the page's rules at a time (<see cref="ShownInFullAsync"/>).</summary>
    internal const int ListingCheckSize = 1000;

    /// <summary>
    /// The ids of those of <paramref name="rows"/> whose text the page shows the reader (<see cref="ShownAsync"/>). Every row is asked about, not the
    /// newest alone as in a search of the text (<see cref="MatchingTextAsync"/>): who looked a record up is asked with no dates given.
    /// </summary>
    private static async Task<List<Guid>> ShownInFullAsync(
        IApplicationDbContext db, IQueryable<AuditLogReadModel> rows, RecordAccess? linkAccess, RecordAccess reader, AuditLogPseudonyms pseudonyms,
        CancellationToken cancellationToken)
    {
        var inFull = new List<Guid>();
        foreach (var ids in (await rows.Select(x => x.Id).ToListAsync(cancellationToken)).Chunk(ListingCheckSize))
        {
            var read = await db.AuditLogReadModels.AsNoTracking().Where(x => ids.Contains(x.Id)).ToListAsync(cancellationToken);
            var shown = await ShownAsync(db, read, linkAccess, reader, pseudonyms, cancellationToken);
            inFull.AddRange(read.Where(x => !shown[x.Id].TextWithheld).Select(x => x.Id));
        }
        return inFull;
    }

    /// <summary>
    /// The row that backs a removed content (roadmap 1.20 PR 9) holds the digest of what it was, for the checks of the chains. It is shown to nobody:
    /// of an entry that said little more than a record's number, somebody could find the number by trying them all.
    /// </summary>
    private static bool HoldsDigests(AuditLogReadModel row) =>
        row.Category == AuditCategories.Integrity && row.ActionType == IntegrityActions.Redaction;

    /// <summary>A row whose message or payload holds any of <paramref name="tokens"/>, each matched whole as it is written.</summary>
    private static Expression<Func<AuditLogReadModel, bool>> HoldsAny(IReadOnlyList<string> tokens)
    {
        var row = Expression.Parameter(typeof(AuditLogReadModel), "x");
        Expression body = Expression.Constant(false);
        foreach (var token in tokens)
        {
            Expression<Func<AuditLogReadModel, bool>> holds = x => x.Message.Contains(token) || x.Payload.Contains(token);
            body = Expression.OrElse(body, new ParameterSwap(holds.Parameters[0], row).Visit(holds.Body));
        }
        return Expression.Lambda<Func<AuditLogReadModel, bool>>(body, row);
    }

    private sealed class ParameterSwap(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }

    /// <summary>
    /// A listed record (<see cref="AuditEntrySubjectReadModel"/>) that is one of <paramref name="seen"/> (roadmap 1.4 PR 6b):
    /// by its id, or, listed by number only, by the number when it names a record of that type the reader may see. A listed
    /// record of a type the number lookup does not resolve is never matched: whether the reader may see it cannot be decided.
    /// </summary>
    private static Expression<Func<AuditEntrySubjectReadModel, bool>> Listing(
        long recordNumber, IReadOnlyCollection<(string Type, Guid Id)> seen)
    {
        var ids = seen.Select(r => r.Id).ToList();
        var types = seen.Select(r => r.Type).Distinct().ToList();
        // The mark of a sealed record is no record of the list: a case's row would be found by its report's number.
        return s => (s.RecordId != null && ids.Contains(s.RecordId.Value) && s.RecordType != AuditSubjects.SealedRecord)
                    || (s.RecordId == null && s.RecordNumber == recordNumber && types.Contains(s.RecordType));
    }

    /// <summary>
    /// Of the records a number names, those whose rows the reader would read in full (roadmap 1.4 PR 6b): each is put to the
    /// rules the page applies to a row about it (<see cref="NamedRecordsAsync"/>, <see cref="RestrictedRowsAsync"/> and
    /// <see cref="AuditLogPseudonyms"/>), so a restricted record, a name that is only a juvenile subject, or an incident whose
    /// victim's pseudonym the reader may not see is left out. Only these are matched among the records a row lists: a row
    /// found through a listed record would say, whatever else found it later, that its search returned that record.
    /// </summary>
    private static async Task<List<(string Type, Guid Id)>> SeenInFullAsync(
        IApplicationDbContext db, IReadOnlyList<(string Type, Guid Id)> records, RecordAccess reader, AuditLogPseudonyms pseudonyms,
        CancellationToken cancellationToken)
    {
        if (records.Count == 0)
            return [];
        var probes = records
            .Select(r => AuditLogReadModel.Create(Guid.NewGuid(), Guid.Empty, "Probe", AuditLogSeverities.Information, DateTime.UtcNow,
                null, r.Id, 0, r.Type, "Probe", null, string.Empty, "{}"))
            .ToList();
        var named = await NamedRecordsAsync(db, probes, reader, pseudonyms, cancellationToken);
        var withheld = await RestrictedRowsAsync(db, named, reader, cancellationToken);
        withheld.UnionWith(await pseudonyms.WithheldRowsAsync(db, probes, named, cancellationToken));
        return probes.Where(p => !withheld.Contains(p.Id)).Select(p => (p.RecordType, p.AggregateId)).ToList();
    }

    /// <summary>How many rows whose text matches a search are checked for a reader who does not qualify for every restriction.</summary>
    internal const int SearchCheckLimit = 500;

    /// <summary>A record id written in a row's payload (an owner, a subject, an incident), in any letter case.</summary>
    private static readonly System.Text.RegularExpressions.Regex PayloadId = new(
        "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Row types that are part of a restrictable record, or drawn from one, but name only themselves: their record is resolved.
    /// A release copy and a victim's pseudonym are among them (the owner's decision of 7 December 2026 on #583): a row written
    /// before #583 that names one (a copy's views, its decided and discarded rows, its print and the download of its file, a
    /// refused change) carries neither its incident nor a stamp.
    /// </summary>
    private static readonly string[] PartTypes =
    [
        AuditSubjects.Case, AuditSubjects.CaseFiling, AuditSubjects.CaseTask, AuditSubjects.CaseActivity, AuditSubjects.Narrative,
        AuditSubjects.Involvement, AuditSubjects.Mugshot, AuditSubjects.ReleaseCopy, AuditSubjects.VictimPseudonym,
        AuditSubjects.Attachment,
    ];

    /// <summary>
    /// Row types naming a case or a part of one, decided by the case's assigned unit as well as its incident: a case or a task
    /// or activity typed <c>Case</c> with its own id (change rows), a filing, and a task or activity entry a refused command
    /// named by its id (roadmap 1.4, #500).
    /// </summary>
    private static readonly string[] CaseRowTypes = [AuditSubjects.Case, AuditSubjects.CaseFiling, AuditSubjects.CaseTask, AuditSubjects.CaseActivity];

    private static readonly string[] RestrictableTypes = [.. RestrictableRecordTypes.All];

    /// <summary>The text shown instead of a row's own when its record is restricted and the reader does not qualify (PR 4c).</summary>
    public const string RestrictedMessage = "The record is restricted. Its details are shown only to those who may see it.";

    /// <summary>
    /// The text shown instead of a search's own when a record it found, but not the one its row is filed under, is one whose rows' text the
    /// reader is not shown (<see cref="FindsAsync"/>).
    /// </summary>
    public const string FoundWithheldMessage =
        "This search found a record whose details are not shown to you, so what was searched for and how many it found are not shown either.";

    /// <summary>The text shown instead of a change's own when it says that it showed a record like that (<see cref="TellsOfFinds"/>).</summary>
    public const string ShowedWithheldMessage =
        "This entry names a record whose details are not shown to you, so what was asked for and answered is not shown either.";

    /// <summary>
    /// The records each row names, where they can be worked out (roadmap 1.3, PR 4c), for the rules that withhold a row's text
    /// (<see cref="RestrictedRowsAsync"/>, and <see cref="AuditLogPseudonyms"/> since roadmap 1.27 PR 3). A row can name its
    /// record in several places: as its subject, through a part of it (a release copy of it, a victim's pseudonym on it and a
    /// file attached to it included, roadmap 1.8 D34), or by id in its payload (a person linked to it, a print or a release copy of it, a case task's incident), so
    /// every id in the payload is a candidate too. A row naming a record of an agency that is not the reader's by number only,
    /// or a case of one (a file on one written with no incident stamped), cannot be worked out: it is
    /// <see cref="AuditRowRecords.Undecided"/>, but by number not what the reader asked for themselves (<see cref="AskedBy"/>). Nothing is read when neither
    /// rule can withhold anything from this reader.
    /// </summary>
    private static async Task<AuditRowRecords> NamedRecordsAsync(
        IApplicationDbContext db, IReadOnlyList<AuditLogReadModel> rows, RecordAccess access, AuditLogPseudonyms pseudonyms,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0 || (access.SeesEveryRestriction && access.SeesEverySeal && !pseudonyms.MayHide))
            return AuditRowRecords.None;
        var undecided = new HashSet<Guid>();
        var recordOf = new Dictionary<Guid, HashSet<Guid>>();
        var byValuesAlone = new Dictionary<Guid, HashSet<Guid>>();
        void Candidate(Guid rowId, Guid recordId)
        {
            if (recordId == Guid.Empty)
                return;
            if (!recordOf.TryGetValue(rowId, out var set))
                recordOf[rowId] = set = [];
            set.Add(recordId);
            if (byValuesAlone.TryGetValue(rowId, out var alone))
                alone.Remove(recordId);
        }
        foreach (var row in rows)
        {
            Candidate(row.Id, row.AggregateId);
            // The record stamped on the row when it was written (PR 4c), whatever has been unlinked or moved since.
            if (row.RestrictedRecordId is { } stamped)
                Candidate(row.Id, stamped);
            if (string.IsNullOrEmpty(row.Payload))
                continue;
            var written = AuditLogValues.WithoutValues(row.Payload);
            foreach (System.Text.RegularExpressions.Match m in PayloadId.Matches(written))
                if (Guid.TryParse(m.Value, out var id))
                    Candidate(row.Id, id);
            // And by the old and new values beside what the event says, told apart: a victim's pseudonym is not asked of these (AuditRowRecords).
            if (ReferenceEquals(written, row.Payload))
                continue;
            var inValues = PayloadId.Matches(row.Payload).Select(m => Guid.TryParse(m.Value, out var id) ? id : Guid.Empty)
                .Except(recordOf.GetValueOrDefault(row.Id) ?? []).ToHashSet();
            foreach (var id in inValues)
                Candidate(row.Id, id);
            byValuesAlone[row.Id] = inValues;
        }
        // Somebody on a report whose name record is closed to the reader is not among its people for them: a value that names their line names them.
        if (byValuesAlone.Count > 0)
        {
            var inAnyValues = byValuesAlone.Values.SelectMany(ids => ids).ToHashSet();
            var people = (await db.NameInvolvements.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
                .Where(i => inAnyValues.Contains(i.Id)).Select(i => new { i.Id, i.NameId }).ToListAsync(cancellationToken)).ToDictionary(i => i.Id, i => i.NameId);
            foreach (var (rowId, ids) in byValuesAlone)
                foreach (var nameId in ids.Where(people.ContainsKey).Select(id => people[id]).Where(id => !recordOf[rowId].Contains(id)).ToList())
                {
                    Candidate(rowId, nameId);
                    ids.Add(nameId);
                }
        }
        var byNumber = new List<AuditLogReadModel>();
        var parts = new List<AuditLogReadModel>();
        foreach (var row in rows)
        {
            if (RestrictableTypes.Contains(row.RecordType))
            {
                // A row stamped with its record needs no lookup by number, and is decided in any agency's viewer.
                if (row.AggregateId == Guid.Empty && row.RecordNumber is not null && row.RestrictedRecordId is null)
                    byNumber.Add(row);
            }
            else if (PartTypes.Contains(row.RecordType) && row.AggregateId != Guid.Empty)
                parts.Add(row);
        }

        // Rows naming a record by number only, resolved in the reader's agency, one query per record type. A row of no agency (a platform
        // administrator's) with them: no two agencies' records of a type share a number. Not one the reader wrote (NotTheReaders).
        var ownAgency = access.AgencyId != Guid.Empty;
        bool OfTheirs(AuditLogReadModel row) => ownAgency && (row.AgencyId is { } agency ? agency == access.AgencyId : row.UserId is null || row.UserId != access.UserId);
        var numbers = byNumber.Where(OfTheirs)
            .GroupBy(r => r.RecordType)
            .ToDictionary(g => g.Key, g => g.Select(r => r.RecordNumber!.Value).Distinct().ToList());
        var byNumberIds = new Dictionary<(string Type, long Number), Guid>();
        foreach (var (type, list) in numbers)
        {
            var found = type switch
            {
                RestrictableRecordTypes.Incident => await db.Incidents.ReadToDecide(access).Where(i => list.Contains(i.RecordNumber))
                    .Select(i => new { Number = (long)i.RecordNumber, i.Id }).ToListAsync(cancellationToken),
                RestrictableRecordTypes.Arrest => await db.Arrests.ReadToDecide(access).Where(a => list.Contains(a.RecordNumber))
                    .Select(a => new { Number = (long)a.RecordNumber, a.Id }).ToListAsync(cancellationToken),
                RestrictableRecordTypes.FieldContact => await db.FieldContacts.ReadToDecide(access).Where(c => list.Contains(c.RecordNumber))
                    .Select(c => new { Number = (long)c.RecordNumber, c.Id }).ToListAsync(cancellationToken),
                _ => await db.Citations.ReadToDecide(access).Where(c => list.Contains(c.RecordNumber))
                    .Select(c => new { Number = (long)c.RecordNumber, c.Id }).ToListAsync(cancellationToken),
            };
            foreach (var f in found)
                byNumberIds[(type, f.Number)] = f.Id;
        }
        foreach (var row in byNumber)
        {
            if (OfTheirs(row) && byNumberIds.TryGetValue((row.RecordType, row.RecordNumber!.Value), out var found))
                Candidate(row.Id, found);
            // Another agency's record by number: cannot be decided here, so closed. Not what the reader asked for, which a sealed record's
            // number, stamped on its row, would stand out from.
            else if (row.AgencyId is not null && row.AgencyId != access.AgencyId && !IsAskedBy(access.UserId, row))
                undecided.Add(row.Id);
        }

        // A name by its number only (the comparison of two names for a merge, a page opened by it), whoever may see the name: the index is the
        // jurisdiction's. Not what the reader asked for themselves (AskedBy): a mark on it would tell them that the number they typed is a hidden name's.
        var namesByNumber = rows.Where(r => r.RecordType == AuditSubjects.Name && r.AggregateId == Guid.Empty && r.RecordNumber is not null
                                            && !IsAskedBy(access.UserId, r)).ToList();
        if (namesByNumber.Count > 0)
        {
            var typed = namesByNumber.Select(r => r.RecordNumber!.Value).Distinct().ToList();
            var names = (await db.Names.IgnoreQueryFilters(EveryFilter).AsNoTracking().Where(n => typed.Contains(n.RecordNumber))
                .Select(n => new { Number = (long)n.RecordNumber, n.JurisdictionId, n.Id }).ToListAsync(cancellationToken)).ToLookup(n => n.Number);
            foreach (var row in namesByNumber)
                foreach (var name in names[row.RecordNumber!.Value].Where(n => row.JurisdictionId is null || n.JurisdictionId == row.JurisdictionId))
                    Candidate(row.Id, name.Id);
        }

        // Rows about a part of a record, resolved to their record, one query per kind of part, by the part's id past the
        // tenant filters: the super-user's viewer has no jurisdiction or agency of its own, and must still find the record. A case's task, activity or
        // filing row is typed Case with its own id; its incident is in its payload (above). A refused command's row naming a task or
        // an activity entry is typed as one (#500): its incident is stamped on it when written, and its case is found here.
        List<Guid> PartIds(string type) => parts.Where(r => r.RecordType == type).Select(r => r.AggregateId).Distinct().ToList();
        var caseIds = PartIds(AuditSubjects.Case);
        var taskOrActivityIds = PartIds(AuditSubjects.CaseTask).Concat(PartIds(AuditSubjects.CaseActivity)).ToList();
        // A filing's change row is typed Case too, and that of one moved to another name (NameLinkMovedDomainEvent) has no incident in it.
        var filingIds = PartIds(AuditSubjects.CaseFiling).Concat(caseIds).ToList();
        var narrativeIds = PartIds(AuditSubjects.Narrative);
        var involvementIds = PartIds(AuditSubjects.Involvement);
        var mugshotIds = PartIds(AuditSubjects.Mugshot);
        var copyIds = PartIds(AuditSubjects.ReleaseCopy);
        var pseudonymIds = PartIds(AuditSubjects.VictimPseudonym);
        var attachmentIds = PartIds(AuditSubjects.Attachment);
        var owners = new List<(Guid Part, Guid Record)>();
        // A case, or a filing of one, is covered by the unit the case is assigned to as well as by its incident's (owner, 6
        // December 2026, 15:41 UTC): the part's case incident and assigned unit, for a case of the reader's agency only.
        var caseOfPart = new Dictionary<Guid, (Guid IncidentId, Guid AssignedUnitId)>();
        if ((caseIds.Count > 0 || taskOrActivityIds.Count > 0) && ownAgency)
        {
            var cases = caseIds.Count == 0 ? [] : await db.Cases.ReadToDecide(access).Where(c => caseIds.Contains(c.Id))
                .Select(c => new { c.Id, c.IncidentId, c.AssignedUnitId }).ToListAsync(cancellationToken);
            owners.AddRange(cases.Select(c => (c.Id, c.IncidentId)));
            foreach (var c in cases.Where(c => c.AssignedUnitId is not null))
                caseOfPart[c.Id] = (c.IncidentId, c.AssignedUnitId!.Value);

            // A task's or an activity's row is typed Case with its own id (its incident is in its payload), or, for a refused
            // command, as the task or activity itself: its case decides it too.
            var partIds = caseIds.Except(cases.Select(c => c.Id)).Concat(taskOrActivityIds).Distinct().ToList();
            if (partIds.Count > 0)
            {
                var caseOfTaskOrActivity = (await db.CaseTasks.AsNoTracking().Where(t => partIds.Contains(t.Id))
                        .Select(t => new { t.Id, t.CaseId, t.IncidentId }).ToListAsync(cancellationToken))
                    .Concat(await db.CaseActivities.AsNoTracking().Where(a => partIds.Contains(a.Id))
                        .Select(a => new { a.Id, a.CaseId, a.IncidentId }).ToListAsync(cancellationToken))
                    .ToList();
                // The case itself too: one can be held for a court order whose incident is not (roadmap 1.20, D29).
                owners.AddRange(caseOfTaskOrActivity.SelectMany(p => new[] { (p.Id, p.IncidentId), (p.Id, p.CaseId) }));
                var ofTheirCases = caseOfTaskOrActivity.Select(p => p.CaseId).Distinct().ToList();
                var assignedCases = ofTheirCases.Count == 0 ? [] : await db.Cases.ReadToDecide(access)
                    .Where(c => ofTheirCases.Contains(c.Id) && c.AssignedUnitId != null)
                    .Select(c => new { c.Id, c.IncidentId, c.AssignedUnitId }).ToListAsync(cancellationToken);
                foreach (var part in caseOfTaskOrActivity)
                    if (assignedCases.FirstOrDefault(c => c.Id == part.CaseId) is { } c)
                        caseOfPart[part.Id] = (c.IncidentId, c.AssignedUnitId!.Value);
            }
        }
        if (filingIds.Count > 0)
        {
            // Its arrest too once a court sealed that: the filing goes with it (roadmap 1.20; 3.3 B15 g), and the row would tell of one the case no longer
            // lists. Under any other mark the case lists the filing, as one that names an arrest the reader cannot open.
            var sealedRecords = SealedRecords.Ids(db);
            var filings = await db.CaseFilings.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
                .Where(f => filingIds.Contains(f.Id))
                .Select(f => new { f.Id, f.IncidentId, f.CaseId, SealedArrestId = f.ArrestId != null && sealedRecords.Contains(f.ArrestId.Value) ? f.ArrestId : null })
                .ToListAsync(cancellationToken);
            owners.AddRange(filings.SelectMany(f => new[] { (f.Id, f.IncidentId), (f.Id, f.CaseId) }));
            owners.AddRange(filings.Where(f => f.SealedArrestId is not null).Select(f => (f.Id, f.SealedArrestId!.Value)));
            var filingCases = filings.Select(f => f.CaseId).Distinct().ToList();
            if (ownAgency && filingCases.Count > 0)
            {
                var assigned = await db.Cases.ReadToDecide(access).Where(c => filingCases.Contains(c.Id) && c.AssignedUnitId != null)
                    .Select(c => new { c.Id, c.IncidentId, c.AssignedUnitId }).ToListAsync(cancellationToken);
                foreach (var f in filings)
                    if (assigned.FirstOrDefault(c => c.Id == f.CaseId && c.IncidentId == f.IncidentId) is { } c)
                        caseOfPart[f.Id] = (c.IncidentId, c.AssignedUnitId!.Value);
            }
        }
        if (narrativeIds.Count > 0)
            owners.AddRange((await db.NarrativeLinks.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
                .Where(l => narrativeIds.Contains(l.NarrativeId) && RestrictableTypes.Contains(l.OwnerType))
                .Select(l => new { l.NarrativeId, l.OwnerId }).ToListAsync(cancellationToken)).Select(l => (l.NarrativeId, l.OwnerId)));
        if (involvementIds.Count > 0)
            owners.AddRange((await db.NameInvolvements.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
                .Where(i => involvementIds.Contains(i.Id) && RestrictableTypes.Contains(i.OwnerType))
                .Select(i => new { i.Id, i.OwnerId }).ToListAsync(cancellationToken)).Select(i => (i.Id, i.OwnerId)));
        if (mugshotIds.Count > 0)
            owners.AddRange((await db.MugshotLinks.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
                .Where(l => (mugshotIds.Contains(l.Id) || mugshotIds.Contains(l.MugshotId)) && RestrictableTypes.Contains(l.OwnerType))
                .Select(l => new { l.Id, l.MugshotId, l.OwnerId }).ToListAsync(cancellationToken))
                .SelectMany(l => new[] { (l.Id, l.OwnerId), (l.MugshotId, l.OwnerId) }));
        // A release copy is drawn from its record, and a victim's pseudonym is recorded on its incident: a row about either
        // is about that record, as it is when stamped at writing (#583), which a row written before #583 is not.
        if (copyIds.Count > 0)
            owners.AddRange((await db.ReleaseCopies.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
                .Where(c => copyIds.Contains(c.Id) && RestrictableTypes.Contains(c.RecordType))
                .Select(c => new { c.Id, c.RecordId }).ToListAsync(cancellationToken)).Select(c => (c.Id, c.RecordId)));
        if (pseudonymIds.Count > 0)
            owners.AddRange((await db.VictimPseudonyms.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
                .Where(p => pseudonymIds.Contains(p.Id) && RestrictableTypes.Contains(p.OwnerType))
                .Select(p => new { p.Id, p.OwnerId }).ToListAsync(cancellationToken)).Select(p => (p.Id, p.OwnerId)));
        // A file on a record is about that record (roadmap 1.8, D34), as a narrative or a photo is. A case's file is about the
        // case: its incident decides it, and the unit the case is assigned to as well, as for a row about the case itself; a
        // case of another agency is decided by the incident stamped on the row when it was written, or else closed.
        var caseFileIds = new HashSet<Guid>();
        if (attachmentIds.Count > 0)
        {
            var files = await db.Attachments.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
                .Where(a => attachmentIds.Contains(a.Id))
                .Select(a => new { a.Id, a.OwnerType, a.OwnerId }).ToListAsync(cancellationToken);
            // A name's file is about the name (PR 4c): a row about one on a name that is only a juvenile subject the reader may
            // not see is withheld as a row about the name is (D15).
            owners.AddRange(files.Where(f => RestrictableTypes.Contains(f.OwnerType) || f.OwnerType == AttachmentOwnerTypes.Name)
                .Select(f => (f.Id, f.OwnerId)));
            var onCases = files.Where(f => f.OwnerType == AttachmentOwnerTypes.Case).ToList();
            caseFileIds.UnionWith(onCases.Select(f => f.Id));
            var fileCases = onCases.Select(f => f.OwnerId).Distinct().ToList();
            var cases = fileCases.Count == 0 || !ownAgency ? [] : await db.Cases.ReadToDecide(access).Where(c => fileCases.Contains(c.Id))
                .Select(c => new { c.Id, c.IncidentId, c.AssignedUnitId }).ToListAsync(cancellationToken);
            foreach (var f in onCases)
            {
                if (cases.FirstOrDefault(c => c.Id == f.OwnerId) is not { } c)
                    continue;
                owners.AddRange([(f.Id, c.IncidentId), (f.Id, c.Id)]);
                if (c.AssignedUnitId is { } unit)
                    caseOfPart[f.Id] = (c.IncidentId, unit);
            }
        }
        var ownerOf = owners.ToLookup(o => o.Part, o => o.Record);
        var caseOfRow = new Dictionary<Guid, (Guid IncidentId, Guid AssignedUnitId)>();
        foreach (var row in parts)
        {
            var found = ownerOf[row.AggregateId].ToList();
            foreach (var record in found)
                Candidate(row.Id, record);
            // A case's file is decided as the case is (its row typed Attachment; only a case's files are in caseOfPart by their id).
            if ((CaseRowTypes.Contains(row.RecordType) || row.RecordType == AuditSubjects.Attachment)
                && caseOfPart.TryGetValue(row.AggregateId, out var ofCase))
                caseOfRow[row.Id] = ofCase;
            if (found.Count == 0 && row.RecordType is AuditSubjects.Case or AuditSubjects.CaseTask or AuditSubjects.CaseActivity
                && row.AgencyId is not null && row.AgencyId != access.AgencyId)
                undecided.Add(row.Id);
            // Another agency's case's file, its row written with no incident stamped on it: closed, as a row about the case is.
            if (found.Count == 0 && caseFileIds.Contains(row.AggregateId) && row.RestrictedRecordId is null
                && row.AgencyId is not null && row.AgencyId != access.AgencyId)
                undecided.Add(row.Id);
        }

        return new AuditRowRecords(recordOf, undecided, caseOfRow) { ByValuesAlone = byValuesAlone };
    }

    /// <summary>
    /// The rows on the page about a restricted record the reader may not see (roadmap 1.3, PR 4c): an incident, arrest or
    /// citation carrying a restriction they do not qualify for, on which they hold no grant and whose access list does
    /// not cover them, or a part of one (a case, a filing, a narrative, a person on it, a photo, a file attached to it, a
    /// release copy of it, a victim's pseudonym on it). Such a row keeps its time, user, record type, action and record number, so audit readers
    /// see who did what to which record (but who took part in it, of who marked it: <see cref="AuditLogRestrictionRows"/>); its message, payload and link are withheld. Decided past the reader's own
    /// read permissions (D36), and closed when the record cannot be worked out (a row naming a record of an agency that is
    /// not the reader's by number only, written before rows were stamped with their record, but for what the reader asked for themselves,
    /// <see cref="AskedBy"/>). Every record the row names
    /// counts: the one stamped on it when it was written (<see cref="AuditLogReadModel.RestrictedRecordId"/>), and those it
    /// names now. A row about a name of the index that is only a juvenile subject the reader may not see (D15), or naming
    /// one in its payload, is withheld the same way.
    /// A row about a case, or a filing of one or a file on one, sees the case's incident where a unit or division grant
    /// covers the reader at the unit the case is assigned to, as the case itself is seen (owner, 6 December 2026, 15:41 UTC).
    /// </summary>
    private static async Task<HashSet<Guid>> RestrictedRowsAsync(
        IApplicationDbContext db, AuditRowRecords named, RecordAccess access, CancellationToken cancellationToken)
    {
        // Who opens every marked record is still not shown every name: one that is on another agency's sealed record alone is closed to a custodian too (3.3 D18).
        if (access.SeesEveryRestriction && access.SeesEveryName)
            return [];
        // A row naming a record that cannot be worked out is withheld (closed).
        var withheld = access.SeesEveryRestriction ? new HashSet<Guid>() : new HashSet<Guid>(named.Undecided);
        var recordOf = named.Of;
        var caseOfRow = named.CaseOf;
        var ids = recordOf.Values.SelectMany(v => v).Distinct().ToList();
        if (ids.Count == 0)
            return withheld;

        // A name that is only a juvenile subject the reader may not see (D15, PR 4c fourth part) is withheld as a record is:
        // a row about it, or naming it in its payload, keeps its time, user, type, action and number only.
        var hiddenNames = await AgencyScopeExtensions.HiddenNamesAsync(db.JuvenileOnlyNameRecords, access, ids, cancellationToken);
        if (hiddenNames.Count > 0)
            foreach (var (rowId, recordIds) in recordOf)
                if (recordIds.Overlaps(hiddenNames))
                    withheld.Add(rowId);
        if (access.SeesEveryRestriction)
            return withheld;

        var unqualified = access.UnqualifiedRestrictions;
        var restricted = await db.RestrictedRecords.IgnoreQueryFilters([QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
            .Where(r => ids.Contains(r.RecordId) && (r.Restrictions & unqualified) != 0
                // A name's own mark closes it only where nothing opens it, which the hidden names above say; one held for an order is closed.
                && (r.RecordType != CourtOrders.NameRecord || (r.Restrictions & (int)RecordRestrictions.HeldForCourtOrder) != 0))
            .Select(r => new { r.RecordId, r.RecordType, r.Restrictions })
            .ToListAsync(cancellationToken);
        // What the reader lacks on each by permission (roadmap 1.3, PR 5, second part): a category they hold at unit or division
        // scope covers a record of their agency owned within their unit or division subtree, or by no unit; another agency's
        // record is decided by their agency-wide grants alone.
        var lackingOn = await RestrictedScopeExtensions.UnqualifiedOnAsync(
            db, access, restricted.Select(r => (r.RecordId, r.RecordType, r.Restrictions)), cancellationToken);
        var hidden = lackingOn.Where(r => r.Value != 0).Select(r => r.Key).ToList();
        if (hidden.Count > 0)
        {
            var userId = access.UserId;
            var granted = await db.RecordAccessGrants.IgnoreQueryFilters([QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
                .Where(g => hidden.Contains(g.RecordId) && g.UserId == userId && userId != Guid.Empty)
                .Select(g => g.RecordId)
                .ToListAsync(cancellationToken);
            var units = access.CoveringUnitIds.ToList();
            // A unit's default lists the unit for its own category only: it covers the reader when nothing else stands.
            var listedLimits = units.Count == 0 ? [] : await db.RecordAccessListEntries.IgnoreQueryFilters([QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
                .Where(l => hidden.Contains(l.RecordId) && l.UnitId != null && units.Contains(l.UnitId.Value))
                .Select(l => new { l.RecordId, l.LimitedTo })
                .ToListAsync(cancellationToken);
            bool Listed(Guid recordId, int lacking) =>
                listedLimits.Any(l => l.RecordId == recordId && (l.LimitedTo is not { } only || (lacking & ~only) == 0));
            var seen = granted.ToHashSet();
            seen.UnionWith(hidden.Where(id => Listed(id, lackingOn[id])));
            // One held for a court order, or kept to the nondisclosure permission's holders, is closed to them whatever part they
            // took in it (1.20, D29; 3.3 D15).
            seen.ExceptWith(hidden.Where(id => (lackingOn[id] & access.HiddenWhateverTheirPart) != 0));
            var restrictionsOf = restricted.GroupBy(r => r.RecordId).ToDictionary(g => g.Key, g => g.First().Restrictions);
            // A row about a case, or a filing of one, whose assigned unit's grants cover the reader where its incident's do not
            // (owner, 6 December 2026, 15:41 UTC): its case's incident is seen for that row only.
            bool SeenAsCase(Guid rowId, Guid recordId)
            {
                if (!caseOfRow.TryGetValue(rowId, out var ofCase) || ofCase.IncidentId != recordId)
                    return false;
                var lacking = access.UnqualifiedOnCase(restrictionsOf[recordId], lackingOn[recordId], ofCase.AssignedUnitId);
                return (lacking & access.HiddenWhateverTheirPart) == 0 && (lacking == 0 || Listed(recordId, lacking));
            }
            foreach (var (rowId, recordIds) in recordOf)
                if (recordIds.Any(id => hidden.Contains(id) && !seen.Contains(id) && !SeenAsCase(rowId, id)))
                    withheld.Add(rowId);
        }
        return withheld;
    }

    /// <summary>
    /// The sealed records, of any agency, that the rows on the page name (roadmap 1.20; 3.3 D25), for a reader who is not the custodian of
    /// records of that agency: a report, arrest or citation, or that of a part, as <see cref="NamedRecordsAsync"/> finds them, and its evidence:
    /// an item taken in from one, whose rows tell its chain, a hold on either, and a request to dispose of such an item. And a name that nothing
    /// but sealed records closes to them (<see cref="NamesOnSealedRecords"/>): "restricted" would say so to whoever holds every other category.
    /// </summary>
    private static async Task<HashSet<Guid>> SealedAmongAsync(
        IApplicationDbContext db, AuditRowRecords named, RecordAccess access, CancellationToken cancellationToken)
    {
        var ids = named.Of.Values.SelectMany(v => v).Distinct().ToList();
        if (access.SeesEverySeal || ids.Count == 0)
            return [];
        var closed = db.RestrictedRecords.SealsClosedTo(access);
        if (!await db.RestrictedRecords.SealsClosedTo(access, orNames: true).AnyAsync(cancellationToken))
            return [];
        var evidence = await EvidenceAnyAgency(db).Where(i => ids.Contains(i.Id)).Select(i => new { i.Id, Report = i.OwnerId }).ToListAsync(cancellationToken);
        evidence.AddRange(await HoldsAnyAgency(db).Where(h => ids.Contains(h.Id) && h.OwnerId != null).Select(h => new { h.Id, Report = h.OwnerId!.Value })
            .ToListAsync(cancellationToken));
        evidence.AddRange(await HoldsAnyAgency(db).Where(h => ids.Contains(h.Id))
            .Join(EvidenceAnyAgency(db), h => h.EvidenceItemId, i => (Guid?)i.Id, (h, i) => new { h.Id, Report = i.OwnerId }).ToListAsync(cancellationToken));
        evidence.AddRange(await DispositionItemsAnyAgency(db).Where(d => ids.Contains(d.EvidenceDispositionRequestId))
            .Join(EvidenceAnyAgency(db), d => d.EvidenceItemId, i => i.Id, (d, i) => new { Id = d.EvidenceDispositionRequestId, Report = i.OwnerId })
            .Distinct().ToListAsync(cancellationToken));
        ids.AddRange(evidence.Select(e => e.Report));
        var sealedRecords = await closed.Where(id => ids.Contains(id)).ToHashSetAsync(cancellationToken);
        sealedRecords.UnionWith(evidence.Where(e => sealedRecords.Contains(e.Report)).Select(e => e.Id).ToList());
        sealedRecords.UnionWith(await NamesOnSealedRecords.ClosedToAsync(db, access, cancellationToken, ids));
        return sealedRecords;
    }

    /// <summary>
    /// The rows on the page of a list or an export that had a sealed record on it when it was read, by the mark written then
    /// (<see cref="AuditLogReadModel.MarkSealed"/>), while the seal stands and is closed to the reader: how many records it held, and by what it
    /// was narrowed, tell of that one too. So do the other rows of the same request: an export's change row says both again. A list read before
    /// the seal has no mark, and keeps its text: it was everybody's list then. Not one filed under the sealed record itself, its first: that row
    /// has the record's number and type, and is a row about it like any other (<see cref="SealedAmongAsync"/>).
    /// <para>
    /// Not the reader's own (<see cref="NotTheReaders"/>): a file handed out before the seal, downloaded again, would say that a record in it is
    /// sealed now.
    /// </para>
    /// </summary>
    private static async Task<HashSet<Guid>> ListingSealedAsync(
        IApplicationDbContext db, IReadOnlyList<AuditLogReadModel> rows, RecordAccess access, CancellationToken cancellationToken)
    {
        if (access.SeesEverySeal)
            return [];
        var lists = rows.Where(r => r.Category is AuditCategories.List or AuditCategories.Export).Select(r => r.Id).ToList();
        var requests = rows.Where(r => r.CorrelationId is not null).Select(r => r.CorrelationId!.Value).Distinct().ToList();
        if (lists.Count == 0 && requests.Count == 0)
            return [];
        var marks = await db.AuditLogReadModels.AsNoTracking().Where(NotTheReaders(access.UserId))
            .Where(r => lists.Contains(r.Id) || (r.CorrelationId != null && requests.Contains(r.CorrelationId.Value)))
            .SelectMany(r => r.Subjects, (r, s) => new { r.Id, r.CorrelationId, s.RecordType, s.RecordId })
            .Where(m => m.RecordType == AuditSubjects.SealedRecord && m.RecordId != null)
            .ToListAsync(cancellationToken);
        if (marks.Count == 0)
            return [];
        var marked = marks.Select(m => m.RecordId!.Value).Distinct().ToList();
        var closed = await db.RestrictedRecords.SealsClosedTo(access).Where(id => marked.Contains(id)).ToHashSetAsync(cancellationToken);
        closed.UnionWith(await NamesOnSealedRecords.ClosedToAsync(db, access, cancellationToken, marked));
        var (listed, asked) = (new HashSet<Guid>(), new HashSet<Guid>());
        foreach (var mark in marks.Where(m => closed.Contains(m.RecordId!.Value)))
        {
            listed.Add(mark.Id);
            if (mark.CorrelationId is { } request)
                asked.Add(request);
        }
        return rows.Where(r => listed.Contains(r.Id) || (r.CorrelationId is { } request && asked.Contains(request))).Select(r => r.Id).ToHashSet();
    }

    /// <summary>
    /// The rows somebody else than the reader wrote: the only ones that a list's mark or a number typed can make a sealed record's
    /// (<see cref="AskedBy"/>).
    /// </summary>
    private static Expression<Func<AuditLogReadModel, bool>> NotTheReaders(Guid reader) => r => r.UserId == null || r.UserId != reader;

    /// <summary>
    /// What <paramref name="reader"/> asked for themselves: each of their rows but a change's and those that only a restricted record gets
    /// (<see cref="OfRestrictedAlone"/>), and the output log's of what they printed or exported, which is written as a change's. Such a row says
    /// what they typed and were answered. Were it to read as a sealed record's, whoever is told that a number is no record's would learn from
    /// their own row that it is a sealed one (3.3 D25), so it reads as if there were no such record. To every other reader it is a sealed
    /// record's row. A change says what the record says, so theirs are left out (<see cref="WithoutTheReadersChangesOfAsync"/>).
    /// </summary>
    private static Expression<Func<AuditLogReadModel, bool>> AskedBy(Guid reader) =>
        r => r.UserId != null && r.UserId == reader && r.UserId != Guid.Empty && !OfRestrictedAlone.Contains(r.EventType)
             && (r.Category != AuditCategories.Change || r.EventType == OutputRecorded);

    /// <summary><see cref="AskedBy"/>, of a row already read.</summary>
    private static bool IsAskedBy(Guid reader, AuditLogReadModel row) =>
        row.UserId is { } by && by == reader && by != Guid.Empty && !OfRestrictedAlone.Contains(row.EventType)
        && (row.Category != AuditCategories.Change || row.EventType == OutputRecorded);

    /// <summary>The rows only a restricted record gets, beside the request's own: that somebody opened it, and that they were refused it.</summary>
    private static readonly string[] OfRestrictedAlone = [IRestrictedRecordAccessLog.Opened, IRestrictedRecordAccessLog.Refused];

    /// <summary>The event type of the output log's row of a print or an export.</summary>
    private static readonly string OutputRecorded = AuditEventTypeFormatter.FromType(typeof(RecordOutputRecordedDomainEvent));

    /// <summary>
    /// <paramref name="query"/> without the rows that only a restricted record gets, where the reader wrote them about one of
    /// <paramref name="seals"/>, which are closed to them: that they opened it (<see cref="IRestrictedRecordAccessLog.Opened"/>), as a file they
    /// took out with one in it has beside its own row, and that they were refused it (<see cref="IRestrictedRecordAccessLog.Refused"/>).
    /// Withheld or not, that such a row is there would say that a record is sealed: a number that is no record's has none.
    /// </summary>
    private static IQueryable<AuditLogReadModel> WithoutTheReadersOpensOf(List<Guid> seals, IQueryable<AuditLogReadModel> query, Guid reader) =>
        seals.Count == 0 ? query : query.Where(x => !OfRestrictedAlone.Contains(x.EventType) || x.UserId == null || x.UserId != reader
            || !(seals.Contains(x.AggregateId) || (x.RestrictedRecordId != null && seals.Contains(x.RestrictedRecordId.Value))
                 || x.Subjects.Any(s => (s.RecordType == AuditSubjects.SealedRecord || x.EventType == IRestrictedRecordAccessLog.Refused)
                                        && s.RecordId != null && seals.Contains(s.RecordId.Value))));

    /// <summary>
    /// <paramref name="query"/> without the reader's own changes of a sealed record. They hold what the record says, which is closed to them, and
    /// shown as "a sealed record" beside what they asked for in the same minute (<see cref="AskedBy"/>) they would say which one it is. Found once,
    /// by all that <see cref="WithoutSealed"/> goes by: a page asks for its rows several times over.
    /// </summary>
    private static async Task<IQueryable<AuditLogReadModel>> WithoutTheReadersChangesOfAsync(
        IApplicationDbContext db, IQueryable<AuditLogReadModel> query, SealedNames? closed, AuditLogPseudonyms pseudonyms, CancellationToken cancellationToken)
    {
        if (closed is null)
            return query;
        var reader = closed.Reader;
        var theirs = query.Where(x => x.UserId == reader && x.Category == AuditCategories.Change);
        var (stays, namesNone) = SealedTests(db, closed, pseudonyms);
        theirs = theirs.Where(Not(stays));
        var ofSealed = await theirs.Where(Not(namesNone)).Select(x => x.Id).ToListAsync(cancellationToken);
        // The ids are read out of the texts of the rest, each text once however many records are sealed: to look for each id in each text took
        // 24 seconds for a thousand ids and a hundred thousand changes.
        var written = closed.Written.ToHashSet(StringComparer.Ordinal);
        await foreach (var change in theirs.Where(namesNone).Select(x => new { x.Id, x.Payload }).AsAsyncEnumerable().WithCancellation(cancellationToken))
            if (NamesOneOf(written, change.Payload))
                ofSealed.Add(change.Id);
        return ofSealed.Count == 0 ? query : query.Where(x => !ofSealed.Contains(x.Id));
    }

    /// <summary>Whether <paramref name="text"/>, a row's content, holds one of <paramref name="ids"/>, which are written as a row's content has them.</summary>
    private static bool NamesOneOf(HashSet<string> ids, string text)
    {
        var sought = ids.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (var id in PayloadId.EnumerateMatches(text))
            if (sought.Contains(text.AsSpan(id.Index, id.Length)))
                return true;
        return false;
    }

    private static Expression<Func<AuditLogReadModel, bool>> Not(Expression<Func<AuditLogReadModel, bool>> rows) =>
        Expression.Lambda<Func<AuditLogReadModel, bool>>(Expression.Not(rows.Body), rows.Parameters);

    /// <summary>
    /// The rows on the page that say a sealed record's number in a way no id tells of: a read of this log filtered by it, and a row of no
    /// agency (a platform administrator's) that names it alone. Neither where the reader wrote it (<see cref="NotTheReaders"/>): whoever has no
    /// agency is refused every record alike, and would learn from their own rows which of the numbers they typed are sealed.
    /// </summary>
    private static async Task<IReadOnlyList<Guid>> SayingSealedNumberAsync(
        IApplicationDbContext db, IReadOnlyList<AuditLogReadModel> rows, RecordAccess access, CancellationToken cancellationToken)
    {
        var reads = rows.Where(r => r.Category == AuditCategories.AuditRead && r.Payload.Contains(NumberFilter, StringComparison.Ordinal))
            .Select(r => new AuditRead(r.Id, r.AgencyId, r.UserId, r.Payload)).ToList();
        var ofNoAgency = rows.Where(r => r.AgencyId is null && (r.UserId is null || r.UserId != access.UserId) && r.RecordNumber is not null
                                         && RestrictableRecordTypes.All.Contains(r.RecordType))
            .Select(r => (r.Id, r.RecordType, Number: r.RecordNumber!.Value)).ToList();
        if (access.SeesEverySeal || reads.Count + ofNoAgency.Count == 0)
            return [];
        var ids = await db.RestrictedRecords.SealsClosedTo(access).ToListAsync(cancellationToken);
        if (reads.Count > 0)
            ids.AddRange(await NamesOnSealedRecords.ClosedToAsync(db, access, cancellationToken));
        var closed = await SealedNumbersAsync(db, ids, cancellationToken);
        return [.. FilteredByOneOf(closed, reads, access), .. NamingOneOf(closed, ofNoAgency)];
    }

    /// <summary>Those of <paramref name="rows"/>, of no agency, that name one of <paramref name="closed"/>: whichever agency's, since no two records of a type share a number.</summary>
    private static IEnumerable<Guid> NamingOneOf(IReadOnlyCollection<SealedNumber> closed, IEnumerable<(Guid Id, string Type, long Number)> rows)
    {
        var numbers = closed.Select(c => (c.Type, c.Number)).ToHashSet();
        return rows.Where(r => numbers.Contains((r.Type, r.Number))).Select(r => r.Id);
    }

    /// <summary>A read of this log that was filtered by a record's number, as its row has it.</summary>
    private sealed record AuditRead(Guid Id, Guid? AgencyId, Guid? UserId, string Payload);

    /// <summary>
    /// Those of <paramref name="reads"/> that were filtered by the number of one of <paramref name="closed"/>, the sealed records closed to the
    /// reader: the row keeps the number and its type among what the log was filtered by. Typed in another agency than the record's, it is no
    /// record's number. Not the reader's own reads (<see cref="NotTheReaders"/>): typing numbers one after the other would tell which are sealed.
    /// </summary>
    private static IEnumerable<Guid> FilteredByOneOf(IReadOnlyCollection<SealedNumber> closed, IEnumerable<AuditRead> reads, RecordAccess reader)
    {
        var numbers = closed.ToLookup(c => c.Number);
        return reads.Where(r => r.UserId is null || r.UserId != reader.UserId)
            .Where(r => NumberFilteredBy(r.Payload) is { } by && numbers[by.Number].Any(c =>
                (by.Type is null || by.Type == c.Type) && (r.AgencyId is null || c.AgencyId is null || r.AgencyId == c.AgencyId)))
            .Select(r => r.Id);
    }

    /// <summary>
    /// The record number that a read of this log was filtered by, and the type it was given with, as the row keeps them, under
    /// <c>Criteria</c> for a read that was refused, failed or cancelled; null for none.
    /// </summary>
    private static (long Number, string? Type)? NumberFilteredBy(string criteria)
    {
        try
        {
            using var payload = JsonDocument.Parse(criteria);
            var asRead = payload.RootElement.TryGetProperty("Criteria", out var kept) ? kept : payload.RootElement;
            if (!asRead.TryGetProperty(nameof(GetJurisdictionAuditLogsQuery.Request), out var request)
                || !request.TryGetProperty(nameof(AuditLogSearchRequest.RecordNumber), out var number) || !number.TryGetInt64(out var asked))
                return null;
            var type = request.TryGetProperty(nameof(AuditLogSearchRequest.SubjectRecordType), out var given) ? given.GetString() : null;
            return (asked, string.IsNullOrWhiteSpace(type) ? null : type);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return null; // not a search of this log's
        }
    }

    /// <summary>The requests that read this log, which alone can be filtered by a record's number (<c>AuditLogFilterListsTests</c> holds them to those there are).</summary>
    internal static readonly string[] ReadsOfThisLog = [nameof(GetJurisdictionAuditLogsQuery), nameof(GetSuperAuditLogsQuery)];

    /// <summary>What the content of a read of this log has where it was filtered by a record's number, up to the number.</summary>
    private const string NumberFilter = "\"" + nameof(AuditLogSearchRequest.RecordNumber) + "\":";

    /// <summary>The number of a sealed record, which with its type is no other record's in any agency; of no agency for a name, which they share.</summary>
    private sealed record SealedNumber(string Type, long Number, Guid? AgencyId);

    /// <summary>
    /// The numbers of the sealed records <paramref name="ids"/>, whichever agency's they are, and of the names among them. Past every filter: a seal closes each of them to
    /// the reader, and the super-user's viewer has no agency to read them in. They only decide which rows are a sealed record's.
    /// </summary>
    private static async Task<List<SealedNumber>> SealedNumbersAsync(IApplicationDbContext db, List<Guid> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
            return [];
        var incidents = await db.Incidents.IgnoreQueryFilters(EveryFilter).AsNoTracking().Where(i => ids.Contains(i.Id))
            .Select(i => new { i.RecordNumber, i.AgencyId }).ToListAsync(cancellationToken);
        var arrests = await db.Arrests.IgnoreQueryFilters(EveryFilter).AsNoTracking().Where(a => ids.Contains(a.Id))
            .Select(a => new { a.RecordNumber, a.AgencyId }).ToListAsync(cancellationToken);
        var citations = await db.Citations.IgnoreQueryFilters(EveryFilter).AsNoTracking().Where(c => ids.Contains(c.Id))
            .Select(c => new { c.RecordNumber, c.AgencyId }).ToListAsync(cancellationToken);
        var contacts = await db.FieldContacts.IgnoreQueryFilters(EveryFilter).AsNoTracking().Where(c => ids.Contains(c.Id))
            .Select(c => new { c.RecordNumber, c.AgencyId }).ToListAsync(cancellationToken);
        var names = await db.Names.IgnoreQueryFilters(EveryFilter).AsNoTracking().Where(n => ids.Contains(n.Id)).Select(n => (long)n.RecordNumber).ToListAsync(cancellationToken);
        return
        [
            .. incidents.Select(i => new SealedNumber(RestrictableRecordTypes.Incident, i.RecordNumber, i.AgencyId)),
            .. arrests.Select(a => new SealedNumber(RestrictableRecordTypes.Arrest, a.RecordNumber, a.AgencyId)),
            .. citations.Select(c => new SealedNumber(RestrictableRecordTypes.Citation, c.RecordNumber, c.AgencyId)),
            .. contacts.Select(c => new SealedNumber(RestrictableRecordTypes.FieldContact, c.RecordNumber, c.AgencyId)),
            .. names.Select(number => new SealedNumber(AuditSubjects.Name, number, null)),
        ];
    }

    // Past the tenant filters, as every part of a record is read here: the super-user's viewer has no jurisdiction or agency of its own.
    private static readonly string[] TenantFilters = [QueryFilterNames.SoftDelete, QueryFilterNames.Jurisdiction, QueryFilterNames.Agency];

    // The records' own marks too: which rows say a sealed record's number, or a hidden name's, is asked for a reader whom the mark keeps from it.
    private static readonly string[] EveryFilter = [.. TenantFilters, QueryFilterNames.Visibility];

    private static IQueryable<EvidenceItem> EvidenceAnyAgency(IApplicationDbContext db) => db.EvidenceItems.IgnoreQueryFilters(TenantFilters).AsNoTracking();

    private static IQueryable<EvidenceHold> HoldsAnyAgency(IApplicationDbContext db) => db.EvidenceHolds.IgnoreQueryFilters(TenantFilters).AsNoTracking();

    private static IQueryable<EvidenceDispositionItem> DispositionItemsAnyAgency(IApplicationDbContext db) =>
        db.EvidenceDispositionItems.IgnoreQueryFilters(TenantFilters).AsNoTracking();

    /// <summary>
    /// The sealed records closed to a reader (<see cref="AgencyScopeExtensions.SealsClosedTo"/>) as a row can name them, and what is theirs:
    /// their evidence, its holds, their releases, requests and prints, their cases and the filings on those, and the filings that name a sealed arrest.
    /// With them the names that nothing but those records closes (<see cref="NamesOnSealedRecords"/>).
    /// </summary>
    /// <param name="Ids">Their ids.</param>
    /// <param name="Written">Their ids as a row's content has them, but a case's and a filing's, whose rows are stamped with its report.</param>
    /// <param name="AgencyId">The reader's agency.</param>
    /// <param name="Numbers">The numbers of those of that agency, by type.</param>
    /// <param name="SayingNumber">The rows that say one of their numbers as <see cref="SayingSealedNumberAsync"/> has it, a search of no agency
    /// that found one by number with them.</param>
    /// <param name="Reader">The reader, whose own rows are not theirs to be told by (<see cref="AskedBy"/>).</param>
    /// <param name="NameIds">The names among them, whose own rows do not stay where every name's are shown alike.</param>
    /// <param name="NameNumbers">Their numbers.</param>
    private sealed record SealedNames(
        List<Guid> Ids, List<string> Written, Guid AgencyId, ILookup<string, long> Numbers, List<Guid> SayingNumber, Guid Reader,
        List<Guid> NameIds, List<long> NameNumbers);

    /// <summary>
    /// <paramref name="query"/> without the rows about a sealed record: by its id, by the record they were stamped with when written
    /// (parts of it included), by its case, by its evidence (<see cref="SealedAmongAsync"/>), and by number for a row written before rows were stamped. A row that names it in its content
    /// alone (one from before the stamp, or one stamped with another record) is left out <paramref name="withPayload"/>: for a filter that leaves few rows,
    /// since every row's content is read. Without, the page still shows it as about a sealed record. So is a search that found one, wherever
    /// it lists it, the row of a list or an export that had one on it when it was read, with every other row of that request
    /// (<see cref="ListingSealedAsync"/>), and a row that says the number of one otherwise (<see cref="SayingSealedNumberAsync"/>).
    /// <para>
    /// What the reader asked for themselves stays (<see cref="AskedBy"/>), as a row of a number that is no record's does.
    /// </para>
    /// <para>
    /// A row about a name stays where the page shows every name's alike (<see cref="AuditLogPseudonyms.WithholdsNameRows"/>): it says nothing there
    /// of what the detail was learned from, and one that a filter leaves out would say which name a sealed record told of. A search does not,
    /// which the page shows with no name's number, nor the row of a name that only sealed records are of, which it shows as theirs.
    /// </para>
    /// </summary>
    private static IQueryable<AuditLogReadModel> WithoutSealed(
        IApplicationDbContext db, IQueryable<AuditLogReadModel> query, SealedNames? closed, AuditLogPseudonyms pseudonyms, bool withPayload)
    {
        if (closed is null)
            return query;
        var (stays, namesNone) = SealedTests(db, closed, pseudonyms);
        var written = closed.Written;
        Expression<Func<AuditLogReadModel, bool>> saysNone = x => !written.Any(id => x.Payload.Contains(id));
        return query.Where(Either(stays, withPayload ? Both(namesNone, saysNone) : namesNone));
    }

    /// <summary>
    /// What <see cref="WithoutSealed"/> goes by, but for a row's content: the rows that stay whatever they name (what the reader asked for, and where the
    /// page shows every name's alike, those about a name), and those that name no sealed record.
    /// </summary>
    private static (Expression<Func<AuditLogReadModel, bool>> Stays, Expression<Func<AuditLogReadModel, bool>> NamesNone) SealedTests(
        IApplicationDbContext db, SealedNames closed, AuditLogPseudonyms pseudonyms)
    {
        var ids = closed.Ids;
        List<long> Of(string type) => closed.Numbers[type].ToList();
        var (incidents, arrests) = (Of(RestrictableRecordTypes.Incident), Of(RestrictableRecordTypes.Arrest));
        var (citations, contacts) = (Of(RestrictableRecordTypes.Citation), Of(RestrictableRecordTypes.FieldContact));
        var (agencyId, sayingNumber) = (closed.AgencyId, closed.SayingNumber);
        var (names, nameNumbers) = (closed.NameIds, closed.NameNumbers);
        // From the lists themselves, which are found by the record: each row's own would be asked for one row at a time.
        var searches = db.AuditLogReadModels.Where(TellsOfFinds).SelectMany(r => r.Subjects, (r, s) => new { r.AgencyId, Found = s })
            .Where(f => (f.Found.RecordId != null && ids.Contains(f.Found.RecordId.Value))
                || (f.Found.RecordId == null && f.Found.RecordNumber != null && f.AgencyId == agencyId
                    && ((f.Found.RecordType == RestrictableRecordTypes.Incident && incidents.Contains(f.Found.RecordNumber.Value))
                        || (f.Found.RecordType == RestrictableRecordTypes.Arrest && arrests.Contains(f.Found.RecordNumber.Value))
                        || (f.Found.RecordType == RestrictableRecordTypes.Citation && citations.Contains(f.Found.RecordNumber.Value))
                        || (f.Found.RecordType == RestrictableRecordTypes.FieldContact && contacts.Contains(f.Found.RecordNumber.Value)))))
            .Select(f => f.Found.AuditEntryId);
        var marked = db.AuditLogReadModels.Where(NotTheReaders(closed.Reader)).SelectMany(r => r.Subjects, (r, s) => new { r.Id, r.CorrelationId, s.RecordType, s.RecordId })
            .Where(m => m.RecordType == AuditSubjects.SealedRecord && m.RecordId != null && ids.Contains(m.RecordId.Value));
        var (lists, requests) = (marked.Select(m => m.Id), marked.Where(m => m.CorrelationId != null).Select(m => m.CorrelationId!.Value));
        Expression<Func<AuditLogReadModel, bool>> namesNone = x => !ids.Contains(x.AggregateId) && (x.RestrictedRecordId == null || !ids.Contains(x.RestrictedRecordId.Value))
            && (x.RestrictedRecordId != null || x.RecordNumber == null || x.AgencyId != agencyId
                || !((x.RecordType == RestrictableRecordTypes.Incident && incidents.Contains(x.RecordNumber.Value))
                     || (x.RecordType == RestrictableRecordTypes.Arrest && arrests.Contains(x.RecordNumber.Value))
                     || (x.RecordType == RestrictableRecordTypes.Citation && citations.Contains(x.RecordNumber.Value))
                     || (x.RecordType == RestrictableRecordTypes.FieldContact && contacts.Contains(x.RecordNumber.Value))))
            && (x.RecordType != AuditSubjects.Name || x.RecordNumber == null || !nameNumbers.Contains(x.RecordNumber.Value))
            && !searches.Contains(x.Id) && !lists.Contains(x.Id) && (x.CorrelationId == null || !requests.Contains(x.CorrelationId.Value))
            && !sayingNumber.Contains(x.Id);
        var stays = AskedBy(closed.Reader);
        if (pseudonyms.WithholdsNameRows)
        {
            var filedUnderAFind = AuditLogNameRows.FiledUnderWhatTheyFound;
            stays = Either(stays, Both(AuditLogNameRows.AboutAName(db), x => !filedUnderAFind.Contains(x.EventType) && !names.Contains(x.AggregateId)
                && (x.RecordType != AuditSubjects.Name || x.RecordNumber == null || !nameNumbers.Contains(x.RecordNumber.Value))));
        }
        return (stays, namesNone);
    }

    private static Expression<Func<AuditLogReadModel, bool>> Both(Expression<Func<AuditLogReadModel, bool>> one, Expression<Func<AuditLogReadModel, bool>> other) =>
        Expression.Lambda<Func<AuditLogReadModel, bool>>(Expression.AndAlso(one.Body, Of(one, other)), one.Parameters);

    private static Expression<Func<AuditLogReadModel, bool>> Either(Expression<Func<AuditLogReadModel, bool>> one, Expression<Func<AuditLogReadModel, bool>> other) =>
        Expression.Lambda<Func<AuditLogReadModel, bool>>(Expression.OrElse(one.Body, Of(one, other)), one.Parameters);

    /// <summary>What <paramref name="other"/> tests, of the row that <paramref name="one"/> tests.</summary>
    private static Expression Of(Expression<Func<AuditLogReadModel, bool>> one, Expression<Func<AuditLogReadModel, bool>> other) =>
        new ParameterSwap(other.Parameters[0], one.Parameters[0]).Visit(other.Body);

    /// <summary>
    /// What names <paramref name="seals"/>, the sealed records closed to <paramref name="access"/>, and which of the rows they may see (<paramref name="visible"/>) say the number of
    /// one; null when there is no such record and no name that one alone closed, as there hardly ever is.
    /// </summary>
    private static async Task<SealedNames?> SealedNamesAsync(
        IApplicationDbContext db, IQueryable<AuditLogReadModel> visible, List<Guid> seals, RecordAccess access, CancellationToken cancellationToken)
    {
        var names = await NamesOnSealedRecords.ClosedToAsync(db, access, cancellationToken);
        if (seals.Count + names.Count == 0)
            return null;
        List<Guid> ids = [.. seals, .. names];
        var numbers = await SealedNumbersAsync(db, ids, cancellationToken);
        var asked = numbers.Select(n => n.Number).Distinct().ToList();
        // Those filtered by a number, nearly none of the reads of the log, and by whose is told from the text of each: to look for each sealed
        // number in it took longer with every record sealed.
        var reads = await visible.Where(x => ReadsOfThisLog.Contains(x.EventType) && x.Category == AuditCategories.AuditRead && x.Payload.Contains(NumberFilter))
            .Select(x => new AuditRead(x.Id, x.AgencyId, x.UserId, x.Payload)).ToListAsync(cancellationToken);
        // With the type too, which the indexes on a number begin with.
        string[] types = [.. RestrictableRecordTypes.All];
        var ofNoAgency = visible.Where(x => x.AgencyId == null);
        var naming = await ofNoAgency.Where(NotTheReaders(access.UserId))
            .Where(x => types.Contains(x.RecordType) && x.RecordNumber != null && asked.Contains(x.RecordNumber.Value))
            .Select(x => new { x.Id, x.RecordType, Number = x.RecordNumber!.Value }).ToListAsync(cancellationToken);
        naming.AddRange(await ofNoAgency.Where(TellsOfFinds).SelectMany(x => x.Subjects)
            .Where(s => s.RecordId == null && types.Contains(s.RecordType) && s.RecordNumber != null && asked.Contains(s.RecordNumber.Value))
            .Select(s => new { Id = s.AuditEntryId, s.RecordType, Number = s.RecordNumber!.Value }).ToListAsync(cancellationToken));
        var evidence = await EvidenceAnyAgency(db).Where(i => ids.Contains(i.OwnerId)).Select(i => i.Id).ToListAsync(cancellationToken);
        var holds = await HoldsAnyAgency(db)
            .Where(h => (h.OwnerId != null && ids.Contains(h.OwnerId.Value)) || (h.EvidenceItemId != null && evidence.Contains(h.EvidenceItemId.Value)))
            .Select(h => h.Id).ToListAsync(cancellationToken);
        // The row of a lift has the release for its record and not the hold. One that ends a hold of another report on such an item names
        // that report alone, and stays, as the page shows it.
        var releases = await db.EvidenceHoldReleases.IgnoreQueryFilters(TenantFilters).AsNoTracking()
            .Where(r => (r.EvidenceHoldId != null && holds.Contains(r.EvidenceHoldId.Value)) || (r.OwnerId != null && ids.Contains(r.OwnerId.Value)))
            .Select(r => r.Id).ToListAsync(cancellationToken);
        evidence.AddRange(await DispositionItemsAnyAgency(db).Where(d => evidence.Contains(d.EvidenceItemId))
            .Select(d => d.EvidenceDispositionRequestId).Distinct().ToListAsync(cancellationToken));
        // A print of one names what it printed in its content alone.
        var prints = evidence.Count == 0 ? [] : await db.RecordOutputs.IgnoreQueryFilters(TenantFilters)
            .Where(o => o.SubjectId != null && evidence.Contains(o.SubjectId.Value)).Select(o => o.Id).ToListAsync(cancellationToken);
        ids.AddRange([.. evidence, .. holds, .. releases, .. prints]);
        var written = ids.Select(id => id.ToString("D")).ToList();
        // A filing's row has the filing's id, typed as a case's or as its own: one that says no incident (a filing moved to another name) is found by it.
        var filings = await db.CaseFilings.IgnoreQueryFilters(TenantFilters).AsNoTracking()
            .Where(f => ids.Contains(f.IncidentId) || (f.ArrestId != null && ids.Contains(f.ArrestId.Value))).Select(f => f.Id).ToListAsync(cancellationToken);
        // The reader's own agency's alone, as the page finds a row's case (NamedRecordsAsync): it closes another's alike, sealed or not, and a filter that left out
        // the sealed one's would say which it is. A Super user is of no agency, and may have no jurisdiction to ask by either.
        if (access.AgencyId != Guid.Empty)
            ids.AddRange(await db.Cases.ReadToDecide(access).Where(c => ids.Contains(c.IncidentId)).Select(c => c.Id).ToListAsync(cancellationToken));
        ids.AddRange(filings);
        return new SealedNames(ids, written, access.AgencyId,
            numbers.Where(n => n.AgencyId == access.AgencyId).ToLookup(n => n.Type, n => n.Number),
            [.. FilteredByOneOf(numbers, reads, access), .. NamingOneOf(numbers, naming.Select(n => (n.Id, n.RecordType, n.Number)))], access.UserId,
            [.. names], numbers.Where(n => n.Type == AuditSubjects.Name).Select(n => n.Number).ToList());
    }

    /// <param name="recordType">Only records of this type; null for every type.</param>
    private static async Task<List<(string Type, Guid Id)>> FindAggregateIdsByRecordNumberAsync(
        IApplicationDbContext db,
        long recordNumber,
        string? recordType,
        RecordAccess? access,
        CancellationToken cancellationToken)
    {
        var ids = new List<(string Type, Guid Id)>();
        bool Wants(string type) => recordType is null || recordType == type;
        // A platform reader (no access given) reads every jurisdiction and has none of their own for the tenant filters: they are lifted for it.
        IQueryable<T> AnyTenantsForPlatform<T>(IQueryable<T> query) where T : class =>
            access is null ? query.IgnoreQueryFilters([QueryFilterNames.Jurisdiction, QueryFilterNames.Agency]) : query;

        // A deleted incident's or field contact's number is withheld from a reader who may not see deleted ones (D30), so it
        // finds nothing, like a number that does not exist. Deleted arrests, citations, names and locations leave their read
        // models, so their numbers find nothing for anyone.
        var seeDeletedIncidents = db.Access.CanSeeDeletedIncidents;
        if (Wants(AuditSubjects.Incident))
            await AddAggregateIdsAsync(AuditSubjects.Incident,
                db.IncidentReadModels.Where(x => x.RecordNumber == recordNumber && (seeDeletedIncidents || !x.IsDeleted)).Select(x => x.Id),
                ids,
                cancellationToken);

        if (Wants(AuditSubjects.Arrest))
            await AddAggregateIdsAsync(AuditSubjects.Arrest,
                db.ArrestReadModels.Where(x => x.RecordNumber == recordNumber).Select(x => x.Id),
                ids,
                cancellationToken);

        if (Wants(AuditSubjects.Citation))
            await AddAggregateIdsAsync(AuditSubjects.Citation,
                db.CitationReadModels.Where(x => x.RecordNumber == recordNumber).Select(x => x.Id),
                ids,
                cancellationToken);

        // Field contacts (roadmap 1.17, D18), whose read model keeps the deleted ones as the incidents' does.
        var seeDeletedFieldContacts = db.Access.CanSeeDeletedFieldContacts;
        if (Wants(AuditSubjects.FieldContact))
            await AddAggregateIdsAsync(AuditSubjects.FieldContact,
                db.FieldContactReadModels.Where(x => x.RecordNumber == recordNumber && (seeDeletedFieldContacts || !x.IsDeleted)).Select(x => x.Id),
                ids,
                cancellationToken);

        if (Wants(AuditSubjects.Name))
            await AddAggregateIdsAsync(AuditSubjects.Name,
                db.NameReadModels.Where(x => x.RecordNumber == recordNumber).Select(x => x.Id),
                ids,
                cancellationToken);

        if (Wants(AuditSubjects.Location))
            await AddAggregateIdsAsync(AuditSubjects.Location,
                db.LocationReadModels.Where(x => x.RecordNumber == recordNumber).Select(x => x.Id),
                ids,
                cancellationToken);

        // Property items (roadmap 1.10). No record link yet: the item's screen comes with the React
        // front end. The read model's filters keep another agency's hidden items out.
        if (Wants(AuditSubjects.PropertyItem))
            await AddAggregateIdsAsync(AuditSubjects.PropertyItem,
                AnyTenantsForPlatform(db.PropertyItemReadModels).Where(x => x.RecordNumber == recordNumber).Select(x => x.Id),
                ids,
                cancellationToken);

        // Vehicles (roadmap 1.9), from the aggregate so a deleted vehicle's history (its delete included) is still
        // found; a deleted vehicle has no read-model row. Only the soft-delete filter is lifted: the agency filter
        // still keeps another agency's unidentified vehicles out. For a platform reader the tenant filters are too.
        if (Wants(AuditSubjects.Vehicle))
            await AddAggregateIdsAsync(AuditSubjects.Vehicle,
                db.Vehicles.IgnoreQueryFilters(access is null ? TenantFilters : [QueryFilterNames.SoftDelete])
                    .Where(x => x.RecordNumber == recordNumber).Select(x => x.Id),
                ids,
                cancellationToken);

        // Protection orders (roadmap 1.18): an agency record, so the agency filter keeps another agency's out, and the
        // soft-delete filter a deleted one: a deleted order is for holders of protection-order.delete only (1.3, D30),
        // whom this search cannot yet tell apart. Its rows are still found by type, user and date.
        if (Wants(AuditSubjects.ProtectionOrder))
            await AddAggregateIdsAsync(AuditSubjects.ProtectionOrder,
                AnyTenantsForPlatform(db.ProtectionOrders)
                    .Where(x => x.RecordNumber == recordNumber).Select(x => x.Id),
                ids,
                cancellationToken);

        // Warrants (roadmap 1.16): an agency record, so the agency filter keeps another agency's out, and, as for orders,
        // the soft-delete filter a deleted one (its rows are still found by type, user and date). Found by its number only
        // for a reader of warrants, and a sealed one only for a reader who may see sealed warrants (D21). A platform reader
        // (no access given) reads every jurisdiction and so has no tenant for the tenant filters: they are lifted for it.
        if (Wants(AuditSubjects.Warrant) && (access is null || access.CanReadWarrants))
        {
            var sealedToo = access is null || access.CanReadSealedWarrants;
            var warrants = access is null
                ? db.Warrants.IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
                : db.Warrants;
            await AddAggregateIdsAsync(AuditSubjects.Warrant,
                warrants.Where(x => x.RecordNumber == recordNumber && (sealedToo || !x.IsSealed)).Select(x => x.Id),
                ids,
                cancellationToken);
        }

        return ids;
    }

    private static async Task AddAggregateIdsAsync(
        string type,
        IQueryable<Guid> query,
        List<(string Type, Guid Id)> ids,
        CancellationToken cancellationToken)
    {
        foreach (var id in await query.ToListAsync(cancellationToken))
        {
            ids.Add((type, id));
        }
    }

    private static IQueryable<AuditLogReadModel> ApplySorting(
        IQueryable<AuditLogReadModel> query,
        AuditLogSearchRequest request)
    {
        IOrderedQueryable<AuditLogReadModel> ordered = (request.SortField, request.SortDescending) switch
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
        return ordered.ThenBy(x => x.Id);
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

    private const string IncidentRecordType = "Incident";

    /// <summary>The text shown instead of a row's own when its record is deleted and withheld from the reader (D30).</summary>
    public const string WithheldMessage = "The record was deleted. Its details are shown only to those who may see deleted records.";

    /// <summary>
    /// The (type, agency, number) of each deleted incident and field contact that a row on the page names by number, for a
    /// reader who may not see deleted ones of the type; none of a type whose deleted records they may see.
    /// </summary>
    private static async Task<HashSet<(string Type, Guid AgencyId, long RecordNumber)>> DeletedNumbersAsync(
        IApplicationDbContext db, IReadOnlyList<AuditLogReadModel> rows, RecordAccess reader, CancellationToken cancellationToken)
    {
        List<long> Numbers(string type) => rows
            .Where(x => x.RecordType == type && x.RecordNumber.HasValue)
            .Select(x => x.RecordNumber!.Value)
            .Distinct()
            .ToList();

        var deleted = new HashSet<(string, Guid, long)>();
        if (!reader.CanSeeDeletedIncidents && Numbers(IncidentRecordType) is { Count: > 0 } incidents)
            deleted.UnionWith((await db.IncidentReadModels.AsNoTracking()
                    .Where(i => i.IsDeleted && incidents.Contains(i.RecordNumber))
                    .Select(i => new { i.AgencyId, i.RecordNumber })
                    .ToListAsync(cancellationToken))
                .Select(i => (IncidentRecordType, i.AgencyId, i.RecordNumber)));
        if (!reader.CanSeeDeletedFieldContacts && Numbers(AuditSubjects.FieldContact) is { Count: > 0 } contacts)
            deleted.UnionWith((await db.FieldContactReadModels.AsNoTracking()
                    .Where(c => c.IsDeleted && contacts.Contains(c.RecordNumber))
                    .Select(c => new { c.AgencyId, c.RecordNumber })
                    .ToListAsync(cancellationToken))
                .Select(c => (AuditSubjects.FieldContact, c.AgencyId, c.RecordNumber)));
        return deleted;
    }

    /// <summary>
    /// The record types, incident and field contact, of which <paramref name="recordNumber"/> is a deleted record's that the
    /// reader may not see (D30), so a search by it finds none of its rows.
    /// </summary>
    private static async Task<List<string>> DeletedTypesNumberedAsync(
        IApplicationDbContext db, long recordNumber, string? subjectType, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var agencyId = access.AgencyId;
        var types = new List<string>();
        if ((subjectType is null || subjectType == IncidentRecordType) && !access.CanSeeDeletedIncidents
            && await db.IncidentReadModels.AsNoTracking()
                .AnyAsync(i => i.RecordNumber == recordNumber && i.IsDeleted && (agencyId == Guid.Empty || i.AgencyId == agencyId), cancellationToken))
            types.Add(IncidentRecordType);
        if ((subjectType is null || subjectType == AuditSubjects.FieldContact) && !access.CanSeeDeletedFieldContacts
            && await db.FieldContactReadModels.AsNoTracking()
                .AnyAsync(c => c.RecordNumber == recordNumber && c.IsDeleted && (agencyId == Guid.Empty || c.AgencyId == agencyId), cancellationToken))
            types.Add(AuditSubjects.FieldContact);
        return types;
    }

    private static async Task<Dictionary<Guid, RecordLink>> LoadRecordLinksAsync(
        IApplicationDbContext db,
        IReadOnlyList<AuditLogReadModel> rows,
        RecordAccess? access,
        CancellationToken cancellationToken)
    {
        var links = new Dictionary<Guid, RecordLink>();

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

        // The incident read model keeps deleted incidents (D30): their rows stay, but their number and link only for a
        // reader who may see deleted incidents; a reader of the agency's incidents who may not is told the record was
        // deleted, and nobody else learns even that. The other read models drop their deleted records, so those rows
        // have no link for anyone, as before. A restricted incident the reader may not see is not linked (D17), like a
        // restricted arrest or citation, which WhereVisibleTo leaves out below.
        await AddLinksAsync(
            rows, "Incident",
            ids => Visible(db.IncidentReadModels, static (q, a) => a.CanReadIncidents && a.AgencyId != Guid.Empty
                    ? q.Where(x => x.AgencyId == a.AgencyId).WhereRestrictionsAllow(a, x => x.Id, x => x.OwningUnitId)
                        .WhereInReadScope(a, RestrictableRecordTypes.Incident, x => x.Id, x => x.OwningUnitId)
                    : q.Where(_ => false))
                .Where(x => ids.Contains(x.Id))
                .Select(x => new RecordLinkProjection(x.Id, x.RecordNumber, x.JurisdictionId, (Guid?)x.AgencyId, x.IsDeleted)),
            // The React incident, found by its number (classic retirement B4).
            "/app/incidents/by-number/",
            links,
            cancellationToken,
            seeDeleted: (access ?? db.Access).CanSeeDeletedIncidents);

        await AddLinksAsync(
            rows, "Arrest",
            ids => Visible(db.ArrestReadModels, static (q, a) => q.WhereVisibleTo(a))
                .Where(x => ids.Contains(x.Id))
                .Select(x => new RecordLinkProjection(x.Id, x.RecordNumber, x.JurisdictionId, (Guid?)x.AgencyId, false)),
            // The React arrest, found by its number (classic retirement B11).
            "/app/arrests/by-number/",
            links,
            cancellationToken);

        await AddLinksAsync(
            rows, "Citation",
            ids => Visible(db.CitationReadModels, static (q, a) => q.WhereVisibleTo(a))
                .Where(x => ids.Contains(x.Id))
                .Select(x => new RecordLinkProjection(x.Id, x.RecordNumber, x.JurisdictionId, (Guid?)x.AgencyId, false)),
            // The React citation, found by its number (classic retirement B6).
            "/app/citations/by-number/",
            links,
            cancellationToken);

        // Roadmap 1.17: field contacts, whose read model keeps the deleted ones, by the incidents' rules.
        await AddLinksAsync(
            rows, AuditSubjects.FieldContact,
            ids => Visible(db.FieldContactReadModels, static (q, a) => a.CanReadFieldContacts && a.AgencyId != Guid.Empty
                    ? q.Where(x => x.AgencyId == a.AgencyId).WhereRestrictionsAllow(a, x => x.Id, x => x.OwningUnitId)
                        .WhereInReadScope(a, RestrictableRecordTypes.FieldContact, x => x.Id, x => x.OwningUnitId)
                        .WhereNotExpired(a, x => x.Id, x => x.ContactedAtUtc)
                    : q.Where(_ => false))
                .Where(x => ids.Contains(x.Id))
                .Select(x => new RecordLinkProjection(x.Id, x.RecordNumber, x.JurisdictionId, (Guid?)x.AgencyId, x.IsDeleted)),
            "/app/field-contacts/by-number/",
            links,
            cancellationToken,
            seeDeleted: (access ?? db.Access).CanSeeDeletedFieldContacts);

        await AddLinksAsync(
            rows, "Name",
            ids => Visible(db.NameReadModels, static (q, a) => q.WhereVisibleTo(a))
                .Where(x => ids.Contains(x.Id))
                .Select(x => new RecordLinkProjection(x.Id, x.RecordNumber, x.JurisdictionId, null, false)),
            // The React name, found by its number (classic retirement B8).
            "/app/names/by-number/",
            links,
            cancellationToken);

        await AddLinksAsync(
            rows, "Location",
            ids => Visible(db.LocationReadModels, static (q, a) => q.WhereVisibleTo(a))
                .Where(x => ids.Contains(x.Id))
                .Select(x => new RecordLinkProjection(x.Id, x.RecordNumber, x.JurisdictionId, null, false)),
            "/locations/",
            links,
            cancellationToken);

        // Roadmap 1.18: orders have no read model and no Blazor page; the link goes to the React app.
        await AddLinksAsync(
            rows, "ProtectionOrder",
            ids => VisibleAggregate(db.ProtectionOrders, static (q, a) => q.WhereVisibleTo(a))
                .Where(x => ids.Contains(x.Id))
                .Select(x => new RecordLinkProjection(x.Id, x.RecordNumber, x.JurisdictionId, (Guid?)x.AgencyId, false)),
            "/app/protection-orders/by-number/",
            links,
            cancellationToken);

        // Roadmap 1.16: warrants have no read model and no Blazor page; the link goes to the React app, and a sealed
        // warrant is linked only for a reader who may see it (D21).
        await AddLinksAsync(
            rows, "Warrant",
            ids => VisibleAggregate(db.Warrants, static (q, a) => q.WhereVisibleTo(a))
                .Where(x => ids.Contains(x.Id))
                .Select(x => new RecordLinkProjection(x.Id, x.RecordNumber, x.JurisdictionId, (Guid?)x.AgencyId, false)),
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
        IDictionary<Guid, RecordLink> links,
        CancellationToken cancellationToken,
        bool seeDeleted = true)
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
            links[match.Id] = match.IsDeleted && !seeDeleted
                ? new RecordLink(null, null, match.JurisdictionId, match.AgencyId, Deleted: true)
                : new RecordLink(match.RecordNumber, $"{routePrefix}{match.RecordNumber}", match.JurisdictionId, match.AgencyId, match.IsDeleted);
        }
    }

    private sealed record RecordLinkProjection(Guid Id, long RecordNumber, Guid JurisdictionId, Guid? AgencyId, bool IsDeleted);

    /// <summary>
    /// An audited record's number and link, and where it belongs; number and link are null when the record is deleted
    /// (<see cref="Deleted"/>) and the reader may not see deleted records (D30).
    /// </summary>
    private sealed record RecordLink(long? RecordNumber, string? NavigationUrl, Guid JurisdictionId, Guid? AgencyId, bool Deleted);
}
