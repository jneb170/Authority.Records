using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ProtectionOrders;

namespace Modules.Records.Application.ProtectionOrders;

/// <summary>
/// Turns orders into what a reader sees (roadmap 1.18): labels from the agency's picklists, names from the shared index
/// (withheld without <see cref="Permissions.NameRead"/>), the status worked out for today, the advisories. Nothing
/// confidential (D11) ever passes through here.
/// </summary>
internal sealed class ProtectionOrderPresenter
{
    private readonly IReadOnlyDictionary<Guid, (string Value, string Label)> _picklist;
    private readonly IReadOnlyDictionary<Guid, NameSummary> _names;
    private readonly IReadOnlyDictionary<Guid, Guid> _activeNameOf;
    private readonly LinkedRecords _links;
    private readonly ProtectionOrderAgency _agency;
    private readonly DateOnly _today;
    private readonly Guid _viewerId;
    private readonly bool _seesJuveniles;
    private readonly IReadOnlySet<Guid> _juvenileOrders;
    private readonly ProtectionOrderPseudonyms? _pseudonyms;
    private readonly IReadOnlyDictionary<Guid, ProtectionOrder> _linkedFrom;

    private ProtectionOrderPresenter(
        IReadOnlyDictionary<Guid, (string Value, string Label)> picklist,
        IReadOnlyDictionary<Guid, NameSummary> names,
        IReadOnlyDictionary<Guid, Guid> activeNameOf,
        LinkedRecords links,
        ProtectionOrderAgency agency,
        DateOnly today,
        Guid viewerId,
        bool seesJuveniles,
        IReadOnlySet<Guid> juvenileOrders,
        ProtectionOrderPseudonyms? pseudonyms,
        IReadOnlyDictionary<Guid, ProtectionOrder> linkedFrom)
    {
        _pseudonyms = pseudonyms;
        _linkedFrom = linkedFrom;
        _picklist = picklist;
        _names = names;
        _activeNameOf = activeNameOf;
        _links = links;
        _agency = agency;
        _today = today;
        _viewerId = viewerId;
        _seesJuveniles = seesJuveniles;
        _juvenileOrders = juvenileOrders;
    }

    /// <summary>
    /// The juvenile mask (roadmap 1.3, "Protection orders are never hidden because a party is a juvenile"): a restrained
    /// person who was a juvenile on the issue date keeps their date of birth and address from a reader who does not hold
    /// <see cref="Permissions.RestrictedJuvenile"/>. The order itself, its terms and their name stay visible. Decided as
    /// <see cref="ProtectionOrderRules.MasksJuvenileAsync"/> decides it: by the stored flag or by the date of birth now.
    /// </summary>
    public bool MasksJuvenile(ProtectionOrder order) => !_seesJuveniles && _juvenileOrders.Contains(order.Id);

    public DateOnly Today => _today;

