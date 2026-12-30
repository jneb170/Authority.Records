using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Queries.FindPossibleDuplicateIncidents;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Locations.Queries.GetLocationsPage;
using Modules.Records.Application.Search.Sources;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Suggestions;

// The review queue (roadmap 1G.0 PR 5b, D13 to D15). Every read goes through WhereVisibleTo, so a suggestion about a call its reader
// may not see is not listed and not found; the queue says only how many of those wait.

/// <summary>Who answered a suggestion (roadmap 1G.0 PR 23, automatic acceptance).</summary>
public enum SuggestionAnsweredBy
{
    /// <summary>The engine accepted it: nobody did, whoever undid it since.</summary>
    Automatically = 1,

    /// <summary>A person accepted or rejected it.</summary>
    APerson,
}

/// <summary>One page of the review queue. The open ones the longest waiting first; the others the latest answered first.</summary>
/// <param name="Answered">Only those the engine answered, or only those a person did; null for either. Of those that wait there are none.</param>
[RequiresPermission(Permissions.InterfaceReview)]
[Audited(AuditKind.List)]
public sealed record GetSuggestionsPageQuery(
    SuggestionQueueView View = SuggestionQueueView.Open,
    InterfaceSuggestionKind? Kind = null,
    Guid? ConnectionId = null,
    Guid? CallId = null,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize,
    SuggestionAnsweredBy? Answered = null) : IRequest<SuggestionPageDto>;

/// <summary>How many suggestions wait, for the menu.</summary>
[RequiresPermission(Permissions.InterfaceReview)]
[Audited(AuditKind.Reference)]
public sealed record GetSuggestionCountsQuery : IRequest<SuggestionCountsDto>;

/// <summary>One suggestion, with what may be the same of the agency's own records. Null when the reader may not see it, or there is none.</summary>
[RequiresPermission(Permissions.InterfaceReview)]
[Audited(AuditKind.View, Subject = AuditSubjects.InterfaceSuggestion, SubjectKey = nameof(SuggestionId))]
public sealed record GetSuggestionQuery(Guid SuggestionId) : IRequest<SuggestionDto?>;

/// <summary>Which messages of outside systems a report, and changes to it, came from, oldest first. Null when the reader may not see the report.</summary>
[RequiresPermission(Permissions.IncidentRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record GetIncidentSourcesQuery(Guid IncidentId) : IRequest<IReadOnlyList<RecordSourceDto>?>;

public sealed class GetSuggestionsPageValidator : AbstractValidator<GetSuggestionsPageQuery>
{
    public GetSuggestionsPageValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.View).IsInEnum();
        RuleFor(x => x.Answered).IsInEnum().When(x => x.Answered is not null);
        // "Unknown" is what a later release's name reads as, never one to ask for.
        RuleFor(x => x.Kind).IsInEnum().NotEqual(InterfaceSuggestionKind.Unknown).When(x => x.Kind is not null);
    }
}

