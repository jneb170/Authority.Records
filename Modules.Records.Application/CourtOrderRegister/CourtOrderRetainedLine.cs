using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// Says, on the line of a record that an order to destroy lets the agency keep closed (roadmap 1.20 PR 7b-3; specification 3.3, D16 and amendment B3), what
/// lifts the retention and the day the record is looked at again, or that the order's clause gives none. Typed by whoever writes the scope and confirmed
/// with it by a custodian of records; like a change to the line, it opens a scope that was declared or confirmed. A scope with such a line is not declared
/// complete, and not confirmed, until its line says both.
/// </summary>
/// <param name="LiftCondition">What lifts the retention, as the order or the law it cites has it.</param>
/// <param name="ReviewOn">The day from the clause. Not given with <paramref name="NoReviewDate"/>.</param>
/// <remarks>What lifts the retention can tell of the person, so it is left out of the audit trail like the record itself (D21, D25).</remarks>
[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record SetCourtOrderRetainedLineTermsCommand(
    Guid Id,
    Guid? ExpectedVersion,
    Guid LineId,
    [property: AuditRedact(AuditMask.Omit)] string? LiftCondition,
    DateOnly? ReviewOn,
    bool NoReviewDate = false) : IRequest;

public sealed class SetCourtOrderRetainedLineTermsValidator : AbstractValidator<SetCourtOrderRetainedLineTermsCommand>
{
    public SetCourtOrderRetainedLineTermsValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.LineId).NotEmpty();
        RuleFor(x => x.LiftCondition).NotEmpty().MaximumLength(CourtOrders.LiftConditionMaxLength);
        RuleFor(x => x.ReviewOn).Null().When(x => x.NoReviewDate).WithMessage("Give the day the retained record is looked at again, or say that the order gives none. Not both.");
        RuleFor(x => x.ReviewOn).NotNull().When(x => !x.NoReviewDate).WithMessage("Give the day the retained record is looked at again, or say that the order gives none.");
    }
}

