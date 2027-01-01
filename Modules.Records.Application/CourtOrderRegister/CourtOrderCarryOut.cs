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
/// Carries out a confirmed order whose lines take whole records away, take a person out of one that stays (PR 5b) or off one that named
/// them by mistake (PR 8b), or leave them in ordinary use (roadmap 1.20 PR 4b, D31). It deletes for good: the records, everything that
/// belongs to them, their copies and their files. An order of nondisclosure deletes nothing: it closes its records to every output for the
/// public (PR 6b, D15), and can be lifted (<see cref="ConfirmCourtOrderLiftCommand"/>). An order that seals deletes nothing either: it closes its records to
/// everybody but a custodian of records, who alone carries it out (PR 7b-1b, D18). All of it or none: an order it cannot finish is refused, naming the line, and nothing
/// changes. The audit row names the order alone (D21). What was answered of evidence in custody is read from the order (<see cref="AnswerCourtOrderEvidenceCommand"/>).
/// </summary>
/// <param name="ScopeVersion">The scope the caller was shown: a scope changed since is not what they mean to carry out.</param>
/// <param name="Version">
/// The order as the caller was shown it: this cannot be taken back, and what somebody else answered of evidence since, or changed of anything else, is not what they saw.
/// </param>
/// <param name="EvidenceStillHeld">
/// The items the caller was shown as still in custody (<see cref="CourtOrderEvidenceAnswerDto.StillHeld"/>) and leaves there. Read where the order's answer is that what it directs of evidence is done
/// (<see cref="CourtOrders.EvidenceDone"/>): an item that is in custody and not among them refuses the order with <see cref="CarryOutCourtOrderHandler.EvidenceStillHeldCode"/>.
/// </param>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record CarryOutCourtOrderCommand(
    Guid Id, Guid ScopeVersion, Guid Version, [property: AuditRedact(AuditMask.Omit)] IReadOnlyList<Guid>? EvidenceStillHeld = null) : IRequest;

public sealed class CarryOutCourtOrderValidator : AbstractValidator<CarryOutCourtOrderCommand>
{
    public CarryOutCourtOrderValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.ScopeVersion).NotEmpty();
        RuleFor(x => x.Version).NotEmpty();
    }
}