public sealed class GetSuggestionsPageHandler(IApplicationDbContext db, ITenantProvider tenant, IUserLookupService users, TimeProvider? time = null)
    : IRequestHandler<GetSuggestionsPageQuery, SuggestionPageDto>
{
    public async Task<SuggestionPageDto> Handle(GetSuggestionsPageQuery request, CancellationToken cancellationToken)
    {
        InterfaceConnectionRules.RequireAgency(tenant);
        var open = db.InterfaceSuggestions.AsNoTracking().WhereOpen(db.Access, db);
        var query = db.InterfaceSuggestions.AsNoTracking().WhereVisibleTo(db.Access, db);
        query = request.View switch
        {
            SuggestionQueueView.Open => query.Where(s => open.Any(o => o.Id == s.Id)),
            SuggestionQueueView.Accepted => query.Where(s => s.Status == InterfaceSuggestionStatus.Accepted),
            SuggestionQueueView.Rejected => query.Where(s => s.Status == InterfaceSuggestionStatus.Rejected),
            SuggestionQueueView.Undone => query.Where(s => s.Status == InterfaceSuggestionStatus.Undone),
            _ => query.Where(s => s.Status == InterfaceSuggestionStatus.Withdrawn
                                  || ((s.Status == InterfaceSuggestionStatus.Waiting || s.Status == InterfaceSuggestionStatus.BeingAccepted)
                                      && !open.Any(o => o.Id == s.Id))),
        };
        if (request.Kind is { } kind)
            query = query.Where(s => s.Kind == kind);
        if (request.ConnectionId is { } connectionId)
            query = query.Where(s => s.ConnectionId == connectionId);
        if (request.CallId is { } callId)
            query = query.Where(s => s.CallId == callId);
        if (request.Answered is { } answered)
            query = query.Where(s => s.AnsweredUtc != null && (s.AnsweredByUserId == null) == (answered == SuggestionAnsweredBy.Automatically));

        var ordered = request.View == SuggestionQueueView.Open
            ? query.OrderBy(s => s.MadeUtc).ThenBy(s => s.Id)
            : query.OrderByDescending(s => s.UndoneUtc ?? s.AnsweredUtc ?? s.RefreshedUtc ?? s.MadeUtc).ThenBy(s => s.Id);
        var (rows, total, page) = await ordered.ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
        var items = await SuggestionReading.ToItemsAsync(db, users, rows, Clock(time), cancellationToken);
        var withheld = await SuggestionReading.WithheldAsync(db, cancellationToken);
        return new SuggestionPageDto(items, total, page, request.PageSize, withheld);
    }

    private static DateTime Clock(TimeProvider? time) => (time ?? TimeProvider.System).GetUtcNow().UtcDateTime;
}

public sealed class GetSuggestionCountsHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider? time = null)
    : IRequestHandler<GetSuggestionCountsQuery, SuggestionCountsDto>
{
    public async Task<SuggestionCountsDto> Handle(GetSuggestionCountsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var overdueFrom = (time ?? TimeProvider.System).GetUtcNow().UtcDateTime
                          - await SuggestionReading.OverdueAfterAsync(db, agencyId, cancellationToken);
        var mine = db.InterfaceSuggestions.AsNoTracking().WhereVisibleTo(db.Access, db).WhereOpen(db.Access, db);
        return new SuggestionCountsDto(
            await mine.CountAsync(cancellationToken),
            await mine.CountAsync(s => s.MadeUtc < overdueFrom, cancellationToken),
            await SuggestionReading.WithheldAsync(db, cancellationToken));
    }
}

