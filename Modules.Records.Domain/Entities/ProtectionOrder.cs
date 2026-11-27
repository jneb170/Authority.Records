using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.ProtectionOrders;

namespace Modules.Records.Domain.Entities;

/// <summary>A party as entered or corrected. <see cref="PartyId"/> names an existing party to keep it (and its confidential details).</summary>
public sealed record ProtectionOrderPartyInput(
    Guid? PartyId,
    ProtectionOrderPartyRole Role,
    Guid NameId,
    string? NameAsOnOrder = null,
    Guid? RelationshipId = null,
    bool CourtExcludedDetails = false,
    bool ApplicantAddressProtected = false,
    bool PseudonymOnFile = false,
    bool AddressConfidentialityParticipant = false);

/// <summary>A condition the order imposes: an item of the agency's <c>ProtectionOrderCondition</c> picklist, whom it binds, and its details.</summary>
public sealed record ProtectionOrderConditionInput(
    Guid ConditionId,
    ConditionAppliesTo AppliesTo = ConditionAppliesTo.RestrainedPerson,
    string? Details = null);

/// <summary>A protected place: its kind and minimum distance. <see cref="PlaceId"/> names an existing place to keep its confidential description.</summary>
public sealed record ProtectionOrderPlaceInput(
    Guid? PlaceId,
    ProtectionOrderPlaceKind Kind,
    decimal? MinimumDistance = null,
    DistanceUnit? DistanceUnit = null,
    bool DescriptionOmittedByCourt = false);

/// <summary>How the order states its end (D4, D5).</summary>
public sealed record ProtectionOrderExpiry(ProtectionOrderExpiryKind Kind, DateOnly? ExpiresOn = null, TimeOnly? ExpiresAtTime = null);

/// <summary>
/// An order's facts as entered or corrected, without its expiry (changed only by an expiry-change entry, D6) and
/// without the confidential details (written only by their own request, D11).
/// </summary>
public sealed record ProtectionOrderDetails
{
    public Guid TypeId { get; init; }
    public string IssuingCourtName { get; init; } = string.Empty;
    public string? IssuingCourtOri { get; init; }
    public string? IssuingState { get; init; }
    public string? JudgeName { get; init; }
    public string? CourtCaseNumber { get; init; }
    public DateOnly IssuedOn { get; init; }

    /// <summary>Null means the issue date (an order is normally effective on issuance, CCP art. 17.292(j)).</summary>
    public DateOnly? EffectiveOn { get; init; }

    public DateOnly ReceivedOn { get; init; }
    public ProtectionOrderSource ReceivedFrom { get; init; }
    public BradyIndicator BradyIndicator { get; init; }

    /// <summary>The restrained person's address as on the order; not confidential (needed to serve it).</summary>
    public PostalAddress? RestrainedAddress { get; init; }

    public string? OtherTerms { get; init; }
    public IReadOnlyList<ProtectionOrderPartyInput> Parties { get; init; } = [];
    public IReadOnlyList<ProtectionOrderConditionInput> Conditions { get; init; } = [];
    public IReadOnlyList<ProtectionOrderPlaceInput> Places { get; init; } = [];
}

/// <summary>A protected person's confidential contact details as entered (D11).</summary>
public sealed record ProtectedContactInput(
    Guid PartyId,
    PostalAddress? Address,
    string? Phone,
    string? WorkplaceName,
    PostalAddress? WorkplaceAddress,
    string? ChildCareOrSchool);

/// <summary>A protected place's confidential description as entered (D11).</summary>
public sealed record ProtectedPlaceDescriptionInput(Guid PlaceId, string? Description);

/// <summary>
/// A protective order, magistrate's order for emergency protection or bond condition protecting a victim, as the
/// agency received it (roadmap 1.18, <c>Documents/specs/1.18-protection-orders.md</c>). An agency record (D1); its
/// parties link to the shared name index. Whether it is in effect is derived (<see cref="ProtectionOrderStatusRules"/>),
/// never stored.
/// </summary>
/// <remarks>
/// The protected people's contact details and the protected places' descriptions are confidential (D11). They are
/// held in their own rows and written only by <see cref="UpdateConfidentialDetails"/>; the ordinary update keeps
/// them, so a user who may not see them can edit the rest without wiping them. Events carry ids and field names,
/// never a name, an address or free text.
/// </remarks>
public sealed partial class ProtectionOrder : LockableAggregateRoot<ProtectionOrder>, IMultiTenant, IAgencyOwned
{
    public const int CourtNameMaxLength = 100;
    public const int CourtOriLength = 9;
    public const int JudgeNameMaxLength = 100;
    public const int CourtCaseNumberMaxLength = 50;
    public const int OtherTermsMaxLength = 2000;
    public const int NameAsOnOrderMaxLength = 150;
    public const int ConditionDetailsMaxLength = 500;
    public const int PlaceDescriptionMaxLength = 300;
    public const int PhoneMaxLength = 30;
    public const int WorkplaceNameMaxLength = 100;
    public const int ChildCareOrSchoolMaxLength = 300;
    public const int DeleteReasonMaxLength = 500;
    public const int MaxProtectedParties = 10;
    public const int MaxConditions = 40;
    public const int MaxPlaces = 20;
    public const decimal MaxDistance = 99_999m;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The agency's number for the order (NCIC OCA); DB-generated, seed 50000.</summary>
    public long RecordNumber { get; private set; }

