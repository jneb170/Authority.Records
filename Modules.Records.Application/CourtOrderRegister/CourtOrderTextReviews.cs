using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// The texts of records that stay which may speak of the person a confirmed order removes (roadmap 1.20 PR 5a, D23), each with the
/// places that look like them marked. A person reads every one: no code can find somebody in prose. It is a view of the order, and
/// the audit row names nothing else (D21, and the owner's ruling on Q9).
/// </summary>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.View, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record GetCourtOrderTextReviewQuery(Guid Id) : IRequest<CourtOrderTextReviewDto>;

/// <param name="ScopeVersion">The confirmed scope the texts were found for, which each decision names.</param>
/// <param name="HiddenUnread">Texts nobody has decided and the caller may not open: somebody who may has to read them.</param>
public sealed record CourtOrderTextReviewDto(Guid ScopeVersion, int HiddenUnread, IReadOnlyList<CourtOrderTextDto> Texts);

/// <param name="Line">The place on the order's page of the line whose record the text may speak of.</param>
/// <param name="Store">The table and, in <paramref name="Field"/>, the column of the text: the screen names them in words.</param>
/// <param name="Records">The records it belongs to, by table and id.</param>
/// <param name="Digest">Says which text was read: a decision about another is refused.</param>
/// <param name="Suggested">Where the text says one of the person's recorded names, dates or numbers. It misses nicknames, misspellings and descriptions.</param>
/// <param name="Decision">Null while nobody has decided it, or since it changed.</param>
public sealed record CourtOrderTextDto(
    Guid ItemId, int Line, string Store, string Field, IReadOnlyList<CourtOrderTextRecordDto> Records, string Text, string Digest, int? MaxLength,
    bool CanRedact, bool CanDeleteRequest, IReadOnlyList<CourtOrderTextSpan> Suggested, string? Decision, IReadOnlyList<CourtOrderTextSpan> Marked,
    Guid? ReviewedByUserId, DateTime? ReviewedAtUtc);

public sealed record CourtOrderTextRecordDto(string Table, Guid Id);

/// <summary>Says what is taken out of a text when the order is carried out. The text itself is not changed before that.</summary>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record RedactCourtOrderTextCommand(
    Guid Id,
    Guid ScopeVersion,
    [property: AuditRedact(AuditMask.Omit)] Guid ItemId,
    [property: AuditRedact(AuditMask.Omit)] string Digest,
    [property: AuditRedact(AuditMask.Omit)] IReadOnlyList<CourtOrderTextSpan> Spans) : IRequest, ICourtOrderTextDecision;

/// <summary>Says that somebody read a text and nothing in it speaks of the person.</summary>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record ConfirmCourtOrderTextCommand(
    Guid Id,
    Guid ScopeVersion,
    [property: AuditRedact(AuditMask.Omit)] Guid ItemId,
    [property: AuditRedact(AuditMask.Omit)] string Digest) : IRequest, ICourtOrderTextDecision;

/// <summary>
/// Says that a records request goes whole with the order: the person made it, about nothing but records the order removes (D23).
/// </summary>
/// <param name="ItemId">The text of the request's description.</param>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record DeleteCourtOrderTextRequestCommand(
    Guid Id,
    Guid ScopeVersion,
    [property: AuditRedact(AuditMask.Omit)] Guid ItemId,
    [property: AuditRedact(AuditMask.Omit)] string Digest) : IRequest, ICourtOrderTextDecision;

/// <summary>A decision about one text: which order, against which scope, and which text as it was read.</summary>
public interface ICourtOrderTextDecision
{
    Guid Id { get; }
    Guid ScopeVersion { get; }
    Guid ItemId { get; }
    string Digest { get; }
}

public sealed class GetCourtOrderTextReviewValidator : AbstractValidator<GetCourtOrderTextReviewQuery>
{
    public GetCourtOrderTextReviewValidator() => RuleFor(x => x.Id).NotEmpty();
}

