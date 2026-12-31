using System.Globalization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Mugshots;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// Prints a letter to the court about an order (roadmap 1.20 PR 10a, D10): what became of the records it covers, or that none was found. Its wording is the
/// agency's (<see cref="ConfigurationKeys.CourtOrderLetterSealingVerified"/> and its fellows), by default the state's; a letter with none is refused. It
/// prints; that it went is recorded apart (<see cref="RecordCourtOrderLetterCommand"/>).
/// </summary>
/// <param name="Kind">One of <see cref="CourtOrders.LetterKinds"/> but the certificate, which has a print of its own.</param>
/// <remarks>The trail leaves the kind of letter out: it says what the order does (D25).</remarks>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Print, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record PrintCourtOrderLetterCommand(Guid Id, [property: AuditRedact(AuditMask.Omit)] string Kind) : IRequest<RecordReport>;

/// <summary>
/// Records that a letter about an order went, on which day and how (D10). Recorded again, it takes the earlier one's place. The letter of an order that found no
/// records ends it: the register forgets the person (D28).
/// </summary>
/// <param name="Version">The order as the caller was shown it: this can be the step after which nothing about the person is left to look at.</param>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record RecordCourtOrderLetterCommand(
    Guid Id, Guid Version, [property: AuditRedact(AuditMask.Omit)] string Kind, DateOnly SentOn, [property: AuditKeep] string Method) : IRequest;

/// <summary>
/// Verifies that an order is done (D27): every record on it dealt with, every file gone, every letter its law asks for sent. One person does it (D32 does not
/// ask for a second). An order that took records away, or a person out of them, is reduced to what the register keeps of one that ended (D28); one that
/// restricts or seals stays whole and in force, but the register forgets its person where a later order took them out of its records meanwhile (PR 10c). An order
/// that found no records and owes no letter ends the same way.
/// </summary>
/// <param name="Version">The order as the caller was shown it: a reduction cannot be taken back.</param>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record VerifyCourtOrderCommand(Guid Id, Guid Version) : IRequest;

/// <summary>
/// Says whether the person an order is about is still on one of its records, where a later order took somebody out of that record and the register could not be
/// certain who that was (roadmap 1.20 PR 10c). Where they are not, and are on none of its other records either, the register forgets whom the order was about.
/// </summary>
/// <param name="Version">The order as the caller was shown it: that the register forgets somebody cannot be taken back.</param>
/// <remarks>The trail has the name of this request, so that name does not say what is asked, and it leaves the line and the answer out: they would tell of the later order (D25).</remarks>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record AnswerCourtOrderCheckCommand(
    Guid Id, Guid Version, [property: AuditRedact(AuditMask.Omit)] Guid LineId, [property: AuditRedact(AuditMask.Omit)] bool StillOnRecord) : IRequest;

public sealed class AnswerCourtOrderCheckValidator : AbstractValidator<AnswerCourtOrderCheckCommand>
{
    public AnswerCourtOrderCheckValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Version).NotEmpty();
        RuleFor(x => x.LineId).NotEmpty();
    }
}

public sealed class PrintCourtOrderLetterValidator : AbstractValidator<PrintCourtOrderLetterCommand>
{
    /// <summary>The certificate says what the order stores, in a print of its own.</summary>
    internal static readonly IReadOnlyList<string> Kinds = [.. CourtOrders.LetterKinds.Where(k => k != CourtOrders.CertificateLetter)];

    public PrintCourtOrderLetterValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Kind).NotEmpty().Must(k => Kinds.Contains(k)).WithMessage($"Use one of: {string.Join(", ", Kinds)}.");
    }
}

