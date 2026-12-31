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

// What a custodian of records says before a sealed record is printed for a person who is not a criminal justice agency (roadmap 1.20 PR 7c-2; 3.3, B12 (2)): whose
// record each line is, and what is printed of every text that somebody typed. No code can find another juvenile in prose, so a person reads all of it. Nothing
// here changes a record. As with every inspection order, only a custodian of records finds the order at all (D21), and the order's row in the audit
// trail names nothing but the order (D25): the records whose texts were shown have rows of their own.

/// <summary>
/// The texts of the records on an inspection order that a copy for a person who is not a criminal justice agency would print, each with what is kept from every such
/// reader and what a custodian answered.
/// </summary>
[RequiresPermission(Permissions.RestrictedSealed)]
[Audited(AuditKind.View, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record GetInspectionCopyReviewQuery(Guid Id) : IRequest<InspectionCopyReviewDto>;

/// <param name="Version">The order's, for <see cref="NameInspectionLinePersonCommand"/>.</param>
/// <param name="ScopeVersion">The list of records the texts are of, which each answer names.</param>
/// <param name="PersonNameId">Whom the copy is about, which each answer names too; null until every line is said to be the same person's.</param>
/// <param name="RefusalCode">
/// Why no copy can be made as things are: <see cref="CourtOrders.InspectionPersonCode"/> until it is said whose record each line is, or
/// <see cref="CourtOrders.InspectionProtectedCode"/>. There are no texts then. Null where the copy waits for answers alone, or for nothing.
/// </param>
public sealed record InspectionCopyReviewDto(
    Guid Version, Guid ScopeVersion, Guid? PersonNameId, IReadOnlyList<InspectionCopyLineDto> Lines, IReadOnlyList<InspectionCopyTextDto> Texts, string? RefusalCode, string? Refusal);

/// <param name="Line">The place of the line on the order's page.</param>
/// <param name="PersonNameId">Whose record it was said to be.</param>
/// <param name="Choices">Whose it can be: whoever was arrested or cited, or is on the report or the case now.</param>
public sealed record InspectionCopyLineDto(
    Guid LineId, int Line, Guid? PersonNameId, IReadOnlyList<InspectionCopyPersonDto> Choices, int? TextsWaiting);

public sealed record InspectionCopyPersonDto(Guid NameId, string Name, DateOnly? DateOfBirth);

/// <param name="Lines">The places on the order's page of the lines that print it.</param>
/// <param name="Store">The table and, in <paramref name="Field"/>, the column of the text: the screen names them in words.</param>
/// <param name="Digest">Says which text was read, about whom, and with what withheld: an answer about another is refused.</param>
/// <param name="IsCityOnly">Somebody lives at this place who is left out or withheld: the copy gives its city and nothing else.</param>
/// <param name="Withheld">What is kept from every such reader, whatever is answered.</param>
/// <param name="LeftByAnotherOrder">A custodian left this text as it is beside a record that another order seals: it speaks of that order's person, or may.</param>
/// <param name="Decision">One of <see cref="CourtOrderTexts.InspectionDecisions"/>; null while nobody has answered it, or since it or what is withheld in it changed.</param>
/// <param name="AsPrinted">How the copy has it, as it was answered; null while it waits, and for one that is left off.</param>
/// <param name="DecisionVersion">The last answer there is, one that no longer holds among them: a new one says that this is the one it replaces.</param>
public sealed record InspectionCopyTextDto(
    Guid ItemId, IReadOnlyList<int> Lines, string Store, string Field, string Text, string Digest, bool IsCityOnly, IReadOnlyList<InspectionCopySpanDto> Withheld,
    bool LeftByAnotherOrder, string? Decision, IReadOnlyList<CourtOrderTextSpan> Marked, string? AsPrinted, Guid? ReviewedByUserId, DateTime? ReviewedAtUtc,
    Guid? DecisionVersion);

/// <param name="Shown">What stands in its place: a victim's pseudonym, or that they are one. Null for a mark that says nothing.</param>
public sealed record InspectionCopySpanDto(int Start, int Length, string? Shown);

/// <summary>
/// Says what the copy prints of one text: the whole of it, the text without what is marked, or nothing. What is kept from every such reader is withheld whichever it is. The
/// answer holds for the text that was read, and is asked for again when the text, what is withheld in it, the order's list of records or whose records they are changes.
/// </summary>
/// <param name="PersonNameId">Whom the copy was about when the text was read (<see cref="InspectionCopyReviewDto.PersonNameId"/>).</param>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record DecideInspectionCopyTextCommand(
    Guid Id,
    Guid ScopeVersion,
    [property: AuditRedact(AuditMask.Omit)] Guid PersonNameId,
    [property: AuditRedact(AuditMask.Omit)] Guid ItemId,
    [property: AuditRedact(AuditMask.Omit)] string Digest,
    [property: AuditRedact(AuditMask.Omit)] Guid? DecisionVersion,
    [property: AuditRedact(AuditMask.Omit)] string Decision,
    [property: AuditRedact(AuditMask.Omit)] IReadOnlyList<CourtOrderTextSpan>? Spans = null) : IRequest, ICourtOrderTextDecision;

/// <summary>
/// Says whose record a line of the order is, or corrects it: the copy leaves out every other juvenile, so it has to be known whom it is about. One of the people on
/// that record now. When it changes, every text of the order is asked for again.
/// </summary>
/// <param name="ExpectedVersion">The order's version the custodian was shown.</param>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record NameInspectionLinePersonCommand(
    Guid Id,
    Guid? ExpectedVersion,
    [property: AuditRedact(AuditMask.Omit)] Guid LineId,
    [property: AuditRedact(AuditMask.Omit)] Guid NameId) : IRequest;