    /// <param name="reader">
    /// Who reads them, for what a victim's pseudonym hides from them (<see cref="ProtectionOrderPseudonyms"/>); null for rows of a list
    /// (<see cref="ToListItem"/>), which say nothing of where an order came from and nothing that was typed on it.
    /// </param>
    public static async Task<ProtectionOrderPresenter> LoadAsync(
        IApplicationDbContext db,
        ProtectionOrderAgency agency,
        IReadOnlyCollection<ProtectionOrder> orders,
        DateTime nowUtc,
        ICurrentUserContext? reader,
        CancellationToken cancellationToken)
    {
        var picklistIds = orders.Select(o => o.TypeId)
            .Concat(orders.SelectMany(o => o.Conditions.Select(c => c.ConditionId)))
            .Concat(orders.SelectMany(o => o.Parties.Where(p => p.RelationshipId is not null).Select(p => p.RelationshipId!.Value)))
            .Concat(orders.SelectMany(o => o.ServiceEntries.Where(e => e.MethodId is not null).Select(e => e.MethodId!.Value)))
            .Distinct()
            .ToList();
        var picklist = picklistIds.Count == 0
            ? new Dictionary<Guid, (string, string)>()
            : await db.PicklistItems.AsNoTracking()
                .Where(p => picklistIds.Contains(p.Id))
                .Select(p => new { p.Id, p.Value, p.Label })
                .ToDictionaryAsync(p => p.Id, p => (p.Value, p.Label), cancellationToken);

        var nameIds = orders.SelectMany(o => o.Parties.Select(p => p.NameId)).Distinct().ToList();
        // The order names its parties to every reader of orders who reads names, as it always has (Family Code 86.001), a
        // party whose name record is hidden from the reader (only a juvenile subject, roadmap 1.3 D15) as any other, so the
        // order does not tell which of its parties' records are hidden; the name record itself stays not found.
        var names = nameIds.Count == 0
            ? new Dictionary<Guid, NameSummary>()
            : await db.NameReadModels.AsNoTracking()
                .ReadAsNamedOnOrder(db.Access)
                .Where(n => nameIds.Contains(n.Id))
                .Select(n => new NameSummary(n.Id, n.RecordNumber, n.NameType, n.LastOrBusinessName, n.FirstName, n.MiddleName, n.DateOfBirth))
                .ToDictionaryAsync(n => n.Id, cancellationToken);

        // The name each party's name was merged into, if any, so two parties who are now one person are noticed. Read to
        // decide (#284): the ids decide an advisory and are never shown.
        var activeNameOf = nameIds.ToDictionary(id => id, id => id);
        var pending = nameIds;
        for (var depth = 0; depth < 10 && pending.Count > 0; depth++)
        {
            var merged = await db.Names.AsNoTracking()
                .ReadToDecide(db.Access)
                .Where(n => pending.Contains(n.Id) && n.MergedIntoNameId != null)
                .Select(n => new { n.Id, Into = n.MergedIntoNameId!.Value })
                .ToDictionaryAsync(n => n.Id, n => n.Into, cancellationToken);
            if (merged.Count == 0)
                break;
            foreach (var nameId in nameIds)
                if (merged.TryGetValue(activeNameOf[nameId], out var into))
                    activeNameOf[nameId] = into;
            pending = merged.Values.Distinct().ToList();
        }

        var links = await LinkedRecords.LoadAsync(db, orders, cancellationToken);
        var access = db.Access;

        // The juvenile mask (roadmap 1.3, PR 4c), from the stored flag or the restrained person's date of birth now. Read
        // to decide (D36): the dates decide the mask and are never shown.
        var restrainedNames = orders.Select(o => o.GetRestrainedParty().NameId).Distinct().ToList();
        var births = restrainedNames.Count == 0
            ? new Dictionary<Guid, DateTime?>()
            : await db.Names.AsNoTracking()
                .ReadToDecide(access)
                .Where(n => restrainedNames.Contains(n.Id))
                .ToDictionaryAsync(n => n.Id, n => n.DateOfBirth, cancellationToken);
        var juvenileOrders = orders
            .Where(o => o.RestrainedPersonIsJuvenile
                        || ProtectionOrderRules.IsJuvenile(agency, o, births.GetValueOrDefault(o.GetRestrainedParty().NameId)))
            .Select(o => o.Id)
            .ToHashSet();

        // What another order says of its link to one of these is shown as that order shows it.
        var linkedFromIds = reader is null ? [] : links.Incoming.Where(l => l.Note is not null).Select(l => l.FromOrderId).Distinct().ToList();
        var linkedFrom = linkedFromIds.Count == 0
            ? new Dictionary<Guid, ProtectionOrder>()
            : await db.ProtectionOrders.AsNoTracking().WhereVisibleTo(access).Where(o => linkedFromIds.Contains(o.Id)).ToDictionaryAsync(o => o.Id, cancellationToken);
        var pseudonyms = reader is null ? null : await ProtectionOrderPseudonyms.LoadAsync(db, reader, [.. orders, .. linkedFrom.Values], cancellationToken);

        return new ProtectionOrderPresenter(picklist, names, activeNameOf, links, agency, agency.Today(nowUtc), access.UserId,
            (access.Qualifies & RecordRestrictions.Juvenile) != 0, juvenileOrders, pseudonyms, linkedFrom);
    }