public sealed class RecordCourtOrderLetterValidator : AbstractValidator<RecordCourtOrderLetterCommand>
{
    public RecordCourtOrderLetterValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Version).NotEmpty();
        RuleFor(x => x.Kind).NotEmpty().Must(k => CourtOrders.LetterKinds.Contains(k)).WithMessage($"Use one of: {string.Join(", ", CourtOrders.LetterKinds)}.");
        RuleFor(x => x.SentOn).NotEmpty();
        RuleFor(x => x.Method).NotEmpty().Must(m => CourtOrders.Methods.Contains(m)).WithMessage($"Use one of: {string.Join(", ", CourtOrders.Methods)}.");
    }
}

public sealed class VerifyCourtOrderValidator : AbstractValidator<VerifyCourtOrderCommand>
{
    public VerifyCourtOrderValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Version).NotEmpty();
    }
}

/// <summary>What the steps that end an order share (roadmap 1.20 PR 10a).</summary>
internal static class CourtOrderEnding
{
    /// <summary>
    /// How many records the search finds that nobody decided since the order was carried out, where its end waits for them (B15 (f)): of an order that seals
    /// and is in force. Such an order is a custodian's of records alone, whose search leaves nothing out. Nought for any other.
    /// </summary>
    public static async Task<int> UndecidedAsync(
        IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, Guid agencyId, CourtOrder order, CancellationToken cancellationToken) =>
        order.EndWaitsForCandidates ? await CourtOrderRules.UndecidedCandidatesAsync(db, tenant, zones, agencyId, order, cancellationToken) : 0;

    /// <summary>
    /// Whether a file of a record the order removed waits to be deleted. The order's status says so of the first ones; a file that a running request stored, found
    /// ten minutes later, is known by its row alone.
    /// </summary>
    public static Task<bool> FilesWaitAsync(IApplicationDbContext db, Guid orderId, CancellationToken cancellationToken) =>
        db.CourtOrderPendingFiles.AnyAsync(f => f.OrderId == orderId, cancellationToken);

    /// <summary>
    /// The lines that took the person out of a report they stay on in another role, by the clerk's decision (D14): as its victim or a witness. The carry-out counted
    /// those entries as found and not cleared, and once the order has forgotten the person nothing else says so.
    /// </summary>
    public static IReadOnlySet<Guid> StaysOn(IEnumerable<CourtOrderStoreCount> counts) =>
        counts.Where(c => c.Store == CourtOrderStoreRules.PeopleOnReports && c.Cleared < c.Found).Select(c => c.LineId).ToHashSet();

    /// <summary>
    /// What the order has to know to forget the person: whether the agency keeps the court's reference, and for each record it keeps closed the name record on it
    /// that the search matches to the person, as the one that stands after merges; the first by id where there are several. And which cases were set aside on a
    /// report the order takes a person out of. Read by the system: who verifies the order need not be able to open the record.
    /// </summary>
    /// <param name="access">The caller's; for the check after a restore, to which nobody is signed in, that to every record of the order's agency.</param>
    public static async Task<CourtOrderReduction> ReductionAsync(
        IApplicationDbContext db, RecordAccess access, Guid jurisdictionId, CourtOrder order, bool keepsCourtReference, CancellationToken cancellationToken)
    {
        var left = await CasesLeftAsync(db, access, order, cancellationToken);
        var closed = order.ScopeLines.Where(l => l.KeepsClosed).ToList();
        if (closed.Count == 0)
            return CourtOrderReduction.Of(keepsCourtReference) with { CasesLeft = left };
        using var system = SystemAccess.Begin();
        var person = await CourtOrderCandidateSearch.PersonAsync(db, access, jurisdictionId, order, cancellationToken, evenSealed: true);
        var on = await CourtOrderNameFieldReading.NamesOnAsync(db, closed.Select(l => l.RecordId).Distinct().ToList(), cancellationToken);
        var matched = closed.ToDictionary(l => l.Id, l => on[l.RecordId].Where(person.Contains).ToList());
        var stands = await CourtOrderInvolvements.SurvivorsAsync(db, access, matched.Values.SelectMany(n => n).ToHashSet(), cancellationToken);
        return new CourtOrderReduction(keepsCourtReference,
            matched.Where(m => m.Value.Count > 0).ToDictionary(m => m.Key, m => m.Value.Select(n => stands[n]).Order().First())) { CasesLeft = left };
    }

