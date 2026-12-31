using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.Holds;

/// <summary>
/// Holds evidence (roadmap 1.11, D11): one item, or every item of the agency on a report, in any role, now and later. Returns the
/// hold's id. An item or report the caller may not see is not found.
/// </summary>
/// <param name="ItemId">The item, or the report: exactly one of them.</param>
/// <param name="Court">With <paramref name="OrderNumber"/>, for a court's order to keep it, and for no other reason.</param>
/// <param name="Note">Why, in words: required for <see cref="EvidenceHoldReason.Other"/>. Shown only to those who may place holds.</param>
[RequiresPermission(Permissions.EvidenceHold)]
[Audited(AuditKind.Change)]
public sealed record PlaceEvidenceHoldCommand(
    EvidenceHoldReason Reason,
    Guid? ItemId = null,
    [property: AuditKeep] string? OwnerType = null,
    Guid? OwnerId = null,
    [property: AuditRedact(AuditMask.Omit)] string? Court = null,
    [property: AuditRedact(AuditMask.Omit)] string? OrderNumber = null,
    [property: AuditRedact(AuditMask.Omit)] string? Note = null) : IRequest<Guid>, IRateLimitedCommand, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => ItemId is { } item
        ? [AuditSubject.ById(AuditSubjects.EvidenceItem, item)]
        : OwnerId is { } report ? [AuditSubject.ById(AuditSubjects.FromOwnerType(OwnerType), report)] : [];
}

/// <summary>
/// Lifts a hold someone placed (roadmap 1.11, D11), with the reason; one placed for a court's order only with the releasing order's
/// court and number. The hold and its lift are kept. Whoever lifts it may not approve the item's disposition (D15, PR 5a).
/// </summary>
[RequiresPermission(Permissions.EvidenceHold)]
[Audited(AuditKind.Change, Subject = AuditSubjects.EvidenceHold, SubjectKey = nameof(HoldId))]
public sealed record LiftEvidenceHoldCommand(
    Guid HoldId,
    [property: AuditRedact(AuditMask.Omit)] string Reason,
    [property: AuditRedact(AuditMask.Omit)] string? Court = null,
    [property: AuditRedact(AuditMask.Omit)] string? OrderNumber = null) : IRequest;

/// <summary>
/// Releases a hold the records give that does not end by itself (roadmap 1.11, D11): a voided report's
/// (<see cref="EvidenceHoldReleaseKind.VoidedReport"/>, with the reason) or a prosecution's
/// (<see cref="EvidenceHoldReleaseKind.ProsecutionConcluded"/>, with the court or prosecutor's office, the cause number or reference
/// and the day it concluded). It attests a fact about the report, so the caller must see it. A conclusion recorded wrongly is recorded
/// again, and the last one stands; a filing sent after the day it concluded holds the evidence still. Returns the release's id.
/// </summary>
[RequiresPermission(Permissions.EvidenceHold)]
[Audited(AuditKind.Change)]
public sealed record ReleaseDerivedHoldCommand(
    EvidenceHoldReleaseKind Kind,
    [property: AuditKeep] string OwnerType,
    Guid OwnerId,
    [property: AuditRedact(AuditMask.Omit)] string? Reason = null,
    [property: AuditRedact(AuditMask.Omit)] string? Court = null,
    [property: AuditRedact(AuditMask.Omit)] string? Reference = null,
    [property: AuditRedact(AuditMask.Omit)] DateOnly? ProsecutionConcludedOn = null) : IRequest<Guid>, IRateLimitedCommand, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(OwnerType), OwnerId)];
}

/// <summary>
/// The holds over one item (roadmap 1.11, D11), placed and derived, each told as the reader may know it (D24,
/// <see cref="EvidenceHoldViews"/>); null when the caller may not see the item. Of one they are told of by its tag alone, one legal hold and
/// nothing else, whatever holds it (roadmap 1.20).
/// </summary>
/// <param name="IncludeLifted">The placed holds since lifted too, for a holder of <c>evidence.hold</c>.</param>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.EvidenceItem, SubjectKey = nameof(ItemId))]
public sealed record GetEvidenceHoldsQuery(Guid ItemId, bool IncludeLifted = false) : IRequest<EvidenceItemHoldsDto?>;

/// <summary>
/// What a report holds (roadmap 1.11, D11): the holds placed on it, and whether it gives one that a person must release. Null when the
/// caller may not see the report. That an order of the register holds the report's evidence is not said here: it would tell whoever
/// opens the report that the order exists (D24).
/// </summary>
[RequiresPermission(Permissions.EvidenceRead)]
[Audited(AuditKind.View)]
public sealed record GetReportEvidenceHoldsQuery([property: AuditKeep] string OwnerType, Guid OwnerId, bool IncludeLifted = false)
    : IRequest<EvidenceReportHoldsDto?>, IAuditSubjectSource
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(OwnerType), OwnerId)];
}