    private ProtectionOrderPseudonyms Pseudonyms =>
        _pseudonyms ?? throw new InvalidOperationException("Only a list row can be shown of an order that was loaded without who reads it.");

    public string? ValueOf(Guid picklistId) => _picklist.TryGetValue(picklistId, out var item) ? item.Value : null;

    public ProtectionOrderTypeRule? RuleFor(ProtectionOrder order) => _agency.RuleFor(ValueOf(order.TypeId));

    public (ProtectionOrderStatus Status, bool ExpiringSoon) StatusOf(ProtectionOrder order)
    {
        var facts = order.StatusFacts(RuleFor(order)?.ExpiryMayMoveByLaw is not null);
        return (ProtectionOrderStatusRules.Evaluate(facts, _today),
            ProtectionOrderStatusRules.IsExpiringSoon(facts, _today, _agency.ExpiringSoonDays));
    }

    public string SentenceFor(ProtectionOrder order)
    {
        var (status, soon) = StatusOf(order);
        return ProtectionOrderRules.StatusSentence(status, order.ExpiryKind, order.ExpiresOn, order.ExpiresAtTime,
            order.EffectiveOn, _today, soon, RuleFor(order), order.ServiceState(), order.StandingTermination(),
            _agency.State.ProtectionOrderStateSystem);
    }

    public ProtectionOrderDto ToDto(ProtectionOrder order)
    {
        var (status, soon) = StatusOf(order);
        var masked = MasksJuvenile(order);
        var shown = Pseudonyms.For(order);
        return new ProtectionOrderDto(
            order.Id,
            order.RecordNumber,
            order.TypeId,
            Label(order.TypeId),
            order.IssuingCourtName,
            order.IssuingCourtOri,
            order.IssuingState,
            order.JudgeName,
            order.CourtCaseNumber,
            order.IssuedOn,
            order.EffectiveOn,
            order.ExpiryKind,
            order.ExpiresOn,
            order.ExpiresAtTime,
            order.ReceivedOn,
            order.ReceivedFrom,
            order.BradyIndicator,
            order.RestrainedAddressIsProtected() || masked ? null : order.GetRestrainedAddress(),
            // Masked, the address is withheld as a juvenile's: saying it is also a protected person's would tell the reader
            // where the juvenile lives (with whom), which their confidential details then name.
            order.RestrainedAddressIsProtected() && !masked,
            masked,
            order.OtherTerms,
            status,
            soon,
            ProtectionOrderStatusRules.IsInForce(status),
            SentenceFor(order),
            order.Parties
                .OrderBy(p => p.Role == ProtectionOrderPartyRole.Restrained ? 0 : 1)
                .Select(p => ToPartyDto(p, masked && p.Role == ProtectionOrderPartyRole.Restrained))
                .ToList(),
            order.Conditions.Select(c => new ProtectionOrderConditionDto(
                c.ConditionId,
                Label(c.ConditionId),
                ValueOf(c.ConditionId),
                NcicProtectionOrderConditions.NcicCodeFor(ValueOf(c.ConditionId) ?? string.Empty),
                c.AppliesTo,
                c.Details)).ToList(),
            order.Places.Select(ToPlaceDto).ToList(),
            [.. ProtectionOrderRules.Advisories(order, RuleFor(order)), .. MergeAdvisories(order)],
            order.HasConfidentialDetails(),
            order.IsLocked,
            order.LockedByUserId,
            order.CreatedAt,
            order.ContentVersion,
            order.ServiceState(),
            HistoryOf(order, shown),
            order.IncidentId is { } incidentId && _links.Incidents.TryGetValue(incidentId, out var incidentNumber)
                && !shown.Hides(InvolvementOwnerTypes.Incident, incidentId)
                ? new ProtectionOrderLinkedRecordDto(incidentId, incidentNumber) : null,
            order.ArrestId is { } arrestId && _links.Arrests.TryGetValue(arrestId, out var arrestNumber)
                && !shown.Hides(InvolvementOwnerTypes.Arrest, arrestId)
                ? new ProtectionOrderLinkedRecordDto(arrestId, arrestNumber) : null);
    }

