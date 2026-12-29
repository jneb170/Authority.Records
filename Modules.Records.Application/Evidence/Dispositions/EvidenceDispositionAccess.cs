using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.Dispositions;

/// <summary>
/// A disposition request as its caller may know it (roadmap 1.11, D24): read by whoever sees one of its items, and by the case officer of
/// one still on it, who signs for it whether or not they see it otherwise. Everything else on it is out of their sight, and they are told
/// only that something is.
/// </summary>
/// <remarks>
/// <b>What is out of sight</b> is an item, whom a return goes back to, or that an order of the register is its basis. None is told apart from
/// the others: as few people as possible should learn that such an order exists.
/// <para>
/// <b>An item from a report sealed to the caller</b> (roadmap 1.20; the owner's ruling of 23 December 2026) is on it for nobody but a custodian
/// of records, its case officer included. The property room is told of one still on a request that it reads for another item, by its tag alone
/// (<see cref="TagOnly"/>), so that it knows what the request waits for. A request of such items alone is no request to it.
/// </para>
/// </remarks>
internal sealed class EvidenceDispositionAccess
{
    /// <summary>The answer for a request that does not exist, is another agency's, or the caller may not see: a 404.</summary>
    internal const string NotFoundMessage = "Evidence disposition record not found.";

    internal const string UnseenCode = "evidence.disposition.unseen";

    internal const string AwaitsWitnessCode = "evidence.disposition.awaits-witness";

    internal const string UnseenMessage = "Part of this request is out of your sight, so someone who may see all of it does this.";

    public required EvidenceDispositionRequest Request { get; init; }

    /// <summary>The items of the request, ended ones too, that the caller sees, tracked, by id.</summary>
    public required IReadOnlyDictionary<Guid, EvidenceItem> Seen { get; init; }

    /// <summary>The items still on it whose case officer the caller is, by id, whether or not they see them otherwise.</summary>
    public required IReadOnlyDictionary<Guid, EvidenceItem> OwnCases { get; init; }

    /// <summary>
    /// The items still on it that the caller is told of by their tag alone (<see cref="EvidenceItemRules.TagOnly"/>), by id: to show no more of.
    /// None once another item of a request that gives its items to somebody went to them: that item's chain says who, and so whom these go to.
    /// </summary>
    public required IReadOnlyDictionary<Guid, EvidenceItem> TagOnly { get; init; }

    /// <summary>
    /// The items on it, ended ones too, from a report whose seal is closed to the caller, whether or not they are told of them. One reason is
    /// typed for all the items, and all go back to one person: none of it is told where one of them is such.
    /// </summary>
    public required IReadOnlySet<Guid> Sealed { get; init; }

    /// <summary>The items still on it whose destruction is recorded and waits for its witness, whether or not the caller sees them.</summary>
    public required IReadOnlySet<Guid> AwaitingWitness { get; init; }

    /// <summary>The orders of the register its terms name, in any version, that the caller may not open: all of them without the register.</summary>
    public required IReadOnlySet<Guid> OrdersUnseen { get; init; }

    /// <summary>Its terms name an order the caller may not open.</summary>
    public bool OrderUnseen => Request.Terms.CourtOrderId is { } order && OrdersUnseen.Contains(order);

    /// <summary>
    /// It goes back, or did in an earlier version of its terms, to someone the caller may not see in the name index, or a victim the screens show
    /// them by a pseudonym; or an item on it is <see cref="Sealed"/>. What was typed on it is then withheld from them.
    /// </summary>
    public required bool WordsUnseen { get; init; }

    /// <summary>An item still on it, its recipient or its basis is out of the caller's sight.</summary>
    public bool PartUnseen => OrderUnseen || WordsUnseen || ItemUnseen;

    private bool ItemUnseen => Request.OpenItemIds.Any(id => !Seen.ContainsKey(id));