/// <summary>One hold, as the reader may know it (D24).</summary>
/// <param name="Reason">
/// An order of the register reads <see cref="EvidenceHoldReason.LegalHold"/> to a reader without <c>court-order.read</c>.
/// </param>
/// <param name="HoldId">The hold to lift; null for one the records give, and for one the reader may not lift.</param>
/// <param name="OwnerType">The report it is on or comes from, when the reader may see that report and be told of it.</param>
/// <param name="OnUnseenReport">It is on, or comes from, a report the reader may not see: "a related report".</param>
/// <param name="CourtOrderId">The order of the register that gives it, for a reader who may open the register.</param>
/// <param name="Court">With the number, the note and who placed it: only for a reader who may lift it.</param>
/// <param name="Lift">How it ended, on a hold since lifted.</param>
public sealed record EvidenceHoldDto(
    EvidenceHoldReason Reason,
    Guid? HoldId,
    string? OwnerType,
    Guid? OwnerId,
    bool OnUnseenReport,
    Guid? CourtOrderId,
    string? Court,
    string? OrderNumber,
    string? Note,
    DateTime? PlacedAtUtc,
    Guid? PlacedByUserId,
    string? PlacedByName,
    EvidenceHoldReleaseDto? Lift);

/// <summary>How a hold ended: a lift, or the release of one the records gave.</summary>
/// <param name="Reference">The releasing order's number, or the prosecution's cause number or reference.</param>
public sealed record EvidenceHoldReleaseDto(
    Guid Id,
    EvidenceHoldReleaseKind Kind,
    string? Court,
    string? Reference,
    DateOnly? ProsecutionConcludedOn,
    string? Reason,
    DateTime RecordedAtUtc,
    Guid RecordedByUserId,
    string RecordedByName)
{
    public static EvidenceHoldReleaseDto Of(EvidenceHoldRelease release) => new(
        release.Id, release.Kind, release.Court, release.Reference, release.ProsecutionConcludedOn, release.Reason, release.RecordedAtUtc,
        release.RecordedByUserId, release.RecordedByName);
}

/// <summary>
/// What keeps one item: the holds over it, none when nothing holds it, and how long it is kept (PR 4b), null once its custody has ended.
/// </summary>
public sealed record EvidenceItemHoldsDto(
    Guid ItemId, string TagNumber, IReadOnlyList<EvidenceHoldDto> Holds, EvidenceRetentionDto? Retention = null) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Holds
        .Where(h => h.OwnerId is not null)
        .Select(h => AuditSubject.ById(AuditSubjects.FromOwnerType(h.OwnerType), h.OwnerId!.Value))
        .Prepend(AuditSubject.ById(AuditSubjects.EvidenceItem, ItemId))
        .Distinct();
}

/// <summary>What a report holds.</summary>
/// <param name="VoidedReportHeld">The report is voided and its evidence is held until someone releases it.</param>
/// <param name="ProsecutionPending">It leads to a prosecution nobody recorded as concluded, which holds its evidence.</param>
/// <param name="Releases">What was released on it, newest first: only for a holder of <c>evidence.hold</c>.</param>
public sealed record EvidenceReportHoldsDto(
    string OwnerType, Guid OwnerId, IReadOnlyList<EvidenceHoldDto> Holds, bool VoidedReportHeld, bool ProsecutionPending,
    IReadOnlyList<EvidenceHoldReleaseDto> Releases);

public sealed class PlaceEvidenceHoldValidator : AbstractValidator<PlaceEvidenceHoldCommand>
{
    public PlaceEvidenceHoldValidator()
    {
        RuleFor(c => c.Reason).Must(EvidenceHoldRules.IsPlaceable)
            .WithMessage("Choose a court order, a legal hold, the prosecutor or another reason.");
        RuleFor(c => c.ItemId).NotEqual(Guid.Empty);
        RuleFor(c => c.ItemId).Null().When(c => c.OwnerId is not null || c.OwnerType is not null)
            .WithMessage("Hold an item or a report, not both.");
        RuleFor(c => c.OwnerId).Must(id => id is { } owner && owner != Guid.Empty).When(c => c.ItemId is null)
            .WithMessage("Name the item or the report to hold.");
        RuleFor(c => c.OwnerType).Must(InvolvementOwnerTypes.IsSupported).When(c => c.ItemId is null)
            .WithMessage("The report is an incident, arrest or citation.");
        this.AddLine(c => c.Court, EvidenceHold.CourtMaxLength, "court's name");
        this.AddLine(c => c.OrderNumber, EvidenceHold.NumberMaxLength, "order number");
        this.AddWords(c => c.Note, "note");
        When(c => c.Reason == EvidenceHoldReason.CourtOrder, () =>
        {
            RuleFor(c => c.Court).NotEmpty().WithMessage("Name the court that ordered the evidence kept.");
            RuleFor(c => c.OrderNumber).NotEmpty().WithMessage("Give the order's or cause number.");
        }).Otherwise(() =>
        {
            RuleFor(c => c.Court).Must(string.IsNullOrWhiteSpace).WithMessage("A court goes with a court order.");
            RuleFor(c => c.OrderNumber).Must(string.IsNullOrWhiteSpace).WithMessage("An order number goes with a court order.");
        });
        RuleFor(c => c.Note).NotEmpty().When(c => c.Reason == EvidenceHoldReason.Other)
            .WithMessage($"Say why the evidence is held, in at least {EvidenceHold.NoteMinLength} characters.");
    }
}