    /// <summary>
    /// A place of service that names a protected person's address is withheld (D11), but never from the user who recorded
    /// it: they wrote it, so showing it tells them nothing, and withholding it would tell them which address they typed
    /// matched a protected one (one probe per address, or many in one place text).
    /// </summary>
    private bool PlaceWithheld(ProtectionOrder order, ProtectionOrderServiceEntry entry) =>
        entry.RecordedByUserId != _viewerId
        && (order.MentionsProtectedAddress(entry.Place) || MentionsMaskedAddress(order, entry.Place));

    /// <summary>
    /// A place of service that names the restrained person's address while the juvenile mask applies (roadmap 1.3, PR 4c):
    /// service on a respondent is mostly at their home, so it would show the address the order's view withholds.
    /// </summary>
    public bool MentionsMaskedAddress(ProtectionOrder order, string? place) =>
        MasksJuvenile(order) && order.GetRestrainedAddress() is { Street: not null } home && PostalAddress.Mentions(place, home);

    private ProtectionOrderHistoryDto HistoryOf(ProtectionOrder order, ProtectionOrderPseudonyms.Shown shown) => new(
        order.ServiceEntries.OrderBy(e => e.ServedOn).ThenBy(e => e.RecordedAtUtc).Select(e => new ProtectionOrderServiceEntryDto(
            e.Id, e.ModificationId, e.Outcome, e.ServedOn, e.ServedAtTime, e.MethodId, e.MethodId is { } m ? Label(m) : null,
            e.ServedByUserId, e.ServedByText,
            PlaceWithheld(order, e) ? null : shown.Place(e.Place), PlaceWithheld(order, e),
            shown.Whereabouts(e.Notes), e.RecordedByUserId, e.RecordedAtUtc, WithdrawalOf(e, shown))).ToList(),
        order.Modifications.OrderBy(m => m.ModifiedOn).ThenBy(m => m.RecordedAtUtc).Select(m => new ProtectionOrderModificationDto(
            m.Id, m.ModifiedOn, m.ReceivedOn, m.ReceivedFrom, m.CourtText, shown.Whereabouts(m.Summary), m.RecordedByUserId, m.RecordedAtUtc,
            WithdrawalOf(m, shown))).ToList(),
        order.ExpiryChanges.OrderBy(c => c.RecordedAtUtc).Select(c => new ProtectionOrderExpiryChangeDto(
            c.Id, c.PreviousKind, c.PreviousExpiresOn, c.PreviousExpiresAtTime, c.NewKind, c.NewExpiresOn, c.NewExpiresAtTime,
            c.Reason, c.ReceivedOn, c.ReceivedFrom, shown.Text(c.Note), c.RecordedByUserId, c.RecordedAtUtc)).ToList(),
        order.CustodyNotices.OrderBy(n => n.OccurredOn).ThenBy(n => n.RecordedAtUtc).Select(n => CustodyOf(n, shown)).ToList(),
        order.Terminations.OrderBy(t => t.RecordedAtUtc).Select(t => new ProtectionOrderTerminationDto(
            t.Id, t.Kind, t.EffectiveOn, t.ReceivedOn, t.ReceivedFrom, t.CourtText, t.SupersedingOrderId,
            t.SupersedingOrderId is { } superseding ? _links.OrderNumber(superseding) : null,
            shown.Text(t.Note), t.RecordedByUserId, t.RecordedAtUtc, WithdrawalOf(t, shown))).ToList(),
        [
            .. order.RelatedOrders.Select(r => new ProtectionOrderRelatedOrderDto(
                r.Id, r.OtherOrderId, _links.OrderNumber(r.OtherOrderId), r.Kind, Incoming: false, shown.Text(r.Note))),
            .. _links.IncomingTo(order.Id).Select(r => new ProtectionOrderRelatedOrderDto(
                r.LinkId, r.FromOrderId, r.FromRecordNumber, r.Kind, Incoming: true,
                r.Note is null || !_linkedFrom.TryGetValue(r.FromOrderId, out var from) ? null : Pseudonyms.For(from, isTold: false).Text(r.Note))),
        ]);