    private static async Task<IReadOnlySet<Guid>> CasesLeftAsync(
        IApplicationDbContext db, RecordAccess access, CourtOrder order, CancellationToken cancellationToken)
    {
        var aside = order.SetAsides.Where(a => a.RecordType == CourtOrders.CaseRecord).Select(a => a.RecordId).ToList();
        var reports = order.ScopeLines.Where(l => l.RecordType == CourtOrders.IncidentRecord && CourtOrders.TakesPersonOut(l.Disposition))
            .Select(l => l.RecordId).ToList();
        return aside.Count == 0 || reports.Count == 0
            ? new HashSet<Guid>()
            : await db.Cases.AsNoTracking().ReadToDecide(access).Where(c => aside.Contains(c.Id) && reports.Contains(c.IncidentId))
                .Select(c => c.Id).ToHashSetAsync(cancellationToken);
    }

    /// <summary>
    /// Of an order that is reduced: how many arrests and citations of the people whose records it keeps closed were entered since it was carried out and are not
    /// on it, under any name record merged with theirs. Which of them somebody set aside before the order was verified is not known any more.
    /// </summary>
    public static async Task<int> EnteredSinceAsync(IApplicationDbContext db, RecordAccess access, CourtOrder order, CancellationToken cancellationToken)
    {
        var kept = order.ScopeLines.Where(l => l.KeepsClosed).Select(l => l.PersonNameId).OfType<Guid>().Distinct().ToList();
        if (kept.Count == 0 || order.CarriedOutAtUtc is not { } carriedOut)
            return 0;
        var names = (await CourtOrderInvolvements.PeopleAsync(db, access, kept, cancellationToken)).SelectMany(p => p).Distinct().ToList();
        var onOrder = order.ScopeLines.Select(l => l.RecordId).ToList();
        return await db.Arrests.AsNoTracking().ReadToDecide(access)
                   .CountAsync(a => a.NameId != null && names.Contains(a.NameId.Value) && a.CreatedAt > carriedOut && !onOrder.Contains(a.Id), cancellationToken)
               + await db.Citations.AsNoTracking().ReadToDecide(access)
                   .CountAsync(c => c.DefendantNameId != null && names.Contains(c.DefendantNameId.Value) && c.CreatedAt > carriedOut && !onOrder.Contains(c.Id),
                       cancellationToken);
    }

    /// <summary>
    /// What stands beside a reduced order and tells of the person goes in the same save (D28): the copies that left, each with whom it went to, and what was
    /// decided of texts. Those left as they are beside a record that is kept closed stay until its line ends, as they would on an order that is whole (B8). So it
    /// does of an order in force whose person the register forgot (PR 10c): the texts were left though they speak of them.
    /// </summary>
    public static async Task ForgetBesideAsync(IApplicationDbContext db, CourtOrder order, CancellationToken cancellationToken)
    {
        if (!order.IsReduced && !order.IsPersonForgotten)
            return;
        db.CourtOrderCopiesLeft.RemoveRange(await db.CourtOrderCopiesLeft.Where(c => c.OrderId == order.Id).ToListAsync(cancellationToken));
        if (!order.ScopeLines.Any(l => l.KeepsClosed))
            db.CourtOrderTextReviews.RemoveRange(await db.CourtOrderTextReviews.Where(r => r.OrderId == order.Id).ToListAsync(cancellationToken));
    }