public sealed class GetInspectionCopyReviewValidator : AbstractValidator<GetInspectionCopyReviewQuery>
{
    public GetInspectionCopyReviewValidator() => RuleFor(x => x.Id).NotEmpty();
}

public sealed class DecideInspectionCopyTextValidator : AbstractValidator<DecideInspectionCopyTextCommand>
{
    public DecideInspectionCopyTextValidator()
    {
        CourtOrderTextReading.Decision(this);
        RuleFor(x => x.PersonNameId).NotEmpty();
        RuleFor(x => x.Decision).Must(d => CourtOrderTexts.InspectionDecisions.Contains(d))
            .WithMessage("Say whether the text is printed whole, printed without what you mark, or left off.");
        RuleFor(x => x.Spans).NotEmpty().When(x => x.Decision == CourtOrderTexts.PrintMarked).WithMessage("Mark what is not to be printed.");
        RuleFor(x => x.Spans).Must(s => s is null or { Count: 0 }).When(x => x.Decision != CourtOrderTexts.PrintMarked)
            .WithMessage("Only a text that is printed without parts of it has marks.");
        RuleFor(x => x.Spans).Must(s => s is null || s.Count <= CourtOrderTexts.MaxSpans)
            .WithMessage($"Mark at most {CourtOrderTexts.MaxSpans} places in one text.");
    }
}

public sealed class NameInspectionLinePersonValidator : AbstractValidator<NameInspectionLinePersonCommand>
{
    public NameInspectionLinePersonValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.LineId).NotEmpty();
        RuleFor(x => x.NameId).NotEmpty();
    }
}

/// <summary>
/// Reads an inspection order for the copy that goes to a person who is not a criminal justice agency, for a custodian of records who may read all of its records as typed. The
/// review and each answer come through here, so nobody answers a text that they would not be shown.
/// </summary>
public sealed class CourtOrderPrivateCopyReview(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICurrentUserContext currentUser, IAgencyModules modules)
{
    /// <summary>The order, its lines that can still be printed, the records whose people a text of them can speak of, and the victims with a pseudonym on those.</summary>
    internal sealed record Opened(
        CourtOrder Order, IReadOnlyList<CourtOrderScopeLine> Lines, CourtOrderPrivateCopyRecords Records, CourtOrderSettings Settings, ScreenSubstitution Screen);

