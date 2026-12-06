using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Names.Merging;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ProtectionOrders;

namespace Modules.Records.Application.ProtectionOrders;

/// <summary>Checks and look-ups shared by the protection order requests (roadmap 1.18).</summary>
internal static class ProtectionOrderRules
{
    public const string NotFoundMessage = "Protection order not found.";

    /// <summary>The refusal of another order a request names (superseding, related) that the caller cannot see.</summary>
    public const string OtherOrderNotFoundMessage = "The other protection order was not found.";

    /// <summary>The refusal of a correction, by someone who may not see the confidential details, that would delete some (D11).</summary>
    public const string RemovalNeedsConfidentialMessage =
        "This correction removes a protected person or place with confidential details on the order, which would delete "
        + "them. Ask someone who may see the confidential details, such as the records unit, to make it.";

    /// <summary>The refusal of a correction that would show a protected person's address to every reader (D11).</summary>
    public const string WithheldAddressShownMessage =
        "This correction removes a protected person whose address is on the order (the restrained person's address, or "
        + "a place of service), so every reader would then see it. Keep them on the order until their address is "
        + "recorded for the person who replaces them, or merge their duplicate name records instead.";

    /// <summary>
    /// The refusal of a correction by a reader the juvenile mask applies to that would lift it (roadmap 1.3, PR 4c): another
    /// restrained person, or an issue date by which the restrained person is an adult, would show them the details withheld.
    /// </summary>
    public const string JuvenileMaskLiftedMessage =
        "Saved, this order would no longer treat the restrained person as a juvenile (by this correction, or by a change to "
        + "their date of birth since), and so would show you details withheld from you. Ask someone who may see juvenile "
        + "records to save it.";

    /// <summary>
    /// The refusal, for a reader the juvenile mask applies to, of a correction that would show a protected person's address
    /// (roadmap 1.3, PR 4c): <see cref="WithheldAddressShownMessage"/> would tell them the juvenile lives at a protected
    /// person's address, which the mask withholds from them.
    /// </summary>
    public const string WithheldDetailsMessage =
        "This correction changes details withheld from you on this order. Ask someone who may see juvenile records to make it.";
    private const string ForbiddenMessage = "You don't have permission to do this.";