public sealed class SetCourtOrderRetainedLineTermsHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<SetCourtOrderRetainedLineTermsCommand>
{
    public async Task Handle(SetCourtOrderRetainedLineTermsCommand request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        order.EnsureBeforeCarryOut();
        var access = db.Access;
        // Like any change to a line: of a record the caller can open, or the line is not there for them.
        await CourtOrderRules.RequireLineRecordReadableAsync(db, currentUser, access, order, request.LineId, cancellationToken);
        if (order.ScopeLines.FirstOrDefault(l => l.Id == request.LineId) is { } line)
            await CourtOrderRules.RequireMayDecideOnAsync(db, currentUser, access, order, [(line.RecordType, line.RecordId)], cancellationToken);
        var shown = order.ScopeVersion;
        order.SetRetainedLineTerms(request.LineId, request.LiftCondition, request.ReviewOn, request.NoReviewDate);
        // What lifts the retention says nothing of any text: what was answered about the texts stands (B8).
        await CourtOrderTextReading.CarryAnswersAsync(db, order, shown, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>
/// A custodian of records looked at a record retained and closed, and sets the next day to look or says that the order gives none (B3 (3)). Nothing else
/// on a carried-out order changes.
/// </summary>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record SetCourtOrderRetainedLineReviewCommand(Guid Id, Guid? ExpectedVersion, Guid LineId, DateOnly? ReviewOn, bool NoReviewDate = false) : IRequest;

/// <summary>
/// Asks for the end of a retained line (D16): what lifts the retention came about, so the record goes back into ordinary use. Nothing changes until a second
/// custodian of records confirms it (<see cref="ConfirmCourtOrderRetainedLineEndCommand"/>, D32). Asked again while one waits, it takes that one's place.
/// </summary>
/// <param name="EndAs">
/// Lifted. Removed is refused by name: a record that has to go is destroyed by an order of its own, logged from the line (<see cref="LogCourtOrderCommand"/>, PR 7b-4),
/// and the line ends when that one is carried out.
/// </param>
/// <param name="Authority">What brings the ending about: the new arrest or charge, or the later order. It can tell of the person, so the trail leaves it out.</param>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record EndCourtOrderRetainedLineCommand(
    Guid Id, Guid? ExpectedVersion, Guid LineId, [property: AuditKeep] string EndAs, [property: AuditRedact(AuditMask.Omit)] string Authority) : IRequest;

/// <summary>Takes back the end of a retained line that waits for its confirmation.</summary>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record CancelCourtOrderRetainedLineEndCommand(Guid Id, Guid? ExpectedVersion, Guid LineId) : IRequest;

/// <summary>
/// A second custodian of records confirms the end of a retained line (D16, D32): the seal comes off its record, unless another holder keeps it (B11 (1)),
/// in one transaction with the journal's entry. The names get back what the line kept of them where the field is still empty, or another line that still
/// seals a record of that person takes it over (B7).
/// </summary>
/// <param name="Version">The order as the caller was shown it, with the ending that waits.</param>
[RequiresPermission(Permissions.CourtOrderConfirm)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record ConfirmCourtOrderRetainedLineEndCommand(Guid Id, Guid Version, Guid LineId) : IRequest;

/// <summary>
/// What waits for a custodian of records on the records the agency keeps closed (B3 (3)): the lines whose day to look again has come, those whose end is
/// asked for and waits for its second person, those whose end a restored backup lost (B6), those whose person a new arrest or citation matches, as
/// the order's own search matches (D8), and those that an order to destroy the record waits for, or whose person a later order took out of it (PR 7b-4). Nobody
/// else is shown it. The row names the orders, and no record (D21).
/// </summary>
[RequiresPermission(Permissions.RestrictedSealed)]
[Audited(AuditKind.List)]
public sealed record GetCourtOrderRetainedLinesQuery : IRequest<IReadOnlyList<CourtOrderRetainedLineItemDto>>;

/// <summary>One record retained and closed that waits for a custodian of records.</summary>
/// <param name="Line">The line's place on the order's page, from 1.</param>
/// <param name="ReviewDue">The day to look at it again has come.</param>
/// <param name="EndWaits">Its end was asked for, and waits for a second custodian.</param>
/// <param name="EndToRepeat">The carried-out journal says that it ended, and a restored backup has it in force: a custodian ends it again by the paper.</param>
/// <param name="NewMatches">
/// How many arrests and citations the order's search finds now that nobody decided on: entered since, and matching its person. Of an order that is reduced, those of
/// the person whose record is kept closed that were entered since it was carried out, one that was set aside before the order was verified among them.
/// </param>
/// <param name="PersonOut">A later order took the person out of the record, which stays closed for nobody: a custodian ends the line as lifted.</param>
/// <param name="Removal">The order logged from the line to destroy its record, until it is carried out; null when none waits.</param>
public sealed record CourtOrderRetainedLineItemDto(
    Guid OrderId, string Number, Guid LineId, int Line, DateOnly? ReviewOn, bool ReviewDue, bool EndWaits, bool EndToRepeat, int NewMatches,
    bool PersonOut = false, CourtOrderRemovalWaitingDto? Removal = null) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.CourtOrder, OrderId);
}

public sealed class SetCourtOrderRetainedLineReviewValidator : AbstractValidator<SetCourtOrderRetainedLineReviewCommand>
{
    public SetCourtOrderRetainedLineReviewValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.LineId).NotEmpty();
    }
}

public sealed class EndCourtOrderRetainedLineValidator : AbstractValidator<EndCourtOrderRetainedLineCommand>
{
    public EndCourtOrderRetainedLineValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.LineId).NotEmpty();
        RuleFor(x => x.EndAs).NotEmpty().Must(e => CourtOrders.RetainedLineEndings.Contains(e))
            .WithMessage($"Use one of: {string.Join(", ", CourtOrders.RetainedLineEndings)}.");
        RuleFor(x => x.Authority).NotEmpty().MaximumLength(CourtOrders.LiftAuthorityMaxLength);
    }
}

public sealed class CancelCourtOrderRetainedLineEndValidator : AbstractValidator<CancelCourtOrderRetainedLineEndCommand>
{
    public CancelCourtOrderRetainedLineEndValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.LineId).NotEmpty();
    }
}