public sealed class GetSuggestionHandler(
    IApplicationDbContext db, ISender sender, IUserLookupService users, ICurrentUserContext user, TimeProvider? time = null)
    : IRequestHandler<GetSuggestionQuery, SuggestionDto?>
{
    /// <summary>The most places shown: enough to choose from, few enough to read.</summary>
    public const int MaxPlaces = 10;

    public async Task<SuggestionDto?> Handle(GetSuggestionQuery request, CancellationToken cancellationToken)
    {
        var suggestion = await db.InterfaceSuggestions.AsNoTracking().WhereVisibleTo(db.Access, db)
            .FirstOrDefaultAsync(s => s.Id == request.SuggestionId, cancellationToken);
        if (suggestion is null)
            return null;

        var item = (await SuggestionReading.ToItemsAsync(db, users, [suggestion], (time ?? TimeProvider.System).GetUtcNow().UtcDateTime, cancellationToken))[0];
        var proposed = suggestion.Proposed;
        string? Now(string field) => proposed.FirstOrDefault(v => v.Field == field)?.Value;

        // Matches are looked for while there is an answer to give, as the reader, by the requests their own screens send.
        IReadOnlyList<PossibleDuplicateIncidentDto> reports = [];
        IReadOnlyList<SuggestedPlaceDto> places = [];
        if (item.CanAnswer)
        {
            if (suggestion.Kind == InterfaceSuggestionKind.NewReport && db.Access.CanReadIncidents)
                reports = await sender.Send(new FindPossibleDuplicateIncidentsQuery(Now(CallForServiceMessage.CallNumber)), cancellationToken);
            if (db.Access.CanReadLocations)
                places = await PlacesAsync(Now(CallForServiceMessage.Address), Now(CallForServiceMessage.PlaceName), cancellationToken);
        }

        return new SuggestionDto(
            item,
            proposed.Select(v => new SuggestedValueDto(v.Field, v.Value, v.Earlier)).ToList(),
            suggestion.Kind == InterfaceSuggestionKind.ReportChange ? await ReportAsync(suggestion.RecordId!.Value, cancellationToken) : null,
            InterfaceSuggestion.ReasonsFor(suggestion.Kind),
            reports,
            places);
    }

    private async Task<SuggestedReportDto?> ReportAsync(Guid incidentId, CancellationToken cancellationToken)
    {
        // The reader may read every report the call is linked to, or the suggestion would not be here.
        var incident = await db.Incidents.AsNoTracking().WhereVisibleTo(db.Access)
            .Where(i => i.Id == incidentId)
            .Select(i => new { i.Id, i.RecordNumber, i.IncidentNum, i.Status, i.ReviewStatus, i.ContentVersion, i.CFSNum, i.ReportedOnUtc, i.LocationId, i.JurisdictionId })
            .FirstOrDefaultAsync(cancellationToken);
        if (incident is null)
            return null;
        string? address = null;
        if (incident.LocationId is { } locationId
            && await db.LocationReadModels.AsNoTracking().WhereVisibleTo(db.Access).FirstOrDefaultAsync(l => l.Id == locationId, cancellationToken) is { } location)
            address = LocationAddressFormatter.ShortAddress((await LocationAddressFormatter.ToDtosAsync(
                db, user, incident.JurisdictionId, [location], cancellationToken))[0]);
        return new SuggestedReportDto(
            incident.Id, incident.RecordNumber, incident.IncidentNum, incident.Status.ToString(), incident.ReviewStatus, incident.ContentVersion,
            incident.CFSNum, incident.ReportedOnUtc, incident.LocationId, address);
    }

    private async Task<IReadOnlyList<SuggestedPlaceDto>> PlacesAsync(string? address, string? placeName, CancellationToken cancellationToken)
    {
        List<LocationDto> found = [];
        foreach (var term in SuggestedPlaces.Terms(address, placeName))
        {
            var page = await sender.Send(new GetLocationsPageQuery(AddressContains: term, PageSize: MaxPlaces), cancellationToken);
            found.AddRange(page.Items.Where(l => found.All(f => f.Id != l.Id)));
        }
        return found.Take(MaxPlaces)
            .Select(l => new SuggestedPlaceDto(l.Id, l.RecordNumber, LocationAddressFormatter.ShortAddress(l), l.CommonPlaceName))
            .ToList();
    }
}

public sealed class GetIncidentSourcesHandler(IApplicationDbContext db, IUserLookupService users) : IRequestHandler<GetIncidentSourcesQuery, IReadOnlyList<RecordSourceDto>?>
{
    public async Task<IReadOnlyList<RecordSourceDto>?> Handle(GetIncidentSourcesQuery request, CancellationToken cancellationToken)
    {
        if (!await db.Incidents.AsNoTracking().WhereVisibleTo(db.Access).AnyAsync(i => i.Id == request.IncidentId, cancellationToken))
            return null;
        var rows = await db.InterfaceRecordSources.AsNoTracking()
            .Where(s => s.RecordType == InterfaceSuggestion.IncidentRecordType && s.RecordId == request.IncidentId && s.AgencyId == db.Access.AgencyId)
            .OrderBy(s => s.AcceptedUtc).ThenBy(s => s.Id)
            .ToListAsync(cancellationToken);
        var connections = await SuggestionReading.ConnectionNamesAsync(db, rows.Select(r => r.ConnectionId), cancellationToken);
        var names = await users.GetDisplayNamesAsync(
            rows.SelectMany(r => new[] { r.AcceptedByUserId, r.UndoneByUserId ?? Guid.Empty, r.DraftedForUserId ?? Guid.Empty })
                .Where(id => id != Guid.Empty).Distinct(), cancellationToken);
        return rows.Select(r => new RecordSourceDto(
            r.Id, r.MadeRecord, r.Changes.Select(c => c.Field).ToList(), r.ConnectionId, connections.GetValueOrDefault(r.ConnectionId) ?? string.Empty,
            r.MessageId, r.SuggestionId, r.AcceptedByUserId == Guid.Empty ? null : SuggestionReading.NameOf(names, r.AcceptedByUserId), r.AcceptedUtc,
            SuggestionReading.NameOf(names, r.UndoneByUserId), r.UndoneUtc, SuggestionReading.NameOf(names, r.DraftedForUserId))).ToList();
    }
}