    public Guid TypeId { get; private set; }
    public string IssuingCourtName { get; private set; } = string.Empty;
    public string? IssuingCourtOri { get; private set; }
    public string? IssuingState { get; private set; }
    public string? JudgeName { get; private set; }
    public string? CourtCaseNumber { get; private set; }
    public DateOnly IssuedOn { get; private set; }
    public DateOnly EffectiveOn { get; private set; }
    public ProtectionOrderExpiryKind ExpiryKind { get; private set; }
    public DateOnly? ExpiresOn { get; private set; }
    public TimeOnly? ExpiresAtTime { get; private set; }
    public DateOnly ReceivedOn { get; private set; }
    public ProtectionOrderSource ReceivedFrom { get; private set; }
    public BradyIndicator BradyIndicator { get; private set; }

    public string? RestrainedStreet { get; private set; }
    public string? RestrainedCity { get; private set; }
    public string? RestrainedState { get; private set; }
    public string? RestrainedZip { get; private set; }
    public string? RestrainedCounty { get; private set; }
    public string? RestrainedCountyCode { get; private set; }

    public string? OtherTerms { get; private set; }

    /// <summary>
    /// The restrained person was younger than the agency's adult criminal age on the issue date (D24). Computed by
    /// the caller, which knows the date of birth and the age rule; stored for the record restrictions of roadmap 1.3.
    /// </summary>
    public bool RestrainedPersonIsJuvenile { get; private set; }

    public Guid? DeletedBy { get; private set; }
    public DateTime? DeletedAtUtc { get; private set; }
    public string? DeleteReason { get; private set; }

    private readonly List<ProtectionOrderParty> _parties = [];
    public IReadOnlyList<ProtectionOrderParty> Parties => _parties.AsReadOnly();

    private readonly List<ProtectionOrderProtectedContact> _protectedContacts = [];

    /// <summary>Confidential (D11): read only through the confidential-details request.</summary>
    public IReadOnlyList<ProtectionOrderProtectedContact> ProtectedContacts => _protectedContacts.AsReadOnly();

    private readonly List<ProtectionOrderConditionLine> _conditions = [];
    public IReadOnlyList<ProtectionOrderConditionLine> Conditions => _conditions.AsReadOnly();

    private readonly List<ProtectionOrderPlace> _places = [];
    public IReadOnlyList<ProtectionOrderPlace> Places => _places.AsReadOnly();

    // Methods, not properties, so no model (including the tests' hand-built ones) takes them for navigations or owned types.
    public ProtectionOrderParty GetRestrainedParty() => _parties.Single(p => p.Role == ProtectionOrderPartyRole.Restrained);
    public IEnumerable<ProtectionOrderParty> GetProtectedParties() => _parties.Where(p => p.Role == ProtectionOrderPartyRole.Protected);

    public PostalAddress? GetRestrainedAddress() => PostalAddress.Normalize(new PostalAddress(
        RestrainedStreet, RestrainedCity, RestrainedState, RestrainedZip, RestrainedCounty, RestrainedCountyCode));

    /// <summary>
    /// True when the restrained person's address on the order is a protected person's recorded address (a shared home,
    /// exclusive possession, PCO 03): it is then the victim's address too, and is withheld with the confidential details.
    /// </summary>
    public bool RestrainedAddressIsProtected() =>
        GetRestrainedAddress() is { Street: not null } restrained
        && _protectedContacts.Any(c => c.GetAddress() is { Street: not null } address && PostalAddress.SamePlace(address, restrained));

    /// <summary>
    /// True when <paramref name="text"/> names the street address of a protected person (D11): a service place written as
    /// "100 Elm St" at a shared home. Compared as places (case, punctuation, suffix and direction words ignored).
    /// </summary>
    public bool MentionsProtectedAddress(string? text) =>
        !string.IsNullOrWhiteSpace(text)
        && _protectedContacts.Any(c => c.GetAddress() is { Street: not null } address && PostalAddress.Mentions(text, address));

    /// <summary>
    /// What the order's own view withholds because it is a protected person's address (D11): the restrained person's
    /// address when it is one, and the service entries whose place names one. Taken before a correction and compared
    /// after it (<see cref="ShowsWithheldSince"/>).
    /// </summary>
    public WithheldAddresses SnapshotWithheldAddresses() => new(
        RestrainedAddressIsProtected() ? GetRestrainedAddress() : null,
        _serviceEntries.Where(e => MentionsProtectedAddress(e.Place)).Select(e => e.Id).ToHashSet());

    /// <summary>
    /// True when something the order's view withheld in <paramref name="before"/> would now be shown to every reader:
    /// the same restrained address no longer matching a protected person's, or a place of service no longer naming
    /// one. Removing the protected person whose address it is does that, since their contact details go with them.
    /// A restrained address replaced by another is not this: the withheld one is no longer on the order.
    /// </summary>
    public bool ShowsWithheldSince(WithheldAddresses before)
    {
        ArgumentNullException.ThrowIfNull(before);
        // The same place, or a street that still names it ("9 Hidden Way Apt 2", a city left out).
        if (before.RestrainedAddress is { } address && !RestrainedAddressIsProtected()
            && GetRestrainedAddress() is { } now
            && (PostalAddress.SamePlace(address, now) || PostalAddress.Mentions(now.Street, address)))
            return true;
        return _serviceEntries.Any(e => before.ServicePlaces.Contains(e.Id) && !MentionsProtectedAddress(e.Place));
    }

