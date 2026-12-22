using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// Carries out a confirmed order whose lines take whole records away, or leave them in ordinary use (roadmap 1.20 PR 4b, D31).
/// It deletes for good: the records, everything that belongs to them, their copies and their files. All of it or none: an order
/// it cannot finish is refused, naming the line, and nothing changes. The audit row names the order alone (D21).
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
        // The demo is one database that every visitor shares: nobody may delete from it for good.
        if (currentUser.IsDemoUser)
            throw new DomainException("court-order.demo", "A court order cannot be carried out in the demo: it deletes records for good.");

        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        var today = CourtOrderRules.Today(zones, agencyId, DateTime.UtcNow);
        order.EnsureScopeAsShown(request.ScopeVersion);
        order.EnsureReadyToCarryOut(today);

        // One rebuild of the read models writes back what it read before the records went, so neither starts while the other runs.
        using var noRebuild = HoldRebuilds(order.JurisdictionId);
        await using var removal = await executor.BeginAsync(db, order, cancellationToken);

        // Asked again, as at the confirmation: a record found since, or one that has come to concern somebody else, is a person's
        // to decide, not this command's.
        if (await CourtOrderRules.UndecidedCandidatesAsync(db, tenant, zones, agencyId, order, cancellationToken) > 0)
            throw new DomainException("court-order.candidates-undecided",
                "The search finds a record nobody has decided on yet. Open the scope again, decide it, and have the scope confirmed.");
        await CourtOrderRules.RequireInstructionsAsync(db, tenant, zones, agencyId, order, cancellationToken);

        var access = db.Access;
        var lines = order.ScopeLines.OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id).ToList();
        var readable = await CourtOrderRules.ReadableLinesAsync(db, access, order, cancellationToken);
        var notBuilt = lines.Where(l => !CourtOrderStoreRules.IsBuilt(l.Disposition, l.RetainClosed))
            .Select(l => new CourtOrderObstacle(l.Id, "What it asks for cannot be carried out yet.")).ToList();
        var held = await CourtOrderEvidence.HeldAsync(db, lines, cancellationToken);

        using var system = SystemAccess.Begin();
        // The list of copies that left is read before the first row it is read from is deleted, for every line, whoever may see it (D30).
        var copies = await CourtOrderCopies.ReadAsync(db, access, lines, zones.GetTimeZone(agencyId), cancellationToken);
        var plan = await removal.PlanAsync(await PersonNamesAsync(access, lines, cancellationToken), cancellationToken);
        Refuse(lines, readable, notBuilt.Concat(held).Concat(plan.Obstacles));

        var done = await removal.DeleteAsync(cancellationToken);
        await CourtOrderResync.RunAsync(db, order, plan.Survivors, cancellationToken);

        db.CourtOrderStoreCounts.AddRange(done.Counts);
        db.CourtOrderPendingFiles.AddRange(done.Files);
        db.CourtOrderCopiesLeft.AddRange(copies.Select((c, i) => new CourtOrderCopyLeft(
            order.Id, i, c.Kind, c.Recipient, c.On, c.Format, c.Reference, c.ByUserId, c.LineIds, c.IsOfIncident, c.OfIncidentId)));
        order.CarryOut(request.ScopeVersion, today, done.Lines, done.Files.Count > 0, tenant.GetUserId(), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
        await removal.CommitAsync(cancellationToken);
    }

    private const string HiddenReason = "Something stands in its way. Somebody who can open its record can see what it is.";

    private static IDisposable HoldRebuilds(Guid jurisdictionId)
    {
        try
        {
            return RebuildReadModelsHandler.Begin(jurisdictionId);
        }
        catch (DomainException ex) when (ex.Code == RebuildReadModelsHandler.AlreadyRunningCode)
        {
            throw new DomainException("court-order.busy", "The read models are being rebuilt. Nothing was deleted. Try again when that is done.");
        }
    }

    /// <summary>For each arrest and citation on the order, its person's name record and every record merged into it.</summary>
    private async Task<ILookup<Guid, Guid>> PersonNamesAsync(RecordAccess access, List<CourtOrderScopeLine> lines, CancellationToken cancellationToken)
    {
        var removed = lines.Where(l => l.Disposition == CourtOrders.Remove).ToList();
        List<Guid> Of(string type) => removed.Where(l => l.RecordType == type).Select(l => l.RecordId).ToList();
        var arrests = Of(CourtOrders.ArrestRecord);
        var citations = Of(CourtOrders.CitationRecord);
        var people = (await db.Arrests.AsNoTracking().ReadToDecide(access).Where(a => arrests.Contains(a.Id) && a.NameId != null)
                .Select(a => new { a.Id, NameId = a.NameId!.Value }).ToListAsync(cancellationToken))
            .Concat(await db.Citations.AsNoTracking().ReadToDecide(access).Where(c => citations.Contains(c.Id) && c.DefendantNameId != null)
                .Select(c => new { c.Id, NameId = c.DefendantNameId!.Value }).ToListAsync(cancellationToken)).ToList();
        if (people.Count == 0)
            return Array.Empty<(Guid, Guid)>().ToLookup(x => x.Item1, x => x.Item2);
        var standing = (await CourtOrderCandidateSearch.NamesStandingForAsync(db, access, people.Select(p => p.NameId).Distinct().ToList(), cancellationToken))
            .ToLookup(s => s.Value, s => s.Key);
        return people.SelectMany(p => standing[p.NameId].Append(p.NameId).Distinct()
                .Select(name => (Line: removed.First(l => l.RecordId == p.Id).Id, Name: name)))
            .ToLookup(x => x.Line, x => x.Name);
    }

    /// <summary>
    /// Refuses the order when anything stands in the way of any line: never part of it (D31). A line is named by its place on the
    /// order's page and by nothing else (D25); what stands in the way of a line whose record the caller cannot open is a fact about
    /// that record, so they are told only that something does.
    /// </summary>
    private static void Refuse(List<CourtOrderScopeLine> lines, IReadOnlySet<Guid> readable, IEnumerable<CourtOrderObstacle> obstacles)
    {
        var reasons = obstacles.Select(o => readable.Contains(o.LineId) ? o : o with { Reason = HiddenReason }).Distinct().Select(o => (Line: lines.FindIndex(l => l.Id == o.LineId) + 1, o.Reason))
            .OrderBy(o => o.Line).Select(o => $"Line {o.Line}: {o.Reason}").ToList();
        if (reasons.Count > 0)
            throw new DomainException(CannotFinishCode, $"The order was not carried out, and nothing was deleted. {string.Join(' ', reasons)}");
    }
}