    /// <summary>
    /// Saves an order that somebody closed by hand: one that was withdrawn, or an inspection that is over. Where a later order had taken its person out of every one of
    /// its records while it was open, the register forgets them now (PR 10c, <see cref="CourtOrder.ForgetOnceClosed"/>).
    /// </summary>
    public static async Task SaveClosedAsync(
        IApplicationDbContext db, ICourtOrderExecutor executor, CourtOrder order, bool keepsCourtReference, Guid byUserId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        order.ForgetOnceClosed(keepsCourtReference, byUserId, nowUtc);
        await ForgetBesideAsync(db, order, cancellationToken);
        await executor.SaveEndingAsync(db, order, byUserId, nowUtc, cancellationToken);
    }
}

public sealed class PrintCourtOrderLetterHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage) : IRequestHandler<PrintCourtOrderLetterCommand, RecordReport>
{
    /// <summary>The handling line of the page, in place of the agency's internal-copy marking: the letter is the court's.</summary>
    internal const string Marking = "To the court, about its order. Not for any other use.";

    public async Task<RecordReport> Handle(PrintCourtOrderLetterCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await db.CourtOrders.AsNoTracking().WhereVisibleTo(db.Access).FirstOrDefaultAsync(o => o.Id == request.Id, cancellationToken)
            ?? throw new InvalidOperationException(CourtOrderRules.NotFound);
        order.EnsureLetterPossible(request.Kind, await CourtOrderEnding.UndecidedAsync(db, tenant, timeZones, agencyId, order, cancellationToken),
            await CourtOrderEnding.FilesWaitAsync(db, order.Id, cancellationToken));
        var staysOn = request.Kind == CourtOrders.ObliterationLetter ? await StaysOnAsync(order, cancellationToken) : 0;
        var settings = await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken);
        var key = CourtOrderSettings.LetterTextKey(request.Kind);
        if (!settings.LetterTexts.TryGetValue(request.Kind, out var text))
            throw new DomainException(CourtOrders.LetterCode,
                $"Your agency has no wording for this letter yet. Somebody who may change the settings writes it under \"{SettingsCatalog.Get(key).Title}\".");

        var p = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        await p.LoadAsync(cancellationToken);
        // As for the return package: the log keeps the order alone, not the court and not which letter it was (D25).
        var reservation = await p.LogAsync(RecordOutputs.CourtOrderLetter, AuditSubjects.CourtOrder, order.Id, order.Number, [], recipient: null, cancellationToken);
        var header = await p.HeaderAsync(reservation, order.Court, containsJuvenile: false, cancellationToken, Marking);
        return new RecordReport(header, CourtOrders.LetterLabel(request.Kind), $"Court order {order.DisplayNumber}", null,
            [
                new ReportSection(PrintSections.Front, "To the court",
                [
                    new ReportFields(
                    [
                        new("Court", order.Court),
                        new("Cause number", order.CauseNumber),
                        new("County", order.County),
                        new("Order", CourtOrderViews.KindLabel(order.KindCode)),
                        new("Authority", CourtOrderKinds.FindAny(order.KindCode)?.Authority ?? order.Authority),
                        new("Person named in the order", order.SubjectName),
                        new("Signed", Day(order.SignedOn)),
                        new("Received by the agency", Day(order.ReceivedOn)),
                        new("Agency's order number", order.DisplayNumber),
                    ]),
                    new ReportNote(text),
                    // Whatever the agency's wording is: it is written once, for every order.
                    .. staysOn == 0 ? Array.Empty<ReportBlock>() :
                    [
                        new ReportNote(string.Create(CultureInfo.InvariantCulture,
                            $"On {staysOn} of these records the person named above stays in another role than the one the order was carried out on, by this agency's decision. What the record says of them in that role was not obliterated.")),
                    ],
                    new ReportSigning(
                    [
                        new ReportSigningPart(null, "Signature, for the agency"),
                        new ReportSigningPart(null, "Name and title"),
                        new ReportSigningPart(null, "Date"),
                    ]),
                ]),
            ], []);
    }

    /// <summary>
    /// How many of the obliterated records the person stays on. The letter speaks of every one of them, so whoever cannot open one cannot print it, as with the
    /// certificate: refused whether or not anybody stays on it, or the refusal would say so.
    /// </summary>
    private async Task<int> StaysOnAsync(CourtOrder order, CancellationToken cancellationToken)
    {
        var obliterated = order.ScopeLines.Where(l => l.Disposition == CourtOrders.Obliterate).Select(l => l.Id).ToHashSet();
        if (!obliterated.IsSubsetOf(await CourtOrderRules.ReadableLinesAsync(db, currentUser, db.Access, order, cancellationToken)))
            throw new DomainException("court-order.scope.unreadable", "This order's scope holds a record you cannot open, so you cannot print this letter.");
        return CourtOrderEnding.StaysOn(await db.CourtOrderStoreCounts.AsNoTracking().Where(c => c.OrderId == order.Id).ToListAsync(cancellationToken))
            .Count(obliterated.Contains);
    }

    private static string? Day(DateOnly? day) => day?.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);
}

public sealed class RecordCourtOrderLetterHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICourtOrderExecutor executor) : IRequestHandler<RecordCourtOrderLetterCommand>
{
    public async Task Handle(RecordCourtOrderLetterCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.Version);
        var settings = await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken);
        var now = DateTime.UtcNow;
        order.RecordLetter(request.Kind, request.SentOn, request.Method, CourtOrderRules.Today(zones, agencyId, now),
            await CourtOrderEnding.UndecidedAsync(db, tenant, zones, agencyId, order, cancellationToken),
            await CourtOrderEnding.FilesWaitAsync(db, order.Id, cancellationToken), settings.KeepsCourtReference);
        await CourtOrderEnding.ForgetBesideAsync(db, order, cancellationToken);
        await executor.SaveEndingAsync(db, order, tenant.GetUserId(), now, cancellationToken);
    }
}

public sealed class VerifyCourtOrderHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICourtOrderExecutor executor) : IRequestHandler<VerifyCourtOrderCommand>
{
    public async Task Handle(VerifyCourtOrderCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.Version);
        var settings = await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken);
        var now = DateTime.UtcNow;
        order.Verify(
            await CourtOrderEnding.UndecidedAsync(db, tenant, zones, agencyId, order, cancellationToken),
            await CourtOrderEnding.FilesWaitAsync(db, order.Id, cancellationToken),
            await CourtOrderEnding.ReductionAsync(db, db.Access, tenant.GetJurisdictionId(), order, settings.KeepsCourtReference, cancellationToken),
            tenant.GetUserId(), now);
        await CourtOrderEnding.ForgetBesideAsync(db, order, cancellationToken);
        await executor.SaveEndingAsync(db, order, tenant.GetUserId(), now, cancellationToken);
    }
}

public sealed class AnswerCourtOrderCheckHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, ICourtOrderExecutor executor)
    : IRequestHandler<AnswerCourtOrderCheckCommand>
{
    public async Task Handle(AnswerCourtOrderCheckCommand request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        CourtOrderLifts.RequireCustodianOfSeal(db.Access, order);
        // Whoever may not be asked is answered as for a line on which there is nothing to say (D25), before anything of the line is looked at.
        if (!await CourtOrderPeopleOut.MayBeAskedAsync(db, currentUser, db.Access, cancellationToken)
            || !(await CourtOrderRules.ReadableLinesAsync(db, currentUser, db.Access, order, cancellationToken)).Contains(request.LineId))
            throw new DomainException(CourtOrders.PersonCode, "There is nothing to check about the person on this record.");
        // Of a record that a reduced order let the agency keep it is asked too.
        order.EnsureRetainedLineVersion(request.Version);
        var settings = await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken);
        var now = DateTime.UtcNow;
        order.SettlePerson(request.LineId, request.StillOnRecord, settings.KeepsCourtReference, tenant.GetUserId(), now);
        await CourtOrderEnding.ForgetBesideAsync(db, order, cancellationToken);
        await executor.SaveEndingAsync(db, order, tenant.GetUserId(), now, cancellationToken);
    }
}