public sealed class LiftEvidenceHoldValidator : AbstractValidator<LiftEvidenceHoldCommand>
{
    public LiftEvidenceHoldValidator()
    {
        RuleFor(c => c.HoldId).NotEmpty();
        RuleFor(c => c.Reason).NotEmpty().WithMessage($"Say why the hold is lifted, in at least {EvidenceHold.NoteMinLength} characters.");
        this.AddWords(c => c.Reason, "reason");
        this.AddLine(c => c.Court, EvidenceHold.CourtMaxLength, "court's name");
        this.AddLine(c => c.OrderNumber, EvidenceHold.NumberMaxLength, "order number");
    }
}

public sealed class ReleaseDerivedHoldValidator : AbstractValidator<ReleaseDerivedHoldCommand>
{
    public ReleaseDerivedHoldValidator()
    {
        RuleFor(c => c.Kind).Must(k => k is EvidenceHoldReleaseKind.VoidedReport or EvidenceHoldReleaseKind.ProsecutionConcluded)
            .WithMessage("Release a voided report's evidence or a concluded prosecution's; a hold someone placed is lifted.");
        RuleFor(c => c.OwnerType).Must(InvolvementOwnerTypes.IsSupported).WithMessage("The report is an incident, arrest or citation.");
        RuleFor(c => c.OwnerId).NotEmpty();
        this.AddWords(c => c.Reason, "reason");
        this.AddLine(c => c.Court, EvidenceHold.CourtMaxLength, "court's name");
        this.AddLine(c => c.Reference, EvidenceHold.NumberMaxLength, "reference");
        When(c => c.Kind == EvidenceHoldReleaseKind.ProsecutionConcluded, () =>
        {
            RuleFor(c => c.Court).NotEmpty().WithMessage("Name the court, or the prosecutor's office that declined the case.");
            RuleFor(c => c.Reference).NotEmpty().WithMessage("Give the cause number, or the prosecutor's reference.");
            RuleFor(c => c.ProsecutionConcludedOn).NotNull().WithMessage("Give the day the prosecution concluded.");
        });
        When(c => c.Kind == EvidenceHoldReleaseKind.VoidedReport, () =>
        {
            RuleFor(c => c.Reason).NotEmpty()
                .WithMessage($"Say why the voided report's evidence is released, in at least {EvidenceHold.NoteMinLength} characters.");
            RuleFor(c => c.Court).Must(string.IsNullOrWhiteSpace).WithMessage("A court goes with a prosecution.");
            RuleFor(c => c.Reference).Must(string.IsNullOrWhiteSpace).WithMessage("A reference goes with a prosecution.");
            RuleFor(c => c.ProsecutionConcludedOn).Null().WithMessage("A day of conclusion goes with a prosecution.");
        });
    }
}

public sealed class GetReportEvidenceHoldsValidator : AbstractValidator<GetReportEvidenceHoldsQuery>
{
    public GetReportEvidenceHoldsValidator()
    {
        RuleFor(q => q.OwnerType).Must(InvolvementOwnerTypes.IsSupported).WithMessage("The report is an incident, arrest or citation.");
        RuleFor(q => q.OwnerId).NotEmpty();
    }
}

internal static class EvidenceHoldValidation
{
    public static void AddLine<T>(this AbstractValidator<T> validator, System.Linq.Expressions.Expression<Func<T, string?>> field, int maxLength, string what) =>
        validator.RuleFor(field).Custom((text, context) =>
        {
            if (EvidenceHoldText.LineProblem(text, maxLength, what) is { } problem)
                context.AddFailure(problem);
        });