/// <summary>What the queue and one suggestion's page read the same way.</summary>
internal static class SuggestionReading
{
    public static async Task<TimeSpan> OverdueAfterAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        TimeSpan.FromMinutes((await InterfaceSettings.ReadAsync(db, agencyId, cancellationToken)).QueueFlagMinutes);

    /// <summary>
    /// How many of the agency's suggestions wait that the reader may not see (D14). A count and nothing else, of the whole agency
    /// whatever the page's filters.
    /// </summary>
    public static async Task<int> WithheldAsync(IApplicationDbContext db, CancellationToken cancellationToken)
    {
        var agencyId = db.Access.AgencyId;
        var all = db.InterfaceSuggestions.AsNoTracking().Where(s => s.AgencyId == agencyId).WhereOpen(db.Access, db);
        var seen = db.InterfaceSuggestions.WhereVisibleTo(db.Access, db);
        return await all.CountAsync(s => !seen.Any(v => v.Id == s.Id), cancellationToken);
    }

    /// <summary>The rows as the queue shows them. Every row is one the reader sees: <see cref="SuggestionScope.WhereVisibleTo"/>.</summary>
    public static async Task<IReadOnlyList<SuggestionListItemDto>> ToItemsAsync(
        IApplicationDbContext db, IUserLookupService users, IReadOnlyList<InterfaceSuggestion> rows, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
            return [];
        var ids = rows.Select(r => r.Id).ToList();
        var open = (await db.InterfaceSuggestions.AsNoTracking().Where(s => ids.Contains(s.Id)).WhereOpen(db.Access, db).Select(s => s.Id)
            .ToListAsync(cancellationToken)).ToHashSet();
        var callIds = rows.Select(r => r.CallId).Distinct().ToList();
        var calls = await db.CallsForService.AsNoTracking().Where(c => callIds.Contains(c.Id))
            .Select(c => new { c.Id, c.CallNumber, c.CallReceivedUtc, c.TypeReceived, c.TypeClosed, c.Address })
            .ToDictionaryAsync(c => c.Id, cancellationToken);
        var incidentIds = rows.Where(r => r.RecordId is not null).Select(r => r.RecordId!.Value).Distinct().ToList();
        var incidents = await db.Incidents.AsNoTracking().WhereVisibleTo(db.Access).Where(i => incidentIds.Contains(i.Id))
            .Select(i => new { i.Id, i.RecordNumber, i.IncidentNum }).ToDictionaryAsync(i => i.Id, cancellationToken);
        var connections = await ConnectionNamesAsync(db, rows.Select(r => r.ConnectionId), cancellationToken);
        var names = await users.GetDisplayNamesAsync(
            rows.SelectMany(r => new[] { r.AnsweredByUserId, r.UndoneByUserId, r.LastRefusedByUserId, r.DraftedForUserId }).OfType<Guid>().Distinct(), cancellationToken);
        var reported = await ReportShownAsync(
            db, rows.Where(r => open.Contains(r.Id) && r.Reason == InterfaceNoDraftReason.ReportMayExist)
                .Select(r => (r.CallId, calls[r.CallId].CallNumber, calls[r.CallId].CallReceivedUtc)).ToList(), cancellationToken);
        var otherShown = await OtherShownAsync(
            db, rows.Where(r => open.Contains(r.Id) && r.Reason is InterfaceNoDraftReason.NumberInUse
                or InterfaceNoDraftReason.CallMayRepeat or InterfaceNoDraftReason.CallAboutChild).ToList(), cancellationToken);
        var overdueAfter = await OverdueAfterAsync(db, rows[0].AgencyId, cancellationToken);

        return rows.Select(r =>
        {
            var call = calls[r.CallId];
            // Named only while the reader can open it: a draft deleted since is not.
            var incident = r.RecordId is { } recordId ? incidents.GetValueOrDefault(recordId) : null;
            return new SuggestionListItemDto(
                r.Id, r.Kind, r.Status, open.Contains(r.Id), r.Revision, r.ConnectionId, connections.GetValueOrDefault(r.ConnectionId) ?? string.Empty,
                call.Id, call.CallNumber, call.CallReceivedUtc, call.TypeClosed ?? call.TypeReceived, call.Address,
                incident?.Id, incident?.RecordNumber, incident?.IncidentNum, r.Proposed.Select(v => v.Field).ToList(), r.MadeUtc, r.RefreshedUtc,
                open.Contains(r.Id) && nowUtc - r.MadeUtc > overdueAfter,
                r.LastRefusal, NameOf(names, r.LastRefusedByUserId), r.LastRefusedUtc,
                r.Rejection, NameOf(names, r.AnsweredByUserId), r.AnsweredUtc, NameOf(names, r.UndoneByUserId), r.UndoneUtc,
                open.Contains(r.Id) ? ShownReason(r.Reason, reported.Contains(r.CallId), otherShown.Contains(r.Id)) : null,
                NameOf(names, r.DraftedForUserId));
        }).ToList();
    }