public sealed class RedactCourtOrderTextValidator : AbstractValidator<RedactCourtOrderTextCommand>
{
    public RedactCourtOrderTextValidator()
    {
        CourtOrderTextReading.Decision(this);
        RuleFor(x => x.Spans).NotEmpty().Must(s => s is null || s.Count <= CourtOrderTexts.MaxSpans)
            .WithMessage($"Mark at most {CourtOrderTexts.MaxSpans} places in one text.");
    }
}

public sealed class ConfirmCourtOrderTextValidator : AbstractValidator<ConfirmCourtOrderTextCommand>
{
    public ConfirmCourtOrderTextValidator() => CourtOrderTextReading.Decision(this);
}

public sealed class DeleteCourtOrderTextRequestValidator : AbstractValidator<DeleteCourtOrderTextRequestCommand>
{
    public DeleteCourtOrderTextRequestValidator() => CourtOrderTextReading.Decision(this);
}

public sealed class GetCourtOrderTextReviewHandler(CourtOrderTextReading reading, ICurrentUserContext currentUser)
    : IRequestHandler<GetCourtOrderTextReviewQuery, CourtOrderTextReviewDto>
{
    public async Task<CourtOrderTextReviewDto> Handle(GetCourtOrderTextReviewQuery request, CancellationToken cancellationToken)
    {
        var read = await reading.ReadAsync(request.Id, scopeVersion: null, cancellationToken);
        return new CourtOrderTextReviewDto(
            read.Order.ScopeVersion,
            read.Texts.Count(t => !t.Text.Reviewed && !t.Readable),
            read.Texts.Where(t => t.Readable).Select(t => Dto(read, t, currentUser.HasPermission(Permissions.NameRead))).OrderBy(t => t.Line).ThenBy(t => t.Store, StringComparer.Ordinal)
                .ThenBy(t => t.Records.Select(r => r.Id).FirstOrDefault()).ThenBy(t => t.Field, StringComparer.Ordinal).ThenBy(t => t.ItemId).ToList());
    }

    /// <param name="showsPerson">Whether the caller reads name records: a mark on a number says that it is this person's.</param>
    private static CourtOrderTextDto Dto(CourtOrderTextsRead read, CourtOrderReadText t, bool showsPerson)
    {
        var text = t.Text;
        var review = text.Reviewed ? read.Reviews.GetValueOrDefault(t.ItemId) : null;
        return new CourtOrderTextDto(
            t.ItemId, read.LineOf(text.LineId), text.Store, text.Field, text.Records.Select(r => new CourtOrderTextRecordDto(r.Table, r.Id)).ToList(),
            text.Text, CourtOrderTexts.Digest(text.Text), text.MaxLength, text.CanRedact, text.CanDeleteRequest,
            showsPerson ? read.Terms.In(text.Text) : [],
            review?.Decision, CourtOrderTexts.Read(review?.Spans) ?? [], review?.ReviewedByUserId, review?.ReviewedAtUtc);
    }
}

public sealed class RedactCourtOrderTextHandler(CourtOrderTextReading reading) : IRequestHandler<RedactCourtOrderTextCommand>
{
    public Task Handle(RedactCourtOrderTextCommand request, CancellationToken cancellationToken) =>
        reading.DecideAsync(request, CourtOrderTexts.Redact, (text, _) =>
        {
            if (!text.CanRedact)
                throw new DomainException(CourtOrderTexts.InvalidCode,
                    "This text is part of a chain of custody, which the system cannot change yet. It can only be confirmed as not speaking of the person.");
            var spans = CourtOrderTexts.Normalize(text.Text, request.Spans);
            CourtOrderTexts.EnsureStorable(text.Text, CourtOrderTexts.Apply(text.Text, spans)!, text.MaxLength);
            return Task.FromResult(spans);
        }, cancellationToken);
}

public sealed class ConfirmCourtOrderTextHandler(CourtOrderTextReading reading) : IRequestHandler<ConfirmCourtOrderTextCommand>
{
    public Task Handle(ConfirmCourtOrderTextCommand request, CancellationToken cancellationToken) =>
        reading.DecideAsync(request, CourtOrderTexts.NoReference, (_, _) => Task.FromResult<IReadOnlyList<CourtOrderTextSpan>>([]), cancellationToken);
}

