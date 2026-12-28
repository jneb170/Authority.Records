using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.Evidence.Inventories;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.Prints;

/// <summary>
/// Prints an evidence item's chain of custody for court (roadmap 1.11, D21): what was taken in, the values fixed at acceptance and what changed
/// them since, every entry of its chain in sequence with corrections and late entries marked, the holds, the disposition requests with their
/// sign-offs and decisions, and the counts that covered it. It says first whether the chain agrees with the tamper-evident audit trail, checked
/// both ways as it is printed (<see cref="IEvidenceChainVerification"/>): it is printed whatever the answer, and a failure is logged as an error.
/// </summary>
/// <param name="Recipient">Who the copy is for, printed on the first page and logged, e.g. "Dallas County District Attorney".</param>
/// <remarks>
/// <para>
/// Needs <c>evidence.read</c> besides <c>records.print</c>, and the item in sight of both. Everything else is as its own page shows it to the caller
/// (D24): the report by number only when they may see it, an audit only with <c>evidence.audit</c>. Whatever is left out is named on the first page,
/// whether or not there is any of it. A victim with a pseudonym is named by it to everyone, as on every print (1.27).
/// </para>
/// <para>
/// Of the court order register it tells nobody, whoever prints it, as it is read outside the agency: an order's hold is a legal hold, and every
/// legal hold in force is printed without a particular.
/// </para>
/// <para>
/// Printed from what is checked: the acts, the values and the classification come from the chain, and the tag, the report and the description,
/// which only the item has, are covered by the check of its first entry.
/// </para>
/// </remarks>
[RequiresPermission(Permissions.RecordsPrint)]
[ScopeCheckedInHandler("Prints only an item the user's records.print scope covers, as evidence.read's scope covers it.")]
[Audited(AuditKind.Print, Subject = AuditSubjects.EvidenceItem, SubjectKey = nameof(ItemId))]
public sealed record PrintEvidenceChainCommand(Guid ItemId, string? Recipient = null) : IRequest<RecordReport>;

public sealed class PrintEvidenceChainValidator : AbstractValidator<PrintEvidenceChainCommand>
{
    public PrintEvidenceChainValidator()
    {
        RuleFor(c => c.ItemId).NotEmpty();
        RuleFor(c => c.Recipient).MaximumLength(RecordOutputs.RecipientMaxLength);
    }
}

