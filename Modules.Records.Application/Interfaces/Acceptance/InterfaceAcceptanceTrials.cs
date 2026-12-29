using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Application.Officers;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Acceptance;

// Trying a kind first (roadmap 1G.0 PR 23, automatic acceptance, A10 and A11): the look back over what people answered in the last 90 days, and the result of
// a trial. Both read and change nothing. Both are of the suggestions the reader may see, so neither tells of a record they may not.

/// <summary>How many the rule would have left to a person for one reason.</summary>
/// <param name="Reason">
/// Why. What stands on another report or call, or on what an officer or an uploader may do, is <see cref="InterfaceNoDraftReason.NotMade"/> whoever reads: said
/// apart, it could tell of a record the reader may not see.
/// </param>
public sealed record InterfaceAcceptanceReasonCountDto(InterfaceNoDraftReason Reason, int Count);

/// <summary>One suggestion the rule would have accepted and a person did not, as it came.</summary>
/// <param name="PersonDid">One of <see cref="InterfaceAcceptancePersonDid"/>: they changed what it proposed, or rejected it (or took it back since).</param>
public sealed record InterfaceAcceptanceDisagreementDto(
    Guid SuggestionId, Guid CallId, string CallNumber, DateTime CallReceivedUtc, Guid? IncidentId, long? RecordNumber, string? IncidentNum,
    string PersonDid, DateTime? AnsweredUtc) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects()
    {
        yield return AuditSubject.ById(AuditSubjects.InterfaceSuggestion, SuggestionId);
        yield return AuditSubject.ById(AuditSubjects.CallForService, CallId);
        if (IncidentId is { } incidentId)
            yield return new AuditSubject(AuditSubjects.Incident, incidentId, RecordNumber);
    }
}

/// <summary>
/// What a kind's rule would have done, against what people did (A10, A11). Of the suggestions the reader may see. One left with nothing said is in no count and
/// no list (the specification, "Counts never tell of a court order").
/// </summary>
/// <param name="Considered">How many were asked of the rule and counted here.</param>
/// <param name="NotReached">Answered in the time and not asked: the look back takes the latest <see cref="LookBack.Most"/>.</param>
/// <param name="WouldAccept">Of those, how many the rule would have accepted: <paramref name="Same"/>, <paramref name="Changed"/>, <paramref name="Rejected"/> and <paramref name="Unanswered"/> together.</param>
/// <param name="Same">The person did the same.</param>
/// <param name="Changed">The person accepted it with a value of their own.</param>
/// <param name="Rejected">The person rejected it, or accepted it and took it back.</param>
/// <param name="Unanswered">Nobody has answered it yet; always 0 of a look back.</param>
/// <param name="LeftToPerson">How many it would have left, by reason.</param>
/// <param name="Disagreements">Those a person changed or rejected, the latest answered first; one page.</param>
/// <param name="NotAsked">What this could not ask or judged as things stand today, in plain sentences.</param>
public sealed record InterfaceAcceptanceTriedDto(
    string Kind, DateTime FromUtc, DateTime ToUtc, int Considered, int NotReached, int WouldAccept, int Same, int Changed, int Rejected, int Unanswered,
    IReadOnlyList<InterfaceAcceptanceReasonCountDto> LeftToPerson, IReadOnlyList<InterfaceAcceptanceDisagreementDto> Disagreements, int DisagreementsTotal,
    int PageNumber, int PageSize, IReadOnlyList<string> NotAsked) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Disagreements.SelectMany(d => d.GetAuditSubjects());
}

/// <summary>
/// Runs a kind's rule over the connection's suggestions of that kind that people answered in the last 90 days, each judged as of its answer (A11). For who sets a
/// connection up or turns a kind on (<c>interface.configure</c> or <c>interface.activate</c>).
/// </summary>
/// <param name="Options">The options to try; one left out is as the rule has it, or its default.</param>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.List)]
public sealed record LookBackOnAcceptanceQuery(Guid ConnectionId, [property: AuditKeep] string Kind, IReadOnlyDictionary<string, int>? Options = null)
    : IRequest<InterfaceAcceptanceTriedDto>;