public sealed class DeleteCourtOrderTextRequestHandler(CourtOrderTextReading reading, IApplicationDbContext db)
    : IRequestHandler<DeleteCourtOrderTextRequestCommand>
{
    public Task Handle(DeleteCourtOrderTextRequestCommand request, CancellationToken cancellationToken) =>
        reading.DecideAsync(request, CourtOrderTexts.DeleteRequest, async (text, terms) =>
        {
            if (!text.CanDeleteRequest)
                throw new DomainException(CourtOrderTexts.InvalidCode,
                    "Only a records request about nothing but records this order removes can be deleted whole. Read its texts instead.");
            var requester = await db.ReleaseRequests.AsNoTracking().WhereVisibleTo(db.Access).Where(r => r.Id == text.RowId).Select(r => r.RequesterName)
                .FirstOrDefaultAsync(cancellationToken);
            if (requester is null || !terms.Names(requester))
                throw new DomainException(CourtOrderTexts.InvalidCode,
                    "The request does not say that the person the order is about made it, so it is not deleted. Read its texts instead.");
            return [];
        }, cancellationToken);
}

/// <summary>One text the review found, and whether the caller may read it.</summary>
internal sealed record CourtOrderReadText(Guid ItemId, CourtOrderText Text, bool Readable);

internal sealed record CourtOrderTextsRead(
    CourtOrder Order, IReadOnlyList<CourtOrderReadText> Texts, IReadOnlyDictionary<Guid, CourtOrderTextReview> Reviews, CourtOrderPersonTerms Terms)
{
    private readonly List<Guid> _lines = Order.ScopeLines.OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id).Select(l => l.Id).ToList();

    public int LineOf(Guid lineId) => _lines.IndexOf(lineId) + 1;
}

/// <summary>
/// Finds the texts of one order by the executor's own plan, so the review lists exactly what the order waits for, and decides who may
/// read each. A decision names a text by its id on the order and is checked against that same list: a caller cannot name a row.
/// </summary>
public sealed class CourtOrderTextReading(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICurrentUserContext currentUser, ICourtOrderExecutor executor)
{
    internal static void Decision<T>(AbstractValidator<T> v) where T : ICourtOrderTextDecision
    {
        v.RuleFor(x => x.Id).NotEmpty();
        v.RuleFor(x => x.ScopeVersion).NotEmpty();
        v.RuleFor(x => x.ItemId).NotEmpty();
        v.RuleFor(x => x.Digest).NotEmpty().MaximumLength(64);
    }