    /// <summary>
    /// The protected parties and the places that have confidential details recorded (D11). Removing one deletes them,
    /// so a correction that removes one is for someone who may see them (UpdateProtectionOrderHandler).
    /// </summary>
    public IReadOnlySet<Guid> WithConfidentialDetails() =>
        _protectedContacts.Where(c => !c.IsEmpty()).Select(c => c.PartyId)
            .Concat(_places.Where(p => p.Description is not null).Select(p => p.Id))
            .ToHashSet();

    /// <summary>True when any confidential detail is recorded, so a reader without the permission can be told it exists.</summary>
    public bool HasConfidentialDetails() =>
        _protectedContacts.Any(c => !c.IsEmpty()) || _places.Any(p => !string.IsNullOrWhiteSpace(p.Description));

    private static readonly DefaultAuthorizationPolicy<ProtectionOrder> _authorizationPolicy = new();
    protected override IAuthorizationPolicy<ProtectionOrder> AuthorizationPolicy => _authorizationPolicy;

    private static readonly TimeoutLockExpirationStrategy<ProtectionOrder> _lockExpirationStrategy = new();
    protected override ILockExpirationStrategy<ProtectionOrder> LockExpirationStrategy => _lockExpirationStrategy;

    private static readonly SystemClock _clock = new();
    protected override IClock Clock => _clock;

    private ProtectionOrder() { } // EF Core materialization: must not raise events.

    internal ProtectionOrder(
        Guid jurisdictionId,
        Guid agencyId,
        ProtectionOrderDetails details,
        ProtectionOrderExpiry expiry,
        DateOnly agencyToday,
        Guid createdByUserId)
    {
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(expiry);
        if (jurisdictionId == Guid.Empty)
            throw new ArgumentException("Jurisdiction is required.", nameof(jurisdictionId));
        if (agencyId == Guid.Empty)
            throw new ArgumentException("Agency is required.", nameof(agencyId));

        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;

        ApplyFacts(details, agencyToday);
        ApplyExpiry(expiry);
        ApplyParties(details.Parties);
        ApplyConditions(details.Conditions);
        ApplyPlaces(details.Places);

        AddDomainEvent(new ProtectionOrderCreatedDomainEvent(Id, AgencyId, createdByUserId));
    }

    /// <summary>
    /// Replaces the order's facts, parties, conditions and places (kinds and distances). Keeps the expiry, which only
    /// <c>ChangeExpiry</c> moves (D6), and every confidential detail of a party or place that remains (D11). Raises one
    /// event naming the changed fields, and nothing when none changed.
    /// </summary>
    public IReadOnlyList<string> Update(ProtectionOrderDetails details, IModificationContext context, DateOnly agencyToday)
    {
        ArgumentNullException.ThrowIfNull(details);
        EnsureNotDeleted();
        EnsureCanModify(context);

        var before = Snapshot();
        _confidentialRemoved.Clear();
        ApplyFacts(details, agencyToday);
        ApplyParties(details.Parties);
        ApplyConditions(details.Conditions);
        ApplyPlaces(details.Places);
        var changed = ChangedFields(before, Snapshot());

        if (changed.Count > 0)
        {
            // The parties, conditions and places live in other tables, so the persistence layer does not see them
            // change the order's own row (#278).
            MarkContentChanged();
            AddDomainEvent(new ProtectionOrderDetailsUpdatedDomainEvent(Id, changed, context.UserId));
        }
        if (_confidentialRemoved.Count > 0)
            AddDomainEvent(new ProtectionOrderConfidentialDetailsUpdatedDomainEvent(Id, _confidentialRemoved.ToList(), context.UserId));
        return changed;
    }

    /// <summary>
    /// Writes the protected people's contact details and the places' descriptions (D11). Every protected party and
    /// place of the order is replaced: one not named in the request is cleared. Names the changed fields only. It does
    /// not move the order's version: these details are saved apart from the order, under the same lock, by people a
    /// supervisor's edit of the order never touches (D11, D22).
    /// </summary>
    public IReadOnlyList<string> UpdateConfidentialDetails(
        IReadOnlyList<ProtectedContactInput> contacts,
        IReadOnlyList<ProtectedPlaceDescriptionInput> places,
        IModificationContext context)
    {
        ArgumentNullException.ThrowIfNull(contacts);
        ArgumentNullException.ThrowIfNull(places);
        EnsureNotDeleted();
        EnsureCanModify(context);

        var protectedIds = GetProtectedParties().Select(p => p.Id).ToHashSet();
        if (contacts.Select(c => c.PartyId).Distinct().Count() != contacts.Count)
            throw Invalid("Each protected person's details may be given once.");
        if (contacts.Any(c => !protectedIds.Contains(c.PartyId)))
            throw Invalid("Contact details can be recorded only for a protected person on this order.");
        var placeIds = _places.Select(p => p.Id).ToHashSet();
        if (places.Select(p => p.PlaceId).Distinct().Count() != places.Count)
            throw Invalid("Each place's description may be given once.");
        if (places.Any(p => !placeIds.Contains(p.PlaceId)))
            throw Invalid("A description can be recorded only for a place on this order.");

        var changed = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var partyId in protectedIds)
        {
            var input = contacts.FirstOrDefault(c => c.PartyId == partyId);
            var existing = _protectedContacts.FirstOrDefault(c => c.PartyId == partyId);
            var next = ProtectionOrderProtectedContact.From(Id, partyId, input);
            if (existing is null)
            {
                if (next.IsEmpty())
                    continue;
                _protectedContacts.Add(next);
                foreach (var field in next.FieldsSet())
                    changed.Add(field);
                continue;
            }

            foreach (var field in existing.Replace(next))
                changed.Add(field);
        }

