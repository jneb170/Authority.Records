using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.Prints;

/// <summary>
/// Prints the record of one disposition request (roadmap 1.11, D14 to D18): what was asked for and on what basis, what became of each item, how it
/// was carried out and before which witness, and every sign-off and decision, those that count no longer included. A request is printed however it
/// stands, and the paper says how that is.
/// </summary>
/// <param name="Recipient">Who the copy is for, printed on the first page and logged.</param>
/// <remarks>
/// <para>
/// Needs <c>evidence.read</c> besides <c>records.print</c>. What it says of the request is what its page shows the caller
/// (<see cref="GetEvidenceDispositionQuery"/>, D24), and of an item what the item's page shows them. Whatever is left out is named on the first
/// page, whether or not there is any of it. A victim with a pseudonym is named by it to everyone, as on every print (1.27).
/// </para>
/// <para>
/// Of the court order register it tells nobody, whoever prints it, as the chain of custody does not: an order of the register that is the request's
/// basis is not printed, nor is a change of the request that was only about one, and the paper says for every request that there may be either. An order the request names by court and
/// number is printed.
/// </para>
/// </remarks>
[RequiresPermission(Permissions.RecordsPrint)]
[ScopeCheckedInHandler("Prints only a request whose items, those the paper shows, the user's records.print scope covers, as evidence.read's scope covers them.")]
[Audited(AuditKind.Print, Subject = AuditSubjects.EvidenceDisposition, SubjectKey = nameof(RequestId))]
public sealed record PrintEvidenceDispositionCommand(Guid RequestId, string? Recipient = null) : IRequest<RecordReport>;

public sealed class PrintEvidenceDispositionValidator : AbstractValidator<PrintEvidenceDispositionCommand>
{
    public PrintEvidenceDispositionValidator()
    {
        RuleFor(c => c.RequestId).NotEmpty();
        RuleFor(c => c.Recipient).MaximumLength(RecordOutputs.RecipientMaxLength);
    }
}