/// <summary>What a kind on trial decided in the last 90 days, and what people did with it (A10). For who may run the look back.</summary>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.List)]
public sealed record GetAcceptanceTrialQuery(Guid ConnectionId, [property: AuditKeep] string Kind, int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize)
    : IRequest<InterfaceAcceptanceTriedDto>;

public sealed class LookBackOnAcceptanceValidator : AbstractValidator<LookBackOnAcceptanceQuery>
{
    public LookBackOnAcceptanceValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.Kind).NotEmpty().MaximumLength(InterfaceConnectionAcceptance.KindMaxLength);
    }
}

public sealed class GetAcceptanceTrialValidator : AbstractValidator<GetAcceptanceTrialQuery>
{
    public GetAcceptanceTrialValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.Kind).NotEmpty().MaximumLength(InterfaceConnectionAcceptance.KindMaxLength);
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
    }
}

/// <summary>What the two ways of trying a kind share.</summary>
internal static class AcceptanceTried
{
    public static readonly TimeSpan Over = TimeSpan.FromDays(90);

    /// <summary>The connection and the kind, for a reader who may set either.</summary>
    public static async Task<(InterfaceConnection Connection, InterfaceAcceptanceKind Kind)> FindAsync(
        IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, Guid connectionId, string kind, CancellationToken cancellationToken)
    {
        if (!currentUser.HasPermission(Permissions.InterfaceConfigure) && !currentUser.HasPermission(Permissions.InterfaceActivate))
            throw new UnauthorizedAccessException("Trying a kind of incoming data needs the permission to set connections up or to turn them on.");
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await db.InterfaceConnections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == connectionId && c.AgencyId == agencyId, cancellationToken)
                         ?? throw new InvalidOperationException(InterfaceConnectionRules.NotFound);
        return (connection, InterfaceAcceptanceRules.RequireKind(kind));
    }

    /// <summary>A reason as it is counted for any reader (<see cref="InterfaceAcceptanceReasonCountDto"/>).</summary>
    public static InterfaceNoDraftReason Told(InterfaceNoDraftReason reason) => reason switch
    {
        InterfaceNoDraftReason.OfficerCannotStart or InterfaceNoDraftReason.UploaderCannotChange or InterfaceNoDraftReason.ReportMayExist
            or InterfaceNoDraftReason.NumberInUse or InterfaceNoDraftReason.CallMayRepeat or InterfaceNoDraftReason.CallAboutChild => InterfaceNoDraftReason.NotMade,
        _ => reason,
    };

    public static IReadOnlyList<InterfaceAcceptanceReasonCountDto> ByReason(IEnumerable<(InterfaceNoDraftReason Reason, int Count)> left) =>
        [.. left.GroupBy(l => Told(l.Reason)).Select(g => new InterfaceAcceptanceReasonCountDto(g.Key, g.Sum(l => l.Count)))
            .OrderByDescending(r => r.Count).ThenBy(r => r.Reason)];

    /// <summary>The suggestions as the list names them: the call's number, and the report's to who may see it (the reader sees every one of these calls).</summary>
    public static async Task<IReadOnlyList<InterfaceAcceptanceDisagreementDto>> ListAsync(
        IApplicationDbContext db, IUserLookupService users, IReadOnlyList<(InterfaceSuggestion Suggestion, string Did)> rows, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var items = await SuggestionReading.ToItemsAsync(db, users, [.. rows.Select(r => r.Suggestion)], nowUtc, cancellationToken);
        return [.. items.Zip(rows, (item, row) => new InterfaceAcceptanceDisagreementDto(
            item.Id, item.CallId, item.CallNumber, item.CallReceivedUtc, item.IncidentId, item.RecordNumber, item.IncidentNum, row.Did, item.AnsweredUtc))];
    }
}