        foreach (var place in _places)
        {
            var description = Clean(places.FirstOrDefault(p => p.PlaceId == place.Id)?.Description, PlaceDescriptionMaxLength, "A place's description");
            if (place.Description != description)
            {
                place.SetDescription(description);
                changed.Add("Places.Description");
            }
        }

        var list = changed.ToList();
        if (list.Count > 0)
            AddDomainEvent(new ProtectionOrderConfidentialDetailsUpdatedDomainEvent(Id, list, context.UserId));
        return list;
    }

    /// <summary>Records whether the restrained person was a juvenile on the issue date (D24). Raises nothing: it is derived.</summary>
    public void SetRestrainedPersonIsJuvenile(bool isJuvenile) => RestrainedPersonIsJuvenile = isJuvenile;

    /// <summary>
    /// Moves the party naming <paramref name="fromNameId"/> to <paramref name="toNameId"/> for a name merge, unmerge or
    /// relink (D28), so an order never stays on a merged-away name. When the other name is already on the order (the
    /// same person entered twice, or on both sides) the move is refused without naming the order: the records unit
    /// corrects the order first. Index upkeep: it needs no lock, but refuses while another user is editing the order.
    /// </summary>
    /// <returns>The moved party's id.</returns>
    public Guid MoveNameLink(Guid fromNameId, Guid toNameId, Guid? mergeId, string? reason, Guid userId, TimeSpan lockTimeout)
    {
        var party = _parties.FirstOrDefault(p => p.NameId == fromNameId)
            ?? throw new InvalidOperationException("The order does not name that person.");
        if (toNameId == Guid.Empty || toNameId == fromNameId)
            throw new DomainException("name.link.target", "Choose the name to move the link to.");
        EnsureNotLockedByAnother(userId, lockTimeout, "A record linked to one of these names");

        if (_parties.Any(p => p.NameId == toNameId))
            throw new DomainException(LinkedConflictCode,
                "These names are linked in a way a merge cannot resolve. Ask the records unit.");

        party.MoveTo(toNameId);
        AddDomainEvent(new ProtectionOrderPartyNameMovedDomainEvent(Id, party.Id, fromNameId, toNameId, mergeId, reason, userId));
        return party.Id;
    }

    /// <summary>Refuses a name move while another user has the order open, as <see cref="MoveNameLink"/> does.</summary>
    public void EnsureFreeForNameMove(Guid userId, TimeSpan lockTimeout) =>
        EnsureNotLockedByAnother(userId, lockTimeout, "A record linked to one of these names");

    /// <summary>True when a party of the order is linked to <paramref name="nameId"/>.</summary>
    public bool Names(Guid nameId) => _parties.Any(p => p.NameId == nameId);

    /// <summary>The refusal of a name move that would put one person on an order twice.</summary>
    public const string LinkedConflictCode = "name.merge.linked-conflict";

    /// <summary>Deletes an order entered in error, with a reason. A lock the deleter held goes with it.</summary>
    public void SoftDelete(Guid userId, string reason)
    {
        var text = Clean(reason, DeleteReasonMaxLength, "The reason")
            ?? throw Invalid("A reason is required to delete an order.");
        base.SoftDelete(userId);
        LockedByUserId = null;
        LockedAtUtc = null;
        DeletedBy = userId;
        DeletedAtUtc = DateTime.UtcNow;
        DeleteReason = text;
        AddDomainEvent(new ProtectionOrderSoftDeletedDomainEvent(Id, userId));
    }

    public override void SoftDelete(Guid userId) =>
        throw new InvalidOperationException("A protection order is deleted with a reason.");

    /// <summary>Restores a deleted order. Restoring one that is not deleted changes nothing and raises nothing.</summary>
    public override void Restore(Guid userId)
    {
        if (!IsDeleted)
            return;

        base.Restore(userId);
        DeletedBy = null;
        DeletedAtUtc = null;
        DeleteReason = null;
        AddDomainEvent(new ProtectionOrderRestoredDomainEvent(Id, userId));
    }

    /// <summary>
    /// The facts the status is derived from, with the type's rule supplied by the caller (D7): the standing
    /// termination's effective date, if any (D17).
    /// </summary>
    public ProtectionOrderStatusFacts StatusFacts(bool expiryMayMoveByLaw) =>
        new(EffectiveOn, ExpiryKind, ExpiresOn, StandingTermination()?.EffectiveOn, expiryMayMoveByLaw);

    private void ApplyFacts(ProtectionOrderDetails d, DateOnly agencyToday)
    {
        if (d.TypeId == Guid.Empty)
            throw Invalid("The order's type is required.");

        var court = Clean(d.IssuingCourtName, CourtNameMaxLength, "The issuing court")
            ?? throw Invalid("The issuing court is required.");
        var ori = Clean(d.IssuingCourtOri, CourtOriLength, "The court's ORI")?.ToUpperInvariant();
        if (ori is not null && (ori.Length != CourtOriLength || !ori.All(char.IsAsciiLetterOrDigit)))
            throw Invalid("The court's ORI is nine letters and digits.");
        var state = Clean(d.IssuingState, 2, "The issuing state")?.ToUpperInvariant();
        if (state is not null && UsStates.Normalize(state) is null)
            throw Invalid("The issuing state must be a two-letter state or territory code.");

        // A court in an eastern zone may have issued the order after its midnight while it is still the day before here (D4).
        if (d.IssuedOn > agencyToday.AddDays(1))
            throw Invalid("The issue date cannot be in the future.");
        var effectiveOn = d.EffectiveOn ?? d.IssuedOn;
        if (effectiveOn < d.IssuedOn)
            throw Invalid("The effective date cannot be before the issue date.");
        if (d.ReceivedOn > agencyToday)
            throw Invalid("The date received cannot be in the future.");
        if (d.ReceivedOn < d.IssuedOn.AddDays(-1))
            throw Invalid("The date received cannot be before the issue date.");
        // On an update the expiry stays as it is (D6), so the new dates must still fit it.
        if (ExpiryKind == ProtectionOrderExpiryKind.Date && ExpiresOn is { } expires)
            EnsureExpiryFits(expires, d.IssuedOn, effectiveOn);

        var restrained = PostalAddress.Normalize(d.RestrainedAddress);
        ValidateAddress(restrained, "The restrained person's address");

        TypeId = d.TypeId;
        IssuingCourtName = court;
        IssuingCourtOri = ori;
        IssuingState = state;
        JudgeName = Clean(d.JudgeName, JudgeNameMaxLength, "The judge's name");
        CourtCaseNumber = Clean(d.CourtCaseNumber, CourtCaseNumberMaxLength, "The court's case number");
        IssuedOn = d.IssuedOn;
        EffectiveOn = effectiveOn;
        ReceivedOn = d.ReceivedOn;
        ReceivedFrom = d.ReceivedFrom;
        BradyIndicator = d.BradyIndicator;
        RestrainedStreet = restrained?.Street;
        RestrainedCity = restrained?.City;
        RestrainedState = restrained?.State;
        RestrainedZip = restrained?.Zip;
        RestrainedCounty = restrained?.County;
        RestrainedCountyCode = restrained?.CountyCode;
        OtherTerms = Clean(d.OtherTerms, OtherTermsMaxLength, "The other terms");
    }

    private void ApplyExpiry(ProtectionOrderExpiry expiry)
    {
        switch (expiry.Kind)
        {
            case ProtectionOrderExpiryKind.Date:
                if (expiry.ExpiresOn is not { } expiresOn)
                    throw Invalid("An expiry date is required when the order states one.");
                EnsureExpiryFits(expiresOn, IssuedOn, EffectiveOn);
                ExpiresOn = expiresOn;
                ExpiresAtTime = expiry.ExpiresAtTime;
                break;
            case ProtectionOrderExpiryKind.NonExpiring:
            case ProtectionOrderExpiryKind.NotStated:
                if (expiry.ExpiresOn is not null || expiry.ExpiresAtTime is not null)
                    throw Invalid("An expiry date or time is recorded only when the order states one.");
                ExpiresOn = null;
                ExpiresAtTime = null;
                break;
            default:
                throw Invalid("The expiry kind is not known.");
        }

        ExpiryKind = expiry.Kind;
    }

    private static void EnsureExpiryFits(DateOnly expiresOn, DateOnly issuedOn, DateOnly effectiveOn)
    {
        // NCIC: EXP must be greater than ISD.
        if (expiresOn <= issuedOn)
            throw Invalid("The expiry date must be after the issue date.");
        if (expiresOn < effectiveOn)
            throw Invalid("The expiry date cannot be before the effective date.");
    }

    private void ApplyParties(IReadOnlyList<ProtectionOrderPartyInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Count(p => p.Role == ProtectionOrderPartyRole.Restrained) != 1)
            throw Invalid("An order restrains exactly one person. An order that restrains both sides is two orders.");
        var protectedCount = inputs.Count(p => p.Role == ProtectionOrderPartyRole.Protected);
        if (protectedCount is < 1 or > MaxProtectedParties)
            throw Invalid($"An order protects one to {MaxProtectedParties} people.");
        if (inputs.Any(p => p.NameId == Guid.Empty))
            throw Invalid("Each party must be a person in the name index.");
        if (inputs.Select(p => p.NameId).Distinct().Count() != inputs.Count)
            throw Invalid("A person may be named on an order only once.");
        if (inputs.Where(p => p.PartyId is not null).Select(p => p.PartyId).Distinct().Count()
            != inputs.Count(p => p.PartyId is not null))
            throw Invalid("Each party may be given once.");

        var kept = new List<ProtectionOrderParty>();
        foreach (var input in inputs)
        {
            var nameAsOnOrder = Clean(input.NameAsOnOrder, NameAsOnOrderMaxLength, "The name as written on the order");
            ProtectionOrderParty party;
            if (input.PartyId is { } partyId)
            {
                party = _parties.FirstOrDefault(p => p.Id == partyId)
                    ?? throw Invalid("A party given is not on this order.");
                if (party.Role != input.Role)
                    throw Invalid("A party's side of the order cannot change: remove the person and add them again.");
                // What was recorded for one person (their confidential details, D11) must never pass to another.
                if (party.NameId != input.NameId)
                    throw Invalid("A party cannot become another person: remove the party and add the other person.");
                party.Set(input, nameAsOnOrder);
            }
            else
            {
                party = new ProtectionOrderParty(Id, input, nameAsOnOrder);
                _parties.Add(party);
            }
            kept.Add(party);
        }

        foreach (var removed in _parties.Except(kept).ToList())
        {
            _parties.Remove(removed);
            if (_protectedContacts.Any(c => c.PartyId == removed.Id && !c.IsEmpty()))
                _confidentialRemoved.Add("ProtectedContacts");
            _protectedContacts.RemoveAll(c => c.PartyId == removed.Id);
        }
    }

    // Confidential details an edit removed with their party or place, so the edit is also a confidential change (D11).
    private readonly SortedSet<string> _confidentialRemoved = new(StringComparer.Ordinal);

    private void ApplyConditions(IReadOnlyList<ProtectionOrderConditionInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Count > MaxConditions)
            throw Invalid($"An order holds at most {MaxConditions} conditions.");
        if (inputs.Any(c => c.ConditionId == Guid.Empty))
            throw Invalid("Each condition must be one of the agency's conditions.");
        if (inputs.Select(c => c.ConditionId).Distinct().Count() != inputs.Count)
            throw Invalid("A condition may be listed once.");
        if (inputs.Any(c => !Enum.IsDefined(c.AppliesTo)))
            throw Invalid("Whom a condition binds is not known.");

        _conditions.Clear();
        foreach (var input in inputs)
            _conditions.Add(new ProtectionOrderConditionLine(
                Id, input.ConditionId, input.AppliesTo, Clean(input.Details, ConditionDetailsMaxLength, "A condition's details")));
    }

    private void ApplyPlaces(IReadOnlyList<ProtectionOrderPlaceInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Count > MaxPlaces)
            throw Invalid($"An order holds at most {MaxPlaces} protected places.");
        if (inputs.Where(p => p.PlaceId is not null).Select(p => p.PlaceId).Distinct().Count()
            != inputs.Count(p => p.PlaceId is not null))
            throw Invalid("Each place may be given once.");

        var kept = new List<ProtectionOrderPlace>();
        foreach (var input in inputs)
        {
            if (!Enum.IsDefined(input.Kind))
                throw Invalid("The kind of place is not known.");
            if (input.MinimumDistance is { } distance)
            {
                if (distance <= 0 || distance > MaxDistance)
                    throw Invalid($"A minimum distance is more than 0 and at most {MaxDistance:N0}.");
                if (input.DistanceUnit is not { } unit || !Enum.IsDefined(unit))
                    throw Invalid("A minimum distance needs its unit.");
            }
            else if (input.DistanceUnit is not null)
            {
                throw Invalid("A unit is given only with a minimum distance.");
            }

            ProtectionOrderPlace place;
            if (input.PlaceId is { } placeId)
            {
                place = _places.FirstOrDefault(p => p.Id == placeId)
                    ?? throw Invalid("A place given is not on this order.");
                place.Set(input);
            }
            else
            {
                place = new ProtectionOrderPlace(Id, input);
                _places.Add(place);
            }
            kept.Add(place);
        }

        if (_places.Any(p => !kept.Contains(p) && p.Description is not null))
            _confidentialRemoved.Add("Places.Description");
        _places.RemoveAll(p => !kept.Contains(p));
    }

    private Dictionary<string, string?> Snapshot() => new(StringComparer.Ordinal)
    {
        [nameof(TypeId)] = TypeId.ToString(),
        [nameof(IssuingCourtName)] = IssuingCourtName,
        [nameof(IssuingCourtOri)] = IssuingCourtOri,
        [nameof(IssuingState)] = IssuingState,
        [nameof(JudgeName)] = JudgeName,
        [nameof(CourtCaseNumber)] = CourtCaseNumber,
        [nameof(IssuedOn)] = IssuedOn.ToString("O"),
        [nameof(EffectiveOn)] = EffectiveOn.ToString("O"),
        [nameof(ReceivedOn)] = ReceivedOn.ToString("O"),
        [nameof(ReceivedFrom)] = ReceivedFrom.ToString(),
        [nameof(BradyIndicator)] = BradyIndicator.ToString(),
        ["RestrainedAddress"] = string.Join('|', RestrainedStreet, RestrainedCity, RestrainedState, RestrainedZip, RestrainedCounty, RestrainedCountyCode),
        [nameof(OtherTerms)] = OtherTerms,
        [nameof(Parties)] = string.Join(';', _parties.OrderBy(p => p.Id).Select(p => p.Fingerprint())),
        [nameof(Conditions)] = string.Join(';', _conditions.OrderBy(c => c.ConditionId).Select(c => c.Fingerprint())),
        [nameof(Places)] = string.Join(';', _places.OrderBy(p => p.Id).Select(p => p.Fingerprint())),
    };

    private static List<string> ChangedFields(Dictionary<string, string?> before, Dictionary<string, string?> after) =>
        before.Where(b => !string.Equals(b.Value, after[b.Key], StringComparison.Ordinal)).Select(b => b.Key).ToList();

    private void EnsureNotDeleted()
    {
        if (IsDeleted)
            throw new DomainException("record.deleted", "A deleted order cannot be changed.");
    }

    internal static void ValidateAddress(PostalAddress? address, string what)
    {
        if (address is null)
            return;
        Clean(address.Street, PostalAddress.StreetMaxLength, $"{what}'s street");
        Clean(address.City, PostalAddress.CityMaxLength, $"{what}'s city");
        Clean(address.Zip, PostalAddress.ZipMaxLength, $"{what}'s ZIP code");
        Clean(address.County, PostalAddress.CountyMaxLength, $"{what}'s county");
        Clean(address.CountyCode, PostalAddress.CountyCodeMaxLength, $"{what}'s county code");
        if (address.State is { } state && UsStates.Normalize(state) is null)
            throw Invalid($"{what}'s state must be a two-letter state or territory code.");
    }

    internal static string? Clean(string? value, int maxLength, string what)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
            throw Invalid($"{what} is at most {maxLength} characters.");
        return trimmed;
    }

    public static DomainException Invalid(string message) => new("protection-order.invalid", message);

    /// <summary>The refusal of a history entry or link id that is not on the order (the API answers it as a 404).</summary>
    public const string EntryNotFoundCode = "protection-order.entry.not-found";

    private static DomainException EntryNotFound(string message) => new(EntryNotFoundCode, message);
}