    private static ProtectionOrderCustodyNoticeDto CustodyOf(ProtectionOrderCustodyNotice n, ProtectionOrderPseudonyms.Shown shown) => new(
        n.Id, n.Kind, n.OccurredOn, n.ReceivedOn, n.ReceivedFrom, shown.Whereabouts(n.Note), n.RecordedByUserId, n.RecordedAtUtc, WithdrawalOf(n, shown));

    private static ProtectionOrderWithdrawalDto? WithdrawalOf(ProtectionOrderHistoryEntry entry, ProtectionOrderPseudonyms.Shown shown) =>
        entry.WithdrawnAtUtc is { } at ? new(entry.WithdrawnByUserId!.Value, at, shown.Text(entry.WithdrawReason) ?? string.Empty) : null;

    /// <summary>
    /// D28: a merge leaves an order alone when both names were on it, so two of its parties can now be one person. Its
    /// own agency is told, so the records unit corrects the order.
    /// </summary>
    private IEnumerable<ProtectionOrderAdvisoryDto> MergeAdvisories(ProtectionOrder order)
    {
        var people = order.Parties.Select(p => _activeNameOf.GetValueOrDefault(p.NameId, p.NameId)).ToList();
        if (people.Distinct().Count() < people.Count)
            yield return new("parties-are-one-person",
                "Two parties on this order are now one person in the name index, after a name merge. Check the order with " +
                "the court's copy and correct its parties, or ask for the merge to be undone.");
    }

    public ProtectionOrderListItemDto ToListItem(ProtectionOrder order)
    {
        var (status, soon) = StatusOf(order);
        return new ProtectionOrderListItemDto(
            order.Id,
            order.RecordNumber,
            order.TypeId,
            Label(order.TypeId),
            order.IssuingCourtName,
            order.CourtCaseNumber,
            order.IssuedOn,
            order.ReceivedOn,
            order.ReceivedFrom,
            order.ExpiryKind,
            order.ExpiresOn,
            status,
            soon,
            ProtectionOrderStatusRules.IsInForce(status),
            Summary(order.GetRestrainedParty().NameId),
            order.GetProtectedParties().Select(p => Summary(p.NameId)).ToList(),
            order.ServiceState());
    }

    /// <summary>The sentence of the restricted item on a name (roadmap 1.3, decision 6c).</summary>
    public const string RestrictedSentence =
        "Restricted order on file: an order in force may name this person under a record you cannot see. Contact records staff; confirm before acting.";

    /// <summary>
    /// The orders in force on a name hidden from the reader by D15 that matches the person (roadmap 1.3, decision 6c): that at
    /// least one exists, nothing more, and never how many. <paramref name="orderId"/> is one of them, for the audit trail only.
    /// </summary>
    public static ProtectionOrderOnNameDto Restricted(Guid orderId) => new(
        null, null, Restricted: true, null, null, null, ExpiringSoon: false, InForce: true, RestrictedSentence,
        null, null, null, [], [], [], [], null, null)
    {
        AuditOrderId = orderId,
    };