    /// <summary>
    /// What a reader is told of <see cref="PartUnseen"/>. Someone who sees every item of the agency can tell what else it must be, so an order
    /// out of sight is said only to whom it stops: those who could otherwise change the request or decide it.
    /// </summary>
    public bool TellsPartUnseen(bool couldAct) => ItemUnseen || ((OrderUnseen || WordsUnseen) && couldAct);

    /// <summary>An approval, or a change of what is asked for, is made by someone who sees all of the request (D24).</summary>
    public void RequireSeesAll()
    {
        if (PartUnseen)
            throw new DomainException(UnseenCode, UnseenMessage);
    }

    /// <summary>
    /// An item whose destruction waits for its witness neither leaves the request nor has its terms changed: the chain already says that it was
    /// destroyed on them. The witness confirms it, or a correction sets it aside, first.
    /// </summary>
    /// <remarks>That one they do not see waits is told no further than that it stops them (D24).</remarks>
    /// <param name="itemIds">The items the act is on, or null for all of them.</param>
    public void RequireNoneAwaitWitness(IEnumerable<Guid>? itemIds = null)
    {
        if (itemIds is null && AwaitingWitness.Count > 0 && !AwaitingWitness.Any(id => Seen.ContainsKey(id) || OwnCases.ContainsKey(id)))
            throw new DomainException(UnseenCode, UnseenMessage);
        if (itemIds is null ? AwaitingWitness.Count > 0 : itemIds.Any(AwaitingWitness.Contains))
            throw new DomainException(AwaitsWitnessCode,
                "A destruction on this request waits for its witness. It must be confirmed, or set aside by a correction, first.");
    }

    /// <summary>
    /// The whole request is not cancelled by someone to whom an item still on it is <see cref="Sealed"/>: it would end what was asked for that
    /// one, which waits for a custodian of records. An item they see can be taken off it, and asked for again.
    /// </summary>
    public void RequireNoneSealed()
    {
        if (Request.OpenItemIds.Any(Sealed.Contains))
            throw TagOnly.Count > 0
                ? new DomainException(EvidenceItemRules.LegalHoldCode, "An item on this request is under a legal hold, so a custodian of records cancels it. Take the other items off it instead.")
                : new DomainException(UnseenCode, UnseenMessage);
    }

    /// <summary>
    /// The terms as a reader is shown them, and what a read judges its items by: so nothing it says tells of an order they may not know of. To
    /// them, the order's hold blocks.
    /// </summary>
    /// <param name="ordersUnseen">What <see cref="OrdersUnseenAsync"/> answers for it.</param>
    public static EvidenceDispositionTerms TermsAsShown(EvidenceDispositionRequest request, IReadOnlySet<Guid> ordersUnseen) =>
        request.Terms.CourtOrderId is { } order && ordersUnseen.Contains(order)
            ? request.Terms with { CourtOrderId = null, OrderDirectsDisposition = false }
            : request.Terms;