/// <summary>A person named on an order, on one side of it (D10). Links to the shared name index.</summary>
public sealed class ProtectionOrderParty
{
    public Guid Id { get; private set; }
    public Guid ProtectionOrderId { get; private set; }
    public ProtectionOrderPartyRole Role { get; private set; }
    public Guid NameId { get; private set; }
    public string? NameAsOnOrder { get; private set; }

    /// <summary>For a protected person: what the restrained person is to them (TCIC RPP's direction).</summary>
    public Guid? RelationshipId { get; private set; }

    /// <summary>The court excluded this person's details from the order (Family Code 85.007).</summary>
    public bool CourtExcludedDetails { get; private set; }

    /// <summary>The court protected this applicant's mailing address and county (Family Code 82.011).</summary>
    public bool ApplicantAddressProtected { get; private set; }

    /// <summary>The person has a pseudonym on file (Code of Criminal Procedure ch. 58).</summary>
    public bool PseudonymOnFile { get; private set; }

    /// <summary>The person takes part in the address confidentiality program; the address recorded is the substitute one.</summary>
    public bool AddressConfidentialityParticipant { get; private set; }

    private ProtectionOrderParty() { } // EF

    internal ProtectionOrderParty(Guid orderId, ProtectionOrderPartyInput input, string? nameAsOnOrder)
    {
        Id = Guid.NewGuid();
        ProtectionOrderId = orderId;
        Role = input.Role;
        Set(input, nameAsOnOrder);
    }