public sealed class GetAcceptanceTrialHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IUserLookupService users, TimeProvider clock)
    : IRequestHandler<GetAcceptanceTrialQuery, InterfaceAcceptanceTriedDto>
{
    public async Task<InterfaceAcceptanceTriedDto> Handle(GetAcceptanceTrialQuery request, CancellationToken cancellationToken)
    {
        var (connection, kind) = await AcceptanceTried.FindAsync(db, tenant, currentUser, request.ConnectionId, request.Kind, cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        var from = now - AcceptanceTried.Over;
        var onTrial = db.InterfaceAcceptanceDecisions.AsNoTracking().Where(d =>
            d.ConnectionId == connection.Id && d.AgencyId == connection.AgencyId && d.Kind == kind.Key && d.Position == nameof(InterfaceAcceptancePosition.Trial));
        var visible = db.InterfaceSuggestions.AsNoTracking().WhereVisibleTo(db.Access, db);
        // Each suggestion once, by the latest word on it: dispatch sent the call again, and the engine decided again.
        var latest = onTrial.Where(d => d.DecidedUtc >= from && !onTrial.Any(l => l.SuggestionId == d.SuggestionId && l.DecidedUtc > d.DecidedUtc)
                                        && visible.Any(s => s.Id == d.SuggestionId));
        var counts = await latest.GroupBy(d => new { d.Outcome, d.Reason, d.PersonDid })
            .Select(g => new { g.Key.Outcome, g.Key.Reason, g.Key.PersonDid, Count = g.Count() }).ToListAsync(cancellationToken);
        var would = counts.Where(c => c.Outcome == InterfaceAcceptanceOutcomes.WouldAccept).ToList();
        int Did(string? did) => would.Where(c => c.PersonDid == did).Sum(c => c.Count);

        var against = latest.Where(d => d.Outcome == InterfaceAcceptanceOutcomes.WouldAccept
                                        && (d.PersonDid == InterfaceAcceptancePersonDid.Changed || d.PersonDid == InterfaceAcceptancePersonDid.Rejected))
            .OrderByDescending(d => d.PersonAnsweredUtc).ThenBy(d => d.Id);
        var (rows, total, page) = await against.ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
        var ids = rows.Select(r => r.SuggestionId).ToList();
        var suggestions = await db.InterfaceSuggestions.AsNoTracking().WhereVisibleTo(db.Access, db).Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, cancellationToken);
        return new InterfaceAcceptanceTriedDto(
            kind.Key, from, now, counts.Sum(c => c.Count), NotReached: 0, would.Sum(c => c.Count), Did(InterfaceAcceptancePersonDid.Same),
            Did(InterfaceAcceptancePersonDid.Changed), Did(InterfaceAcceptancePersonDid.Rejected), Did(null),
            AcceptanceTried.ByReason(counts.Where(c => c.Outcome == InterfaceAcceptanceOutcomes.Left)
                .Select(c => (Enum.TryParse<InterfaceNoDraftReason>(c.Reason, out var reason) ? reason : InterfaceNoDraftReason.NotMade, c.Count))),
            await AcceptanceTried.ListAsync(db, users, [.. rows.Where(r => suggestions.ContainsKey(r.SuggestionId)).Select(r => (suggestions[r.SuggestionId], r.PersonDid!))], now, cancellationToken),
            total, page, request.PageSize,
            ["Each was decided as the report stood when it came. A correction is compared with the report as it stands, so one the rule did not write is not built on by the next."]);
    }
}

public sealed class LookBackOnAcceptanceHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IUserLookupService users, OfficersOfRecordWriter officers,
    IUserRecordAccess userAccess, CallChangeApplier corrections, TimeProvider clock)
    : IRequestHandler<LookBackOnAcceptanceQuery, InterfaceAcceptanceTriedDto>
{
    public async Task<InterfaceAcceptanceTriedDto> Handle(LookBackOnAcceptanceQuery request, CancellationToken cancellationToken)
    {
        var (connection, kind) = await AcceptanceTried.FindAsync(db, tenant, currentUser, request.ConnectionId, request.Kind, cancellationToken);
        var stands = await db.InterfaceConnectionAcceptances.AsNoTracking()
            .Where(r => r.ConnectionId == connection.Id && r.AgencyId == connection.AgencyId && r.Kind == kind.Key).Select(r => r.OptionsJson).FirstOrDefaultAsync(cancellationToken);
        var options = kind.Canonical(request.Options, stands, out var problem)
                      ?? throw new DomainException(InterfaceAcceptanceRules.OptionsCode, problem!);
        var now = clock.GetUtcNow().UtcDateTime;
        var from = now - AcceptanceTried.Over;

        var answered = db.InterfaceSuggestions.AsNoTracking().WhereVisibleTo(db.Access, db)
            .Where(s => s.ConnectionId == connection.Id && s.Kind == kind.Answers && s.AnsweredByUserId != null && s.AnsweredUtc >= from
                        && (s.Status == InterfaceSuggestionStatus.Accepted || s.Status == InterfaceSuggestionStatus.Rejected || s.Status == InterfaceSuggestionStatus.Undone));
        var total = await answered.CountAsync(cancellationToken);
        // The earliest answered first: what the rule would have made before decides about what came after, as it does live.
        var rows = (await answered.OrderByDescending(s => s.AnsweredUtc).ThenBy(s => s.Id).Take(LookBack.Most).ToListAsync(cancellationToken))
            .OrderBy(s => s.AnsweredUtc).ThenBy(s => s.Id).ToList();
        var judge = new LookBack(db, officers, userAccess, corrections, kind, kind.ReadOptions(options));
        var judged = kind.Answers == InterfaceSuggestionKind.NewReport
            ? await judge.DraftsAsync(rows, connection, cancellationToken)
            : await judge.CorrectionsAsync(rows, connection, cancellationToken);

        var would = judged.Where(j => j.Left is null).ToList();
        int Did(string did) => would.Count(j => j.Did == did);
        var against = would.Where(j => j.Did != InterfaceAcceptancePersonDid.Same).OrderByDescending(j => j.Suggestion.AnsweredUtc).ThenBy(j => j.Suggestion.Id).ToList();
        return new InterfaceAcceptanceTriedDto(
            kind.Key, from, now, judged.Count, total - rows.Count, would.Count, Did(InterfaceAcceptancePersonDid.Same),
            Did(InterfaceAcceptancePersonDid.Changed), Did(InterfaceAcceptancePersonDid.Rejected), Unanswered: 0,
            AcceptanceTried.ByReason(judged.Where(j => j.Left is not null).Select(j => (j.Left!.Value, 1))),
            await AcceptanceTried.ListAsync(db, users, [.. against.Take(ListPaging.MaxPageSize).Select(j => (j.Suggestion, j.Did))], now, cancellationToken),
            against.Count, PageNumber: 1, ListPaging.MaxPageSize, LookBack.NotAsked(kind));
    }
}