    public static void AddWords<T>(this AbstractValidator<T> validator, System.Linq.Expressions.Expression<Func<T, string?>> field, string what) =>
        validator.RuleFor(field).Custom((text, context) =>
        {
            if (EvidenceHoldText.WordsProblem(text, what) is { } problem)
                context.AddFailure(problem);
        });
}

/// <summary>What the hold requests share: finding what a hold is on, past nothing the caller may not see.</summary>
internal static class EvidenceHoldAccess
{
    /// <summary>The answer for a hold that does not exist, is another agency's, or is on what the caller may not see: a 404.</summary>
    internal const string NotFoundMessage = "Evidence hold record not found.";

    /// <summary>The report is one the caller may see, or "Incident record not found.", as for a report that does not exist.</summary>
    public static async Task EnsureReportVisibleAsync(IApplicationDbContext db, string ownerType, Guid ownerId, CancellationToken cancellationToken)
    {
        if (!await SeesReportAsync(db, ownerType, ownerId, cancellationToken))
            throw new InvalidOperationException($"{ownerType} record not found.");
    }

    public static async Task<bool> SeesReportAsync(IApplicationDbContext db, string ownerType, Guid ownerId, CancellationToken cancellationToken) =>
        (await EvidenceItemViews.VisibleReportsAsync(db, [(ownerType, ownerId)], cancellationToken)).Contains(ownerId);
}