    public ProtectionOrderOnNameDto ToOnName(ProtectionOrder order, ProtectionOrderPartyRole role, IReadOnlySet<Guid> personNameIds)
    {
        var (status, soon) = StatusOf(order);
        return new ProtectionOrderOnNameDto(
            order.Id,
            order.RecordNumber,
            Restricted: false,
            role,
            Label(order.TypeId),
            status,
            soon,
            ProtectionOrderStatusRules.IsInForce(status),
            SentenceFor(order),
            order.ExpiryKind,
            order.ExpiresOn,
            order.ExpiresAtTime,
            order.Parties.Where(p => p.Role != role && !personNameIds.Contains(p.NameId)).Select(p => Summary(p.NameId)).ToList(),
            order.Conditions.Select(c => Label(c.ConditionId) ?? NcicProtectionOrderConditions.NcicCodeFor(ValueOf(c.ConditionId) ?? string.Empty)).ToList(),
            order.Places.Select(ToPlaceDto).ToList(),
            MergeAdvisories(order).ToList(),
            order.ServiceState(),
            order.LatestCustodyNotice() is { } custody ? CustodyOf(custody, Pseudonyms.For(order, isTold: false)) : null);
    }

    private ProtectionOrderPartyDto ToPartyDto(ProtectionOrderParty party, bool withholdBirth)
    {
        _names.TryGetValue(party.NameId, out var name);
        return new ProtectionOrderPartyDto(
            party.Id,
            party.Role,
            party.NameId,
            name?.RecordNumber,
            name?.DisplayName,
            withholdBirth ? null : name?.DateOfBirth,
            party.NameAsOnOrder,
            party.RelationshipId,
            party.RelationshipId is { } relationshipId ? Label(relationshipId) : null,
            party.CourtExcludedDetails,
            party.ApplicantAddressProtected,
            party.PseudonymOnFile,
            party.AddressConfidentialityParticipant);
    }

    private ProtectionOrderNameSummaryDto Summary(Guid nameId) =>
        _names.TryGetValue(nameId, out var name)
            ? new ProtectionOrderNameSummaryDto(nameId, name.RecordNumber, name.DisplayName)
            : new ProtectionOrderNameSummaryDto(nameId, null, null);

    private static ProtectionOrderPlaceDto ToPlaceDto(ProtectionOrderPlace place) => new(
        place.Id,
        place.Kind,
        place.MinimumDistance,
        place.DistanceUnit,
        place.DescriptionOmittedByCourt,
        !string.IsNullOrWhiteSpace(place.Description));

    private string? Label(Guid picklistId) => _picklist.TryGetValue(picklistId, out var item) ? item.Label : null;

    private sealed record NameSummary(
        Guid Id, long RecordNumber, string NameType, string Last, string? First, string? Middle, DateTime? DateOfBirth)
    {
        public string DisplayName =>
            NameType == NameTypes.Business || string.IsNullOrWhiteSpace(First) ? Last
            : string.IsNullOrWhiteSpace(Middle) ? $"{Last}, {First}" : $"{Last}, {First} {Middle}";
    }
}