    /// <summary>
    /// The order, tracked, when the caller can read orders and it is their agency's; otherwise "not found", so another
    /// agency's order and a hidden module look the same as no order at all.
    /// </summary>
    public static async Task<ProtectionOrder> FindAsync(
        IApplicationDbContext db, Guid id, CancellationToken cancellationToken, bool includeDeleted = false)
    {
        var query = db.ProtectionOrders.AsQueryable();
        if (includeDeleted)
            query = query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]);
        return await query.WhereVisibleTo(db.Access).FirstOrDefaultAsync(o => o.Id == id, cancellationToken)
            ?? throw new InvalidOperationException(NotFoundMessage);
    }

    /// <summary>Refuses, as the pipeline would (403), a caller who lacks a permission the request's attribute cannot also name.</summary>
    public static void EnsurePermission(ICurrentUserContext user, string permission)
    {
        if (!user.HasPermission(permission))
            throw new UnauthorizedAccessException(ForbiddenMessage);
    }

    /// <summary>
    /// Checks the details against the agency's picklists and state, and resolves every party to an active name (a merged
    /// name resolves to its survivor, as every name link does). Returns the details with the resolved name ids and the
    /// type's picklist value. A value already on <paramref name="existing"/> is accepted even if since deactivated or
    /// marked for another state (D8), so an agency can still correct an old order.
    /// </summary>
    public static async Task<(ProtectionOrderDetails Details, string TypeValue)> ResolveAsync(
        IApplicationDbContext db,
        ITenantProvider tenant,
        ProtectionOrderAgency agency,
        ProtectionOrderDetails details,
        ProtectionOrder? existing,
        CancellationToken cancellationToken)
    {
        if (!db.Access.CanReadNames)
            throw new UnauthorizedAccessException(ForbiddenMessage);

        var agencyId = tenant.GetAgencyId();
        var jurisdictionId = tenant.GetJurisdictionId();
        var ids = new HashSet<Guid> { details.TypeId };
        ids.UnionWith(details.Conditions.Select(c => c.ConditionId));
        ids.UnionWith(details.Parties.Where(p => p.RelationshipId is not null).Select(p => p.RelationshipId!.Value));
        var items = await db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && ids.Contains(p.Id))
            .Select(p => new { p.Id, p.PicklistType, p.Value, p.IsActive })
            .ToListAsync(cancellationToken);

        var keptConditions = existing?.Conditions.Select(c => c.ConditionId).ToHashSet() ?? [];
        var keptRelationships = existing?.Parties.Where(p => p.RelationshipId is not null).Select(p => p.RelationshipId!.Value).ToHashSet() ?? [];

        string Check(Guid id, string type, string what, bool kept)
        {
            var item = items.FirstOrDefault(i => i.Id == id && i.PicklistType == type)
                ?? throw ProtectionOrder.Invalid($"{what} is not one of the agency's choices.");
            if (kept)
                return item.Value;
            if (!item.IsActive)
                throw ProtectionOrder.Invalid($"{what} is no longer offered by the agency.");
            if (!StateMarkedValues.IsAvailableFor(item.Value, agency.State.Code))
                throw ProtectionOrder.Invalid($"{what} belongs to another state's law and cannot be used by an agency in {agency.State.Name}.");
            return item.Value;
        }

        var typeValue = Check(details.TypeId, PicklistTypes.ProtectionOrderType, "The order's type", existing?.TypeId == details.TypeId);
        var conditionValues = details.Conditions.ToDictionary(
            c => c.ConditionId,
            c => Check(c.ConditionId, PicklistTypes.ProtectionOrderCondition, "A condition", keptConditions.Contains(c.ConditionId)));
        foreach (var party in details.Parties.Where(p => p.RelationshipId is not null))
            Check(party.RelationshipId!.Value, PicklistTypes.ProtectionOrderRelationship, "A relationship", keptRelationships.Contains(party.RelationshipId!.Value));

        // D9: "other terms" (PCO 08) needs its text, in the condition's details or the order's other terms.
        if (details.Conditions.Any(c => conditionValues[c.ConditionId] == NcicProtectionOrderConditions.Other
                                        && string.IsNullOrWhiteSpace(c.Details))
            && string.IsNullOrWhiteSpace(details.OtherTerms))
            throw ProtectionOrder.Invalid("\"Other terms\" needs the terms written in its details or in the order's other terms.");

        var parties = new List<ProtectionOrderPartyInput>(details.Parties.Count);
        foreach (var party in details.Parties)
        {
            // A party the order already holds, saved again unchanged, is kept even when its name record is hidden from the
            // writer (roadmap 1.3, D15): an administrator who may not see a juvenile's record can still correct the order.
            var kept = party.PartyId is { } keptId && existing?.Parties.Any(p => p.Id == keptId && p.NameId == party.NameId) == true;
            var name = await ActiveNames.FindAsync(db, party.NameId, jurisdictionId, cancellationToken, keptOnRecord: kept)
                ?? throw new InvalidOperationException("Name record not found.");
            var nameId = name.Id;

            // A party a merge left on the retired name (both names were on the order, D28) is the same person: it keeps
            // its link, so an edit is not refused as a change of person, until the records unit corrects the order.
            if (party.PartyId is { } partyId
                && existing?.Parties.FirstOrDefault(p => p.Id == partyId) is { } stored
                && stored.NameId != nameId
                && (await ActiveNames.FindAsync(db, stored.NameId, jurisdictionId, cancellationToken, keptOnRecord: true))?.Id == nameId)
                nameId = stored.NameId;

            parties.Add(party with { NameId = nameId });
        }

        return (details with { Parties = parties }, typeValue);
    }

    /// <summary>
    /// Whether the restrained person was younger than the agency's adult criminal age on the issue date (D24), from the
    /// date of birth on their name. Unknown birth dates are not juvenile; record restrictions (1.3) decide the rest.
    /// </summary>
    public static async Task<bool> RestrainedPersonIsJuvenileAsync(
        IApplicationDbContext db, ProtectionOrderAgency agency, ProtectionOrder order, CancellationToken cancellationToken)
    {
        // A protective check (#284, D36): it reads the true date of birth whatever the caller may see, and shows it nowhere.
        var nameId = order.GetRestrainedParty().NameId;
        var dateOfBirth = await db.Names.AsNoTracking()
            .ReadToDecide(db.Access)
            .Where(n => n.Id == nameId)
            .Select(n => n.DateOfBirth)
            .FirstOrDefaultAsync(cancellationToken);
        return IsJuvenile(agency, order, dateOfBirth);
    }

    /// <summary>
    /// True when the juvenile mask applies to the reader (roadmap 1.3, PR 4c): they do not hold
    /// <see cref="Permissions.RestrictedJuvenile"/>, and the restrained person was a juvenile on the issue date by the stored
    /// flag or by the date of birth on their name now. Decided when read as well as when saved, so a date of birth recorded
    /// or corrected on the name since, or a changed adult age, masks the order before its next save; either one is enough.
    /// </summary>
    public static async Task<bool> MasksJuvenileAsync(
        IApplicationDbContext db, ProtectionOrderAgency agency, ProtectionOrder order, CancellationToken cancellationToken) =>
        (db.Access.Qualifies & RecordRestrictions.Juvenile) == 0
        && (order.RestrainedPersonIsJuvenile || await RestrainedPersonIsJuvenileAsync(db, agency, order, cancellationToken));

    internal static bool IsJuvenile(ProtectionOrderAgency agency, ProtectionOrder order, DateTime? dateOfBirth) =>
        PersonAge.On(dateOfBirth, order.IssuedOn.ToDateTime(TimeOnly.MinValue)) is { } years && years < agency.AdultCriminalAge;

    /// <summary>
    /// Works the juvenile flag out from a date of birth the caller already holds: a merge's survivor, whose merged fields
    /// are not saved yet (D24). Read with the order's own agency's settings.
    /// </summary>
    public static async Task RefreshJuvenileAsync(
        IApplicationDbContext db, ProtectionOrder order, DateTime? restrainedDateOfBirth, CancellationToken cancellationToken)
    {
        var agency = await ProtectionOrderAgency.ReadAsync(db, order.AgencyId, cancellationToken);
        order.SetRestrainedPersonIsJuvenile(IsJuvenile(agency, order, restrainedDateOfBirth));
    }

    /// <summary>
    /// Works the juvenile flag (D24) out again after a merge, an unmerge or a relink moved <paramref name="partyId"/> to
    /// another name, when that party is the restrained person. Read with the order's own agency's settings.
    /// </summary>
    public static async Task RefreshJuvenileAfterNameMoveAsync(
        IApplicationDbContext db, ProtectionOrder order, Guid partyId, CancellationToken cancellationToken)
    {
        if (order.GetRestrainedParty().Id != partyId)
            return;
        var agency = await ProtectionOrderAgency.ReadAsync(db, order.AgencyId, cancellationToken);
        order.SetRestrainedPersonIsJuvenile(await RestrainedPersonIsJuvenileAsync(db, agency, order, cancellationToken));
    }

    /// <summary>Refuses a picklist item that is not one of the agency's active choices of <paramref name="type"/>.</summary>
    public static async Task EnsurePicklistItemAsync(
        IApplicationDbContext db, Guid agencyId, Guid id, string type, string what, CancellationToken cancellationToken)
    {
        var active = await db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && p.Id == id && p.PicklistType == type)
            .Select(p => (bool?)p.IsActive)
            .FirstOrDefaultAsync(cancellationToken);
        if (active is null)
            throw ProtectionOrder.Invalid($"{what} is not one of the agency's choices.");
        if (active == false)
            throw ProtectionOrder.Invalid($"{what} is no longer offered by the agency.");
    }

    /// <summary>
    /// Refuses another order that is not one the caller may see: another agency's, a deleted one, or none (D17, D18).
    /// Answered as not found, so it tells nothing of other agencies' orders; in words of its own, so it is not taken for
    /// the order the request is about (the API answers it as a 422, not the route's 404).
    /// </summary>
    public static async Task EnsureOtherOrderAsync(IApplicationDbContext db, Guid orderId, CancellationToken cancellationToken)
    {
        if (!await db.ProtectionOrders.WhereVisibleTo(db.Access).AnyAsync(o => o.Id == orderId, cancellationToken))
            throw new InvalidOperationException(OtherOrderNotFoundMessage);
    }

    /// <summary>The advisories the type's state rule gives for the order's dates (D7). Never a refusal.</summary>
    public static IReadOnlyList<ProtectionOrderAdvisoryDto> Advisories(ProtectionOrder order, ProtectionOrderTypeRule? rule)
    {
        if (rule is null)
            return [];

        var advisories = new List<ProtectionOrderAdvisoryDto>();
        if (order.ExpiryKind == ProtectionOrderExpiryKind.Date && order.ExpiresOn is { } expiresOn)
        {
            var days = expiresOn.DayNumber - order.IssuedOn.DayNumber;
            if (rule.MinDaysAtIssue is { } min && days < min)
                advisories.Add(new("expiry-before-statutory-range",
                    $"The expiry is {days} days after issue; {rule.DurationAuthority} gives at least {min}. Check the order."));
            if (rule.MaxDaysAtIssue is { } max && days > max)
                advisories.Add(new("expiry-after-statutory-range",
                    $"The expiry is {days} days after issue; {rule.DurationAuthority} gives at most {max}. Check the order."));
        }

        if (order.ExpiryKind == ProtectionOrderExpiryKind.NotStated && rule.NoPeriodStated is { } noPeriod)
            advisories.Add(new("no-period-stated", noPeriod));
        if (rule.ExpiryMayMoveByLaw is { } moves)
            advisories.Add(new("expiry-may-move-by-law", moves));
        return advisories;
    }

    /// <summary>The status sentence (D3): the facts, as this agency's records hold them.</summary>
    public static string StatusSentence(
        ProtectionOrderStatus status, ProtectionOrderExpiryKind expiryKind, DateOnly? expiresOn, TimeOnly? expiresAtTime,
        DateOnly effectiveOn, DateOnly today, bool expiringSoon, ProtectionOrderTypeRule? rule,
        ProtectionOrderServiceState serviceState = ProtectionOrderServiceState.Served, ProtectionOrderTermination? termination = null,
        string? stateSystem = null)
    {
        // The state's system (TCIC in Texas, StateProfile.ProtectionOrderStateSystem) and NCIC; NCIC alone elsewhere.
        var confirmIn = stateSystem is null ? "NCIC" : $"{stateSystem} or NCIC";
        static string Date(DateOnly d) => d.ToString("yyyy-MM-dd");
        var at = expiresAtTime is { } time ? $" at {time:HH:mm} as written on the order" : "";
        var sentence = status switch
        {
            ProtectionOrderStatus.Terminated when termination is not null =>
                $"No longer in effect: {TerminationWord(termination.Kind)} from {Date(termination.EffectiveOn)}.",
            ProtectionOrderStatus.Terminated => "No longer in effect: terminated.",
            ProtectionOrderStatus.PastStatedExpiry =>
                $"Past its stated expiry of {Date(expiresOn!.Value)}. {rule?.ExpiryMayMoveByLaw ?? $"The law may extend it. Confirm in {confirmIn}."}",
            ProtectionOrderStatus.Expired => expiresOn!.Value.AddDays(1) == today
                ? $"Expired yesterday ({Date(expiresOn.Value)})."
                : $"Expired on {Date(expiresOn!.Value)}.",
            ProtectionOrderStatus.NotYetInEffect => $"Not yet in effect: takes effect on {Date(effectiveOn)}.",
            ProtectionOrderStatus.ExpiresToday => $"In effect; expires today{at}.",
            ProtectionOrderStatus.ExpiryNotRecorded => "May be in effect: no expiry date is recorded. Confirm with the court.",
            _ => expiryKind == ProtectionOrderExpiryKind.NonExpiring
                ? "In effect; does not expire."
                : $"In effect; expires on {Date(expiresOn!.Value)}{at}{(expiringSoon ? " (expiring soon)" : "")}.",
        };
        // D17: a termination dated after today changes the status on that date; D16: where the law makes an unserved order
        // unenforceable, an order in force that is not served says so, with the citation.
        if (termination is not null && termination.EffectiveOn > today)
            sentence += $" A termination ({TerminationWord(termination.Kind)}) takes effect on {Date(termination.EffectiveOn)}.";
        if (rule?.ServiceRequiredBeforeEnforcement is { } unserved && serviceState != ProtectionOrderServiceState.Served
            && ProtectionOrderStatusRules.IsInForce(status))
            sentence += " " + unserved;
        return $"{sentence} Per this agency's records: confirm in {confirmIn} before acting.";
    }

    private static string TerminationWord(ProtectionOrderTerminationKind kind) => kind switch
    {
        ProtectionOrderTerminationKind.Vacated => "vacated",
        ProtectionOrderTerminationKind.Dismissed => "dismissed",
        ProtectionOrderTerminationKind.Rescinded => "rescinded",
        ProtectionOrderTerminationKind.Superseded => "superseded",
        _ => "terminated",
    };
}