    /// <summary>
    /// Why the engine did not answer it, as the queue says it. What it says of a report a change is for is shown only to who may read that
    /// report, as the suggestion is. A report the reader may not see is not hinted at: it reads as an officer who could not
    /// start it, which is an everyday reason, and both as <see cref="InterfaceNoDraftReason.NotMade"/>, which says neither. So the queue
    /// tells nothing of a colleague's access either. The same holds for a number another report has, for a call that may repeat another and for
    /// a call about a child the report is linked to beside this one (PR 22): each is said only to who may see that other report or call
    /// (<paramref name="otherShown"/>).
    /// </summary>
    private static InterfaceNoDraftReason? ShownReason(InterfaceNoDraftReason? reason, bool reportShown, bool otherShown) => reason switch
    {
        InterfaceNoDraftReason.OfficerCannotStart or InterfaceNoDraftReason.UploaderCannotChange => InterfaceNoDraftReason.NotMade,
        InterfaceNoDraftReason.ReportMayExist when !reportShown => InterfaceNoDraftReason.NotMade,
        InterfaceNoDraftReason.NumberInUse or InterfaceNoDraftReason.CallMayRepeat or InterfaceNoDraftReason.CallAboutChild when !otherShown =>
            InterfaceNoDraftReason.NotMade,
        _ => reason,
    };

    /// <summary>
    /// Of the suggestions the engine left because another report has the corrected number, because the call may repeat another, or because
    /// this call or another of the report's is about a child, those of which the reader may see such a report or such a call, as things
    /// stand now. One they may not see is not hinted at. Few rows carry such a reason, so each is asked by itself.
    /// </summary>
    private static async Task<IReadOnlySet<Guid>> OtherShownAsync(
        IApplicationDbContext db, IReadOnlyList<InterfaceSuggestion> rows, CancellationToken cancellationToken)
    {
        var shown = new HashSet<Guid>();
        foreach (var row in rows)
        {
            var call = await db.CallsForService.AsNoTracking().FirstOrDefaultAsync(c => c.Id == row.CallId, cancellationToken);
            if (call is null)
                continue;
            if (row.Reason == InterfaceNoDraftReason.CallMayRepeat)
            {
                var others = call.OfficerUserId is { } officerId ? await CallDraftMaker.RepeatedCallsAsync(db, call, officerId, cancellationToken) : [];
                if (others.Count > 0 && await db.CallsForService.AsNoTracking().WhereVisibleTo(db.Access, db).AnyAsync(c => others.Contains(c.Id), cancellationToken))
                    shown.Add(row.Id);
                continue;
            }
            if (row is { Reason: InterfaceNoDraftReason.CallAboutChild, RecordId: { } ofReport })
            {
                if (await CallsAboutAChild.Of(db.CallsForService.AsNoTracking().WhereVisibleTo(db.Access, db), db, db.Access.AgencyId, row.CallId, ofReport)
                        .AnyAsync(cancellationToken))
                    shown.Add(row.Id);
                continue;
            }
            if (row.RecordId is not { } reportId || !db.Access.CanReadIncidents
                || row.Proposed.FirstOrDefault(v => v.Field == CallForServiceMessage.CallNumber)?.Value is not { } number)
                continue;
            var holders = await CallNumberHolders.OfAsync(db, call, reportId, number, cancellationToken);
            if (holders.Count > 0 && await db.Incidents.AsNoTracking().WhereVisibleTo(db.Access).AnyAsync(i => holders.Contains(i.Id), cancellationToken))
                shown.Add(row.Id);
        }
        return shown;
    }