/// <summary>
/// What a reader is told of a hold (roadmap 1.11, D24). Everyone who sees the item learns that it is held and why, by the reason's
/// name alone. A report the reader may not see, or that holds the item only through one they may not see, is "a related report"; where a
/// court sealed one of the two, it is told as a legal hold instead, which is what the item's own report would be (roadmap 1.20). An
/// order of the register is "legal hold" to anyone without <c>court-order.read</c>, told exactly as a placed one is to a reader who may
/// not place holds: with no report, no date and no name. So it is to a reader of the register where the order's own page keeps the line from
/// them, for a victim's sake above all (roadmap 1.27; the owner's yes of 24 December 2026): the hold would name the report beside the order. The court, the number, the words typed and who placed it are for a holder of
/// <c>evidence.hold</c> who may see the report it is on: a note can name an internal investigation, and the officer it is about can
/// hold the item.
/// </summary>
/// <remarks>
/// It hides which it is from whoever may not place holds, unless they read the audit log, which has no row of an order's hold being
/// placed. A holder of <c>evidence.hold</c> who sees every report, and not the register, reads the particulars of every placed hold, so
/// a legal hold without any tells them an order may be behind it. Accepted (the builder's decision, 22 December 2026): they must be
/// able to tell a hold they can lift from one they cannot.
/// </remarks>
internal sealed class EvidenceHoldViews(
    bool seesParticulars, bool seesCourtOrders, IReadOnlySet<Guid> visibleReports, IReadOnlySet<Guid> sealedReports,
    IReadOnlySet<(Guid OrderId, Guid SourceId)> orderedUnsaid)
{
    /// <param name="item">The item whose holds they are; null for a report's own.</param>
    public static async Task<EvidenceHoldViews> ForAsync(IApplicationDbContext db, ICurrentUserContext currentUser,
        IEnumerable<EvidenceHoldFact> facts, EvidenceItem? item, CancellationToken cancellationToken)
    {
        var reports = facts.Where(f => f.SourceType is not null).SelectMany(f => f.ListedOn.Append((f.SourceType!, f.SourceId!.Value))).Distinct().ToList();
        var visible = (await EvidenceItemViews.VisibleReportsAsync(db, reports, cancellationToken)).ToHashSet();
        var unsaid = await OrderedUnsaidAsync(db, currentUser, facts, visible.ToHashSet(), cancellationToken);
        // A victim's vehicle on a report that hides it and on one that does not (the owner's ruling of 23 December 2026): the other is told
        // of as one out of the reader's sight is.
        if (item is not null)
            visible.ExceptWith(await ScreenPseudonyms.ReportsTellingOfVehicleAsync(db, currentUser, item, reports, cancellationToken));
        var unseen = reports.Select(r => r.Item2).Where(id => !visible.Contains(id)).Distinct().ToList();
        return new(currentUser.HasPermission(Permissions.EvidenceHold), db.Access.CanReadCourtOrders, visible,
            await SealedToReaderAsync(db, unseen, cancellationToken), unsaid);
    }

    /// <summary>Of <paramref name="unseen"/>, reports out of the reader's sight, those that a court sealed to them: nothing is told of one.</summary>
    internal static async Task<IReadOnlySet<Guid>> SealedToReaderAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> unseen, CancellationToken cancellationToken) =>
        unseen.Count == 0 || !db.Access.SealedRecordsHidden || db.Access.SeesEverySeal
            ? new HashSet<Guid>()
            : await db.Access.RestrictedRecords!.SealsClosedTo(db.Access).Where(id => unseen.Contains(id)).ToHashSetAsync(cancellationToken);

    /// <summary>
    /// Each order of the register that holds the item, with a report it holds it through, where the order's page shows the reader no line of the order on that
    /// report or its case (<see cref="CourtOrderRules.ReadableLinesAsync"/>, the one rule of what the page shows): a report with a victim whose name is kept from
    /// them, an arrest that lists such a victim, a line that was carried out on either, or one that names a person to somebody who reads no name records. Named
    /// beside the order, the hold would say what the page does not: that the order has a line on the report, whose own page then says by elimination whom the
    /// pseudonym stands for. A report the reader may not see is told as "a related report" (D24), unless a victim's name is kept from them on it. An order the
    /// reader does not find at all, such as one to destroy a record that was kept closed (1.20 PR 7b-4), is told of on no report, seen or not.
    /// </summary>
    /// <param name="visibleReports">The reports of <paramref name="facts"/> that the reader may see.</param>
    private static async Task<IReadOnlySet<(Guid OrderId, Guid SourceId)>> OrderedUnsaidAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, IEnumerable<EvidenceHoldFact> facts, IReadOnlySet<Guid> visibleReports,
        CancellationToken cancellationToken)
    {
        var unsaid = new HashSet<(Guid, Guid)>();
        var ordered = facts.Where(f => f is { IsDerived: true, Reason: EvidenceHoldReason.CourtOrder, CourtOrderId: not null, SourceId: not null })
            .Select(f => (OrderId: f.CourtOrderId!.Value, SourceType: f.SourceType!, SourceId: f.SourceId!.Value)).Distinct().ToList();
        if (ordered.Count == 0 || !db.Access.CanReadCourtOrders)
            return unsaid;
        var withheld = await CourtOrderInvolvements.WithheldAsync(
            db, currentUser, db.Access, ordered.Select(o => (o.SourceType, o.SourceId)), withArrests: false, cancellationToken);
        var orderIds = ordered.Select(o => o.OrderId).Distinct().ToList();
        var orders = await db.CourtOrders.AsNoTracking().WhereVisibleTo(db.Access).Where(o => orderIds.Contains(o.Id)).ToDictionaryAsync(o => o.Id, cancellationToken);
        var said = new HashSet<(Guid, Guid)>();
        foreach (var order in orders.Values)
        {
            var readable = await CourtOrderRules.ReadableLinesAsync(db, currentUser, db.Access, order, cancellationToken);
            var lines = order.ScopeLines.Where(l => readable.Contains(l.Id)).ToList();
            // A line on a case holds through its report.
            var reportOf = await CourtOrderInvolvements.IncidentsOfAsync(
                db, db.Access, lines.Where(l => l.RecordType == CourtOrders.CaseRecord).Select(l => l.RecordId).Distinct().ToList(), cancellationToken);
            said.UnionWith(lines.Select(l => (order.Id, reportOf.GetValueOrDefault(l.RecordId, l.RecordId))));
        }
        unsaid.UnionWith(ordered.Where(o => withheld.Contains(o.SourceId) || !orders.ContainsKey(o.OrderId)
                                            || (visibleReports.Contains(o.SourceId) && !said.Contains((o.OrderId, o.SourceId))))
            .Select(o => (o.OrderId, o.SourceId)));
        return unsaid;
    }

    /// <summary>
    /// Each hold as the reader may know it, those that read alike told once: how many reports they may not see is not theirs to count. In
    /// the order of what is shown and of nothing else, since a placed hold standing before a derived one would tell them apart. A lifted
    /// hold only with its lift: without it, it would read as one in force.
    /// </summary>
    public IReadOnlyList<EvidenceHoldDto> Show(IEnumerable<EvidenceHoldFact> facts, IReadOnlyDictionary<Guid, EvidenceHoldRelease>? lifts = null) =>
        InOrder(facts.Select(f => (Lift: lifts is not null && f.Placed is { } placed ? lifts.GetValueOrDefault(placed.Id) : null, Fact: f))
            .Select(f => (f.Lift, Shown: Show(f.Fact, f.Lift)))
            .Where(f => f.Lift is null || f.Shown.Lift is not null)
            .Select(f => f.Shown));

    /// <summary>Holds as a reader is told them, those that read alike once, in the order of what they are told.</summary>
    public static IReadOnlyList<EvidenceHoldDto> InOrder(IEnumerable<EvidenceHoldDto> shown) =>
        shown.Distinct()
            .OrderBy(h => h.Lift is not null)
            .ThenBy(h => h.Reason)
            .ThenBy(h => h.OnUnseenReport)
            .ThenBy(h => h.PlacedAtUtc)
            .ThenBy(h => h.OwnerType, StringComparer.Ordinal)
            .ThenBy(h => h.OwnerId)
            .ToList();

    private EvidenceHoldDto Show(EvidenceHoldFact fact, EvidenceHoldRelease? lift)
    {
        var fromRegister = fact is { IsDerived: true, Reason: EvidenceHoldReason.CourtOrder };
        var reason = fromRegister && (!seesCourtOrders || (fact is { CourtOrderId: { } order, SourceId: { } ordered } && orderedUnsaid.Contains((order, ordered))))
            ? EvidenceHoldReason.LegalHold
            : fact.Reason;
        // Named only to whoever sees a report it holds the item through: else the name would tell of a link to a report out of their sight.
        var shown = fact.SourceId is { } source && visibleReports.Contains(source) && fact.ListedOn.Any(r => visibleReports.Contains(r.OwnerId));
        var unseen = fact.SourceId is not null && !shown;
        // Told alike, whichever it is: a legal hold the reader may not have the particulars of, and an order they may not know of.
        if (reason == EvidenceHoldReason.LegalHold && (fromRegister || !seesParticulars || unseen))
            return Bare(reason);
        if (unseen && fact.ListedOn.Select(r => r.OwnerId).Append(fact.SourceId!.Value).Any(sealedReports.Contains))
            return Bare(EvidenceHoldReason.LegalHold);

        var dto = Bare(reason) with
        {
            OwnerType = shown ? fact.SourceType : null,
            OwnerId = shown ? fact.SourceId : null,
            OnUnseenReport = unseen,
            CourtOrderId = fact.CourtOrderId,
        };
        return fact.Placed is { } hold && seesParticulars && !unseen
            ? dto with
            {
                HoldId = hold.Id,
                Court = hold.Court,
                OrderNumber = hold.OrderNumber,
                Note = hold.Note,
                PlacedAtUtc = hold.PlacedAtUtc,
                PlacedByUserId = hold.PlacedByUserId,
                PlacedByName = hold.PlacedByName,
                Lift = lift is null ? null : EvidenceHoldReleaseDto.Of(lift),
            }
            : dto;
    }

    /// <summary>That there is such a hold, and nothing else of it.</summary>
    public static EvidenceHoldDto Bare(EvidenceHoldReason reason) =>
        new(reason, null, null, null, false, null, null, null, null, null, null, null, null);
}

