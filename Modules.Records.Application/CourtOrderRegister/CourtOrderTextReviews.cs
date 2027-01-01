using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Cases.Queries.GetCaseById;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.History;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Locations.PremiseNotes;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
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
/// <param name="IsFile">
/// A file on a report the person is taken out of, and not a text: <paramref name="Text"/> is what the file was called, and somebody has to open it.
/// It is kept or deleted (<see cref="KeepCourtOrderFileCommand"/>, <see cref="DeleteCourtOrderFileCommand"/>), and nothing in it is redacted.
/// </param>
/// <param name="AttachmentId">Of a file, which attachment it is: by this it is opened, as on the report.</param>
/// <param name="DecisionVersion">The last decision there is, one that no longer holds among them: a new one says that this is the one it replaces.</param>
public sealed record CourtOrderTextDto(
    Guid ItemId, int Line, string Store, string Field, IReadOnlyList<CourtOrderTextRecordDto> Records, string Text, string Digest, int? MaxLength,
    bool CanRedact, bool CanDeleteRequest, IReadOnlyList<CourtOrderTextSpan> Suggested, string? Decision, IReadOnlyList<CourtOrderTextSpan> Marked,
    Guid? ReviewedByUserId, DateTime? ReviewedAtUtc, Guid? DecisionVersion, bool IsFile = false, Guid? AttachmentId = null);

public sealed record CourtOrderTextRecordDto(string Table, Guid Id);

/// <summary>Says what is taken out of a text when the order is carried out. The text itself is not changed before that.</summary>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record RedactCourtOrderTextCommand(
    Guid Id,
    Guid ScopeVersion,
    [property: AuditRedact(AuditMask.Omit)] Guid ItemId,
    [property: AuditRedact(AuditMask.Omit)] string Digest,
    [property: AuditRedact(AuditMask.Omit)] Guid? DecisionVersion,
    [property: AuditRedact(AuditMask.Omit)] IReadOnlyList<CourtOrderTextSpan> Spans) : IRequest, ICourtOrderTextDecision;

/// <summary>Says that somebody read a text and nothing in it speaks of the person.</summary>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record ConfirmCourtOrderTextCommand(
    Guid Id,
    Guid ScopeVersion,
    [property: AuditRedact(AuditMask.Omit)] Guid ItemId,
    [property: AuditRedact(AuditMask.Omit)] string Digest,
    [property: AuditRedact(AuditMask.Omit)] Guid? DecisionVersion) : IRequest, ICourtOrderTextDecision;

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
    [property: AuditRedact(AuditMask.Omit)] string Digest,
    [property: AuditRedact(AuditMask.Omit)] Guid? DecisionVersion) : IRequest, ICourtOrderTextDecision;

/// <summary>
/// Says that a file on a report the person is taken out of stays (the specification, <c>Attachments</c>): no code can tell whom a file shows, so
/// somebody opened it, and it neither shows the person nor speaks of them.
/// </summary>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record KeepCourtOrderFileCommand(
    Guid Id,
    Guid ScopeVersion,
    [property: AuditRedact(AuditMask.Omit)] Guid ItemId,
    [property: AuditRedact(AuditMask.Omit)] string Digest,
    [property: AuditRedact(AuditMask.Omit)] Guid? DecisionVersion) : IRequest, ICourtOrderTextDecision;

/// <summary>Says that such a file is deleted when the order is carried out: it shows the person, or speaks of them.</summary>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record DeleteCourtOrderFileCommand(
    Guid Id,
    Guid ScopeVersion,
    [property: AuditRedact(AuditMask.Omit)] Guid ItemId,
    [property: AuditRedact(AuditMask.Omit)] string Digest,
    [property: AuditRedact(AuditMask.Omit)] Guid? DecisionVersion) : IRequest, ICourtOrderTextDecision;

/// <summary>
/// Beside an order that seals (amendment B8): says that a text stays as it is, though it speaks of the person or may. Nothing is taken out of a text
/// beside a seal, since a lift could not give it back; the order's page tells a custodian of records how many were left.
/// </summary>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record LeaveCourtOrderTextCommand(
    Guid Id,
    Guid ScopeVersion,
    [property: AuditRedact(AuditMask.Omit)] Guid ItemId,
    [property: AuditRedact(AuditMask.Omit)] string Digest,
    [property: AuditRedact(AuditMask.Omit)] Guid? DecisionVersion) : IRequest, ICourtOrderTextDecision;

/// <summary>
/// Beside an order that seals (amendment B8): the record a text belongs to is sealed too. It is put on the order as a line that seals, as
/// <see cref="AddCourtOrderScopeLineCommand"/> puts it there and by the same rules, so the caller also needs <c>court-order.write</c>, and the scope opens
/// again (D8). What was decided of the order's other texts stands.
/// </summary>
/// <param name="RecordType">Which of the records the text belongs to: a report, a case or a field contact.</param>
/// <param name="Instruction">The adviser's instruction, where the line needs one: a report that carries somebody else's matter (B5).</param>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record SealCourtOrderTextRecordCommand(
    Guid Id,
    Guid ScopeVersion,
    [property: AuditRedact(AuditMask.Omit)] Guid ItemId,
    [property: AuditRedact(AuditMask.Omit)] string Digest,
    [property: AuditRedact(AuditMask.Omit)] Guid? DecisionVersion,
    [property: AuditRedact(AuditMask.Omit)] string RecordType,
    [property: AuditRedact(AuditMask.Omit)] Guid RecordId,
    [property: AuditRedact(AuditMask.Omit)] string? Instruction = null,
    [property: AuditRedact(AuditMask.Omit)] string? Note = null) : IRequest, ICourtOrderTextDecision;