    /// <summary>
    /// Of the calls the engine made no draft of because a report of them may exist, those of which the reader may see such a report: one
    /// linked to the call, which who sees the call may read (D11) unless it was deleted and they may not see deleted reports, or one that has
    /// its number. A report they may not see is not hinted at.
    /// </summary>
    private static async Task<IReadOnlySet<Guid>> ReportShownAsync(
        IApplicationDbContext db, IReadOnlyList<(Guid Id, string Number, DateTime ReceivedUtc)> calls, CancellationToken cancellationToken)
    {
        if (calls.Count == 0)
            return new HashSet<Guid>();
        var ids = calls.Select(c => c.Id).ToList();
        var seesDeleted = db.Access.CanSeeDeletedOwner(RestrictableRecordTypes.Incident);
        var shown = (await db.CallIncidentLinks.AsNoTracking()
                .Where(l => ids.Contains(l.CallId) && (seesDeleted || db.Incidents.Any(i => i.Id == l.IncidentId)))
                .Select(l => l.CallId).Distinct().ToListAsync(cancellationToken))
            .ToHashSet();
        if (!db.Access.CanReadIncidents)
            return shown;
        var numbers = calls.Select(c => CallReportMatch.KeyOf(c.Number)).Distinct().ToList();
        var agencyId = db.Access.AgencyId;
        var reports = await db.Incidents.AsNoTracking().WhereVisibleTo(db.Access).Where(i => i.AgencyId == agencyId).WhereNumberedAs(numbers)
            .Select(i => new { i.CFSNum, At = i.ReportedOnUtc ?? i.CreatedAt }).ToListAsync(cancellationToken);
        shown.UnionWith(calls.Where(c => reports.Any(r => CallReportMatch.KeyOf(r.CFSNum) == CallReportMatch.KeyOf(c.Number) && CallReportMatch.AboutWhen(r.At, c.ReceivedUtc)))
            .Select(c => c.Id));
        return shown;
    }

    public static Task<Dictionary<Guid, string>> ConnectionNamesAsync(IApplicationDbContext db, IEnumerable<Guid> connectionIds, CancellationToken cancellationToken)
    {
        var ids = connectionIds.Distinct().ToList();
        return db.InterfaceConnections.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
    }

    public static string? NameOf(IReadOnlyDictionary<Guid, string> names, Guid? userId) =>
        userId is { } id ? names.GetValueOrDefault(id) ?? "A former user" : null;
}

/// <summary>What to ask the location index for when dispatch says where a call was, as the place picker asks (<c>addressSearch.ts</c>).</summary>
internal static class SuggestedPlaces
{
    /// <summary>
    /// The address as sent, then its number and bare street name (the index keeps a direction and a street type apart from the name),
    /// then the place's own name; each once.
    /// </summary>
    public static IReadOnlyList<string> Terms(string? address, string? placeName)
    {
        List<string> terms = [];
        if (address?.Trim() is { Length: > 0 } text)
        {
            terms.Add(text);
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            var number = words.Count > 1 && char.IsAsciiDigit(words[0][0]) && words[0].All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? words[0] : null;
            var street = number is null ? words : words[1..];
            if (street.Count > 1 && AddressWords.DirectionForms(street[0]).Count > 0)
                street = street[1..];
            if (street.Count > 1 && AddressWords.DirectionForms(street[^1]).Count > 0)
                street = street[..^1];
            if (street.Count > 1 && AddressWords.StreetTypeForms(street[^1]).Count > 0)
                street = street[..^1];
            terms.Add(string.Join(' ', number is null ? street : [number, .. street]));
        }
        if (placeName?.Trim() is { Length: > 0 } place)
            terms.Add(place);
        return terms.Select(t => t.Length > MaxTermLength ? t[..MaxTermLength] : t).Where(t => t.Length >= 2)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private const int MaxTermLength = 200;
}