public sealed class PlaceEvidenceHoldHandler(IApplicationDbContext db, ITenantProvider tenant, IUserLookupService users)
    : IRequestHandler<PlaceEvidenceHoldCommand, Guid>
{
    public async Task<Guid> Handle(PlaceEvidenceHoldCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var actor = await EvidenceItemRules.ActorAsync(tenant, users, cancellationToken);
        var terms = new EvidenceHoldTerms(request.Reason, request.Court, request.OrderNumber, request.Note);
        EvidenceHold hold;
        if (request.ItemId is { } itemId)
        {
            hold = EvidenceHold.OnItem(await EvidenceItemRules.FindAsync(db, agencyId, itemId, cancellationToken), terms, actor, DateTime.UtcNow);
        }
        else
        {
            await EvidenceHoldAccess.EnsureReportVisibleAsync(db, request.OwnerType!, request.OwnerId!.Value, cancellationToken);
            hold = EvidenceHold.OnReport(tenant.GetJurisdictionId(), agencyId, request.OwnerType!, request.OwnerId.Value, terms, actor, DateTime.UtcNow);
        }
        // The save writes the token of every active item the hold covers (D9, EvidenceHoldTokens).
        db.EvidenceHolds.Add(hold);
        await db.SaveChangesAsync(cancellationToken);
        return hold.Id;
    }
}