public sealed class ConfirmCourtOrderRetainedLineEndValidator : AbstractValidator<ConfirmCourtOrderRetainedLineEndCommand>
{
    public ConfirmCourtOrderRetainedLineEndValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Version).NotEmpty();
        RuleFor(x => x.LineId).NotEmpty();
    }
}

/// <summary>What the requests about a record retained and closed, once its order is carried out, share: they are a custodian's of records alone (D16).</summary>
internal static class CourtOrderRetainedLines
{
    /// <summary>
    /// The order, for a custodian of records who can open the line's record. To anybody else a closed retained line is not there, in the words of an order
    /// that is not there; where the agency has no custodian at all, the refusal says so, since nothing can be done until it has one (B2).
    /// </summary>
    public static async Task<CourtOrder> FindAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, IRecordsCustodians custodians, ITenantProvider tenant, Guid id, Guid lineId,
        CancellationToken cancellationToken)
    {
        if (currentUser.IsDemoUser)
            throw new DomainException(CourtOrderRules.DemoCode, "What becomes of a retained record cannot be decided in the demo: every visitor shares its records.");
        CourtOrderRules.RequireAgency(tenant);
        var access = db.Access;
        if (access.SealedRecordsHidden)
            throw (await CourtOrderCustody.ReadAsync(db, custodians, tenant, cancellationToken)).HasCustodian
                ? new InvalidOperationException(CourtOrderRules.NotFound)
                : new DomainException(CourtOrders.NoCustodianCode, CourtOrderCustody.NobodyMessage);
        var order = await CourtOrderRules.FindAsync(db, id, cancellationToken);
        if (order.ScopeLines.FirstOrDefault(l => l.Id == lineId) is not { IsRetainedClosed: true })
            throw new InvalidOperationException(CourtOrderRules.NotFound);
        await CourtOrderRules.RequireLineRecordReadableAsync(db, currentUser, access, order, lineId, cancellationToken);
        return order;
    }

    /// <summary>
    /// The refusals of an order logged to destroy the record of the line <paramref name="lineId"/> (PR 7b-4): the demo's, that the agency has no custodian of records, and
    /// for anybody who is none, or cannot open the record, the words of an order that is not there, whether or not there is such a line. For a custodian then what
    /// the line itself says against it (<see cref="CourtOrder.EnsureRetainedLineCanBeRemoved"/>), and that another order to destroy the record waits already.
    /// Nothing is written on the line's order: whoever else reads that one finds it as it was.
    /// </summary>
    public static async Task RequireRemovableAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, IRecordsCustodians custodians, ITenantProvider tenant, Guid lineId, CancellationToken cancellationToken)
    {
        var orderId = await db.CourtOrders.AsNoTracking().WhereVisibleTo(db.Access).Where(o => o.ScopeLines.Any(l => l.Id == lineId)).Select(o => o.Id)
            .FirstOrDefaultAsync(cancellationToken);
        var order = await FindAsync(db, currentUser, custodians, tenant, orderId, lineId, cancellationToken);
        order.EnsureRetainedLineCanBeRemoved(lineId);
        await RequireNoRemovalWaitsAsync(db, lineId, cancellationToken);
    }

    /// <summary>
    /// Refuses the end of a line as lifted, or another order to destroy its record, while one logged from it is not carried out: the paper that order is worked
    /// by says that the record goes. Only a custodian of records gets this far, and the words name no number all the same.
    /// </summary>
    public static async Task RequireNoRemovalWaitsAsync(IApplicationDbContext db, Guid lineId, CancellationToken cancellationToken)
    {
        if ((await RemovalsWaitingAsync(db, db.Access, [lineId], cancellationToken)).Count > 0)
            throw new DomainException("court-order.status", "An order to destroy this record, logged from this line, is not carried out yet. Carry it out or withdraw it first.");
    }

    /// <summary>By line, the order logged from it to destroy its record that is still open and not carried out: the first, where two were logged at the same moment.</summary>
    public static async Task<IReadOnlyDictionary<Guid, CourtOrderRemovalWaitingDto>> RemovalsWaitingAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyList<Guid> lineIds, CancellationToken cancellationToken)
    {
        if (lineIds.Count == 0)
            return new Dictionary<Guid, CourtOrderRemovalWaitingDto>();
        var open = CourtOrders.OpenStatuses;
        var waiting = await db.CourtOrders.AsNoTracking().WhereVisibleTo(access)
            .Where(o => o.OfRetainedLineId != null && lineIds.Contains(o.OfRetainedLineId.Value) && o.CarriedOutAtUtc == null && open.Contains(o.Status))
            .OrderBy(o => o.Year).ThenBy(o => o.Number)
            .Select(o => new { o.Id, o.Year, o.Number, LineId = o.OfRetainedLineId!.Value }).ToListAsync(cancellationToken);
        return waiting.GroupBy(o => o.LineId).ToDictionary(g => g.Key, g => new CourtOrderRemovalWaitingDto(g.First().Id, CourtOrders.FormatNumber(g.First().Year, g.First().Number)));
    }

    /// <summary>The line that <paramref name="order"/> was logged from to destroy its record, with its order where the register still has it.</summary>
    public static async Task<CourtOrderOfRetainedLineDto?> LineOfAsync(
        IApplicationDbContext db, RecordAccess access, CourtOrder order, CancellationToken cancellationToken)
    {
        if (order.OfRetainedLineId is not { } lineId)
            return null;
        var first = await db.CourtOrders.AsNoTracking().WhereVisibleTo(access).FirstOrDefaultAsync(o => o.ScopeLines.Any(l => l.Id == lineId), cancellationToken);
        return first is null
            ? new CourtOrderOfRetainedLineDto(lineId, null, null, null)
            : new CourtOrderOfRetainedLineDto(lineId, first.Id, first.DisplayNumber, InPlace(first).FindIndex(l => l.Id == lineId) + 1);
    }

    /// <summary>The lines of <paramref name="order"/> in their places on its page.</summary>
    public static List<CourtOrderScopeLine> InPlace(CourtOrder order) => order.ScopeLines.OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id).ToList();

    /// <summary>
    /// Refuses the end of a report's line while the line of one of its cases keeps that case closed. A case has no mark of its own: it is closed by its
    /// report's (<see cref="CourtOrderRules.RequireReportOfCaseAsync"/>), so with the report's line ended first everybody could open a case that the
    /// register says is closed. The case's line ends first, and its case stays closed until the report's does.
    /// </summary>
    public static async Task RequireCasesEndedAsync(IApplicationDbContext db, CourtOrder order, Guid lineId, CancellationToken cancellationToken)
    {
        if (order.ScopeLines.FirstOrDefault(l => l.Id == lineId) is not { RecordType: CourtOrders.IncidentRecord } line)
            return;
        var cases = order.ScopeLines.Where(l => l.RecordType == CourtOrders.CaseRecord && l.KeepsClosed).Select(l => l.RecordId).ToList();
        if (cases.Count > 0 && await db.Cases.AsNoTracking().ReadToDecide(db.Access).AnyAsync(c => cases.Contains(c.Id) && c.IncidentId == line.RecordId, cancellationToken))
            throw new DomainException(CourtOrders.CaseAloneCode, "A case of this report is kept closed by the same order, and is closed only while its report is. End the case's line first.");
    }
}