/// <summary>A decision about one text: which order, against which scope, and which text as it was read.</summary>
public interface ICourtOrderTextDecision
{
    Guid Id { get; }
    Guid ScopeVersion { get; }
    Guid ItemId { get; }
    string Digest { get; }

    /// <summary>The decision the caller was shown, null when there was none: nobody replaces one they have not seen.</summary>
    Guid? DecisionVersion { get; }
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

public sealed class KeepCourtOrderFileValidator : AbstractValidator<KeepCourtOrderFileCommand>
{
    public KeepCourtOrderFileValidator() => CourtOrderTextReading.Decision(this);
}

public sealed class DeleteCourtOrderFileValidator : AbstractValidator<DeleteCourtOrderFileCommand>
{
    public DeleteCourtOrderFileValidator() => CourtOrderTextReading.Decision(this);
}

public sealed class LeaveCourtOrderTextValidator : AbstractValidator<LeaveCourtOrderTextCommand>
{
    public LeaveCourtOrderTextValidator() => CourtOrderTextReading.Decision(this);
}

public sealed class SealCourtOrderTextRecordValidator : AbstractValidator<SealCourtOrderTextRecordCommand>
{
    public SealCourtOrderTextRecordValidator()
    {
        CourtOrderTextReading.Decision(this);
        RuleFor(x => x.RecordType).NotEmpty().MaximumLength(40);
        RuleFor(x => x.RecordId).NotEmpty();
        RuleFor(x => x.Instruction).MaximumLength(CourtOrders.InstructionMaxLength);
        RuleFor(x => x.Note).MaximumLength(CourtOrders.NoteMaxLength);
    }
}

public sealed class GetCourtOrderTextReviewHandler(CourtOrderTextReading reading, CourtOrderRecordTrail trail)
    : IRequestHandler<GetCourtOrderTextReviewQuery, CourtOrderTextReviewDto>
{
    public async Task<CourtOrderTextReviewDto> Handle(GetCourtOrderTextReviewQuery request, CancellationToken cancellationToken)
    {
        var read = await reading.ReadAsync(request.Id, scopeVersion: null, cancellationToken);
        await RecordShownAsync(read, cancellationToken);
        return new CourtOrderTextReviewDto(
            read.Order.ScopeVersion,
            read.Texts.Count(t => !t.Text.Reviewed && !t.Readable),
            read.Texts.Where(t => t.Readable).Select(t => Dto(read, t)).OrderBy(t => t.Line).ThenBy(t => t.Store, StringComparer.Ordinal)
                .ThenBy(t => t.Records.Select(r => r.Id).FirstOrDefault()).ThenBy(t => t.Field, StringComparer.Ordinal).ThenBy(t => t.ItemId).ToList());
    }

    /// <summary>
    /// A restricted report whose texts are shown here was opened, and a victim named in one was seen by their true name: both are always in the
    /// trail, on rows of the report's own (<see cref="CourtOrderRecordTrail"/>), as when the return package shows them.
    /// </summary>
    private async Task RecordShownAsync(CourtOrderTextsRead read, CancellationToken cancellationToken)
    {
        foreach (var of in read.Texts.Where(t => t.Readable).SelectMany(t => t.Text.Everywhere.Select(r => (Record: r, t.Text)))
                     .GroupBy(x => x.Record, x => (x.Text.Text, x.Text.IsFile)))
        {
            if (!OpenedAs.TryGetValue(of.Key.Table, out var opened))
                continue; // no restriction and no victim's pseudonym is kept on one of these
            var scope = trail.OpenScope();
            using (AuditScope.Enter(scope))
                foreach (var (text, isFile) in of)
                    if (of.Key.Table == Places)
                        read.Words.Text(of.Key.Id, text);
                    else if (read.Screens.GetValueOrDefault(of.Key) is { } screen)
                    {
                        // What a file shows, or its name says without the word, nobody can tell: it was shown whoever is protected there.
                        if (isFile)
                            screen.RecordAllShown();
                        else
                            screen.TextWithCodes(text, []);
                    }
            await trail.RecordOpenAsync(AuditSubject.ById(opened.Subject, of.Key.Id), (opened.Request, AuditKind.View), scope, cancellationToken);
        }
    }

    /// <summary>The records that can be restricted, or have a victim with a pseudonym, and the read that opens each.</summary>
    internal static readonly IReadOnlyDictionary<string, (string Subject, string Request)> OpenedAs = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
    {
        ["Incidents"] = (AuditSubjects.Incident, nameof(GetIncidentByIdQuery)),
        ["Arrests"] = (AuditSubjects.Arrest, nameof(GetArrestByIdQuery)),
        ["Citations"] = (AuditSubjects.Citation, nameof(GetCitationByIdQuery)),
        ["Cases"] = (AuditSubjects.Case, nameof(GetCaseByIdQuery)),
        ["FieldContacts"] = (AuditSubjects.FieldContact, nameof(GetFieldContactByIdQuery)),
        ["CallsForService"] = (AuditSubjects.CallForService, nameof(GetCallQuery)),
        [Places] = (AuditSubjects.Location, nameof(GetPremiseNotesQuery)),
    };

    /// <summary>A place is not restricted, but what is typed of it can name a victim protected there (1.12).</summary>
    internal const string Places = "Locations";

    private static CourtOrderTextDto Dto(CourtOrderTextsRead read, CourtOrderReadText t)
    {
        var text = t.Text;
        var last = read.Reviews.GetValueOrDefault(t.ItemId);
        var review = text.Reviewed ? last : null;
        return new CourtOrderTextDto(
            t.ItemId, read.LineOf(text.LineId), text.Store, text.Field, text.Records.Select(r => new CourtOrderTextRecordDto(r.Table, r.Id)).ToList(),
            text.Text, text.Digest, text.MaxLength, text.CanRedact, text.CanDeleteRequest,
            text.IsFile ? [] : read.Terms.In(text.Text),
            review?.Decision, CourtOrderTexts.Read(review?.Spans) ?? [], review?.ReviewedByUserId, review?.ReviewedAtUtc, last?.Version,
            text.IsFile, text.IsFile ? text.RowId : null);
    }
}

public sealed class RedactCourtOrderTextHandler(CourtOrderTextReading reading) : IRequestHandler<RedactCourtOrderTextCommand>
{
    public Task Handle(RedactCourtOrderTextCommand request, CancellationToken cancellationToken) =>
        reading.DecideAsync(request, CourtOrderTexts.Redact, (text, _) =>
        {
            CourtOrderTextReading.RequireText(text);
            if (!text.CanRedact)
                throw new DomainException(CourtOrderTexts.InvalidCode,
                    "This text says who holds a piece of evidence now, as its chain of custody does, so it can only be confirmed. Check the item back in first, then mark the name in its chain of custody.");
            var spans = CourtOrderTexts.Normalize(text.Text, request.Spans);
            var redacted = CourtOrderTexts.Apply(text.Text, spans)!;
            // The database takes no write of a custody row that changes nothing, so the order would wait for this text again, with nobody told why.
            if (redacted == text.Text)
                throw new DomainException(CourtOrderTexts.InvalidCode,
                    "What you marked was already taken out of this text. Mark words that are still there, or confirm the text.");
            CourtOrderTexts.EnsureStorable(text.Text, redacted, text.MaxLength);
            return Task.FromResult((text.Digest, spans));
        }, cancellationToken);
}

public sealed class ConfirmCourtOrderTextHandler(CourtOrderTextReading reading) : IRequestHandler<ConfirmCourtOrderTextCommand>
{
    public Task Handle(ConfirmCourtOrderTextCommand request, CancellationToken cancellationToken) =>
        reading.DecideAsync(request, CourtOrderTexts.NoReference, (text, _) =>
        {
            CourtOrderTextReading.RequireText(text);
            return Task.FromResult<(string, IReadOnlyList<CourtOrderTextSpan>)>((text.Digest, []));
        }, cancellationToken);
}

public sealed class KeepCourtOrderFileHandler(CourtOrderTextReading reading) : IRequestHandler<KeepCourtOrderFileCommand>
{
    public Task Handle(KeepCourtOrderFileCommand request, CancellationToken cancellationToken) =>
        reading.DecideFileAsync(request, CourtOrderTexts.KeepFile, cancellationToken);
}

public sealed class DeleteCourtOrderFileHandler(CourtOrderTextReading reading) : IRequestHandler<DeleteCourtOrderFileCommand>
{
    public Task Handle(DeleteCourtOrderFileCommand request, CancellationToken cancellationToken) =>
        reading.DecideFileAsync(request, CourtOrderTexts.DeleteFile, cancellationToken);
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
            return (CourtOrderTexts.DigestOfRequest(requester, text.Text), []);
        }, cancellationToken);
}