public sealed class LiftEvidenceHoldHandler(IApplicationDbContext db, ITenantProvider tenant, IUserLookupService users)
    : IRequestHandler<LiftEvidenceHoldCommand>
{
    public async Task Handle(LiftEvidenceHoldCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var actor = await EvidenceItemRules.ActorAsync(tenant, users, cancellationToken);
        var hold = await db.EvidenceHolds.AsNoTracking().FirstOrDefaultAsync(h => h.Id == request.HoldId && h.AgencyId == agencyId, cancellationToken)
            ?? throw new InvalidOperationException(EvidenceHoldAccess.NotFoundMessage);
        string? tag = null;
        if (hold.EvidenceItemId is { } itemId)
        {
            tag = await EvidenceItemRules.Visible(db, agencyId).Where(i => i.Id == itemId).Select(i => i.TagNumber).FirstOrDefaultAsync(cancellationToken)
                ?? throw new InvalidOperationException(EvidenceHoldAccess.NotFoundMessage);
        }
        else if (!await EvidenceHoldAccess.SeesReportAsync(db, hold.OwnerType!, hold.OwnerId!.Value, cancellationToken))
        {
            throw new InvalidOperationException(EvidenceHoldAccess.NotFoundMessage);
        }
        if (await db.EvidenceHoldReleases.AnyAsync(r => r.EvidenceHoldId == hold.Id, cancellationToken))
            throw new DomainException("evidence.hold.lifted", "This hold was already lifted.");

        db.EvidenceHoldReleases.Add(EvidenceHoldRelease.Lift(hold, tag, request.Reason, request.Court, request.OrderNumber, actor, DateTime.UtcNow));
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class ReleaseDerivedHoldHandler(
    IApplicationDbContext db, ITenantProvider tenant, IUserLookupService users, IAgencyTimeZoneProvider timeZones)
    : IRequestHandler<ReleaseDerivedHoldCommand, Guid>
{
    public async Task<Guid> Handle(ReleaseDerivedHoldCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        var actor = await EvidenceItemRules.ActorAsync(tenant, users, cancellationToken);
        await EvidenceHoldAccess.EnsureReportVisibleAsync(db, request.OwnerType, request.OwnerId, cancellationToken);

        var now = DateTime.UtcNow;
        EvidenceHoldRelease release;
        if (request.Kind == EvidenceHoldReleaseKind.VoidedReport)
        {
            if (!(await EvidenceHoldFacts.OnReportAsync(db, request.OwnerType, request.OwnerId, cancellationToken)).VoidedHeld)
                throw new DomainException("evidence.hold.nothing-to-release", "This report is not voided, or its evidence was already released.");
            release = EvidenceHoldRelease.OfVoidedReport(tenant.GetJurisdictionId(), agencyId, request.OwnerType, request.OwnerId, request.Reason, actor, now);
        }
        else
        {
            var concludedOn = request.ProsecutionConcludedOn ?? throw new DomainException("evidence.hold.concluded-on", "Give the day the prosecution concluded.");
            var today = EvidenceItemRules.AgencyDate(timeZones, agencyId, now);
            // Checked before its next day is asked for: the last day there is has none.
            if (EvidenceHoldRelease.ConclusionProblem(concludedOn, today) is { } problem)
                throw new DomainException("evidence.hold.concluded-on", problem);
            release = EvidenceHoldRelease.OfProsecution(tenant.GetJurisdictionId(), agencyId, request.OwnerType, request.OwnerId, request.Court,
                request.Reference, concludedOn, request.Reason, actor, now, today,
                AgencyTimeZone.DayStartUtc(concludedOn.AddDays(1), timeZones.GetTimeZone(agencyId)));
            // An arrest or a citation leads to a prosecution by itself, an incident only through its case.
            if (request.OwnerType == InvolvementOwnerTypes.Incident)
            {
                var sent = await EvidenceHoldFacts.FirstSentAtUtcAsync(db, request.OwnerId, cancellationToken)
                    ?? throw new DomainException("evidence.hold.nothing-to-release",
                        "This incident's case was never sent to the prosecutor. Record the conclusion on the arrest or citation it is about.");
                if (sent > release.CoversFilingsUntilUtc)
                    throw new DomainException("evidence.hold.concluded-on", "The case was first sent to the prosecutor after that day.");
            }
            // A citation begins its prosecution. An arrest may follow one that is over, as on a warrant after judgment.
            else if (request.OwnerType == InvolvementOwnerTypes.Citation
                     && concludedOn < DateOnly.FromDateTime(await db.Citations.Where(c => c.Id == request.OwnerId).Select(c => c.IssueDate).SingleAsync(cancellationToken)))
                throw new DomainException("evidence.hold.concluded-on", "The citation was issued after that day.");
        }
        db.EvidenceHoldReleases.Add(release);
        await db.SaveChangesAsync(cancellationToken);
        return release.Id;
    }
}

public sealed class GetEvidenceHoldsHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IAgencyTimeZoneProvider timeZones)
    : IRequestHandler<GetEvidenceHoldsQuery, EvidenceItemHoldsDto?>
{
    public async Task<EvidenceItemHoldsDto?> Handle(GetEvidenceHoldsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var item = await EvidenceItemRules.VisibleOrTagOnly(db, agencyId).AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == request.ItemId, cancellationToken);
        if (item is null)
            return null;
        if ((await EvidenceItemRules.TagOnlyAmongAsync(db, agencyId, [item.Id], cancellationToken)).Count > 0)
            return new EvidenceItemHoldsDto(item.Id, item.TagNumber, [EvidenceHoldViews.Bare(EvidenceHoldReason.LegalHold)]);

        var facts = item.Status == EvidenceStatus.Disposed
            ? []
            : (await EvidenceHoldFacts.ForItemsAsync(db, [item], cancellationToken)).GetValueOrDefault(item.Id) ?? [];
        var lifts = new Dictionary<Guid, EvidenceHoldRelease>();
        if (request.IncludeLifted && currentUser.HasPermission(Permissions.EvidenceHold))
        {
            var reports = await EvidenceHoldFacts.Listed(db).Where(p => p.PropertyItemId == item.PropertyItemId).Select(p => p.OwnerId).Distinct().ToListAsync(cancellationToken);
            facts = [.. facts, .. await LiftedAsync(db, h => h.EvidenceItemId == item.Id || (h.OwnerId != null && reports.Contains(h.OwnerId.Value)), lifts, cancellationToken)];
        }
        var views = await EvidenceHoldViews.ForAsync(db, currentUser, facts, item, cancellationToken);
        var kept = item.Status == EvidenceStatus.Disposed
            ? null
            : (await (await EvidenceEligibility.ReadAsync(db, timeZones, item.AgencyId, cancellationToken)).ForItemsAsync([item], cancellationToken))[item.Id];
        return new EvidenceItemHoldsDto(item.Id, item.TagNumber, views.Show(facts, lifts), kept);
    }

    /// <summary>The placed holds since lifted, with their lifts put in <paramref name="lifts"/>.</summary>
    internal static async Task<IReadOnlyList<EvidenceHoldFact>> LiftedAsync(IApplicationDbContext db,
        System.Linq.Expressions.Expression<Func<EvidenceHold, bool>> on, Dictionary<Guid, EvidenceHoldRelease> lifts, CancellationToken cancellationToken)
    {
        var agencyId = db.Access.AgencyId;
        var rows = await db.EvidenceHolds.AsNoTracking().Where(h => h.AgencyId == agencyId).Where(on)
            .Join(db.EvidenceHoldReleases.AsNoTracking(), h => h.Id, r => r.EvidenceHoldId, (h, r) => new { Hold = h, Lift = r })
            .ToListAsync(cancellationToken);
        foreach (var row in rows)
            lifts[row.Hold.Id] = row.Lift;
        return rows.Select(x => EvidenceHoldFact.Of(x.Hold)).ToList();
    }
}