    internal void Set(ProtectionOrderPartyInput input, string? nameAsOnOrder)
    {
        if (!Enum.IsDefined(input.Role))
            throw ProtectionOrder.Invalid("A party's side of the order is not known.");
        var isProtected = Role == ProtectionOrderPartyRole.Protected;
        if (!isProtected && (input.RelationshipId is not null || input.CourtExcludedDetails || input.ApplicantAddressProtected
                             || input.PseudonymOnFile || input.AddressConfidentialityParticipant))
            throw ProtectionOrder.Invalid("The relationship and the victim's flags are recorded for a protected person only.");

        NameId = input.NameId;
        NameAsOnOrder = nameAsOnOrder;
        RelationshipId = input.RelationshipId;
        CourtExcludedDetails = input.CourtExcludedDetails;
        ApplicantAddressProtected = input.ApplicantAddressProtected;
        PseudonymOnFile = input.PseudonymOnFile;
        AddressConfidentialityParticipant = input.AddressConfidentialityParticipant;
    }

    internal void MoveTo(Guid nameId) => NameId = nameId;

    internal string Fingerprint() =>
        string.Join('|', Id, Role, NameId, NameAsOnOrder, RelationshipId, CourtExcludedDetails, ApplicantAddressProtected,
            PseudonymOnFile, AddressConfidentialityParticipant);
}