    /// <summary>
    /// Of the orders the requests' terms name, in any version, those the caller may not open: every one of them without the register, and an order
    /// to seal that was carried out for all but a custodian of records (3.3, D21). And an order they may open that covers one of the request's
    /// items by a line its own page keeps from them alone (<see cref="EvidenceDispositionOrders.KeptFromAsync"/>; roadmap 1.20 PR 4d-2): named
    /// as the basis of that item's disposal, it would say what its page does not.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> OrdersUnseenAsync(
        IApplicationDbContext db, ICurrentUserContext user, IEnumerable<EvidenceDispositionRequest> requests, CancellationToken cancellationToken)
    {
        var asked = requests.ToList();
        var named = asked.SelectMany(r => r.TermsVersions).Select(t => t.CourtOrderId).OfType<Guid>().ToHashSet();
        if (named.Count == 0)
            return named;
        var opened = await db.CourtOrders.AsNoTracking().WhereVisibleTo(db.Access).Where(o => named.Contains(o.Id)).ToListAsync(cancellationToken);
        named.ExceptWith(opened.Select(o => o.Id));
        if (opened.Count == 0)
            return named;
        // Every item that has a place on the request, ended ones too, whoever sees it: read here, since a list loads only the caller's own.
        var naming = asked.Where(r => r.TermsVersions.Any(t => t.CourtOrderId is { } id && !named.Contains(id))).ToList();
        var requestIds = naming.Select(r => r.Id).ToList();
        var places = (await db.EvidenceDispositionItems.AsNoTracking().Where(i => requestIds.Contains(i.EvidenceDispositionRequestId))
                .Select(i => new { i.EvidenceDispositionRequestId, i.EvidenceItemId }).Distinct().ToListAsync(cancellationToken))
            .ToLookup(i => i.EvidenceDispositionRequestId, i => i.EvidenceItemId);
        var itemsOf = naming
            .SelectMany(r => r.TermsVersions.Select(t => t.CourtOrderId).OfType<Guid>().Where(id => !named.Contains(id)).Distinct(), (r, order) => (Order: order, Request: r.Id))
            .GroupBy(x => x.Order)
            .ToDictionary(g => g.Key, g => (IReadOnlyCollection<Guid>)g.SelectMany(x => places[x.Request]).ToHashSet());
        named.UnionWith((await EvidenceDispositionOrders.KeptFromAsync(db, user, opened, itemsOf, cancellationToken)).Keys);
        return named;
    }

    /// <summary>The request, tracked with what is on it, or "Evidence disposition record not found."</summary>
    public static async Task<EvidenceDispositionAccess> FindAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid agencyId, Guid userId, Guid requestId, CancellationToken cancellationToken) =>
        await FindOrDefaultAsync(db, user, agencyId, userId, requestId, cancellationToken) ?? throw new InvalidOperationException(NotFoundMessage);

    /// <param name="forPaper">For a paper that is read outside the agency: an item on it from a sealed report is sealed to whoever prints it, a custodian of
    /// records too, so that what was typed for both is not on another item's paper (roadmap 1.20; 3.3 B9).</param>
    public static async Task<EvidenceDispositionAccess?> FindOrDefaultAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid agencyId, Guid userId, Guid requestId, CancellationToken cancellationToken, bool forPaper = false)
    {
        if (await LoadAsync(db, agencyId, requestId, cancellationToken) is not { } request)
            return null;
        var ids = request.Items.Select(i => i.EvidenceItemId).Distinct().ToList();
        var seen = await EvidenceItemRules.Visible(db, agencyId).Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, cancellationToken);
        var openIds = request.OpenItemIds;
        var open = await db.EvidenceItems.Where(i => i.AgencyId == agencyId && openIds.Contains(i.Id)).ToListAsync(cancellationToken);
        var sealedToThem = await EvidenceItemRules.SealedToCaller(db, agencyId).Where(i => ids.Contains(i.Id)).Select(i => i.Id).ToHashSetAsync(cancellationToken);
        if (forPaper)
            sealedToThem.UnionWith(await EvidenceItemRules.OfSealedReports(db, agencyId).Where(i => ids.Contains(i.Id)).Select(i => i.Id).ToListAsync(cancellationToken));
        var tellsWhom = request.Outcomes.Count > 0 && request.Kind is not (EvidenceDispositionKind.Destroy or EvidenceDispositionKind.ConvertToAgencyUse
            or EvidenceDispositionKind.WriteOff or EvidenceDispositionKind.Retain);
        var tagOnly = await EvidenceItemRules.TagOnlyAmongAsync(db, agencyId, tellsWhom ? [] : openIds, cancellationToken);
        // Nobody's part in a sealed report opens it (3.3, D18), nor its evidence.
        var mayBeOwn = open.Where(i => !sealedToThem.Contains(i.Id)).ToList();
        var officers = await EvidenceCaseOfficers.ForReportsAsync(db, mayBeOwn.Select(i => (i.OwnerType, i.OwnerId)), cancellationToken);
        var own = mayBeOwn.Where(i => officers[i.OwnerId].Contains(userId)).ToDictionary(i => i.Id);
        return seen.Count == 0 && own.Count == 0
            ? null
            : new EvidenceDispositionAccess
            {
                Request = request, Seen = seen, OwnCases = own, Sealed = sealedToThem,
                TagOnly = open.Where(i => tagOnly.Contains(i.Id)).ToDictionary(i => i.Id),
                AwaitingWitness = open.Where(i => i.AwaitsDestructionWitness).Select(i => i.Id).ToHashSet(),
                OrdersUnseen = await OrdersUnseenAsync(db, user, [request], cancellationToken),
                // By whom any version names: a court order that removes the recipient's name record empties the request's own (roadmap 1.20 PR 4d-2).
                WordsUnseen = sealedToThem.Count > 0 || ((request.RecipientNameId is not null || request.TermsVersions.Any(t => t.RecipientNameId is not null))
                    && (await EvidenceRecipients.RequestsWithUnseenAsync(db, user, request.JurisdictionId, [request.Id], cancellationToken)).Count > 0),
            };
    }

    /// <summary>The request, tracked with everything on it, past the caller's sight: to decide with, not to show.</summary>
    public static async Task<EvidenceDispositionRequest?> LoadAsync(IApplicationDbContext db, Guid agencyId, Guid requestId, CancellationToken cancellationToken)
    {
        if (agencyId == Guid.Empty)
            return null;
        var request = await db.EvidenceDispositionRequests.Include(r => r.TermsVersions)
            .FirstOrDefaultAsync(r => r.AgencyId == agencyId && r.Id == requestId, cancellationToken);
        if (request is null)
            return null;
        // Read one after another, not joined: up to 500 items, each with its sign-offs and decisions. The context puts them on the request.
        await db.EvidenceDispositionItems.Where(i => i.EvidenceDispositionRequestId == requestId).LoadAsync(cancellationToken);
        await db.EvidenceSignOffs.Where(s => s.EvidenceDispositionRequestId == requestId).LoadAsync(cancellationToken);
        await db.EvidenceDispositionDecisions.Where(d => d.EvidenceDispositionRequestId == requestId).LoadAsync(cancellationToken);
        await db.EvidenceDispositionOutcomes.Where(o => o.EvidenceDispositionRequestId == requestId).LoadAsync(cancellationToken);
        return request;
    }

    /// <summary>
    /// The items a request names, on this request and seen by the caller, or a refusal of each that is not, in the words of an item that does
    /// not exist (D24), or, of one they are told of by its tag alone, as under a legal hold.
    /// </summary>
    public List<EvidenceItem> Named(IReadOnlyCollection<Guid> itemIds, List<EvidenceBatchRefusal> refusals)
    {
        var open = Request.OpenItemIds.ToHashSet();
        var items = new List<EvidenceItem>();
        foreach (var id in itemIds.Distinct())
        {
            if (open.Contains(id) && (Seen.GetValueOrDefault(id) ?? OwnCases.GetValueOrDefault(id)) is { } item)
                items.Add(item);
            else if (TagOnly.TryGetValue(id, out var held))
                refusals.Add(EvidenceItemRules.OnLegalHold(held));
            else
                refusals.Add(new EvidenceBatchRefusal(id.ToString(), EvidenceItemRules.NotFoundCode, EvidenceItemRules.NotFoundMessage));
        }
        return items;
    }
}