    internal static string TableOf(string recordType) => recordType switch
    {
        CourtOrders.ArrestRecord => "Arrests",
        CourtOrders.CitationRecord => "Citations",
        CourtOrders.IncidentRecord => "Incidents",
        CourtOrders.CaseRecord => "Cases",
        _ => throw new DomainException("court-order.record", "The order lists a record that is not printed for an inspection."),
    };

    /// <param name="scopeVersion">For an answer: the list of records the custodian was shown.</param>
    internal async Task<Opened> OpenAsync(Guid orderId, Guid? scopeVersion, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var access = db.Access;
        // Only a custodian of records finds an inspection order (D21): to anybody else it is not there.
        var order = await CourtOrderRules.FindAsync(db, orderId, cancellationToken);
        order.EnsureInspectionTextsCanBeReviewed(scopeVersion);
        // The texts are read as they were typed, all of them: whoever would be kept from a part of the record cannot say what is printed of it.
        PrintCourtOrderReturnPackageHandler.RequireNeeds("Reading a record through for an inspection", modules, currentUser, access, agencyId);
        var lines = CourtOrderPrivateCopyPeople.LinesOf(order);
        var readable = await CourtOrderRules.ReadableLinesAsync(db, currentUser, access, order, cancellationToken);
        if (lines.Any(l => !readable.Contains(l.Id)))
            throw Unreadable();
        await CourtOrderInspections.RequireNotDeletedAsync(db, lines, cancellationToken);
        var beside = await CourtOrderInspections.SealedBesideAsync(db, order, withDeleted: true, cancellationToken);
        await PrintCourtOrderReturnPackageHandler.RequireLinkedAsync(db, currentUser, access, lines.Select(l => (l.RecordType, l.RecordId)).ToList(),
            lines.SelectMany(l => beside[l.RecordId]).ToHashSet(), Unreadable, cancellationToken);

        var records = await CourtOrderPrivateCopyRecords.ReadAsync(db, access, lines, zones.GetTimeZone(agencyId), cancellationToken);
        // The copy of a case has its report's text, and what is withheld in it tells of whoever is on the report's arrests and citations.
        await PrintCourtOrderReturnPackageHandler.RequireLinkedAsync(db, currentUser, access,
            records.Cases.Values.Select(c => (CourtOrders.IncidentRecord, c.Report)).ToList(), lines.SelectMany(l => beside[l.RecordId]).ToHashSet(), Unreadable, cancellationToken);
        var reports = records.Reports.Keys.Cast<Guid?>().ToList();
        var screen = (await ScreenPseudonyms.LoadAsync(db, currentUser, reports, cancellationToken)).For(reports);
        if (!screen.SeesTrueName && !screen.IsNothing)
            throw Unreadable();
        return new Opened(order, lines, records, await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken), screen);
    }

    internal static DomainException Unreadable() => new("court-order.scope.unreadable",
        "A record on this order, or one linked to it, is one you cannot open or cannot read whole, so you cannot say what is printed of it.");
}