    /// <param name="scopeVersion">For a decision: the scope the caller was shown.</param>
    internal async Task<CourtOrderTextsRead> ReadAsync(Guid orderId, Guid? scopeVersion, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, orderId, cancellationToken);
        order.EnsureTextsCanBeReviewed(scopeVersion);
        var access = db.Access;
        var lines = order.ScopeLines.OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id).ToList();
        var readableLines = await CourtOrderRules.ReadableLinesAsync(db, access, order, cancellationToken);
        var removed = lines.Where(l => l.Disposition == CourtOrders.Remove).Select(l => new CourtOrderRemovedRecord(l.Id, l.RecordType, l.RecordId)).ToList();

        CourtOrderRemovalPlan plan;
        ILookup<Guid, Guid> personNames;
        CourtOrderPersonTerms terms;
        await using (var removal = await executor.BeginAsync(db, order, onlyLook: true, cancellationToken))
        using (SystemAccess.Begin())
        {
            personNames = await CourtOrderRepeat.PersonNamesAsync(db, access, removed, cancellationToken);
            plan = await removal.PlanAsync(personNames, cancellationToken);
            terms = await CourtOrderPersonTerms.ReadAsync(
                db, access, order, personNames.SelectMany(n => n), (await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken)).State, cancellationToken);
        }
        if (plan.Texts is not { } texts)
        {
            CarryOutCourtOrderHandler.Refuse(lines, readableLines, plan.Obstacles, "The texts cannot be listed.");
            texts = [];
        }

        var reviews = await db.CourtOrderTextReviews.AsNoTracking().Where(r => r.OrderId == order.Id).ToDictionaryAsync(r => r.Id, cancellationToken);
        // Outside system mode: what follows is what this caller may open. A text found through a line whose record they may not open is not
        // shown either: it would tell them which report that record is on (D25).
        var readable = await ReadableAsync(access, texts, cancellationToken);
        return new CourtOrderTextsRead(
            order, texts.Select((t, i) => new CourtOrderReadText(
                CourtOrderTextReview.IdOf(order.Id, t.Store, t.RowId, t.Field), t, readable[i] && readableLines.Contains(t.LineId))).ToList(), reviews, terms);
    }

    /// <param name="check">Refuses the decision, or gives the spans it takes out.</param>
    internal async Task DecideAsync(
        ICourtOrderTextDecision request, string decision, Func<CourtOrderText, CourtOrderPersonTerms, Task<IReadOnlyList<CourtOrderTextSpan>>> check,
        CancellationToken cancellationToken)
    {
        var read = await ReadAsync(request.Id, request.ScopeVersion, cancellationToken);
        // One the caller may not open answers as one that is not there.
        var text = read.Texts.FirstOrDefault(t => t.ItemId == request.ItemId && t.Readable)?.Text
                   ?? throw new DomainException(CourtOrderTexts.InvalidCode, "That text is not one this order waits for.");
        if (!string.Equals(CourtOrderTexts.Digest(text.Text), request.Digest, StringComparison.OrdinalIgnoreCase))
            throw new DomainException(CourtOrderTexts.InvalidCode, "The text has changed since it was read. Read it again.");
        var spans = await check(text, read.Terms);

        var review = await db.CourtOrderTextReviews.FirstOrDefaultAsync(r => r.Id == request.ItemId, cancellationToken);
        if (review is null)
            db.CourtOrderTextReviews.Add(review = new CourtOrderTextReview(read.Order.Id, text.LineId, text.Store, text.RowId, text.Field));
        review.Decide(text.LineId, decision, text.Text, spans, read.Order.ScopeVersion, tenant.GetUserId(), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>What a kind of text asks of its reader besides the record it is on, as the screen that shows it does.</summary>
    private static readonly IReadOnlyDictionary<string, string> AsksAlso = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["CallRemarks"] = Permissions.CallRemarks,
        ["InterfaceSuggestions"] = Permissions.InterfaceReview,
        ["NameInvolvements"] = Permissions.NameRead,
        ["NameScarsMarksTattoos"] = Permissions.NameRead,
        ["FieldContactPersons"] = Permissions.NameRead,
        ["ProtectionOrderParties"] = Permissions.NameRead,
        ["PropertyInvolvements"] = Permissions.PropertyRead,
        ["VehicleInvolvements"] = Permissions.VehicleRead,
        ["VehiclePersonLinks"] = Permissions.VehicleRead,
        ["FieldContactVehicles"] = Permissions.VehicleRead,
    };

    /// <summary>
    /// For each text, whether the caller could read it where it stands: every record it belongs to is theirs to open, with what that
    /// kind of text asks besides, and none is an incident with a victim whose name is kept from them (1.27): prose can say who they are
    /// without the name. One that belongs to no record with a rule of its own is only for somebody no restriction keeps from anything.
    /// </summary>
    private async Task<IReadOnlyList<bool>> ReadableAsync(RecordAccess access, IReadOnlyList<CourtOrderText> texts, CancellationToken cancellationToken)
    {
        var records = texts.SelectMany(t => t.Records).Distinct().ToList();
        var open = new HashSet<(string Table, Guid Id)>();
        var incidents = new Dictionary<(string Table, Guid Id), IReadOnlyList<Guid?>>();
        foreach (var group in records.GroupBy(r => r.Table))
        {
            var ids = group.Select(r => r.Id).ToList();
            open.UnionWith((await OpenAsync(access, group.Key, ids, cancellationToken)).Select(id => (group.Key, id)));
            foreach (var (id, of) in await IncidentsOfAsync(group.Key, ids, cancellationToken))
                incidents[(group.Key, id)] = of;
        }

        var pseudonyms = await ScreenPseudonyms.LoadAsync(db, currentUser, incidents.Values.SelectMany(i => i), cancellationToken);
        return texts.Select(t =>
            (t.Records.Count > 0 ? t.Records.All(open.Contains) : access.ReadsAgencyWide && access.QualifiesForEveryCategory)
            && (!t.Store.StartsWith("Evidence", StringComparison.Ordinal) || currentUser.HasPermission(Permissions.EvidenceRead))
            && (!AsksAlso.TryGetValue(t.Store, out var also) || currentUser.HasPermission(also))
            && pseudonyms.For(t.Records.SelectMany(r => incidents.GetValueOrDefault(r, []))) is { } shown && (shown.SeesTrueName || shown.IsNothing))
            .ToList();
    }

    /// <summary>The incidents whose victims a record's own screen protects, as that screen finds them.</summary>
    private async Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid?>>> IncidentsOfAsync(string table, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        if (table == "Cases")
            return (await db.Cases.AsNoTracking().ReadToDecide(db.Access).Where(c => ids.Contains(c.Id)).Select(c => new { c.Id, c.IncidentId })
                .ToListAsync(cancellationToken)).ToDictionary(c => c.Id, c => (IReadOnlyList<Guid?>)[c.IncidentId]);
        if (table == "CallsForService")
            return (await db.CallIncidentLinks.AsNoTracking().Where(l => ids.Contains(l.CallId)).Select(l => new { l.CallId, l.IncidentId })
                .ToListAsync(cancellationToken)).GroupBy(l => l.CallId).ToDictionary(g => g.Key, g => (IReadOnlyList<Guid?>)g.Select(l => (Guid?)l.IncidentId).ToList());
        var ownerType = table switch
        {
            "Incidents" => InvolvementOwnerTypes.Incident,
            "Arrests" => InvolvementOwnerTypes.Arrest,
            "FieldContacts" => FieldContact.RecordType,
            _ => null, // a citation's own screens keep the true name, and the others show no incident's people
        };
        var of = new Dictionary<Guid, IReadOnlyList<Guid?>>();
        if (ownerType is not null)
            foreach (var id in ids)
                of[id] = await ScreenPseudonyms.IncidentsOfAsync(db, ownerType, id, cancellationToken);
        return of;
    }

    private async Task<IReadOnlySet<Guid>> OpenAsync(RecordAccess access, string table, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var recordType = table switch
        {
            "Arrests" => CourtOrders.ArrestRecord,
            "Citations" => CourtOrders.CitationRecord,
            "Incidents" => CourtOrders.IncidentRecord,
            "Cases" => CourtOrders.CaseRecord,
            "Warrants" => CourtOrders.WarrantRecord,
            "ProtectionOrders" => CourtOrders.ProtectionOrderRecord,
            "FieldContacts" => CourtOrders.FieldContactRecord,
            _ => null,
        };
        if (recordType is not null)
            return await CourtOrderRules.ReadableIdsAsync(db, access, recordType, ids, cancellationToken);
        return table switch
        {
            "ReleaseRequests" => (await db.ReleaseRequests.AsNoTracking().WhereVisibleTo(access).Where(r => ids.Contains(r.Id)).Select(r => r.Id)
                .ToListAsync(cancellationToken)).ToHashSet(),
            "CallsForService" => (await db.CallsForService.AsNoTracking().WhereVisibleTo(access, db).Where(c => ids.Contains(c.Id)).Select(c => c.Id)
                .ToListAsync(cancellationToken)).ToHashSet(),
            _ => new HashSet<Guid>(),
        };
    }
}