public sealed class GetReportEvidenceHoldsHandler(IApplicationDbContext db, ICurrentUserContext currentUser)
    : IRequestHandler<GetReportEvidenceHoldsQuery, EvidenceReportHoldsDto?>
{
    public async Task<EvidenceReportHoldsDto?> Handle(GetReportEvidenceHoldsQuery request, CancellationToken cancellationToken)
    {
        if (!await EvidenceHoldAccess.SeesReportAsync(db, request.OwnerType, request.OwnerId, cancellationToken))
            return null;

        IReadOnlyList<EvidenceHoldFact> facts = (await EvidenceHoldFacts.InForce(db)
                .Where(h => h.OwnerType == request.OwnerType && h.OwnerId == request.OwnerId)
                .ToListAsync(cancellationToken))
            .Select(EvidenceHoldFact.Of)
            .ToList();
        var lifts = new Dictionary<Guid, EvidenceHoldRelease>();
        IReadOnlyList<EvidenceHoldReleaseDto> releases = [];
        if (currentUser.HasPermission(Permissions.EvidenceHold))
        {
            if (request.IncludeLifted)
                facts = [.. facts, .. await GetEvidenceHoldsHandler.LiftedAsync(db, h => h.OwnerType == request.OwnerType && h.OwnerId == request.OwnerId, lifts, cancellationToken)];
            var agencyId = db.Access.AgencyId;
            releases = (await db.EvidenceHoldReleases.AsNoTracking()
                    // Not an ended link's: it would tell of evidence on a report at the link's other end.
                    .Where(r => r.AgencyId == agencyId && r.OwnerType == request.OwnerType && r.OwnerId == request.OwnerId
                                && r.Kind != EvidenceHoldReleaseKind.LinkEnded)
                    .OrderByDescending(r => r.RecordedAtUtc)
                    .ToListAsync(cancellationToken))
                .Select(EvidenceHoldReleaseDto.Of)
                .ToList();
        }
        var views = await EvidenceHoldViews.ForAsync(db, currentUser, facts, item: null, cancellationToken);
        var (voidedHeld, pending) = await EvidenceHoldFacts.OnReportAsync(db, request.OwnerType, request.OwnerId, cancellationToken);
        return new EvidenceReportHoldsDto(request.OwnerType, request.OwnerId, views.Show(facts, lifts), voidedHeld, pending, releases);
    }
}