/// <summary>What the terms of a disposition request are checked with, beside each item's own rules.</summary>
internal static class EvidenceDispositionTermsCheck
{
    /// <summary>
    /// <paramref name="terms"/> as they may be saved, or a refusal: complete for the kind, naming values of the agency's lists and an order of
    /// the register the caller may open. A kept item with no day given is looked at again in a year (the owner, 6 December 2026). What only a
    /// state's law asks for is taken only from an agency such a law applies to.
    /// </summary>
    /// <param name="current">The terms they replace: a value switched off since may stay.</param>
    /// <param name="items">What the request is of (<see cref="EvidenceRecipients.RequireAsync"/>).</param>
    /// <returns>
    /// The terms, whom a return goes back to by the record a merge left; their name as it is now, for the terms to keep; and the items that the
    /// caller may not be told the order named covers, which are to be refused as ones it does not
    /// (<see cref="EvidenceDispositionChecks.Verdict(Guid, EvidenceDispositionKind, EvidenceDispositionTerms, IReadOnlySet{Guid})"/>).
    /// </returns>
    public static async Task<(EvidenceDispositionTerms Terms, string? RecipientName, IReadOnlySet<Guid> NotSaidToCover)> CheckedAsync(IApplicationDbContext db, ICurrentUserContext user,
        AgencySettings settings, Guid agencyId, Guid jurisdictionId, EvidenceDispositionKind kind,
        EvidenceDispositionTerms terms, EvidenceDispositionTerms? current, IEnumerable<EvidenceItem> items, DateOnly today, CancellationToken cancellationToken)
    {
        if (kind == EvidenceDispositionKind.Retain && terms.ReviewOn is null)
            terms = terms with { ReviewOn = today.AddYears(1) };
        if (terms.State is { IsEmpty: false } && settings.EvidenceDispositionLaws.Count == 0)
            throw new ValidationException([new ValidationFailure($"Terms.{nameof(terms.State)}", "The law of the agency's state asks for none of this.")]);
        if (terms.ProblemFor(kind, today) is { } problem)
            throw new ValidationException([new ValidationFailure($"Terms.{problem.Term}", problem.Message)]);

        if (terms.PartyCode?.Trim() is { Length: > 0 } party && party != current?.PartyCode)
        {
            // What a party already has, it may keep, though the agency no longer sends it anything.
            var anyValue = kind == EvidenceDispositionKind.KeptByParty;
            if (!await db.PicklistItems.AsNoTracking().AnyAsync(p => p.AgencyId == agencyId && p.PicklistType == PicklistTypes.EvidenceExternalParty
                    && p.Value == party && (p.IsActive || anyValue), cancellationToken))
                throw new DomainException("evidence.party", "Choose the outside party from the agency's list.");
        }
        if (terms.DestructionMethodCode?.Trim() is { Length: > 0 } method && method != current?.DestructionMethodCode)
            await EvidenceItemRules.PicklistCodeAsync(db, agencyId, PicklistTypes.EvidenceDestructionMethod, method,
                "evidence.disposition.method", "Choose the method of destruction from the agency's list.", cancellationToken);
        IReadOnlySet<Guid> notSaidToCover = new HashSet<Guid>();
        if (terms.CourtOrderId is { } orderId)
        {
            // One answer for an order that is not there, is closed, or the caller may not know of (3.3, D21).
            if (await db.CourtOrders.AsNoTracking().WhereVisibleTo(db.Access)
                    .FirstOrDefaultAsync(o => !o.IsDeleted && o.Id == orderId && CourtOrders.OpenStatuses.Contains(o.Status), cancellationToken) is not { } order)
                throw new DomainException(EvidenceDispositionCodes.Order, "The court order named is not an open one of the register.");
            // One they may open that covers an item by a line its page keeps from them covers it no more than any other order does: an answer of its
            // own would say that the line is there (roadmap 1.20 PR 4d-2).
            notSaidToCover = (await EvidenceDispositionOrders.KeptFromAsync(db, user, [order],
                new Dictionary<Guid, IReadOnlyCollection<Guid>> { [orderId] = items.Select(i => i.Id).ToHashSet() }, cancellationToken)).GetValueOrDefault(orderId, notSaidToCover);
        }
        if (terms.RecipientNameId is not { } nameId)
            return (terms, null, notSaidToCover);
        var recipient = await EvidenceRecipients.RequireAsync(db, user, jurisdictionId, nameId, items, cancellationToken);
        return (terms with { RecipientNameId = recipient.NameId }, recipient.Name, notSaidToCover);
    }
}
