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
    private readonly ProtectionOrderAgency _agency;
    private readonly DateOnly _today;

    private ProtectionOrderPresenter(
        IReadOnlyDictionary<Guid, (string Value, string Label)> picklist,
        IReadOnlyDictionary<Guid, NameSummary> names,
        ProtectionOrderAgency agency,
        DateOnly today)
    {
        _picklist = picklist;
        _names = names;
        _agency = agency;
        _today = today;
    }

    public DateOnly Today => _today;

    public static async Task<ProtectionOrderPresenter> LoadAsync(
        IApplicationDbContext db,
        ProtectionOrderAgency agency,
        IReadOnlyCollection<ProtectionOrder> orders,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var picklistIds = orders.Select(o => o.TypeId)
            .Concat(orders.SelectMany(o => o.Conditions.Select(c => c.ConditionId)))
            .Concat(orders.SelectMany(o => o.Parties.Where(p => p.RelationshipId is not null).Select(p => p.RelationshipId!.Value)))
            .Distinct()
            .ToList();
        var picklist = picklistIds.Count == 0
            ? new Dictionary<Guid, (string, string)>()
            : await db.PicklistItems.AsNoTracking()
                .Where(p => picklistIds.Contains(p.Id))
                .Select(p => new { p.Id, p.Value, p.Label })
                .ToDictionaryAsync(p => p.Id, p => (p.Value, p.Label), cancellationToken);

        var nameIds = orders.SelectMany(o => o.Parties.Select(p => p.NameId)).Distinct().ToList();
        var names = nameIds.Count == 0
            ? new Dictionary<Guid, NameSummary>()
            : await db.NameReadModels.AsNoTracking()
                .WhereVisibleTo(db.Access)
                .Where(n => nameIds.Contains(n.Id))
                .Select(n => new NameSummary(n.Id, n.RecordNumber, n.NameType, n.LastOrBusinessName, n.FirstName, n.MiddleName, n.DateOfBirth))
                .ToDictionaryAsync(n => n.Id, cancellationToken);

        return new ProtectionOrderPresenter(picklist, names, agency, agency.Today(nowUtc));
    }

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
            order.EffectiveOn, _today, soon, RuleFor(order));
    }

    public ProtectionOrderDto ToDto(ProtectionOrder order)
    {
        var (status, soon) = StatusOf(order);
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
            order.GetRestrainedAddress(),
            order.OtherTerms,
            status,
            soon,
            ProtectionOrderStatusRules.IsInForce(status),
            SentenceFor(order),
            order.Parties
                .OrderBy(p => p.Role == ProtectionOrderPartyRole.Restrained ? 0 : 1)
                .Select(ToPartyDto)
                .ToList(),
            order.Conditions.Select(c => new ProtectionOrderConditionDto(
                c.ConditionId,
                Label(c.ConditionId),
                ValueOf(c.ConditionId),
                NcicProtectionOrderConditions.NcicCodeFor(ValueOf(c.ConditionId) ?? string.Empty),
                c.AppliesTo,
                c.Details)).ToList(),
            order.Places.Select(ToPlaceDto).ToList(),
            ProtectionOrderRules.Advisories(order, RuleFor(order)),
            order.HasConfidentialDetails(),
            order.RestrainedPersonIsJuvenile,
            order.IsLocked,
            order.LockedByUserId,
            order.CreatedAt,
            order.ContentVersion);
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
            order.GetProtectedParties().Select(p => Summary(p.NameId)).ToList());
    }

    public ProtectionOrderOnNameDto ToOnName(ProtectionOrder order, ProtectionOrderPartyRole role)
    {
        var (status, soon) = StatusOf(order);
        return new ProtectionOrderOnNameDto(
            order.Id,
            order.RecordNumber,
            role,
            Label(order.TypeId),
            status,
            soon,
            ProtectionOrderStatusRules.IsInForce(status),
            SentenceFor(order),
            order.ExpiryKind,
            order.ExpiresOn,
            order.ExpiresAtTime,
            order.Parties.Where(p => p.Role != role).Select(p => Summary(p.NameId)).ToList(),
            order.Conditions.Select(c => Label(c.ConditionId) ?? NcicProtectionOrderConditions.NcicCodeFor(ValueOf(c.ConditionId) ?? string.Empty)).ToList(),
            order.Places.Select(ToPlaceDto).ToList());
    }

    private ProtectionOrderPartyDto ToPartyDto(ProtectionOrderParty party)
    {
        _names.TryGetValue(party.NameId, out var name);
        return new ProtectionOrderPartyDto(
            party.Id,
            party.Role,
            party.NameId,
            name?.RecordNumber,
            name?.DisplayName,
            name?.DateOfBirth,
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