public sealed class GetInspectionCopyReviewHandler(CourtOrderPrivateCopyReview review, IApplicationDbContext db, CourtOrderRecordTrail trail)
    : IRequestHandler<GetInspectionCopyReviewQuery, InspectionCopyReviewDto>
{
    public async Task<InspectionCopyReviewDto> Handle(GetInspectionCopyReviewQuery request, CancellationToken cancellationToken)
    {
        var opened = await review.OpenAsync(request.Id, scopeVersion: null, cancellationToken);
        var (order, lines) = (opened.Order, opened.Lines);
        var choices = await CourtOrderPrivateCopyPeople.ChoicesAsync(db, lines, opened.Records, cancellationToken);
        CourtOrderPrivateCopy? copy = null;
        DomainException? refusal = null;
        try
        {
            copy = await CourtOrderPrivateCopy.ReadAsync(db, order, opened.Records, opened.Settings, cancellationToken);
        }
        catch (DomainException e) when (e.Code is CourtOrders.InspectionPersonCode or CourtOrders.InspectionProtectedCode)
        {
            refusal = e;
        }

        await RecordShownAsync(opened, choices, copy?.Texts ?? [], cancellationToken);
        var places = order.ScopeLines.OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id).Select((l, i) => (l.Id, Place: i + 1)).ToDictionary(l => l.Id, l => l.Place);
        var leftElsewhere = await LeftElsewhereAsync(order, copy?.Texts ?? [], cancellationToken);
        return new InspectionCopyReviewDto(
            order.ContentVersion, order.ScopeVersion, copy?.People.Subject,
            lines.OrderBy(l => places[l.Id]).Select(l => new InspectionCopyLineDto(l.Id, places[l.Id], l.PersonNameId, choices[l.Id].ToList(), copy?.WaitingOn(l.Id))).ToList(),
            copy is null ? [] : copy.Texts.Select(t => Dto(copy, t)).ToList(), refusal?.Code, refusal?.Message);

        InspectionCopyTextDto Dto(CourtOrderPrivateCopy copy, PrivateCopyText t)
        {
            var (last, answer) = (copy.LastAnswerTo(t), copy.AnswerTo(t));
            return new InspectionCopyTextDto(
                copy.ItemIdOf(t), t.LineIds.Select(id => places[id]).Order().ToList(), t.Store, t.Field, t.Text, copy.DigestOf(t), t.IsCityOnly,
                copy.WithheldIn(t).Select(s => new InspectionCopySpanDto(s.Start, s.Length, s.Replacement)).ToList(), leftElsewhere.Contains((t.Store, t.RowId, t.Field)),
                answer?.Decision, CourtOrderTexts.Read(answer?.Spans) ?? [], answer is null ? null : copy.Printed(t), answer?.ReviewedByUserId, answer?.ReviewedAtUtc, last?.Version);
        }
    }

    /// <summary>
    /// Every record the review showed was opened, and a victim whose name is in a text or among the people was seen by their true name: both are on rows of the
    /// record's own (<see cref="CourtOrderRecordTrail"/>), as when the return package shows them.
    /// </summary>
    private async Task RecordShownAsync(
        CourtOrderPrivateCopyReview.Opened opened, ILookup<Guid, InspectionCopyPersonDto> choices, IReadOnlyList<PrivateCopyText> texts, CancellationToken cancellationToken)
    {
        foreach (var record in opened.Lines.Select(l => (Table: CourtOrderPrivateCopyReview.TableOf(l.RecordType), Id: l.RecordId)).Concat(texts.SelectMany(t => t.Records)).Distinct().ToList())
        {
            var (subject, request) = GetCourtOrderTextReviewHandler.OpenedAs[record.Table];
            var scope = trail.OpenScope();
            using (AuditScope.Enter(scope))
            {
                foreach (var person in opened.Lines.Where(l => l.RecordId == record.Id).SelectMany(l => choices[l.Id]))
                    opened.Screen.Person(person.NameId, person.Name, person.DateOfBirth?.ToDateTime(TimeOnly.MinValue));
                foreach (var text in texts.Where(t => t.Records.Contains(record)))
                    opened.Screen.TextWithCodes(text.Text, []);
            }
            await trail.RecordOpenAsync(AuditSubject.ById(subject, record.Id), (request, AuditKind.View), scope, cancellationToken);
        }
    }

    /// <summary>The texts that a custodian left as they are beside a record that another order in force seals or keeps closed.</summary>
    private async Task<IReadOnlySet<(string Store, Guid RowId, string Field)>> LeftElsewhereAsync(
        CourtOrder order, IReadOnlyList<PrivateCopyText> texts, CancellationToken cancellationToken)
    {
        var rows = texts.Select(t => t.RowId).Distinct().ToList();
        var others = db.CourtOrders.AsNoTracking().WhereVisibleTo(db.Access).WhereNotLifted().Where(o => o.Id != order.Id).Select(o => o.Id);
        return (await db.CourtOrderTextReviews.AsNoTracking()
                .Where(r => rows.Contains(r.RowId) && r.Decision == CourtOrderTexts.LeftAsItIs && others.Contains(r.OrderId))
                .Select(r => new { r.Store, r.RowId, r.Field }).ToListAsync(cancellationToken))
            .Select(r => (r.Store, r.RowId, r.Field)).ToHashSet();
    }
}