public sealed class PrintEvidenceChainHandler(
    ISender sender,
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyModules modules,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage,
    IEvidenceChainVerification verification,
    ILogger<PrintEvidenceChainHandler> logger) : IRequestHandler<PrintEvidenceChainCommand, RecordReport>
{
    public async Task<RecordReport> Handle(PrintEvidenceChainCommand request, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        EvidencePrintRules.RequireAny(currentUser, modules, agencyId, "a chain of custody", Permissions.EvidenceRead);
        var (item, chain, shown) = await ReadAsync(agencyId, request.ItemId, cancellationToken);
        await EvidencePrintRules.EnsurePrintScopeAsync(db, agencyId, [item.Id], new HashSet<Guid>(), cancellationToken);
        // A chain of custody is read in court and at a laboratory: not made of an item from a report a court sealed (3.3 B9).
        await SealedMarking.RefuseOutwardAsync(db, [item.OwnerId], cancellationToken);

        var check = EvidenceChainFindings.Of(item, chain, await verification.CheckAsync(db, item, chain, cancellationToken));
        if (check.HasFailed)
            logger.LogError("The chain of custody of evidence item {EvidenceItemId} failed its check against the audit trail: {Failures}", item.Id, check.ForLog());
        else if (check.NotChecked.Count > 0 || check.Trail.Log.HasOpenFindings)
            logger.LogWarning("The chain of custody of evidence item {EvidenceItemId} could not be checked in full: entries {Entries}; open findings in the audit trail: {OpenFindings}",
                item.Id, check.NotChecked, check.Trail.Log.HasOpenFindings);

        var printer = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        await printer.LoadAsync(cancellationToken);
        var onRequests = await db.EvidenceDispositionRequests.AsNoTracking().Include(r => r.TermsVersions)
            .Where(r => r.AgencyId == agencyId && r.Items.Any(i => i.EvidenceItemId == item.Id)).ToListAsync(cancellationToken);
        var requests = await EvidencePrintRules.WithoutOrderChangesAsync(db, item.JurisdictionId, shown, onRequests, cancellationToken);
        var holds = await HoldsAsync(item.Id, cancellationToken);
        var counts = await CountsAsync(agencyId, item.Id, cancellationToken);
        var reports = await EvidencePrintRules.ReportNumbersAsync(db,
            holds.Where(h => h.OwnerId is not null).Select(h => (h.OwnerType!, h.OwnerId!.Value)).Append((item.OwnerType, item.OwnerId)).Distinct().ToList(), cancellationToken);
        var sealedRequests = await EvidenceRecipients.WithSealedItemAsync(db, agencyId, onRequests.Select(r => r.Id).ToList(), cancellationToken, forPaper: true);
        var (release, pseudonyms, toJuvenile) = await ReleaseAsync(agencyId, item, chain, onRequests, sealedRequests, holds, printer, cancellationToken);

        var ofVictim = (await EvidencePrintRules.VictimVehiclesAsync(db, [item], pseudonyms, cancellationToken)).Count > 0;
        var content = new EvidenceChainContent(item, chain, check, release, toJuvenile, requests, holds, counts, reports,
            // The page of the same vehicle under another tag may give the numbers this paper withholds.
            ofVictim ? [] : await OtherTagsAsync(agencyId, item, cancellationToken),
            sealedRequests,
            // Roadmap 1.9 D24: a copy taken from a vehicle record withholds the vehicle's identifiers from a reader of no vehicles.
            WithholdsVehicle: item.IntakeCopy.TakenFromVehicle && !currentUser.HasPermission(Permissions.VehicleRead),
            WithholdsVictimVehicle: ofVictim);
        var document = new EvidenceChainDocument(content, printer, await EvidencePrintRules.WordsAsync(db, agencyId, cancellationToken), pseudonyms);
        var sections = document.Sections();
        // Only where a victim is named by one here: the pseudonyms looked for are also those of other reports that what was typed could come from.
        if (document.NamesByPseudonym && await printer.PseudonymNoteAsync(pseudonyms, cancellationToken) is { } note)
            sections = sections.Select(s => s.Code == EvidenceChainDocument.ItemSection ? s with { Blocks = [.. s.Blocks, note] } : s).ToList();

        var log = new RecordOutputLog(db, tenant, timeZones);
        var reservation = await log.ReserveAsync(cancellationToken);
        log.AddPrint(reservation, RecordOutputs.EvidenceChain, RecordOutputs.Pdf, AuditSubjects.EvidenceItem, item.Id, null, [], request.Recipient);
        await db.SaveChangesAsync(cancellationToken);

        return new RecordReport(
            await printer.HeaderAsync(reservation, request.Recipient, toJuvenile, cancellationToken),
            "Chain of custody", $"Evidence {item.TagNumber}", Watermark: null, sections, NotIncluded(content))
        {
            AlsoNames =
            [
                .. holds.Where(h => h.OwnerId is { } on && reports.ContainsKey(on)).Select(h => (Type: h.OwnerType!, Id: h.OwnerId!.Value))
                    .Concat(reports.ContainsKey(item.OwnerId) ? [(Type: item.OwnerType, Id: item.OwnerId)] : [])
                    .Distinct().Select(r => AuditSubject.ById(AuditSubjects.FromOwnerType(r.Type), r.Id)),
                .. requests.Select(r => AuditSubject.ById(AuditSubjects.EvidenceDisposition, r.Id)),
                .. counts.Select(c => AuditSubject.ById(AuditSubjects.EvidenceInventory, c.Id)),
                .. content.OtherTags.Select(t => AuditSubject.ById(AuditSubjects.EvidenceItem, t.ItemId)),
            ],
        };
    }

    /// <summary>
    /// The item, its chain and the requests it is or was on, as they were at one moment. An act recorded between the reads would look like a
    /// difference between the item and its chain, or be done in one section and not in another, so they are read again; what differs while nothing
    /// is recorded is one.
    /// </summary>
    private async Task<(EvidenceItem Item, IReadOnlyList<EvidenceCustodyEvent> Chain, IReadOnlyList<EvidenceDispositionDto> Requests)> ReadAsync(
        Guid agencyId, Guid itemId, CancellationToken cancellationToken)
    {
        const int attempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            var item = await EvidenceItemRules.Visible(db, agencyId).AsNoTracking().FirstOrDefaultAsync(i => i.Id == itemId, cancellationToken)
                ?? throw await EvidenceItemRules.NotFoundAsync(db, agencyId, [itemId], cancellationToken);
            var chain = await EvidenceItemRules.ChainAsync(db, agencyId, itemId, cancellationToken);
            var requests = await RequestsAsync(itemId, cancellationToken);
            var isUnchanged = item.LastSequence == await EvidenceItemRules.Visible(db, agencyId).AsNoTracking().Where(i => i.Id == itemId)
                .Select(i => i.LastSequence).FirstOrDefaultAsync(cancellationToken);
            if (isUnchanged && (attempt >= attempts || (chain.Count > 0 && chain[^1].Sequence == item.LastSequence)))
                return (item, chain, requests);
            if (attempt >= attempts)
                throw new RecordVersionConflictException("item of evidence");
        }
    }

    /// <summary>
    /// The item's holds as the caller is shown them, but for a legal hold in force, which says no more than that. An order of the register reads
    /// as one: beside a legal hold with particulars, one without any would tell whoever gets the paper that an order may be behind it. On the item's
    /// page the caller must be able to tell a hold they can lift from one they cannot (D24); a paper that leaves the agency has no such need. So does a hold
    /// of another report that a court sealed, which a custodian of records is shown on the page (roadmap 1.20; 3.3 B9); one of its lifted holds is left out, as
    /// it is for everybody else.
    /// </summary>
    private async Task<IReadOnlyList<EvidenceHoldDto>> HoldsAsync(Guid itemId, CancellationToken cancellationToken)
    {
        var holds = (await sender.Send(new GetEvidenceHoldsQuery(itemId, IncludeLifted: true), cancellationToken))?.Holds ?? [];
        var sealedReports = (await SealedMarking.SealedAmongAsync(db, holds.Select(h => h.OwnerId).OfType<Guid>().ToList(), cancellationToken)).ToHashSet();
        bool OnSealed(EvidenceHoldDto h) => h.OwnerId is { } on && sealedReports.Contains(on);
        // In the order of what is printed: an order's hold left where its own reason had put it would be told by its place.
        return EvidenceHoldViews.InOrder(holds.Where(h => h.Lift is null || !OnSealed(h))
            .Select(h => h.CourtOrderId is not null || h is { Reason: EvidenceHoldReason.LegalHold, Lift: null } || OnSealed(h) ? EvidenceHoldViews.Bare(EvidenceHoldReason.LegalHold) : h));
    }

    /// <summary>
    /// The other times the agency took the same property in, of those the caller may see: a thing written off and found, or given back and taken
    /// again, has a tag and a chain for each time, and a paper about one says that there are others. A time on a report that a court sealed is on nobody's
    /// paper, a custodian of records' neither (3.3 B9): the item's page tells them of it.
    /// </summary>
    private async Task<IReadOnlyList<EvidenceChainOtherTag>> OtherTagsAsync(Guid agencyId, EvidenceItem item, CancellationToken cancellationToken)
    {
        var ofSealed = EvidenceItemRules.OfSealedReports(db, agencyId).Select(i => i.Id);
        return await EvidenceItemRules.Visible(db, agencyId).AsNoTracking()
            .Where(i => i.PropertyItemId == item.PropertyItemId && i.Id != item.Id && !ofSealed.Contains(i.Id))
            .OrderBy(i => i.TagNumber).Select(i => new EvidenceChainOtherTag(i.Id, i.TagNumber, i.Status != EvidenceStatus.Disposed)).ToListAsync(cancellationToken);
    }

    /// <summary>Every disposition request the item is or was on, as the caller is shown it, the earliest first.</summary>
    private async Task<IReadOnlyList<EvidenceDispositionDto>> RequestsAsync(Guid itemId, CancellationToken cancellationToken)
    {
        var requests = new List<EvidenceDispositionDto>();
        for (var number = 1; ; number++)
        {
            var page = await sender.Send(new GetEvidenceDispositionsPageQuery(ItemId: itemId, SortField: EvidenceDispositionSortFields.Number,
                SortDescending: false, PageNumber: number, PageSize: ListPaging.MaxPageSize), cancellationToken);
            foreach (var row in page.Items)
                if (await sender.Send(new GetEvidenceDispositionQuery(row.Id) { IsForPrint = true }, cancellationToken) is { } request)
                    requests.Add(request);
            // By the count, not by a page that is not full: a page past the last answers with the last again.
            if (number >= page.TotalPages)
                return requests;
        }
    }

    /// <summary>
    /// What each completed count the caller may read says of the item, whether it found it or not: a count that missed it belongs on a paper that
    /// is disclosed as much as one that did not.
    /// </summary>
    private async Task<IReadOnlyList<EvidenceChainCount>> CountsAsync(Guid agencyId, Guid itemId, CancellationToken cancellationToken)
    {
        var lines = await EvidenceInventoryRules.Readable(db, currentUser, agencyId, tenant.GetUserId()).AsNoTracking()
            .Where(c => c.Status == EvidenceInventoryStatus.Completed)
            .Join(db.EvidenceInventoryLines.AsNoTracking().Where(l => l.AgencyId == agencyId && l.EvidenceItemId == itemId),
                c => c.Id, l => l.EvidenceInventoryId, (c, l) => new
                {
                    c.Id, c.RecordNumber, c.Kind, c.LocationPath, c.OpenedAtUtc, CompletedAtUtc = c.CompletedAtUtc!.Value, c.ConductorName, c.WitnessName,
                    l.Sequence, l.Result, l.ScannedLocationPath,
                })
            .ToListAsync(cancellationToken);
        return lines.GroupBy(l => l.Id).Select(g => g.MaxBy(l => l.Sequence)!).OrderBy(l => l.CompletedAtUtc).ThenBy(l => l.RecordNumber)
            .Select(l => new EvidenceChainCount(l.Id, l.RecordNumber, l.Kind, l.LocationPath, l.OpenedAtUtc, l.CompletedAtUtc, l.ConductorName, l.WitnessName, l.Result, l.ScannedLocationPath))
            .ToList();
    }

    /// <summary>
    /// Whom the item went back to, as the paper may name them, the pseudonyms everything typed is read through, and whether that person was a
    /// juvenile on that day, who is marked as every print marks one (1.7).
    /// </summary>
    private async Task<(EvidenceChainRelease? Release, PseudonymSubstitution Pseudonyms, bool ToJuvenile)> ReleaseAsync(
        Guid agencyId, EvidenceItem item, IReadOnlyList<EvidenceCustodyEvent> chain, IReadOnlyList<EvidenceDispositionRequest> onRequests,
        IReadOnlySet<Guid> sealedRequests, IReadOnlyList<EvidenceHoldDto> holds, ReportPrinter printer, CancellationToken cancellationToken)
    {
        var everNamed = await EvidencePrintRules.EverNamedAsync(db, item.JurisdictionId, onRequests, cancellationToken);
        var pseudonyms = await EvidencePrintRules.PseudonymsAsync(db, currentUser,
            await ReportsOfWordsAsync(agencyId, item, chain, onRequests.Select(r => r.Id).ToList(), holds, cancellationToken), everNamed, cancellationToken);
        if (chain.FirstOrDefault(e => e.Kind == EvidenceCustodyKind.ReleasedToOwner) is not { } release)
            return (null, pseudonyms, false);

        var (recipient, isHidden, areWordsHidden) = await EvidenceRecipients.OfChainAsync(db, currentUser, agencyId, chain, cancellationToken);
        var hasSealedItem = release.DispositionRequestId is { } request && sealedRequests.Contains(request);
        var (said, toJuvenile) = await EvidencePrintRecipients.SayAsync(db, currentUser, item.JurisdictionId, recipient, release.RecipientName, isHidden, areWordsHidden,
            hasSealedItem, everNamed, release.OccurredAtUtc, pseudonyms, printer, cancellationToken);
        return (said, pseudonyms, toJuvenile);
    }

    /// <summary>
    /// The reports that what was typed here may be about, whose victims with a pseudonym it could name: the item's own; every other that lists it or
    /// holds it, as a hold is printed with its note; and those of the items it shares a request or an act with, as one reason is typed for them all.
    /// </summary>
    private async Task<IReadOnlyList<(string Type, Guid Id)>> ReportsOfWordsAsync(
        Guid agencyId, EvidenceItem item, IReadOnlyList<EvidenceCustodyEvent> chain, IReadOnlyCollection<Guid> requestIds, IReadOnlyList<EvidenceHoldDto> holds,
        CancellationToken cancellationToken)
    {
        var together = await db.EvidenceDispositionItems.AsNoTracking().Where(i => i.AgencyId == agencyId && requestIds.Contains(i.EvidenceDispositionRequestId))
            .Select(i => i.EvidenceItemId).Distinct().ToListAsync(cancellationToken);
        // An act on several items at once is an event of each, recorded by one person at one moment.
        var typed = chain.Where(e => e.Reason is not null || e.ExternalReference is not null || e.To?.Party is not null || e.From?.Party is not null).ToList();
        var (by, at) = (typed.Select(e => e.RecordedBy.UserId).Distinct().ToList(), typed.Select(e => e.RecordedAtUtc).Distinct().ToList());
        together.AddRange(await db.EvidenceCustodyEvents.AsNoTracking()
            .Where(e => e.AgencyId == agencyId && by.Contains(e.RecordedByUserId) && at.Contains(e.RecordedAtUtc))
            .Select(e => e.EvidenceItemId).Distinct().ToListAsync(cancellationToken));
        var takenInOn = await db.EvidenceItems.AsNoTracking().Where(i => i.AgencyId == agencyId && together.Contains(i.Id))
            .Select(i => new { i.OwnerType, i.OwnerId }).Distinct().ToListAsync(cancellationToken);
        var listedOn = await EvidenceHoldFacts.Listed(db).Where(p => p.PropertyItemId == item.PropertyItemId)
            .Select(p => new { p.OwnerType, p.OwnerId }).Distinct().ToListAsync(cancellationToken);
        return takenInOn.Concat(listedOn).Select(r => (r.OwnerType, r.OwnerId)).Append((item.OwnerType, item.OwnerId))
            .Concat(holds.Where(h => h.OwnerId is not null).Select(h => (h.OwnerType!, h.OwnerId!.Value)))
            .Distinct().ToList();
    }

    /// <summary>What the caller may not see and what this paper never says, named whether or not there is any of it, so that it is not taken for the whole.</summary>
    private List<string> NotIncluded(EvidenceChainContent content)
    {
        var left = new List<string>();
        if (!content.Reports.ContainsKey(content.Item.OwnerId))
            left.Add("The report the item was taken in on, and its description there (not in the printing person's sight)");
        if (content.WithholdsVehicle)
            left.Add("The vehicle's make, model, color and numbers (no permission)");
        else if (content.WithholdsVictimVehicle)
            left.Add(EvidencePrintRules.VictimVehicleNotIncluded);
        left.Add(content.WithholdsVictimVehicle
            ? "Any custody of the same property under another tag"
            : "Any custody of the same property under a tag that is not in the printing person's sight");
        if (content.Item.Notes is not null)
            left.Add("The property room's note on the item, which is no part of its chain");
        left.Add(currentUser.HasPermission(Permissions.EvidenceHold)
            ? "Particulars of legal holds in force, and of any hold on a report that is not in the printing person's sight, one since lifted included"
            : "Particulars of holds, and holds since lifted (no permission)");
        if (content.Requests.Any(r => r.WordsWithheld))
            left.Add("Part of what was written on a disposition request (no permission)");
        left.Add("Any order or other basis of a disposition request that this paper does not name, and any change of a request that was only about one");
        left.Add("Whom a disposition request named for a return that was not carried out, and the grounds and notices it gives under the law of the state");
        if (!currentUser.HasPermission(Permissions.EvidenceAudit))
        {
            left.Add("Audits (no permission)");
            if (currentUser.ScopeOf(Permissions.EvidenceRead) != PermissionScope.Agency && !currentUser.HasPermission(Permissions.EvidenceCustody))
                left.Add("Inventories the printing person had no part in (no permission)");
        }
        return left;
    }
}
