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
/// public (PR 6b, D15), and can be lifted (<see cref="ConfirmCourtOrderLiftCommand"/>). All of it or none: an order it cannot finish is refused, naming the line, and nothing
/// changes. The audit row names the order alone (D21).
/// </summary>
/// <param name="ScopeVersion">The scope the caller was shown: a scope changed since is not what they mean to carry out.</param>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record CarryOutCourtOrderCommand(Guid Id, Guid ScopeVersion) : IRequest;

public sealed class CarryOutCourtOrderValidator : AbstractValidator<CarryOutCourtOrderCommand>
{
    public CarryOutCourtOrderValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.ScopeVersion).NotEmpty();
    }
}

public sealed class CarryOutCourtOrderHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICurrentUserContext currentUser, ICourtOrderExecutor executor)
    : IRequestHandler<CarryOutCourtOrderCommand>
{
    /// <summary>The code of the refusal of an order that cannot be carried out completely (D31).</summary>
    public const string CannotFinishCode = "court-order.cannot-finish";

    public async Task Handle(CarryOutCourtOrderCommand request, CancellationToken cancellationToken)
    {
        // The demo is one database that every visitor shares: nobody may delete from it for good, or close its records to the public.
        if (currentUser.IsDemoUser)
            throw new DomainException(CourtOrderRules.DemoCode, "A court order cannot be carried out in the demo: every visitor shares its records.");

        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        var today = CourtOrderRules.Today(zones, agencyId, DateTime.UtcNow);
        order.EnsureScopeAsShown(request.ScopeVersion);
        order.EnsureReadyToCarryOut(today);
        if (order.Effect == CourtOrders.Restrict)
        {
            await RestrictAsync(order, agencyId, request.ScopeVersion, today, cancellationToken);
            return;
        }

        // One rebuild of the read models writes back what it read before the records went, so neither starts while the other runs.
        using var noRebuild = CourtOrderRepeat.TryHoldRebuilds(order.JurisdictionId)
            ?? throw new DomainException("court-order.busy", "The read models are being rebuilt. Nothing was deleted. Try again when that is done.");
        await using var removal = await executor.BeginAsync(db, order, onlyLook: false, cancellationToken);

        await RequireStillDecidedAsync(order, agencyId, cancellationToken);

        var access = db.Access;
        var lines = order.ScopeLines.OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id).ToList();
        var readable = await CourtOrderRules.ReadableLinesAsync(db, currentUser, access, order, cancellationToken);
        var notBuilt = lines.Where(l => !CourtOrderStoreRules.IsBuilt(l.Disposition, l.RetainClosed))
            .Select(l => new CourtOrderObstacle(l.Id, "What it asks for cannot be carried out yet.")).ToList();
        ILookup<Guid, Guid> personNames;
        using (SystemAccess.Begin())
            personNames = await CourtOrderRepeat.PersonNamesAsync(db, access, CourtOrderRemovedRecord.Of(lines), cancellationToken);
        var held = await CourtOrderEvidence.HeldAsync(db, lines, personNames, cancellationToken);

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
        // Outside system mode: what the caller is told is what they may open.
        await RefuseAsync(db, access, lines, readable, notBuilt.Concat(held).Concat(plan.Obstacles), "The order was not carried out, and nothing was deleted.", cancellationToken);
        RefuseUnread(lines, readable, plan.Texts ?? []);

        using var system = SystemAccess.Begin();
        var done = await removal.DeleteAsync(cancellationToken);
        await CourtOrderResync.RunAsync(db, order.JurisdictionId, order.AgencyId, plan.Survivors, cancellationToken);

        db.CourtOrderStoreCounts.AddRange(done.Counts);
        db.CourtOrderPendingFiles.AddRange(done.Files);
        db.CourtOrderCopiesLeft.AddRange(CourtOrderRepeat.CopiesLeft(order.Id, copies));
        // The decisions about the texts are done with: the journal says what was taken out, and where.
        db.CourtOrderTextReviews.RemoveRange(await db.CourtOrderTextReviews.Where(r => r.OrderId == order.Id).ToListAsync(cancellationToken));
        order.CarryOut(request.ScopeVersion, today, done.Lines, done.Files.Count > 0, tenant.GetUserId(), DateTime.UtcNow);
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
    private static void RefuseUnread(List<CourtOrderScopeLine> lines, IReadOnlySet<Guid> readable, IReadOnlyList<CourtOrderText> texts)
    {
        var unread = texts.Where(t => !t.Reviewed)
            .GroupBy(t => readable.Contains(t.LineId) ? lines.FindIndex(l => l.Id == t.LineId) + 1 : int.MaxValue).OrderBy(g => g.Key)
            .Select(g => g.Key == int.MaxValue ? $"At records you cannot open: {g.Count()}." : $"Line {g.Key}: {g.Count()}.").ToList();
        if (unread.Count > 0)
            throw new DomainException(CourtOrderTexts.UnreviewedCode,
                "The order was not carried out, and nothing was deleted. Records that stay have texts that may speak of the person, and nobody has "
                + $"read them, or they changed since. Texts to read: {string.Join(' ', unread)}");
    }

    private const string HiddenReason = "Something stands in its way. Somebody who can open every record it concerns can see what it is.";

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
        var open = new HashSet<(string RecordType, Guid RecordId)>();
        foreach (var group in found.SelectMany(o => o.About).Distinct().GroupBy(r => r.RecordType, r => r.RecordId))
            open.UnionWith((await CourtOrderRules.ReadableIdsAsync(db, access, group.Key, group.ToList(), cancellationToken)).Select(id => (group.Key, id)));
        var reasons = found
            .Select(o => (Line: lines.FindIndex(l => l.Id == o.LineId) + 1, Reason: readable.Contains(o.LineId) && o.About.All(open.Contains) ? o.Reason : HiddenReason))
            .Distinct().OrderBy(o => o.Line).Select(o => $"Line {o.Line}: {o.Reason}").ToList();
        if (reasons.Count > 0)
            throw new DomainException(CannotFinishCode, $"{said} {string.Join(' ', reasons)}");
    }
}