/// <summary>
/// The rule of a kind asked of suggestions people answered already, each as of its answer (A11; the attack, M8): what the answer itself made or changed is left out,
/// a call's age is measured to when it came, and a correction is compared with what the report said before it. The conditions are those of
/// <see cref="CallDraftMaker"/> and <see cref="CallChangeApplier"/>, in their order; what cannot be known any more is in <see cref="NotAsked"/>.
/// </summary>
internal sealed class LookBack(
    IApplicationDbContext db, OfficersOfRecordWriter officers, IUserRecordAccess userAccess, CallChangeApplier corrections, InterfaceAcceptanceKind kind,
    IReadOnlyDictionary<string, int> options)
{
    /// <summary>The most suggestions one look back asks about, the latest answered: it answers a person who waits.</summary>
    public const int Most = 500;

    /// <param name="Left">Why the rule would have left it to a person; null when it would have accepted it.</param>
    internal sealed record Judged(InterfaceSuggestion Suggestion, InterfaceNoDraftReason? Left, string Did);

    public static IReadOnlyList<string> NotAsked(InterfaceAcceptanceKind kind) => kind.Answers == InterfaceSuggestionKind.NewReport
        ?
        [
            "What an officer may do is read as it is today, not as it was then.",
            "A call number or time that somebody changed on the report since then counts as changed by the person who accepted it.",
        ]
        :
        [
            "Whether the report was being edited, in review, approved or finished then is not known any more.",
            "A restriction is read as it is today, so one lifted since is not seen.",
            "A correction somebody rejected is compared with the report as it is today.",
        ];

    public async Task<List<Judged>> DraftsAsync(IReadOnlyList<InterfaceSuggestion> rows, InterfaceConnection connection, CancellationToken cancellationToken)
    {
        List<Judged> judged = [];
        if (rows.Count == 0)
            return judged;
        var agencyId = connection.AgencyId;
        var draftDays = TimeSpan.FromDays((await InterfaceSettings.ReadAsync(db, agencyId, cancellationToken)).CallDraftDays);
        var callIds = rows.Select(r => r.CallId).Distinct().ToList();
        var calls = await db.CallsForService.AsNoTracking().Where(c => callIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, cancellationToken);
        // Every report counts, whoever may see it, as the engine has it: what of it is told is one neutral reason.
        var links = (await db.CallIncidentLinks.AsNoTracking().Where(l => callIds.Contains(l.CallId) && l.AgencyId == agencyId)
            .Select(l => new { l.CallId, l.IncidentId, l.LinkedAtUtc }).ToListAsync(cancellationToken)).ToLookup(l => l.CallId);
        var reportIds = rows.Select(r => r.RecordId).OfType<Guid>().Concat(links.SelectMany(l => l).Select(l => l.IncidentId)).Distinct().ToList();
        var reports = await db.Incidents.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking().Where(i => reportIds.Contains(i.Id) && i.AgencyId == agencyId)
            .ToDictionaryAsync(i => i.Id, cancellationToken);
        var keys = calls.Values.Select(c => CallReportMatch.KeyOf(c.CallNumber)).Distinct().ToList();
        var numbered = (await db.Incidents.AsNoTracking().Where(i => i.JurisdictionId == connection.JurisdictionId && i.AgencyId == agencyId).WhereNumberedAs(keys)
            .Select(i => new { i.Id, i.CFSNum, i.CreatedAt, At = i.ReportedOnUtc ?? i.CreatedAt }).ToListAsync(cancellationToken))
            .ToLookup(i => CallReportMatch.KeyOf(i.CFSNum));
        Dictionary<Guid, (bool MayWrite, RecordAccess Access)> asked = [];
        List<(CallForService Call, Guid OfficerId)> made = [];

        foreach (var row in rows)
        {
            if (!calls.TryGetValue(row.CallId, out var call))
                continue;
            // Another report stood on the call by then: it was settled, and the engine says nothing of such a call.
            var before = links[call.Id].Where(l => l.IncidentId != row.RecordId && l.LinkedAtUtc < row.AnsweredUtc)
                .Select(l => reports.GetValueOrDefault(l.IncidentId)).OfType<Incident>().ToList();
            if (before.Exists(i => !i.IsDeleted && i.Status != RecordStatus.Voided))
                continue;
            var left = before.Count > 0 ? InterfaceNoDraftReason.ReportMayExist
                : row.MadeUtc - call.CallReceivedUtc > draftDays ? InterfaceNoDraftReason.CallTooOld
                : numbered[CallReportMatch.KeyOf(call.CallNumber)].Any(i => i.Id != row.RecordId && i.CreatedAt < row.AnsweredUtc && CallReportMatch.AboutWhen(i.At, call.CallReceivedUtc))
                    ? InterfaceNoDraftReason.ReportMayExist
                : (InterfaceNoDraftReason?)null;
            left ??= call.OfficerUserId is not { } officerId || officerId == Guid.Empty ? InterfaceNoDraftReason.OfficerNotMatched
                : !await CanStartAsync(officerId, call) ? InterfaceNoDraftReason.OfficerCannotStart
                : await RepeatsAsync(call, officerId) ? InterfaceNoDraftReason.CallMayRepeat
                : null;
            if (left is null)
                made.Add((call, call.OfficerUserId!.Value));
            var report = row.RecordId is { } id ? reports.GetValueOrDefault(id) : null;
            judged.Add(new(row, left,
                row.Status != InterfaceSuggestionStatus.Accepted || report is not { IsDeleted: false } ? InterfaceAcceptancePersonDid.Rejected
                : SaysAll(SuggestedFieldsOfReport.Of(report), row.Proposed.Where(v => v.Field is CallForServiceMessage.CallNumber or CallForServiceMessage.ReceivedAt))
                    ? InterfaceAcceptancePersonDid.Same
                    : InterfaceAcceptancePersonDid.Changed));
        }
        return judged;

        async Task<bool> CanStartAsync(Guid officerId, CallForService call)
        {
            if (!asked.TryGetValue(officerId, out var officer))
                asked[officerId] = officer = (
                    await officers.MayWriteReportsAsync(db, connection.JurisdictionId, agencyId, officerId, cancellationToken) is not null,
                    await userAccess.ForAsync(agencyId, officerId, cancellationToken));
            return officer.MayWrite && officer.Access.CanReadIncidents && await officer.Access.SeesUnlinkedCallAsync(db, call, cancellationToken);
        }

        async Task<bool> RepeatsAsync(CallForService call, Guid officerId) =>
            made.Exists(m => m.OfficerId == officerId && m.Call.Id != call.Id && (m.Call.CallReceivedUtc - call.CallReceivedUtc).Duration() <= CallDraftMaker.RepeatWithin
                             && CallDraftMaker.SameAddress(m.Call.Address, m.Call.City, call.Address, call.City))
            || (await CallDraftMaker.RepeatedCallsAsync(db, call, officerId, cancellationToken)).Count > 0;
    }

    public async Task<List<Judged>> CorrectionsAsync(IReadOnlyList<InterfaceSuggestion> rows, InterfaceConnection connection, CancellationToken cancellationToken)
    {
        List<Judged> judged = [];
        if (rows.Count == 0)
            return judged;
        var agencyId = connection.AgencyId;
        var (ids, callIds) = (rows.Select(r => r.Id).ToList(), rows.Select(r => r.CallId).Distinct().ToList());
        var reportIds = rows.Select(r => r.RecordId).OfType<Guid>().Distinct().ToList();
        var calls = await db.CallsForService.AsNoTracking().Where(c => callIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, cancellationToken);
        var reports = await db.Incidents.AsNoTracking().Where(i => reportIds.Contains(i.Id) && i.AgencyId == agencyId).ToDictionaryAsync(i => i.Id, cancellationToken);
        var marks = (await db.RestrictedRecords.AsNoTracking().Where(r => reportIds.Contains(r.RecordId) && r.AgencyId == agencyId)
            .Select(r => new { r.RecordId, r.Restrictions }).ToListAsync(cancellationToken)).ToLookup(r => r.RecordId, r => r.Restrictions);
        var sources = (await db.InterfaceRecordSources.AsNoTracking().Where(s => reportIds.Contains(s.RecordId) && s.AgencyId == agencyId && !s.MadeRecord)
            .ToListAsync(cancellationToken)).ToList();
        var ofSuggestion = sources.ToDictionary(s => s.SuggestionId);
        var others = (await db.InterfaceSuggestions.IgnoreQueryFilters([QueryFilterNames.KnownNames]).AsNoTracking()
            .Where(s => s.AgencyId == agencyId && s.RecordId != null && reportIds.Contains(s.RecordId.Value) && s.Kind != InterfaceSuggestionKind.NewReport
                        && s.Status != InterfaceSuggestionStatus.Waiting && s.Status != InterfaceSuggestionStatus.BeingAccepted && s.Status != InterfaceSuggestionStatus.Withdrawn)
            .ToListAsync(cancellationToken)).ToLookup(s => s.RecordId!.Value);
        var messageIds = rows.Select(r => r.MessageId).Distinct().ToList();
        var uploaders = await db.InterfaceMessages.AsNoTracking().Where(m => messageIds.Contains(m.Id) && m.AgencyId == agencyId)
            .Select(m => new { m.Id, m.ReceivedByUserId }).ToDictionaryAsync(m => m.Id, m => m.ReceivedByUserId, cancellationToken);
        Dictionary<Guid, bool> mayChange = [];
        List<(Guid ReportId, Guid CallId, DateTime At)> made = [];

        foreach (var row in rows)
        {
            if (row.RecordId is not { } reportId || !reports.TryGetValue(reportId, out var report) || !calls.TryGetValue(row.CallId, out var call))
                continue;
            // One a court order closed since: nothing is said of it here either.
            if (marks[reportId].Any(m => (m & CallChangeApplier.ClosedByOrder) != 0))
                continue;
            var source = ofSuggestion.GetValueOrDefault(row.Id);
            if (source?.HasUnknownField == true)
                continue;
            var changes = source?.Changes ?? [];
            var before = SuggestedFieldsOfReport.Of(report).PutBack(changes);
            var after = before.PutBack(changes.Select(c => c with { Before = c.After }));
            var proposed = row.Proposed;
            // The report said it already: there was nothing to correct.
            var place = proposed.Any(v => CallSuggestionWriter.PlaceFields.Contains(v.Field));
            var toWrite = place ? [] : proposed.Where(v => !before.Says(v.Field, v.Value)).ToList();
            if (!place && toWrite.Count == 0)
                continue;
            var left = place ? InterfaceNoDraftReason.PlaceToChoose
                : !kind.AnswersAll(row.Kind, proposed.Select(v => v.Field)) ? InterfaceNoDraftReason.NotMade
                : await LeftAsync(row, report, call, before, toWrite);
            if (left is null)
                made.Add((reportId, row.CallId, row.AnsweredUtc!.Value));
            judged.Add(new(row, left,
                row.Status != InterfaceSuggestionStatus.Accepted ? InterfaceAcceptancePersonDid.Rejected
                : SaysAll(after, toWrite) ? InterfaceAcceptancePersonDid.Same
                : InterfaceAcceptancePersonDid.Changed));
        }
        return judged;

        async Task<InterfaceNoDraftReason?> LeftAsync(
            InterfaceSuggestion row, Incident report, CallForService call, SuggestedFieldsOfReport before, List<InterfaceProposedValue> toWrite)
        {
            var at = row.AnsweredUtc!.Value;
            if (marks[report.Id].Any(m => m != 0))
                return InterfaceNoDraftReason.ReportRestricted;
            if (await CallsAboutAChild.Of(db.CallsForService, db, agencyId, row.CallId, report.Id).AnyAsync(cancellationToken))
                return InterfaceNoDraftReason.CallAboutChild;
            if (toWrite.Exists(v => !before.Says(v.Field, v.Earlier)))
                return InterfaceNoDraftReason.ReportDiffers;
            // What people had answered about this report by then, the latest first; one taken back after that stood as accepted.
            var earlier = others[report.Id].Where(s => s.Id != row.Id && s.AnsweredUtc < at).OrderByDescending(s => s.AnsweredUtc).ToList();
            if (earlier.Exists(s => s.Status != InterfaceSuggestionStatus.Accepted && !(s.Status == InterfaceSuggestionStatus.Undone && s.UndoneUtc > at))
                || toWrite.Exists(v => earlier.Where(s => s.Kind == InterfaceSuggestionKind.ReportChange).SelectMany(s => s.Proposed).FirstOrDefault(p => p.Field == v.Field) is { } last
                                       && !before.Says(last.Field, last.Value)))
                return InterfaceNoDraftReason.DecidedBefore;
            if (!uploaders.TryGetValue(row.MessageId, out var uploader) || (uploader is { } by && !await MayChangeAsync(by)))
                return InterfaceNoDraftReason.UploaderCannotChange;
            var after = toWrite.Aggregate(before, (held, v) => held.With(v));
            if (after.ReportedOnUtc > at)
                return InterfaceNoDraftReason.ValueNotValid;
            if (before.ReportedOnUtc is { } was && after.ReportedOnUtc is { } willBe
                && (willBe - was).Duration() > TimeSpan.FromHours(options[InterfaceAcceptanceRegistry.LargestTimeChangeHours]))
                return InterfaceNoDraftReason.LargeChange;
            if (toWrite.Exists(v => v.Field == CallForServiceMessage.CallNumber)
                && (await CallNumberHolders.OfAsync(db, call, report.Id, after.CallNumber, cancellationToken)).Count > 0)
                return InterfaceNoDraftReason.NumberInUse;
            var since = at - CallChangeApplier.OftenWithin;
            var byItself = others[report.Id].Where(s => s.CallId == row.CallId && s.AnsweredByUserId is null).Select(s => s.Id).ToHashSet();
            var taken = made.Count(m => m.ReportId == report.Id && m.CallId == row.CallId && m.At >= since)
                        + sources.Count(s => byItself.Contains(s.SuggestionId) && s.AcceptedUtc >= since && s.AcceptedUtc < at && (s.UndoneUtc is null || s.UndoneUtc > at));
            return taken >= CallChangeApplier.CorrectionsBeforeOften ? InterfaceNoDraftReason.CorrectedOften : null;
        }

        async Task<bool> MayChangeAsync(Guid userId)
        {
            if (!mayChange.TryGetValue(userId, out var may))
                mayChange[userId] = may = await corrections.UploaderMayChangeAsync(connection.JurisdictionId, agencyId, userId, cancellationToken);
            return may;
        }
    }

    private static bool SaysAll(SuggestedFieldsOfReport report, IEnumerable<InterfaceProposedValue> values) =>
        values.Where(v => v.Value is not null).All(v => report.Says(v.Field, v.Value));
}