public sealed class SetCourtOrderRetainedLineReviewHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IRecordsCustodians custodians)
    : IRequestHandler<SetCourtOrderRetainedLineReviewCommand>
{
    public async Task Handle(SetCourtOrderRetainedLineReviewCommand request, CancellationToken cancellationToken)
    {
        var order = await CourtOrderRetainedLines.FindAsync(db, currentUser, custodians, tenant, request.Id, request.LineId, cancellationToken);
        order.EnsureRetainedLineVersion(request.ExpectedVersion);
        order.SetRetainedLineReview(request.LineId, request.ReviewOn, request.NoReviewDate);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class EndCourtOrderRetainedLineHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IRecordsCustodians custodians)
    : IRequestHandler<EndCourtOrderRetainedLineCommand>
{
    public async Task Handle(EndCourtOrderRetainedLineCommand request, CancellationToken cancellationToken)
    {
        var order = await CourtOrderRetainedLines.FindAsync(db, currentUser, custodians, tenant, request.Id, request.LineId, cancellationToken);
        order.EnsureRetainedLineVersion(request.ExpectedVersion);
        // Ended as removed is refused in its own words, whatever waits.
        if (request.EndAs != CourtOrders.EndedAsRemoved)
        {
            await CourtOrderRetainedLines.RequireNoRemovalWaitsAsync(db, request.LineId, cancellationToken);
            await CourtOrderRetainedLines.RequireCasesEndedAsync(db, order, request.LineId, cancellationToken);
        }
        order.AskRetainedLineEnd(request.LineId, request.EndAs, request.Authority, tenant.GetUserId(), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class CancelCourtOrderRetainedLineEndHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IRecordsCustodians custodians)
    : IRequestHandler<CancelCourtOrderRetainedLineEndCommand>
{
    public async Task Handle(CancelCourtOrderRetainedLineEndCommand request, CancellationToken cancellationToken)
    {
        var order = await CourtOrderRetainedLines.FindAsync(db, currentUser, custodians, tenant, request.Id, request.LineId, cancellationToken);
        order.EnsureRetainedLineVersion(request.ExpectedVersion);
        order.CancelRetainedLineEnd(request.LineId);
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class ConfirmCourtOrderRetainedLineEndHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IRecordsCustodians custodians, ICourtOrderExecutor executor)
    : IRequestHandler<ConfirmCourtOrderRetainedLineEndCommand>
{
    /// <summary>
    /// The lift of an order that sealed, for one line (<see cref="ConfirmCourtOrderLiftHandler"/>; PR 7b-2, B11). The seal comes off through the context,
    /// so that what stands beside the record is worked out again in the same save, with no read model rebuilt meanwhile (B15 h). That save writes no change
    /// row and no event of the record (B15 c): the order's own rows are the trail. The locks are left alone: the seal ended them.
    /// </summary>
    public async Task Handle(ConfirmCourtOrderRetainedLineEndCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRetainedLines.FindAsync(db, currentUser, custodians, tenant, request.Id, request.LineId, cancellationToken);
        order.EnsureRetainedLineVersion(request.Version);
        var settings = await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken);
        order.EnsureRetainedLineEndCanBeConfirmed(request.LineId, tenant.GetUserId(), settings.RequiresAnotherUser);
        // An end is not asked for beside an order to destroy the record, nor such an order logged beside an end: this holds where both came at the same moment.
        await CourtOrderRetainedLines.RequireNoRemovalWaitsAsync(db, request.LineId, cancellationToken);
        await CourtOrderRetainedLines.RequireCasesEndedAsync(db, order, request.LineId, cancellationToken);

        using var noRebuild = CourtOrderRepeat.TryHoldRebuilds(order.JurisdictionId)
            ?? throw new DomainException("court-order.busy", "The read models are being rebuilt. Nothing was lifted. Try again when that is done.");
        await using var marking = await executor.BeginMarkingAsync(db, order, cancellationToken);
        // Another order can seal the record, in another agency's hands a name: read whoever asks.
        using var system = SystemAccess.Begin();
        // A record that is gone since is passed over, so what stands in the line's way is not asked.
        await marking.HoldRecordsAsync(cancellationToken, request.LineId);
        var line = order.ScopeLines.Single(l => l.Id == request.LineId);
        var names = (await CourtOrderNameFieldReading.NamesAsync(db, [line.RecordId], cancellationToken))
            .Concat(line.NameFields.Select(f => f.NameId)).Distinct().ToList();
        await marking.HoldNamesAsync(names, cancellationToken);
        var kept = await CourtOrderNameFieldReading.KeptAsync(db, order, cancellationToken, request.LineId);

        var now = DateTime.UtcNow;
        var done = await marking.LiftSealAsync(new CourtOrderUnsealWork(names, kept.PutBack, request.LineId), cancellationToken);
        foreach (var (other, lineId, field) in kept.TakenOver)
            other.KeepNameField(lineId, field.NameId, field.Field, field.Value);
        order.ConfirmRetainedLineEnd(request.LineId, tenant.GetUserId(), settings.RequiresAnotherUser, done.JournalEntryId, now);
        // B12: an order that lets somebody see this record has nothing sealed left to show, and closes with the end of the line.
        await CourtOrderInspections.CloseWhereSealLiftedAsync(db, order, tenant.GetUserId(), now, cancellationToken, request.LineId);
        // The answers that left a text as it was beside a closed record (B8) go with the order's last closed line. A text can stand beside several of its
        // records and is stored under one of them, so while another line keeps its record closed they all go on being counted: rather one too many than one missed.
        if (!order.ScopeLines.Any(l => l.KeepsClosed))
            db.CourtOrderTextReviews.RemoveRange(await db.CourtOrderTextReviews.Where(r => r.OrderId == order.Id).ToListAsync(cancellationToken));
        await CourtOrderResync.RunAsync(db, order.JurisdictionId, order.AgencyId, done.Touched, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await marking.CommitAsync(cancellationToken);
    }
}

public sealed class GetCourtOrderRetainedLinesHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICurrentUserContext currentUser)
    : IRequestHandler<GetCourtOrderRetainedLinesQuery, IReadOnlyList<CourtOrderRetainedLineItemDto>>
{
    public async Task<IReadOnlyList<CourtOrderRetainedLineItemDto>> Handle(GetCourtOrderRetainedLinesQuery request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var access = db.Access;
        // The permission is a custodian's alone; asked of the access as well, which decides what the search leaves out.
        if (access.SealedRecordsHidden)
            return [];
        var today = CourtOrderRules.Today(zones, agencyId, DateTime.UtcNow);
        var zone = zones.GetTimeZone(agencyId);
        var orders = await db.CourtOrders.AsNoTracking().WhereVisibleTo(access)
            .Where(o => o.CarriedOutAtUtc != null
                        && o.ScopeLines.Any(l => l.Disposition == CourtOrders.Retain && l.RetainClosed == true && l.DoneAtUtc != null && l.EndedAtUtc == null))
            .OrderBy(o => o.Year).ThenBy(o => o.Number).ToListAsync(cancellationToken);
        var removals = await CourtOrderRetainedLines.RemovalsWaitingAsync(
            db, access, orders.SelectMany(o => o.ScopeLines).Where(l => l.KeepsClosed).Select(l => l.Id).ToList(), cancellationToken);
        var items = new List<CourtOrderRetainedLineItemDto>();
        foreach (var order in orders)
        {
            var readable = await CourtOrderRules.ReadableLinesAsync(db, currentUser, access, order, cancellationToken);
            var lines = CourtOrderRetainedLines.InPlace(order);
            // The order's own search, as it stands now (D8): an arrest or a citation that nobody decided on was entered since the order was carried out, since
            // none was undecided then. It matches the order's person, whose record every closed line of the order is. A reduced order has nobody to search for.
            var found = order.IsReduced
                ? await CourtOrderEnding.EnteredSinceAsync(db, access, order, cancellationToken)
                : (await CourtOrderCandidateSearch.RunAsync(db, access, tenant.GetJurisdictionId(), order, zone, cancellationToken)).Undecided(order)
                    .Count(c => c.RecordType is CourtOrders.ArrestRecord or CourtOrders.CitationRecord);
            foreach (var line in lines.Where(l => l.KeepsClosed && readable.Contains(l.Id)))
            {
                var due = line.ReviewOn is { } on && on <= today;
                var removal = removals.GetValueOrDefault(line.Id);
                if (due || line.EndAskedAtUtc is not null || line.IsEndToRepeat || found > 0 || line.IsPersonOut || removal is not null)
                    items.Add(new CourtOrderRetainedLineItemDto(
                        order.Id, order.DisplayNumber, line.Id, lines.IndexOf(line) + 1, line.ReviewOn, due, line.EndAskedAtUtc is not null, line.IsEndToRepeat, found,
                        line.IsPersonOut, removal));
            }
        }
        return items;
    }
}