/// <summary>
/// The records an order's links point at, as the caller may see them (roadmap 1.18, PR 3): an incident or arrest number
/// only with that type's read permission, another order's number only when it is visible, and the links other visible
/// orders hold to these ones.
/// </summary>
internal sealed record LinkedRecords(
    IReadOnlyDictionary<Guid, long> Incidents,
    IReadOnlyDictionary<Guid, long> Arrests,
    IReadOnlyDictionary<Guid, long> Orders,
    IReadOnlyList<IncomingOrderLink> Incoming)
{
    public long? OrderNumber(Guid orderId) => Orders.TryGetValue(orderId, out var number) ? number : null;

    public IEnumerable<IncomingOrderLink> IncomingTo(Guid orderId) => Incoming.Where(l => l.ToOrderId == orderId);

    public static async Task<LinkedRecords> LoadAsync(
        IApplicationDbContext db, IReadOnlyCollection<ProtectionOrder> orders, CancellationToken cancellationToken)
    {
        var (incidents, arrests) = await LoadRecordLinksAsync(db, orders, cancellationToken);

        var orderIds = orders.Select(o => o.Id).ToList();
        // A collection projection rather than SelectMany, which SQLite cannot translate (no APPLY).
        var incoming = orderIds.Count == 0
            ? []
            : (await db.ProtectionOrders.AsNoTracking().WhereVisibleTo(db.Access)
                .Where(o => !orderIds.Contains(o.Id) && o.RelatedOrders.Any(r => orderIds.Contains(r.OtherOrderId)))
                .Select(o => new
                {
                    o.Id,
                    o.RecordNumber,
                    Links = o.RelatedOrders.Where(r => orderIds.Contains(r.OtherOrderId))
                        .Select(r => new { r.Id, r.OtherOrderId, r.Kind, r.Note }).ToList(),
                })
                .ToListAsync(cancellationToken))
            .SelectMany(o => o.Links.Select(r => new IncomingOrderLink(r.Id, o.Id, o.RecordNumber, r.OtherOrderId, r.Kind, r.Note)))
            .ToList();

        var otherIds = orders.SelectMany(o => o.RelatedOrders.Select(r => r.OtherOrderId))
            .Concat(orders.SelectMany(o => o.Terminations.Where(t => t.SupersedingOrderId is not null).Select(t => t.SupersedingOrderId!.Value)))
            .Distinct()
            .ToList();
        var numbers = otherIds.Count == 0
            ? new Dictionary<Guid, long>()
            : await db.ProtectionOrders.AsNoTracking().WhereVisibleTo(db.Access)
                .Where(o => otherIds.Contains(o.Id))
                .Select(o => new { o.Id, o.RecordNumber })
                .ToDictionaryAsync(o => o.Id, o => o.RecordNumber, cancellationToken);

        return new LinkedRecords(incidents, arrests, numbers, incoming);
    }

    /// <summary>
    /// The incidents and arrests the orders link to that the caller is shown, by id with their record numbers: none of a
    /// type they may not read, none restricted from them, and no deleted one (a deleted incident keeps its read model
    /// row; a deleted arrest has none). A link absent here reads as null on the order, so the link write
    /// (<c>LinkProtectionOrderRecordsHandler</c>) keeps it rather than let a view that did not show it clear it.
    /// </summary>
    public static async Task<(IReadOnlyDictionary<Guid, long> Incidents, IReadOnlyDictionary<Guid, long> Arrests)> LoadRecordLinksAsync(
        IApplicationDbContext db, IReadOnlyCollection<ProtectionOrder> orders, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var incidentIds = orders.Where(o => o.IncidentId is not null).Select(o => o.IncidentId!.Value).Distinct().ToList();
        var incidents = incidentIds.Count == 0
            ? new Dictionary<Guid, long>()
            : await db.IncidentReadModels.AsNoTracking().WhereVisibleTo(access)
                .Where(i => !i.IsDeleted && incidentIds.Contains(i.Id)) // the read model has no soft-delete filter
                .Select(i => new { i.Id, i.RecordNumber })
                .ToDictionaryAsync(i => i.Id, i => i.RecordNumber, cancellationToken);

        var arrestIds = orders.Where(o => o.ArrestId is not null).Select(o => o.ArrestId!.Value).Distinct().ToList();
        var arrests = arrestIds.Count == 0
            ? new Dictionary<Guid, long>()
            : await db.ArrestReadModels.AsNoTracking().WhereVisibleTo(access)
                .Where(a => arrestIds.Contains(a.Id))
                .Select(a => new { a.Id, a.RecordNumber })
                .ToDictionaryAsync(a => a.Id, a => a.RecordNumber, cancellationToken);

        return (incidents, arrests);
    }
}

/// <summary>A link another order holds to this one (D18).</summary>
internal sealed record IncomingOrderLink(
    Guid LinkId, Guid FromOrderId, long FromRecordNumber, Guid ToOrderId, ProtectionOrderRelationKind Kind, string? Note);