public sealed class LeaveCourtOrderTextHandler(CourtOrderTextReading reading) : IRequestHandler<LeaveCourtOrderTextCommand>
{
    public Task Handle(LeaveCourtOrderTextCommand request, CancellationToken cancellationToken) =>
        reading.DecideAsync(request, CourtOrderTexts.LeftAsItIs, (text, _) =>
            Task.FromResult<(string, IReadOnlyList<CourtOrderTextSpan>)>((text.Digest, [])), cancellationToken);
}

public sealed class SealCourtOrderTextRecordHandler(
    CourtOrderTextReading reading, IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICurrentUserContext currentUser,
    IAgencyModules modules)
    : IRequestHandler<SealCourtOrderTextRecordCommand>
{
    /// <summary>The records a text can belong to that an order to seal can have as a line beside the person's own (B8): a report, a case, a field contact.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Tables = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [CourtOrders.IncidentRecord] = "Incidents", [CourtOrders.CaseRecord] = "Cases", [CourtOrders.FieldContactRecord] = "FieldContacts",
    };

    public Task Handle(SealCourtOrderTextRecordCommand request, CancellationToken cancellationToken)
    {
        // A line is put on an order by whoever works the register, here as there.
        if (!currentUser.HasPermission(Permissions.CourtOrderWrite))
            throw PermissionRefusal.For(modules, db.Access.AgencyId, Permissions.CourtOrderWrite);
        return reading.DecideAsync(request, CourtOrderTexts.JoinScope, (text, _) =>
            Tables.TryGetValue(request.RecordType, out var table) && text.Records.Contains((table, request.RecordId))
                ? Task.FromResult<(string, IReadOnlyList<CourtOrderTextSpan>)>((text.Digest, []))
                : throw new DomainException(CourtOrderTexts.InvalidCode,
                    "Name the report, the case or the field contact this text belongs to. A text of any other record is read, or left as it is."),
            cancellationToken, async (order, context) =>
            {
                var shown = order.ScopeVersion;
                await CourtOrderRules.AddLineAsync(context, tenant, zones, currentUser, order, new AddCourtOrderScopeLineCommand(
                    order.Id, null, request.RecordType, request.RecordId, CourtOrders.Seal, Note: request.Note, Instruction: request.Instruction), cancellationToken);
                // The line changed the scope, and nothing about any other text: what was decided of those stands against the scope as it is now.
                await CourtOrderTextReading.CarryAnswersAsync(context, order, shown, cancellationToken);
            });
    }
}