public sealed class CarryOutCourtOrderHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICurrentUserContext currentUser, ICourtOrderExecutor executor,
    IRecordsCustodians custodians, IAgencyModules modules)
    : IRequestHandler<CarryOutCourtOrderCommand>
{
    /// <summary>The code of the refusal of an order that cannot be carried out completely (D31).</summary>
    public const string CannotFinishCode = "court-order.cannot-finish";

    /// <summary>The code of the refusal that asks for <see cref="AnswerCourtOrderEvidenceCommand"/>.</summary>
    public const string EvidenceUnansweredCode = "court-order.evidence-unanswered";

    /// <summary>The code of the refusal that shows evidence still in custody although what the order directs is said to be done (<see cref="CarryOutCourtOrderCommand.EvidenceStillHeld"/>).</summary>
    public const string EvidenceStillHeldCode = "court-order.evidence-still-held";

    private const string NothingDeleted = "The order was not carried out, and nothing was deleted.";

    public async Task Handle(CarryOutCourtOrderCommand request, CancellationToken cancellationToken)
    {
        // The demo is one database that every visitor shares: nobody may delete from it for good, or close its records to the public.
        if (currentUser.IsDemoUser)
            throw new DomainException(CourtOrderRules.DemoCode, "A court order cannot be carried out in the demo: every visitor shares its records.");

        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        var today = CourtOrderRules.Today(zones, agencyId, DateTime.UtcNow);
        // A seal is a custodian's of records to carry out (D18). Asked before the scope, the dates or anything on the order is: the refusal tells nothing of it.
        // So is an order to destroy that keeps a record closed, whole (B3, B15 j).
        if (CourtOrderCustody.SealsARecord(order))
            (await CourtOrderCustody.ReadAsync(db, custodians, tenant, cancellationToken)).RequireCustodian(db.Access, order.HasClosedRetainedLine);
        order.EnsureScopeAsShown(request.ScopeVersion);
        order.EnsureVersion(request.Version);
        order.EnsureReadyToCarryOut(today);
        if (order.Effect == CourtOrders.Restrict)
        {
            await RestrictAsync(order, agencyId, request.ScopeVersion, today, cancellationToken);
            return;
        }
        if (order.Effect == CourtOrders.Seal)
        {
            await SealAsync(order, agencyId, request.ScopeVersion, today, cancellationToken);
            return;
        }

        // One rebuild of the read models writes back what it read before the records went, so neither starts while the other runs.
        using var noRebuild = CourtOrderRepeat.TryHoldRebuilds(order.JurisdictionId)
            ?? throw new DomainException("court-order.busy", "The read models are being rebuilt. Nothing was deleted. Try again when that is done.");
        // Who the custodians are is asked of the accounts before the records are held: their locks on a record that is kept closed stand (B15 d).
        var keepLocksOf = order.HasClosedRetainedLine ? await custodians.IdsAsync(order.JurisdictionId, agencyId, cancellationToken) : [];
        var evidenceInUse = modules.IsEnabled(agencyId, ModuleCatalog.Evidence);
        // The texts beside the records the order keeps closed (B8), by a look of its own that ends before any record is held: its plan reads the records
        // that go as gone. Which of them the removal does not list itself is asked below, once the removal's plan is made.
        CourtOrderRemovalPlan? besideClosed = null;
        if (order.HasClosedRetainedLine)
            await using (var look = await executor.BeginAsync(db, order, onlyLook: true, cancellationToken, besideClosed: true))
            using (SystemAccess.Begin())
                besideClosed = await look.PlanAsync(Array.Empty<Guid>().ToLookup(id => id), cancellationToken);
        await using var removal = await executor.BeginAsync(db, order, onlyLook: false, cancellationToken);

        await RequireStillDecidedAsync(order, agencyId, cancellationToken);
        // A case that is kept closed is closed by its report's seal (D16): asked again, as for an order that seals.
        if (order.HasClosedRetainedLine)
            await CourtOrderRules.RequireReportsOfCasesAsync(db, db.Access, order, cancellationToken);

        var access = db.Access;
        var lines = order.ScopeLines.OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id).ToList();
        var readable = await CourtOrderRules.ReadableLinesAsync(db, currentUser, access, order, cancellationToken);
        var notBuilt = lines.Where(l => !CourtOrderStoreRules.IsBuilt(l.Disposition, l.RetainClosed))
            .Select(l => new CourtOrderObstacle(l.Id, "What it asks for cannot be carried out yet.")).ToList();
        ILookup<Guid, Guid> personNames;
        using (SystemAccess.Begin())
            personNames = await CourtOrderRepeat.PersonNamesAsync(db, access, CourtOrderRemovedRecord.Of(lines), cancellationToken);
        var held = await CourtOrderEvidence.HeldAsync(db, zones, evidenceInUse, lines, cancellationToken);

        IReadOnlyList<CourtOrderCopy> copies;
        CourtOrderRemovalPlan plan;
        using (SystemAccess.Begin())
        {
            // The list of copies that left is read before the first row it is read from is deleted, for every line, whoever may see it (D30).
            copies = await CourtOrderCopies.ReadAsync(db, access, lines, zones.GetTimeZone(agencyId), cancellationToken);
            plan = await removal.PlanAsync(personNames, cancellationToken);
            // A copy that left between the two reads would be deleted and never listed: the interface engine sends with nobody at a screen (1G.0,
            // D21). One that leaves after the plan is found when the removal is checked.
            if ((await CourtOrderCopies.ReadAsync(db, access, lines, zones.GetTimeZone(agencyId), cancellationToken)).Count != copies.Count)
                throw new DomainException("court-order.busy", "A copy of a record on this order left the agency at the same moment. Nothing was deleted. Try again.");
        }
        // The records the order lets the agency keep closed are sealed in this transaction (D16, D31): held now, after those that go.
        IReadOnlyList<CourtOrderObstacle> closedObstacles = [];
        if (removal.Closed is { } toClose)
            using (SystemAccess.Begin())
                closedObstacles = await toClose.HoldRecordsAsync(cancellationToken);
        // Outside system mode: what the caller is told is what they may open. And after the plan, which holds the records: evidence taken in at the same moment is there by now.
        var (directed, withEvidence) = await CourtOrderEvidence.DirectedAsync(db, evidenceInUse, order.Id, lines, readable, cancellationToken);
        var heldByFilings = await CourtOrderEvidence.HeldByFilingsAsync(db, evidenceInUse, plan.Filings, held.Select(o => o.LineId).ToHashSet(), cancellationToken);
        // Said to be done: whoever goes ahead on that has to have seen what is in custody all the same, so it takes somebody who may look.
        var (stillHeld, unseen) = order.EvidenceAnswer == CourtOrders.EvidenceDone
            ? await CourtOrderEvidence.StillHeldAsync(db, evidenceInUse, order, readable, cancellationToken) : ([], []);
        var closedLines = lines.Where(l => l.IsRetainedClosed).Select(l => l.Id).ToHashSet();
        await RefuseAsync(db, access, lines, readable,
            notBuilt.Concat(held).Concat(directed).Concat(unseen.Select(id => new CourtOrderObstacle(id, HiddenReason))).Concat(heldByFilings).Concat(plan.Obstacles).Concat(closedObstacles)
                .Concat((besideClosed?.Obstacles ?? []).Where(o => closedLines.Contains(o.LineId))),
            NothingDeleted, cancellationToken);
        RequireEvidenceAnswered(lines, withEvidence, order.EvidenceAnswer, stillHeld.Where(i => request.EvidenceStillHeld?.Contains(i.ItemId) != true).Select(i => i.LineId).Distinct().ToList());
        RefuseUnread(lines, readable, plan.Texts ?? []);
        // Beside a closed record a text is answered, never changed: one the removal lists as well is the removal's (D23).
        var own = (plan.Texts ?? []).Select(t => (t.Store, t.RowId, t.Field)).ToHashSet();
        var beside = (besideClosed?.Texts ?? []).Where(t => closedLines.Contains(t.LineId) && !own.Contains((t.Store, t.RowId, t.Field))).ToList();
        RefuseUnread(lines, readable, beside, "deleted", "Records that stay open beside one that is kept closed");
        // Once the texts are decided, so that a name somebody marked in one is no longer there.
        await RefuseAsync(db, access, lines, readable,
            await CourtOrderVictimNames.UncoveredAsync(db, access, order, lines, plan.Texts ?? [], plan.Pseudonyms, cancellationToken), NothingDeleted, cancellationToken);

        using var system = SystemAccess.Begin();
        // Whom the agency's other orders on those records are about is asked while the person is still on them (PR 10c).
        var peopleOut = await CourtOrderPeopleOut.ReadAsync(
            db, access, order, personNames, plan.Filings.Select(f => f.FilingId).Concat(plan.FilingsMoved).ToList(), cancellationToken);
        // What was decided of the names on the records that are kept closed (B7) is asked before anything goes: a past value can go with what is deleted, and the
        // decision was about that one too (1.29, D16).
        IReadOnlyList<CourtOrderNameFieldToClear> toClear = [];
        if (removal.Closed is { } keeping)
        {
            await keeping.HoldNamesAsync(await CourtOrderNameFieldReading.NamesAsync(db, order, cancellationToken), cancellationToken);
            (_, toClear) = await CourtOrderNameFieldReading.ToClearAsync(db, order, cancellationToken);
        }
        var done = await removal.DeleteAsync(cancellationToken);
        await CourtOrderResync.RunAsync(db, order.JurisdictionId, order.AgencyId, plan.Survivors, cancellationToken);
        var carriedOut = done.Lines;
        if (removal.Closed is { } closed)
        {
            // After the others are gone: what a name shows is asked of what is left, and a name that is on none of these records any more keeps what it has. The
            // mark is saved through the context with the order, so that what stands beside each record is worked out again in that save (the stamper), while the
            // removal wrote directly.
            var names = await CourtOrderNameFieldReading.NamesAsync(db, order, cancellationToken);
            var clear = await CourtOrderNameFieldReading.StillOnAsync(db, order, toClear, cancellationToken);
            var sealing = await closed.SealAsync(new CourtOrderSealWork(names, clear, [.. keepLocksOf, tenant.GetUserId()]), cancellationToken);
            await CourtOrderResync.RunAsync(db, order.JurisdictionId, order.AgencyId, sealing.Touched, cancellationToken);
            db.CourtOrderStoreCounts.AddRange(sealing.Counts);
            carriedOut = done.Lines.Concat(sealing.Lines).ToDictionary(l => l.Key, l => l.Value);
        }

        db.CourtOrderStoreCounts.AddRange(done.Counts);
        db.CourtOrderPendingFiles.AddRange(done.Files);
        db.CourtOrderCopiesLeft.AddRange(CourtOrderRepeat.CopiesLeft(order.Id, copies));
        // The decisions about the texts are done with: the journal says what was taken out, and where. But where a text beside a record that is kept
        // closed was left as it is: it still speaks of the person, and the order's page tells a custodian how many do (B8) until the line ends.
        var left = beside.Where(t => t.Reviewed).Select(t => CourtOrderTextReview.IdOf(order.Id, t.Store, t.RowId, t.Field)).ToHashSet();
        db.CourtOrderTextReviews.RemoveRange((await db.CourtOrderTextReviews.Where(r => r.OrderId == order.Id).ToListAsync(cancellationToken))
            .Where(r => r.Decision != CourtOrderTexts.LeftAsItIs || !left.Contains(r.Id)));
        // What the agency's other orders say of the records that went goes with them (B11 (4)), and so does the person they were about, once they are on none of
        // the records that stay.
        removal.NoteEndings(await CourtOrderRecordsRemoved.EndAsync(
            db, agencyId, order.Id, done.Gone, tenant.GetUserId(), DateTime.UtcNow, cancellationToken, peopleOut: peopleOut));
        order.CarryOut(request.ScopeVersion, today, carriedOut, done.Files.Count > 0, tenant.GetUserId(), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        await removal.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// An order of nondisclosure (PR 6b, D15): the records stay in use, and each carries the mark that every output for the public asks for. Nothing
    /// of them is read again or written again but the mark, so no text is reviewed and no copy of theirs changes.
    /// </summary>
    private async Task RestrictAsync(CourtOrder order, Guid agencyId, Guid scopeVersion, DateOnly today, CancellationToken cancellationToken)
    {
        await using var marking = await executor.BeginMarkingAsync(db, order, cancellationToken);
        await RequireStillDecidedAsync(order, agencyId, cancellationToken);
        await CourtOrderRules.RequireReportsOfCasesAsync(db, db.Access, order, cancellationToken);

        var access = db.Access;
        var lines = order.ScopeLines.OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id).ToList();
        var readable = await CourtOrderRules.ReadableLinesAsync(db, currentUser, access, order, cancellationToken);
        IReadOnlyList<CourtOrderObstacle> obstacles;
        using (SystemAccess.Begin())
            obstacles = await marking.HoldRecordsAsync(cancellationToken);
        await RefuseAsync(db, access, lines, readable, obstacles, "The order was not carried out, and nothing was restricted.", cancellationToken);

        using var system = SystemAccess.Begin();
        var done = await marking.PutOnAsync(cancellationToken);
        db.CourtOrderStoreCounts.AddRange(done.Counts);
        // What was public until now: the agency has to know whom it told (D30). Read last, since the rows it is read from stay, and one that leaves
        // meanwhile should be on it.
        db.CourtOrderCopiesLeft.AddRange(CourtOrderRepeat.CopiesLeft(
            order.Id, await CourtOrderCopies.ReadAsync(db, access, lines, zones.GetTimeZone(agencyId), cancellationToken)));
        order.CarryOut(scopeVersion, today, done.Lines, filesToDelete: false, tenant.GetUserId(), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        await marking.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// An order that seals (PR 7b-1b, D18): the records stay, and each carries the mark that closes it to everybody but a custodian of records. The mark is
    /// saved through the context, so that what stands beside the record (its report's counts, its case's clock, its photographs) is worked out again in the
    /// same save (<c>RecordRestrictionStamper</c>), and no read model is rebuilt meanwhile from what was read before (B15 h). A line that exempts its record
    /// leaves it as it is, so an order with such lines alone, or with none, is carried out with nothing written but the order (B15 e). From this save on
    /// the order is a custodian's alone (D21).
    /// </summary>
    private async Task SealAsync(CourtOrder order, Guid agencyId, Guid scopeVersion, DateOnly today, CancellationToken cancellationToken)
    {
        using var noRebuild = CourtOrderRepeat.TryHoldRebuilds(order.JurisdictionId)
            ?? throw new DomainException("court-order.busy", "The read models are being rebuilt. Nothing was sealed. Try again when that is done.");
        // Who the custodians are is asked of the accounts before the records are held: their locks on a sealed record stand (B15 d).
        var keepLocksOf = await custodians.IdsAsync(order.JurisdictionId, agencyId, cancellationToken);
        // The texts beside the records (B8), by the plan the custodian's look lists them by, in a transaction of its own that ends before the records are
        // held. A text typed between this look and the seal is read by nobody, as one typed the day after is not.
        CourtOrderRemovalPlan beside;
        await using (var look = await executor.BeginAsync(db, order, onlyLook: true, cancellationToken))
        using (SystemAccess.Begin())
            beside = await look.PlanAsync(Array.Empty<Guid>().ToLookup(id => id), cancellationToken);
        await using var marking = await executor.BeginMarkingAsync(db, order, cancellationToken);
        await RequireStillDecidedAsync(order, agencyId, cancellationToken);
        await CourtOrderRules.RequireReportsOfCasesAsync(db, db.Access, order, cancellationToken);

        var access = db.Access;
        var lines = order.ScopeLines.OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id).ToList();
        var readable = await CourtOrderRules.ReadableLinesAsync(db, currentUser, access, order, cancellationToken);
        var notBuilt = lines.Where(l => !CourtOrderStoreRules.IsBuilt(l.Disposition, l.RetainClosed))
            .Select(l => new CourtOrderObstacle(l.Id, "What it asks for cannot be carried out yet.")).ToList();
        IReadOnlyList<CourtOrderObstacle> obstacles;
        using (SystemAccess.Begin())
            obstacles = await marking.HoldRecordsAsync(cancellationToken);
        await RefuseAsync(db, access, lines, readable, notBuilt.Concat(obstacles).Concat(beside.Obstacles), "The order was not carried out, and nothing was sealed.", cancellationToken);
        var texts = beside.Texts ?? [];
        RefuseUnread(lines, readable, texts, "sealed", "Records that stay open");

        using var system = SystemAccess.Begin();
        // The names on the records are held, and what was decided of their own fields is asked again of what they hold now (B7).
        await marking.HoldNamesAsync(await CourtOrderNameFieldReading.NamesAsync(db, order, cancellationToken), cancellationToken);
        var (names, clear) = await CourtOrderNameFieldReading.ToClearAsync(db, order, cancellationToken);
        var done = await marking.SealAsync(new CourtOrderSealWork(names, clear, [.. keepLocksOf, tenant.GetUserId()]), cancellationToken);
        await CourtOrderResync.RunAsync(db, order.JurisdictionId, order.AgencyId, done.Touched, cancellationToken);

        db.CourtOrderStoreCounts.AddRange(done.Counts);
        // What left the agency before the seal: the custodian has to know whom it told (D30, B15 a). Read last, as for an order of nondisclosure.
        db.CourtOrderCopiesLeft.AddRange(CourtOrderRepeat.CopiesLeft(
            order.Id, await CourtOrderCopies.ReadAsync(db, access, lines.Where(l => l.Disposition == CourtOrders.Seal).ToList(), zones.GetTimeZone(agencyId), cancellationToken)));
        // What was decided of the texts is done with, but where a text was left as it is: it still speaks of the person on a record everybody reads, and
        // the order's page tells a custodian how many do (B8). The lift deletes those.
        var left = texts.Where(t => t.Reviewed).Select(t => CourtOrderTextReview.IdOf(order.Id, t.Store, t.RowId, t.Field)).ToHashSet();
        db.CourtOrderTextReviews.RemoveRange((await db.CourtOrderTextReviews.Where(r => r.OrderId == order.Id).ToListAsync(cancellationToken))
            .Where(r => r.Decision != CourtOrderTexts.LeftAsItIs || !left.Contains(r.Id)));
        order.CarryOut(scopeVersion, today, done.Lines, filesToDelete: false, tenant.GetUserId(), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        await marking.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// Asked again, as at the confirmation: a record found since, or one that has come to concern somebody else, is a person's to decide, not
    /// this command's.
    /// </summary>
    private async Task RequireStillDecidedAsync(CourtOrder order, Guid agencyId, CancellationToken cancellationToken)
    {
        if (await CourtOrderRules.UndecidedCandidatesAsync(db, tenant, zones, agencyId, order, cancellationToken) > 0)
            throw new DomainException("court-order.candidates-undecided",
                "The search finds a record nobody has decided on yet. Open the scope again, decide it, and have the scope confirmed.");
        await CourtOrderRules.RequireInstructionsAsync(db, tenant, zones, agencyId, order, cancellationToken);
    }

    /// <summary>
    /// The order waits while one text is unread, or has changed since it was read (D23). How many there are is said to anybody who carries
    /// orders out, as the count of matches nobody could open is (D8), and at which line only where they can open its record: the rest is one number,
    /// as in the review.
    /// </summary>
    /// <param name="done">What the order would have done: "deleted", or "sealed" (B8).</param>
    private static void RefuseUnread(
        List<CourtOrderScopeLine> lines, IReadOnlySet<Guid> readable, IReadOnlyList<CourtOrderText> texts, string done = "deleted", string where = "Records that stay")
    {
        var unread = texts.Where(t => !t.Reviewed)
            .GroupBy(t => readable.Contains(t.LineId) ? lines.FindIndex(l => l.Id == t.LineId) + 1 : int.MaxValue).OrderBy(g => g.Key)
            .Select(g => g.Key == int.MaxValue ? $"At records you cannot open: {g.Count()}." : $"Line {g.Key}: {g.Count()}.").ToList();
        if (unread.Count > 0)
            throw new DomainException(CourtOrderTexts.UnreviewedCode,
                $"The order was not carried out, and nothing was {done}. {where} have texts that may speak of the person, and nobody has "
                + $"read them, or they changed since. Texts to read: {string.Join(' ', unread)}");
    }

    /// <summary>
    /// What was answered of evidence (<see cref="CourtOrder.EvidenceAnswer"/>). With no answer the order waits, whatever is in custody: the only evidence may be on a linked report, which the order
    /// holds nothing on, and a correction of the paper asks again of an order that was waiting for it. That the order says nothing of evidence, or says to keep it, goes ahead, and the evidence
    /// stays as it is with its records. That it directs some and that is not done yet waits, wherever that evidence is: it may be on a report the order does not name. That it is done goes ahead
    /// once the caller was shown what is still in custody, for an item that the order does not speak of stays with its record, and one that was forgotten would have nothing left that says it was
    /// the order's.
    /// </summary>
    /// <param name="withEvidence">
    /// The lines that take a person out of a record with an item in custody, as far as the caller may know of it (<see cref="CourtOrderEvidence.DirectedAsync"/>): any other stands in the way,
    /// whatever was answered.
    /// </param>
    /// <param name="notShown">The lines with an item still in custody that the caller was not shown (<see cref="CourtOrderEvidence.StillHeldAsync"/>).</param>
    private static void RequireEvidenceAnswered(List<CourtOrderScopeLine> lines, IReadOnlyList<Guid> withEvidence, string? answer, IReadOnlyList<Guid> notShown)
    {
        string At(IReadOnlyList<Guid> ids)
        {
            var at = ids.Select(id => lines.FindIndex(l => l.Id == id) + 1).Order().ToList();
            return at.Count == 0 ? string.Empty : $" {(at.Count == 1 ? "Line" : "Lines")} {string.Join(", ", at)}.";
        }

        // Says nothing of what is in custody, or whether anything is: every order is asked alike.
        if (answer is null)
            throw new DomainException(EvidenceUnansweredCode,
                $"{NothingDeleted} Nobody has answered what this order says of evidence. Read it, and say whether it says to keep an item, or to return, destroy or hand one over, and whether that is done.");
        if (answer == CourtOrders.EvidenceToDo)
            throw new DomainException(CannotFinishCode,
                $"{NothingDeleted} The answer on this order is that it says what becomes of evidence, and that this is not done yet. Deal with that evidence as the order directs, "
                + "then answer that it is done. An item that another order covers as well can go once somebody has answered for that order too and left the item to this one."
                + At(withEvidence));
        if (answer == CourtOrders.EvidenceDone && notShown.Count > 0)
            throw new DomainException(EvidenceStillHeldCode,
                $"{NothingDeleted} The answer on this order is that what it says of evidence is done, and evidence is still in custody on its records or on a report linked to them. Look at "
                + $"each item on the order's page: if the order speaks of one, answer that it is not done yet; if it speaks of none, carry the order out from there.{At(notShown)}");
    }

    internal const string HiddenReason = "Something stands in its way. Somebody who can open every record it concerns can see what it is.";

    /// <summary>
    /// Refuses the order when anything stands in the way of any line: never part of it (D31). A line is named by its place on the
    /// order's page and by nothing else (D25); what stands in the way of a line whose record the caller cannot open is a fact about
    /// that record, so they are told only that something does, and so is what tells of another record they cannot open.
    /// </summary>
    internal static async Task RefuseAsync(
        IApplicationDbContext db, RecordAccess access, List<CourtOrderScopeLine> lines, IReadOnlySet<Guid> readable,
        IEnumerable<CourtOrderObstacle> obstacles, string said, CancellationToken cancellationToken)
    {
        var found = obstacles.ToList();
        var open = await CourtOrderRules.ReadableAmongAsync(db, access, found.SelectMany(o => o.About), cancellationToken);
        var reasons = found
            .Select(o => (Line: lines.FindIndex(l => l.Id == o.LineId) + 1, Reason: IsTold(o, readable, open) ? o.Reason : HiddenReason))
            .Distinct().OrderBy(o => o.Line).Select(o => $"Line {o.Line}: {o.Reason}").ToList();
        if (reasons.Count > 0)
            throw new DomainException(CannotFinishCode, $"{said} {string.Join(' ', reasons)}");
    }

    private static bool IsTold(CourtOrderObstacle obstacle, IReadOnlySet<Guid> readable, IReadOnlySet<(string, Guid)> open) =>
        readable.Contains(obstacle.LineId) && obstacle.About.All(open.Contains);
}