/// <summary>
/// A protected person's confidential contact details (D11), one row per protected party. Read and written only by
/// the confidential-details requests; never in an event, a list, a log line or an exception message.
/// </summary>
public sealed class ProtectionOrderProtectedContact
{
    public Guid Id { get; private set; }
    public Guid ProtectionOrderId { get; private set; }
    public Guid PartyId { get; private set; }

    public string? Street { get; private set; }
    public string? City { get; private set; }
    public string? State { get; private set; }
    public string? Zip { get; private set; }
    public string? County { get; private set; }
    public string? CountyCode { get; private set; }
    public string? Phone { get; private set; }
    public string? WorkplaceName { get; private set; }
    public string? WorkplaceStreet { get; private set; }
    public string? WorkplaceCity { get; private set; }
    public string? WorkplaceState { get; private set; }
    public string? WorkplaceZip { get; private set; }
    public string? WorkplaceCounty { get; private set; }
    public string? WorkplaceCountyCode { get; private set; }
    public string? ChildCareOrSchool { get; private set; }

    private ProtectionOrderProtectedContact() { } // EF

    public PostalAddress? GetAddress() => PostalAddress.Normalize(new PostalAddress(Street, City, State, Zip, County, CountyCode));

    public PostalAddress? GetWorkplaceAddress() => PostalAddress.Normalize(new PostalAddress(
        WorkplaceStreet, WorkplaceCity, WorkplaceState, WorkplaceZip, WorkplaceCounty, WorkplaceCountyCode));

    public bool IsEmpty() => GetAddress() is null && GetWorkplaceAddress() is null && Phone is null && WorkplaceName is null && ChildCareOrSchool is null;