public sealed class PrintEvidenceDispositionHandler(
    ISender sender,
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IAgencyModules modules,
    IAgencyTimeZoneProvider timeZones,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService storage) : IRequestHandler<PrintEvidenceDispositionCommand, RecordReport>
{
    public async Task<RecordReport> Handle(PrintEvidenceDispositionCommand command, CancellationToken cancellationToken)
    {
        var agencyId = EvidenceItemRules.RequireAgency(tenant);
        EvidencePrintRules.RequireAny(currentUser, modules, agencyId, "a disposition record", Permissions.EvidenceRead);
        var (shown, items, acts, answers) = await ReadAsync(agencyId, command.RequestId, cancellationToken);
        var stored = await db.EvidenceDispositionRequests.AsNoTracking().Include(r => r.TermsVersions).Include(r => r.Items)
            .SingleAsync(r => r.AgencyId == agencyId && r.Id == shown.Id, cancellationToken);
        var request = (await EvidencePrintRules.WithoutOrderChangesAsync(db, stored.JurisdictionId, [shown], [stored], cancellationToken))[0];
        await EvidencePrintRules.EnsurePrintScopeAsync(db, agencyId, request.Items.Select(i => i.ItemId).ToList(), new HashSet<Guid>(), cancellationToken);
        // The record of a disposal goes to whoever received the items: not made with an item from a report a court sealed (3.3 B9).
        await SealedMarking.RefuseOutwardAsync(db, items.Values.Select(i => i.OwnerId).Distinct().ToList(), cancellationToken);

        var printer = new ReportPrinter(db, tenant, currentUser, timeZones, directory, users, storage);
        await printer.LoadAsync(cancellationToken);
        var reports = await EvidencePrintRules.ReportNumbersAsync(db, items.Values.Select(i => (i.OwnerType, i.OwnerId)).Distinct().ToList(), cancellationToken);
        var hasSealedItem = (await EvidenceRecipients.WithSealedItemAsync(db, agencyId, [stored.Id], cancellationToken)).Count > 0;
        var (release, toJuvenile, recipients, pseudonyms, namesByPseudonym) =
            await RecipientsAsync(agencyId, request, stored, hasSealedItem, acts, printer, cancellationToken);
        var content = new EvidenceDispositionContent(request, items, acts, answers, release, toJuvenile, recipients, reports, hasSealedItem,
            // Roadmap 1.9 D24: a copy taken from a vehicle record withholds the vehicle's identifiers from a reader of no vehicles.
            currentUser.HasPermission(Permissions.VehicleRead) ? new HashSet<Guid>() : items.Values.Where(i => i.IntakeCopy.TakenFromVehicle).Select(i => i.Id).ToHashSet(),
            await EvidencePrintRules.VictimVehiclesAsync(db, items.Values.ToList(), pseudonyms, cancellationToken));

        var document = new EvidenceDispositionDocument(content, printer, await EvidencePrintRules.WordsAsync(db, agencyId, cancellationToken), pseudonyms, namesByPseudonym);
        var sections = document.Sections();
        // Only where a victim is named by one here: the pseudonyms looked for are also those of other reports that what was typed could come from.
        if (document.NamesByPseudonym && await printer.PseudonymNoteAsync(pseudonyms, cancellationToken) is { } note)
            sections = sections.Select(s => s.Code == EvidenceDispositionDocument.RequestSection ? s with { Blocks = [.. s.Blocks, note] } : s).ToList();

        var log = new RecordOutputLog(db, tenant, timeZones);
        var reservation = await log.ReserveAsync(cancellationToken);
        log.AddPrint(reservation, RecordOutputs.EvidenceDisposition, RecordOutputs.Pdf, AuditSubjects.EvidenceDisposition, request.Id, request.RecordNumber, [], command.Recipient);
        await db.SaveChangesAsync(cancellationToken);

        return new RecordReport(
            await printer.HeaderAsync(reservation, command.Recipient, toJuvenile || recipients.Values.Any(r => r.IsJuvenile), cancellationToken),
            "Evidence disposition record", $"Evidence disposition {request.RecordNumber}", Watermark: null, sections, NotIncluded(content))
        {
            AlsoNames =
            [
                .. request.Items.Select(i => AuditSubject.ById(AuditSubjects.EvidenceItem, i.ItemId)),
                .. items.Values.Where(i => reports.ContainsKey(i.OwnerId)).Select(i => AuditSubject.ById(AuditSubjects.FromOwnerType(i.OwnerType), i.OwnerId)).Distinct(),
            ],
        };
    }

    /// <summary>
    /// The request as the caller is shown it, with the acts that carried it out, as they were at one moment. An act recorded between the reads, or
    /// confirmed by its witness, would be on the paper as done and not done, so they are read again when the request or the chain of an item on it
    /// changed meanwhile, or when what it says was carried out is not what stands on the chains.
    /// </summary>
    private async Task<(EvidenceDispositionDto Request, IReadOnlyDictionary<Guid, EvidenceItem> Items, IReadOnlyList<EvidenceCustodyEvent> Acts,
        IReadOnlyList<EvidenceCustodyEvent> Answers)> ReadAsync(Guid agencyId, Guid requestId, CancellationToken cancellationToken)
    {
        const int attempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            var version = await VersionAsync();
            var request = await sender.Send(new GetEvidenceDispositionQuery(requestId) { IsForPrint = true }, cancellationToken)
                ?? throw new InvalidOperationException(EvidenceDispositionAccess.NotFoundMessage);
            // Of one the page tells by its tag alone (roadmap 1.20) a paper that leaves the agency says only what it says of any item not shown.
            request = request with { Items = request.Items.Where(i => !i.TagOnly).ToList() };
            // An item the caller only signs for, as its case officer, they do not see as an item: its chain and what it is are not theirs.
            var ids = request.Items.Select(i => i.ItemId).ToList();
            var items = await EvidenceItemRules.Visible(db, agencyId).AsNoTracking().Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, cancellationToken);
            var seen = items.Keys.ToList();
            var acts = await db.EvidenceCustodyEvents.AsNoTracking()
                .Where(e => e.AgencyId == agencyId && e.DispositionRequestId == requestId && seen.Contains(e.EvidenceItemId))
                .ToListAsync(cancellationToken);
            var actIds = acts.Select(e => (Guid?)e.Id).ToList();
            var answers = await db.EvidenceCustodyEvents.AsNoTracking()
                .Where(e => e.AgencyId == agencyId && seen.Contains(e.EvidenceItemId)
                    && (actIds.Contains(e.RefersToEventId) || actIds.Contains(e.CorrectsEventId) || e.Kind == EvidenceCustodyKind.Found))
                .ToListAsync(cancellationToken);
            var standing = acts.Where(a => !answers.Any(c => c.CorrectsEventId == a.Id)).Select(a => a.Id).ToHashSet();
            var isUnchanged = version == await VersionAsync();
            var said = request.Items.Where(i => items.ContainsKey(i.ItemId) && i.Outcome is not null).Select(i => i.Outcome!.CustodyEventId).ToHashSet();
            if (isUnchanged && (attempt >= attempts || standing.SetEquals(said)))
                return (request, items, acts.OrderBy(a => a.OccurredAtUtc).ThenBy(a => a.RecordedAtUtc).ThenBy(a => items[a.EvidenceItemId].TagNumber, StringComparer.Ordinal).ToList(), answers);
            if (attempt >= attempts)
                throw new RecordVersionConflictException("disposition request");
        }

        // An act on an item that is no part of the request, such as finding one it wrote off, leaves the request's own version as it was.
        async Task<string> VersionAsync()
        {
            var version = await db.EvidenceDispositionRequests.AsNoTracking().Where(r => r.AgencyId == agencyId && r.Id == requestId)
                .Select(r => r.RowVersion).FirstOrDefaultAsync(cancellationToken) ?? [];
            var entries = await db.EvidenceItems.AsNoTracking()
                .Where(i => i.AgencyId == agencyId && db.EvidenceDispositionItems.Any(on => on.EvidenceDispositionRequestId == requestId && on.EvidenceItemId == i.Id))
                .SumAsync(i => (long)i.LastSequence, cancellationToken);
            return $"{Convert.ToHexString(version)} {entries}";
        }
    }

    /// <summary>
    /// Whom a return goes back to, in each version of its terms and as it was carried out, as the paper may name them; and the pseudonyms everything
    /// typed is read through, those of anyone the request ever named included.
    /// </summary>
    private async Task<(EvidenceChainRelease? Release, bool ToJuvenile, IReadOnlyDictionary<int, EvidenceDispositionRecipient> Recipients, PseudonymSubstitution Pseudonyms,
        bool NamesByPseudonym)> RecipientsAsync(
        Guid agencyId, EvidenceDispositionDto request, EvidenceDispositionRequest stored, bool hasSealedItem, IReadOnlyList<EvidenceCustodyEvent> acts,
        ReportPrinter printer, CancellationToken cancellationToken)
    {
        var everNamed = await EvidencePrintRules.EverNamedAsync(db, stored.JurisdictionId, [stored], cancellationToken);
        var pseudonyms = await EvidencePrintRules.PseudonymsAsync(db, currentUser,
            await ReportsOfWordsAsync(agencyId, stored.Items.Select(i => i.EvidenceItemId).Distinct().ToList(), cancellationToken), everNamed, cancellationToken);

        var released = acts.FirstOrDefault(a => a.Kind == EvidenceCustodyKind.ReleasedToOwner);
        var recipients = new Dictionary<int, EvidenceDispositionRecipient>();
        // Whom an item from a report sealed to the printing person goes back to, or would have, is said by nothing here (1.20): not by a pseudonym,
        // nor by the mark of a juvenile.
        if (hasSealedItem)
            return (released is null ? null : new EvidenceChainRelease(null, TakerWithheld: true, WordsWithheld: true), false, recipients, pseudonyms, false);
        var namesByPseudonym = false;
        var survivors = await EvidenceRecipients.SurvivorsAsync(db, stored.JurisdictionId,
            stored.TermsVersions.Select(t => t.RecipientNameId).Append(stored.RecipientNameId).OfType<Guid>().Distinct().ToList(), cancellationToken);
        foreach (var terms in request.EarlierTerms.Append(request.Terms))
        {
            // Neither shown whom these terms name nor told that they may not be: someone with no part in such requests, whom the page tells nothing.
            if (terms.RecipientName is null && !terms.RecipientNotShown)
                continue;
            var named = stored.TermsVersions.Single(t => t.Version == terms.Version);
            // A juvenile on the day it went back to them, or, where it never did, on the day these terms were asked for: not by how old they are now.
            var on = released is not null && terms.Version == request.Terms.Version ? released.OccurredAtUtc : terms.RecordedAtUtc;
            var (said, isJuvenile) = await EvidencePrintRecipients.SayAsync(db, currentUser, stored.JurisdictionId,
                named.RecipientNameId is { } id ? survivors[id] : null, named.RecipientName, isHidden: terms.RecipientNotShown, areWordsHidden: false, hasSealedItem: false,
                everNamed, on, pseudonyms, printer, cancellationToken);
            if (said.Recipient is not { } name)
                continue;
            recipients[terms.Version] = new EvidenceDispositionRecipient(name, isJuvenile);
            namesByPseudonym |= said.NamedByPseudonym;
        }
        if (released is null)
            return (null, false, recipients, pseudonyms, namesByPseudonym);

        var (recipient, isHidden, areWordsHidden) = await EvidenceRecipients.OfChainAsync(db, currentUser, agencyId, [released], cancellationToken);
        var (release, toJuvenile) = await EvidencePrintRecipients.SayAsync(db, currentUser, stored.JurisdictionId, recipient, released.RecipientName, isHidden, areWordsHidden, hasSealedItem: false,
            everNamed, released.OccurredAtUtc, pseudonyms, printer, cancellationToken);
        return (release, toJuvenile, recipients, pseudonyms, namesByPseudonym || release.NamedByPseudonym);
    }

    /// <summary>
    /// The reports that what was typed here may be about, whose victims with a pseudonym it could name: those that every item ever on the request,
    /// in the caller's sight or not, was taken in on, as one reason is typed for them all, and every other that lists the same property.
    /// </summary>
    private async Task<IReadOnlyList<(string Type, Guid Id)>> ReportsOfWordsAsync(Guid agencyId, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken)
    {
        var takenIn = await db.EvidenceItems.AsNoTracking().Where(i => i.AgencyId == agencyId && itemIds.Contains(i.Id))
            .Select(i => new { i.OwnerType, i.OwnerId, i.PropertyItemId }).ToListAsync(cancellationToken);
        var property = takenIn.Select(i => i.PropertyItemId).Distinct().ToList();
        var listedOn = await EvidenceHoldFacts.Listed(db).Where(p => property.Contains(p.PropertyItemId))
            .Select(p => new { p.OwnerType, p.OwnerId }).Distinct().ToListAsync(cancellationToken);
        return takenIn.Select(i => (i.OwnerType, i.OwnerId)).Concat(listedOn.Select(p => (p.OwnerType, p.OwnerId))).Distinct().ToList();
    }

    /// <summary>What the caller may not see and what this paper never says, named whether or not there is any of it, so that it is not taken for the whole.</summary>
    private static List<string> NotIncluded(EvidenceDispositionContent content)
    {
        var left = new List<string>
        {
            "Items of the request that are not in the printing person's sight",
            "The description of an item as it was typed on its report",
            "Any order or other basis of the request that this paper does not name, and any change of the request that was only about one",
            "Holds on the items, and any other disposition request they were on",
        };
        if (content.Request.WordsWithheld)
            left.Add("Part of what was written on the request, and what it gives under the law of the state (no permission)");
        if (content.WithheldVehicles.Count > 0)
            left.Add("The make, model and numbers of a vehicle (no permission)");
        if (content.VictimVehicles.Any(id => !content.WithheldVehicles.Contains(id)))
            left.Add(EvidencePrintRules.VictimVehicleNotIncluded);
        return left;
    }
}