public sealed class DecideInspectionCopyTextHandler(CourtOrderPrivateCopyReview review, IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<DecideInspectionCopyTextCommand>
{
    public async Task Handle(DecideInspectionCopyTextCommand request, CancellationToken cancellationToken)
    {
        var opened = await review.OpenAsync(request.Id, request.ScopeVersion, cancellationToken);
        var copy = await CourtOrderPrivateCopy.ReadAsync(db, opened.Order, opened.Records, opened.Settings, cancellationToken);
        if (copy.People.Subject != request.PersonNameId)
            throw new DomainException(CourtOrderTexts.InvalidCode, "Whose record this is was corrected since you read the text. Read it again.");
        var text = copy.Texts.FirstOrDefault(t => copy.ItemIdOf(t) == request.ItemId)
                   ?? throw new DomainException(CourtOrderTexts.InvalidCode, "That text is not one this order waits for.");
        var digest = copy.DigestOf(text);
        if (!string.Equals(digest, request.Digest, StringComparison.OrdinalIgnoreCase))
            throw new DomainException(CourtOrderTexts.InvalidCode, "The text has changed since it was read, or what is withheld in it has. Read it again.");
        var spans = CourtOrderTexts.TakesMarks(request.Decision) ? CourtOrderTexts.Normalize(text.Text, [.. request.Spans ?? []]) : [];

        // The order is read again and its version moves with the answer, as in CourtOrderTextReading.DecideAsync: a print, a close, a correction of whose record it is
        // or another custodian's answer meanwhile refuses this, whichever of the two is saved first.
        db.DetachAllTracked();
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureInspectionTextsCanBeReviewed(request.ScopeVersion);
        if (order.ContentVersion != opened.Order.ContentVersion)
            throw new DomainException(CourtOrderTexts.InvalidCode, "The order was changed since you read the text. Read it again.");
        var answer = await db.CourtOrderTextReviews.FirstOrDefaultAsync(r => r.Id == request.ItemId, cancellationToken);
        if (answer?.Version != request.DecisionVersion)
            throw new DomainException(CourtOrderTexts.InvalidCode, "Somebody else decided about this text since you read it. Read it again.");
        db.TouchConcurrencyToken(order);
        if (answer is null)
            db.CourtOrderTextReviews.Add(answer = new CourtOrderTextReview(order.Id, text.LineIds[0], text.Store, text.RowId, text.Field));
        answer.Decide(text.LineIds[0], request.Decision, digest, spans, order.ScopeVersion, tenant.GetUserId(), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class NameInspectionLinePersonHandler(CourtOrderPrivateCopyReview review, IApplicationDbContext db) : IRequestHandler<NameInspectionLinePersonCommand>
{
    public async Task Handle(NameInspectionLinePersonCommand request, CancellationToken cancellationToken)
    {
        var (order, lines, records, _, _) = await review.OpenAsync(request.Id, scopeVersion: null, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        var line = lines.FirstOrDefault(l => l.Id == request.LineId)
                   ?? throw new DomainException(CourtOrders.InspectionPersonCode, "That line is not one of this order that can be printed.");
        if ((await CourtOrderPrivateCopyPeople.ChoicesAsync(db, [line], records, cancellationToken))[line.Id].All(p => p.NameId != request.NameId))
            throw CourtOrderPrivateCopyPeople.NotTheirs();
        if (!order.NamePersonOfInspectionLine(line.Id, request.NameId))
            return;
        // Each was read with somebody else in mind, or with nobody.
        db.CourtOrderTextReviews.RemoveRange(await db.CourtOrderTextReviews.Where(r => r.OrderId == order.Id).ToListAsync(cancellationToken));
        await db.SaveChangesAsync(cancellationToken);
    }
}