/// <summary>One text the review found, and whether the caller may read it.</summary>
/// <param name="BesideSeal">
/// It stands beside a record that the order seals, or lets the agency keep closed (B8): it is answered and never changed. False for a text of a record
/// that stays when the order removes another, which is marked or confirmed (D23).
/// </param>
internal sealed record CourtOrderReadText(Guid ItemId, CourtOrderText Text, bool Readable, bool BesideSeal = false);

/// <param name="Screens">For each record a text belongs to, the victims with a pseudonym on its incidents.</param>
/// <param name="Words">For each place a text belongs to, what the caller is shown of what is typed about it.</param>
internal sealed record CourtOrderTextsRead(
    CourtOrder Order, IReadOnlyList<CourtOrderReadText> Texts, IReadOnlyDictionary<Guid, CourtOrderTextReview> Reviews, CourtOrderPersonTerms Terms,
    IReadOnlyDictionary<(string Table, Guid Id), ScreenSubstitution> Screens, PlaceWords Words)
{
    private readonly List<Guid> _lines = Order.ScopeLines.OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id).Select(l => l.Id).ToList();

    public int LineOf(Guid lineId) => _lines.IndexOf(lineId) + 1;
}

/// <summary>
/// Finds the texts of one order by the executor's own plan, so the review lists exactly what the order waits for, and decides who may
/// read each. A decision names a text by its id on the order and is checked against that same list: a caller cannot name a row.
/// </summary>
public sealed class CourtOrderTextReading(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICurrentUserContext currentUser, ICourtOrderExecutor executor,
    IRecordsCustodians custodians)
{
    /// <summary>
    /// Beside a seal, carries the answers made against the scope as it was, <paramref name="from"/>, to the scope as it is now
    /// (<see cref="CourtOrderTextReview.CarryTo"/>). Only for a change that says nothing of any other text (B8). The caller saves. Under an order to
    /// destroy that keeps a record closed (PR 7b-3) the same, of every answer: what the names on the closed record keep, and what lifts its retention, say
    /// nothing of which records go or of any text.
    /// </summary>
    internal static async Task CarryAnswersAsync(IApplicationDbContext db, CourtOrder order, Guid from, CancellationToken cancellationToken)
    {
        if (!CourtOrderCustody.SealsARecord(order) || order.ScopeVersion == from)
            return;
        foreach (var review in await db.CourtOrderTextReviews.Where(r => r.OrderId == order.Id && r.ScopeVersion == from).ToListAsync(cancellationToken))
            review.CarryTo(from, order.ScopeVersion);
    }

    internal static void Decision<T>(AbstractValidator<T> v) where T : ICourtOrderTextDecision
    {
        v.RuleFor(x => x.Id).NotEmpty();
        v.RuleFor(x => x.ScopeVersion).NotEmpty();
        v.RuleFor(x => x.ItemId).NotEmpty();
        v.RuleFor(x => x.Digest).NotEmpty().MaximumLength(64);
    }

    /// <summary>A file is opened and kept or deleted: to say that its name was read says nothing of what it shows.</summary>
    internal static void RequireText(CourtOrderText text)
    {
        if (text.IsFile)
            throw new DomainException(CourtOrderTexts.InvalidCode, "This is a file. Open it, and say whether it is kept or deleted.");
    }

    /// <param name="scopeVersion">For a decision: the scope the caller was shown.</param>
    internal async Task<CourtOrderTextsRead> ReadAsync(Guid orderId, Guid? scopeVersion, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, orderId, cancellationToken);
        // The texts beside a seal are a custodian's of records to read, as the seal is theirs to carry out (D18, B8). Asked before anything of the order is.
        if (order.Effect == CourtOrders.Seal)
            (await CourtOrderCustody.ReadAsync(db, custodians, tenant, cancellationToken)).RequireCustodian(db.Access);
        order.EnsureTextsCanBeReviewed(scopeVersion);
        var access = db.Access;
        var lines = order.ScopeLines.OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id).ToList();
        var readableLines = await CourtOrderRules.ReadableLinesAsync(db, currentUser, access, order, cancellationToken);
        var removed = order.Effect == CourtOrders.Seal ? CourtOrderRemovedRecord.OfSealed(lines) : CourtOrderRemovedRecord.Of(lines);

        var state = (await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken)).State;
        CourtOrderRemovalPlan plan;
        ILookup<Guid, Guid> personNames;
        await using (var removal = await executor.BeginAsync(db, order, onlyLook: true, cancellationToken))
        using (SystemAccess.Begin())
        {
            personNames = await CourtOrderRepeat.PersonNamesAsync(db, access, removed, cancellationToken);
            plan = await removal.PlanAsync(personNames, cancellationToken);
        }
        // Beside the records an order to destroy keeps closed (D16, B8): a second look, of which the texts the removal does not list itself are kept.
        var beside = await BesideClosedAsync(db, executor, order, plan.Texts, cancellationToken);
        if (beside.Texts.Count > 0)
        {
            removed = [.. removed, .. CourtOrderRemovedRecord.OfSealed(lines)];
            using (SystemAccess.Begin())
                personNames = await CourtOrderRepeat.PersonNamesAsync(db, access, removed, cancellationToken);
        }
        // A mark on a number says that it is the person's: made only of what the caller may open of them.
        var terms = await CourtOrderPersonTerms.ReadAsync(
            db, access, order, removed.Where(r => readableLines.Contains(r.LineId)).ToList(), personNames, state, cancellationToken);
        if (plan.Texts is not { } texts || beside.Obstacles.Count > 0)
        {
            await CarryOutCourtOrderHandler.RefuseAsync(
                db, access, lines, readableLines, plan.Obstacles.Concat(beside.Obstacles), "The texts cannot be listed.", cancellationToken);
            texts = [];
        }
        var besideSeal = order.Effect == CourtOrders.Seal;
        var ownCount = texts.Count;
        texts = [.. texts, .. beside.Texts];

        var reviews = await db.CourtOrderTextReviews.AsNoTracking().Where(r => r.OrderId == order.Id).ToDictionaryAsync(r => r.Id, cancellationToken);
        // Outside system mode: what follows is what this caller may open. A text found through a line whose record they may not open is not
        // shown either: it would tell them which report that record is on (D25).
        var (readable, screens, words) = await ReadableAsync(access, texts, cancellationToken);
        // A text beside a record that is kept closed is a custodian's of records to read, as the seal is theirs to carry out (D18, B8): to anybody else
        // it is one of the texts they cannot open.
        return new CourtOrderTextsRead(
            order, texts.Select((t, i) => new CourtOrderReadText(
                CourtOrderTextReview.IdOf(order.Id, t.Store, t.RowId, t.Field), t,
                readable[i] && readableLines.Contains(t.LineId) && (i < ownCount || !access.SealedRecordsHidden),
                BesideSeal: besideSeal || i >= ownCount)).ToList(), reviews, terms, screens, words);
    }

    /// <summary>
    /// The texts beside the records that an order to destroy lets the agency keep closed (D16, B8; PR 7b-3), and what stands in the way of listing them:
    /// those the second look finds through a closed line and the removal's own plan, <paramref name="own"/>, does not list. A text of both is the
    /// removal's: it is marked or confirmed as any text of a record that stays (D23). None for an order that keeps no record closed. In a transaction of
    /// its own, which ends here.
    /// </summary>
    internal static async Task<(IReadOnlyList<CourtOrderText> Texts, IReadOnlyList<CourtOrderObstacle> Obstacles)> BesideClosedAsync(
        IApplicationDbContext db, ICourtOrderExecutor executor, CourtOrder order, IReadOnlyList<CourtOrderText>? own, CancellationToken cancellationToken)
    {
        if (order.Effect != CourtOrders.Remove || !order.HasClosedRetainedLine)
            return ([], []);
        CourtOrderRemovalPlan plan;
        await using (var look = await executor.BeginAsync(db, order, onlyLook: true, cancellationToken, besideClosed: true))
        using (SystemAccess.Begin())
            plan = await look.PlanAsync(Array.Empty<Guid>().ToLookup(id => id), cancellationToken);
        var closed = order.ScopeLines.Where(l => l.IsRetainedClosed).Select(l => l.Id).ToHashSet();
        var listed = (own ?? []).Select(t => (t.Store, t.RowId, t.Field)).ToHashSet();
        return ((plan.Texts ?? []).Where(t => closed.Contains(t.LineId) && !listed.Contains((t.Store, t.RowId, t.Field))).ToList(),
            plan.Obstacles.Where(o => closed.Contains(o.LineId)).ToList());
    }

    /// <summary>Decides about a file. A text is read, and marked or confirmed.</summary>
    internal Task DecideFileAsync(ICourtOrderTextDecision request, string decision, CancellationToken cancellationToken) =>
        DecideAsync(request, decision, (text, _) =>
            text.IsFile
                ? Task.FromResult<(string, IReadOnlyList<CourtOrderTextSpan>)>((text.Digest, []))
                : throw new DomainException(CourtOrderTexts.InvalidCode, "This is a text, and not a file. Read it, and mark or confirm it."),
            cancellationToken);

    /// <param name="check">Refuses the decision, or gives the digest of what it is about and the spans it takes out.</param>
    internal async Task DecideAsync(
        ICourtOrderTextDecision request, string decision, Func<CourtOrderText, CourtOrderPersonTerms, Task<(string Digest, IReadOnlyList<CourtOrderTextSpan> Spans)>> check,
        CancellationToken cancellationToken, Func<CourtOrder, IApplicationDbContext, Task>? then = null)
    {
        var read = await ReadAsync(request.Id, request.ScopeVersion, cancellationToken);
        // One the caller may not open answers as one that is not there.
        var found = read.Texts.FirstOrDefault(t => t.ItemId == request.ItemId && t.Readable)
                    ?? throw new DomainException(CourtOrderTexts.InvalidCode, "That text is not one this order waits for.");
        var text = found.Text;
        // Beside a seal nothing is taken out of a text or deleted, and only there is a text left as it is (B8). It is decided by the text: an order to
        // destroy that keeps a record closed has texts of both kinds (PR 7b-3), and beside its closed record no record joins the scope from here.
        var sealing = read.Order.Effect == CourtOrders.Seal;
        if (found.BesideSeal
                ? !(sealing ? CourtOrderTexts.DecisionsBesideSeal.Contains(decision) : CourtOrderTexts.AnswersBesideSeal(decision))
                : decision is CourtOrderTexts.JoinScope or CourtOrderTexts.LeftAsItIs)
            throw new DomainException(CourtOrderTexts.InvalidCode,
                !found.BesideSeal ? "Only beside a record that is sealed, or kept closed, is a text left as it is."
                : sealing ? "Nothing is taken out of a text beside a seal, since a lift could not give it back. Say that it does not speak of the person, that its "
                            + "record is sealed too, or that it is left as it is."
                : "Nothing is taken out of a text beside a record that is kept closed, since the end of its retention could not give it back. Say that it "
                  + "does not speak of the person, or that it is left as it is.");
        if (!string.Equals(text.Digest, request.Digest, StringComparison.OrdinalIgnoreCase))
            throw new DomainException(CourtOrderTexts.InvalidCode, "The text has changed since it was read. Read it again.");
        var (digest, spans) = await check(text, read.Terms);

        // The order is read again and its version moves with the decision: one carried out, or decided on by somebody else, meanwhile
        // refuses this, whichever of the two is saved first.
        db.DetachAllTracked();
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureTextsCanBeReviewed(request.ScopeVersion);
        var review = await db.CourtOrderTextReviews.FirstOrDefaultAsync(r => r.Id == request.ItemId, cancellationToken);
        if (review?.Version != request.DecisionVersion)
            throw new DomainException(CourtOrderTexts.InvalidCode, "Somebody else decided about this text since you read it. Read it again.");
        db.TouchConcurrencyToken(order);
        if (review is null)
            db.CourtOrderTextReviews.Add(review = new CourtOrderTextReview(order.Id, text.LineId, text.Store, text.RowId, text.Field));
        review.Decide(text.LineId, decision, digest, spans, order.ScopeVersion, tenant.GetUserId(), DateTime.UtcNow);
        if (then is not null)
            await then(order, db);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// What each kind of text asks of its reader besides the records it belongs to, as what shows it elsewhere does. A kind that is not here
    /// is shown to nobody; <c>CourtOrderTextReaderTests</c> fails until it is.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string[]> Asks = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        // The record's own words, and what was said of it at its review, its corrections and its closing.
        ["ArrestAffidavits"] = [], ["ArrestAmendments"] = [], ["ArrestCustodies"] = [], ["ArrestReviews"] = [], ["CallsForService"] = [], ["CitationCorrections"] = [], ["CitationOffenseDetails"] = [],
        ["Citations"] = [], ["Cases"] = [], ["Incidents"] = [],
        ["CaseActivities"] = [], ["CaseAssignments"] = [], ["CaseClosureRequests"] = [], ["CaseFilingChecklistAnswers"] = [], ["CaseFilings"] = [],
        ["CaseStatusChanges"] = [], ["CaseTasks"] = [],
        ["FieldContactActions"] = [], ["FieldContacts"] = [], ["FieldContactStopData"] = [],
        ["IncidentAmendments"] = [], ["IncidentRecordsChecks"] = [], ["IncidentReopenRequests"] = [], ["IncidentReviews"] = [],
        ["ProtectionOrderConditionLines"] = [], ["ProtectionOrderCustodyNotices"] = [], ["ProtectionOrderExpiryChanges"] = [],
        ["ProtectionOrderModifications"] = [], ["ProtectionOrderRelatedOrders"] = [], ["ProtectionOrders"] = [],
        ["ProtectionOrderServiceEntries"] = [], ["ProtectionOrderTerminations"] = [],
        ["ReleaseFeeLines"] = [], ["ReleaseFeeStatements"] = [], ["ReleaseLetters"] = [], ["ReleasePayments"] = [],
        ["ReleaseRequestEntries"] = [], ["ReleaseRequests"] = [],
        ["WarrantConfirmations"] = [], ["WarrantLocates"] = [], ["Warrants"] = [], ["WarrantSecondPartyChecks"] = [], ["WarrantServiceAttempts"] = [],
        ["WarrantServices"] = [], ["WarrantStateFileEntries"] = [], ["WarrantStatusEntries"] = [], ["WarrantSubjectRelinks"] = [], ["WarrantValidations"] = [],
        // What hangs on a report and has a read of its own.
        ["Attachments"] = [Permissions.RecordsRead],
        ["DigitalEvidenceReferences"] = [Permissions.RecordsRead],
        ["Narratives"] = [Permissions.RecordsRead],
        ["RecordRestrictionLedger"] = [Permissions.RecordsRead],
        ["SupplementReviews"] = [Permissions.RecordsRead],
        // The indexes.
        ["FieldContactPersons"] = [Permissions.NameRead],
        ["IndexFacts"] = [Permissions.NameRead],
        ["NameInvolvements"] = [Permissions.NameRead],
        ["NameMergeEntries"] = [Permissions.NameRead],
        ["NameMerges"] = [Permissions.NameRead],
        ["NameProposedUpdates"] = [Permissions.NameRead],
        ["Names"] = [Permissions.NameRead],
        ["NameScarsMarksTattoos"] = [Permissions.NameRead],
        ["PropertyInvolvements"] = [Permissions.PropertyRead],
        ["FieldContactVehicles"] = [Permissions.VehicleRead],
        // Why a contact was kept is for who manages the contacts' retention, as in the contact's view (roadmap 1.17, D19).
        ["FieldContactHolds"] = [Permissions.FieldContactManage],
        // Why some were disposed of (D20) says nothing of whom it was typed about, so it is also only for somebody no restriction keeps from anything.
        ["FieldContactDisposals"] = [Permissions.FieldContactManage],
        ["VehicleInvolvements"] = [Permissions.VehicleRead],
        // An agency's own words beside an entry the agencies share, learned from a record on the order (PR 10d): as the vehicle's and the place's pages ask.
        ["PremiseNotes"] = [Permissions.LocationRead],
        ["VehicleStatusEntries"] = [Permissions.VehicleRead],
        // Evidence: a text of an item is for whoever sees the item too.
        ["EvidenceCustodyEvents"] = [Permissions.EvidenceRead],
        ["EvidenceDispositionDecisions"] = [Permissions.EvidenceRead],
        ["EvidenceDispositionRequests"] = [Permissions.EvidenceRead],
        ["EvidenceDispositionTerms"] = [Permissions.EvidenceRead],
        ["EvidenceHoldReleases"] = [Permissions.EvidenceRead],
        ["EvidenceHolds"] = [Permissions.EvidenceRead],
        ["EvidenceInventories"] = [Permissions.EvidenceRead],
        ["EvidenceItems"] = [Permissions.EvidenceRead],
        ["EvidenceSignOffs"] = [Permissions.EvidenceRead],
        // What is kept apart: where a protected person can be found, who is behind a pseudonym, what a caller told dispatch.
        ["ProtectionOrderPlaces"] = [Permissions.ProtectionOrderConfidential],
        ["VictimPseudonymDuties"] = [Permissions.RecordsPseudonym],
        ["VictimPseudonyms"] = [Permissions.RecordsPseudonym],
        ["CallRemarks"] = [Permissions.CallRemarks],
        ["InterfaceRecordSources"] = [Permissions.InterfaceReview],
        ["InterfaceSuggestions"] = [Permissions.InterfaceReview],
        // The state's reports are cut by a rule of their own, and nobody reads their texts here.
        ["NibrsReportStates"] = [Permissions.NibrsReport],
        ["NibrsSubmissionItems"] = [Permissions.NibrsReport],
        ["NibrsSubmissionResults"] = [Permissions.NibrsReport],
    };

    /// <summary>
    /// For each text, whether the caller could read it where it stands: every record it belongs to, one the order removes too, is theirs to open, with what that
    /// kind of text asks besides, and none is an incident with a victim whose name is kept from them (1.27): prose can say who they are
    /// without the name. Nor does it name one whose own place it is typed about, as the place's page would show it (1.12): marked, it has to be read whole.
    /// One that belongs to no record with a rule of its own is only for somebody no restriction keeps from anything.
    /// </summary>
    private async Task<(IReadOnlyList<bool> Readable, IReadOnlyDictionary<(string Table, Guid Id), ScreenSubstitution> Screens, PlaceWords Words)> ReadableAsync(
        RecordAccess access, IReadOnlyList<CourtOrderText> texts, CancellationToken cancellationToken)
    {
        var records = texts.SelectMany(t => t.Everywhere).Distinct().ToList();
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
        var withheld = await WithheldOnRequestsAsync(db, currentUser, texts, cancellationToken);
        var addressOf = await PlacesOfPastAddressesAsync(texts, cancellationToken);
        IEnumerable<Guid> PlacesOf(CourtOrderText t) => t.Everywhere.Where(r => r.Table == GetCourtOrderTextReviewHandler.Places).Select(r => r.Id)
            .Concat(t.Store == PastValues && addressOf.TryGetValue(t.RowId, out var place) ? [place] : []);
        var words = await ScreenPseudonyms.ForPlacesAsync(db, currentUser,
            texts.SelectMany(t => PlacesOf(t).Select(id => (Id: id, t.Text))).GroupBy(x => x.Id, x => x.Text)
                .Select(place => PlaceTyped.Saying(place.Key, string.Join('\n', place))), cancellationToken);
        // No category opens a court's seal (D18): where the agency holds a sealed record, a text that belongs to no record is a custodian's of records
        // to read. One answer for everybody about the agency, asked without a reader, as CourtOrderCustody asks it.
        var sealedFlag = (int)RecordRestrictions.Sealed;
        var keptBySeal = access.SealedRecordsHidden && texts.Any(t => t.Records.Count == 0)
            && await db.RestrictedRecords.AsNoTracking().AnyAsync(r => r.AgencyId == access.AgencyId && (r.Restrictions & sealedFlag) != 0, cancellationToken);
        var readable = texts.Select(t =>
            (t.Records.Count > 0 ? t.Everywhere.All(open.Contains) : access.ReadsAgencyWide && access.QualifiesForEveryCategory && !keptBySeal)
            && Asks.TryGetValue(t.Store, out var asks) && asks.All(currentUser.HasPermission)
            // A child's relatives, on an arrest that may have proved an adult's and is then open to everybody who reads arrests.
            && (t.Store != "ArrestCustodies" || !JuvenileCustody.NameColumns.Contains(t.Field) || access.QualifiesForJuvenile)
            && (!t.IsRemoved || access.CanSeeDeletedAttachments)
            && !withheld.Contains((t.Store, t.RowId))
            && PlacesOf(t).All(id => words.ShowsWhole(id, t.Text))
            && (t.Store != PastValues || !addressOf.ContainsKey(t.RowId) || currentUser.HasPermission(Permissions.LocationRead))
            && pseudonyms.For(t.Everywhere.SelectMany(r => incidents.GetValueOrDefault(r, []))) is { } shown && (shown.SeesTrueName || shown.IsNothing))
            .ToList();
        return (readable, incidents.ToDictionary(i => i.Key, i => pseudonyms.For(i.Value)), words);
    }

    private const string PastValues = "IndexFacts";

    /// <summary>
    /// The location of each past address among <paramref name="texts"/> (roadmap 1.29): the words kept with it are the location's own, a name it has for who lives
    /// there too, so they are read as the location is.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, Guid>> PlacesOfPastAddressesAsync(IReadOnlyList<CourtOrderText> texts, CancellationToken cancellationToken)
    {
        var rows = texts.Where(t => t.Store == PastValues && t.Field == nameof(IndexFact.Label)).Select(t => t.RowId).Distinct().ToList();
        if (rows.Count == 0)
            return new Dictionary<Guid, Guid>();
        return (await db.IndexFacts.AsNoTracking().Where(f => rows.Contains(f.Id)).Select(f => new { f.Id, f.SubjectType, f.Field, f.Value }).ToListAsync(cancellationToken))
            .Select(f => (f.Id, Place: IndexFactCatalog.Find(f.SubjectType, f.Field)?.PlaceIn(f.Value)))
            .Where(f => f.Place is not null).ToDictionary(f => f.Id, f => f.Place!.Value);
    }

    /// <summary>
    /// The rows of <paramref name="texts"/> typed on a request to dispose of evidence, or as it was carried out, that the request's own page
    /// withholds from the caller (<see cref="EvidenceRecipients.RequestsWithUnseenAsync"/>, the one rule of it): the request has, or had, an item
    /// from a report sealed to them, and one text is typed for all its items; or it gives, or gave, its items back to somebody out of their
    /// sight, such as a victim whose name is kept from them.
    /// </summary>
    internal static async Task<IReadOnlySet<(string Store, Guid Row)>> WithheldOnRequestsAsync(
        IApplicationDbContext db, ICurrentUserContext user, IReadOnlyList<CourtOrderText> texts, CancellationToken cancellationToken)
    {
        var requestOf = new Dictionary<(string Store, Guid Row), Guid>();
        foreach (var store in texts.GroupBy(t => t.Store, t => t.RowId))
        {
            var rows = store.Distinct().ToList();
            var asked = store.Key switch
            {
                "EvidenceDispositionRequests" => db.EvidenceDispositionRequests.Where(r => rows.Contains(r.Id)).Select(r => new { Row = r.Id, Request = r.Id }),
                "EvidenceDispositionTerms" => db.EvidenceDispositionRequests.SelectMany(r => r.TermsVersions).Where(t => rows.Contains(t.Id))
                    .Select(t => new { Row = t.Id, Request = t.EvidenceDispositionRequestId }),
                "EvidenceSignOffs" => db.EvidenceSignOffs.Where(s => rows.Contains(s.Id)).Select(s => new { Row = s.Id, Request = s.EvidenceDispositionRequestId }),
                "EvidenceDispositionDecisions" => db.EvidenceDispositionDecisions.Where(d => rows.Contains(d.Id))
                    .Select(d => new { Row = d.Id, Request = d.EvidenceDispositionRequestId }),
                "EvidenceCustodyEvents" => db.EvidenceCustodyEvents.Where(e => rows.Contains(e.Id) && e.DispositionRequestId != null)
                    .Select(e => new { Row = e.Id, Request = e.DispositionRequestId!.Value }),
                _ => null,
            };
            if (asked is not null)
                foreach (var row in await asked.AsNoTracking().ToListAsync(cancellationToken))
                    requestOf[(store.Key, row.Row)] = row.Request;
        }
        var requests = requestOf.Values.Distinct().ToList();
        var withheld = new HashSet<Guid>();
        foreach (var jurisdiction in await db.EvidenceDispositionRequests.AsNoTracking().Where(r => requests.Contains(r.Id)).Select(r => r.JurisdictionId).Distinct().ToListAsync(cancellationToken))
            withheld.UnionWith(await EvidenceRecipients.RequestsWithUnseenAsync(db, user, jurisdiction, requests, cancellationToken));
        return requestOf.Where(r => withheld.Contains(r.Value)).Select(r => r.Key).ToHashSet();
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
            "EvidenceItems" => (await db.EvidenceItems.AsNoTracking().WhereVisibleTo(access).Where(i => ids.Contains(i.Id)).Select(i => i.Id)
                .ToListAsync(cancellationToken)).ToHashSet(),
            "CallsForService" => (await db.CallsForService.AsNoTracking().WhereVisibleTo(access, db).Where(c => ids.Contains(c.Id)).Select(c => c.Id)
                .ToListAsync(cancellationToken)).ToHashSet(),
            // The indexes are the jurisdiction's. An entry that was deleted since still has the row, and its words are read by whoever reads the index.
            "Vehicles" => !access.CanReadVehicles ? [] : (await db.Vehicles.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking().Where(v => ids.Contains(v.Id))
                .Select(v => v.Id).ToListAsync(cancellationToken)).ToHashSet(),
            "Locations" => !access.CanReadLocations ? [] : (await db.Locations.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking().Where(l => ids.Contains(l.Id))
                .Select(l => l.Id).ToListAsync(cancellationToken)).ToHashSet(),
            _ => new HashSet<Guid>(),
        };
    }
}