    internal static ProtectionOrderProtectedContact From(Guid orderId, Guid partyId, ProtectedContactInput? input)
    {
        var address = PostalAddress.Normalize(input?.Address);
        var workplace = PostalAddress.Normalize(input?.WorkplaceAddress);
        ProtectionOrder.ValidateAddress(address, "The protected person's address");
        ProtectionOrder.ValidateAddress(workplace, "The workplace");
        return new ProtectionOrderProtectedContact
        {
            Id = Guid.NewGuid(),
            ProtectionOrderId = orderId,
            PartyId = partyId,
            Street = address?.Street,
            City = address?.City,
            State = address?.State,
            Zip = address?.Zip,
            County = address?.County,
            CountyCode = address?.CountyCode,
            Phone = ProtectionOrder.Clean(input?.Phone, ProtectionOrder.PhoneMaxLength, "The phone number"),
            WorkplaceName = ProtectionOrder.Clean(input?.WorkplaceName, ProtectionOrder.WorkplaceNameMaxLength, "The workplace's name"),
            WorkplaceStreet = workplace?.Street,
            WorkplaceCity = workplace?.City,
            WorkplaceState = workplace?.State,
            WorkplaceZip = workplace?.Zip,
            WorkplaceCounty = workplace?.County,
            WorkplaceCountyCode = workplace?.CountyCode,
            ChildCareOrSchool = ProtectionOrder.Clean(input?.ChildCareOrSchool, ProtectionOrder.ChildCareOrSchoolMaxLength,
                "The child care facility or school"),
        };
    }

    /// <summary>Takes <paramref name="next"/>'s values and returns the names of the fields that changed.</summary>
    internal IEnumerable<string> Replace(ProtectionOrderProtectedContact next)
    {
        var changed = new List<string>();
        if (!Equals(GetAddress(), next.GetAddress())) changed.Add("ProtectedContacts.Address");
        if (Phone != next.Phone) changed.Add("ProtectedContacts.Phone");
        if (WorkplaceName != next.WorkplaceName || !Equals(GetWorkplaceAddress(), next.GetWorkplaceAddress())) changed.Add("ProtectedContacts.Workplace");
        if (ChildCareOrSchool != next.ChildCareOrSchool) changed.Add("ProtectedContacts.ChildCareOrSchool");

        Street = next.Street; City = next.City; State = next.State; Zip = next.Zip; County = next.County; CountyCode = next.CountyCode;
        Phone = next.Phone;
        WorkplaceName = next.WorkplaceName;
        WorkplaceStreet = next.WorkplaceStreet; WorkplaceCity = next.WorkplaceCity; WorkplaceState = next.WorkplaceState;
        WorkplaceZip = next.WorkplaceZip; WorkplaceCounty = next.WorkplaceCounty; WorkplaceCountyCode = next.WorkplaceCountyCode;
        ChildCareOrSchool = next.ChildCareOrSchool;
        return changed;
    }

    internal IEnumerable<string> FieldsSet()
    {
        if (GetAddress() is not null) yield return "ProtectedContacts.Address";
        if (Phone is not null) yield return "ProtectedContacts.Phone";
        if (WorkplaceName is not null || GetWorkplaceAddress() is not null) yield return "ProtectedContacts.Workplace";
        if (ChildCareOrSchool is not null) yield return "ProtectedContacts.ChildCareOrSchool";
    }

    internal void MoveToParty(Guid partyId) => PartyId = partyId;
}

/// <summary>A condition the order imposes (D9): an item of the agency's condition list, whom it binds, and details as written.</summary>
public sealed class ProtectionOrderConditionLine
{
    public Guid Id { get; private set; }
    public Guid ProtectionOrderId { get; private set; }
    public Guid ConditionId { get; private set; }
    public ConditionAppliesTo AppliesTo { get; private set; }
    public string? Details { get; private set; }

    private ProtectionOrderConditionLine() { } // EF

    internal ProtectionOrderConditionLine(Guid orderId, Guid conditionId, ConditionAppliesTo appliesTo, string? details)
    {
        Id = Guid.NewGuid();
        ProtectionOrderId = orderId;
        ConditionId = conditionId;
        AppliesTo = appliesTo;
        Details = details;
    }

    internal string Fingerprint() => string.Join('|', ConditionId, AppliesTo, Details);
}

/// <summary>
/// A protected place (D11): its kind and minimum distance as written, which every reader of the order sees, and its
/// description, which is confidential and written only by the confidential-details request.
/// </summary>
public sealed class ProtectionOrderPlace
{
    public Guid Id { get; private set; }
    public Guid ProtectionOrderId { get; private set; }
    public ProtectionOrderPlaceKind Kind { get; private set; }
    public decimal? MinimumDistance { get; private set; }
    public DistanceUnit? DistanceUnit { get; private set; }

    /// <summary>The court left the place's description out for the protected person's safety (CCP art. 17.292(e)).</summary>
    public bool DescriptionOmittedByCourt { get; private set; }

    /// <summary>Confidential (D11).</summary>
    public string? Description { get; private set; }

    private ProtectionOrderPlace() { } // EF

    internal ProtectionOrderPlace(Guid orderId, ProtectionOrderPlaceInput input)
    {
        Id = Guid.NewGuid();
        ProtectionOrderId = orderId;
        Set(input);
    }

    internal void Set(ProtectionOrderPlaceInput input)
    {
        Kind = input.Kind;
        MinimumDistance = input.MinimumDistance;
        DistanceUnit = input.DistanceUnit;
        DescriptionOmittedByCourt = input.DescriptionOmittedByCourt;
    }

    internal void SetDescription(string? description) => Description = description;

    internal string Fingerprint() => string.Join('|', Id, Kind, MinimumDistance, DistanceUnit, DescriptionOmittedByCourt);
}

/// <summary>What an order's view withheld as a protected person's address at one moment (<see cref="ProtectionOrder.SnapshotWithheldAddresses"/>).</summary>
public sealed record WithheldAddresses(PostalAddress? RestrainedAddress, IReadOnlySet<Guid> ServicePlaces);
