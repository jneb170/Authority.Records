using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Domain.Entities.Evidence;

/// <summary>
/// An agency user as a custody event names them (owner, 9 December 2026, on #641): the account, and the name and badge or staff
/// number it had when the event was recorded, kept in the event so the chain still says who held the item after the account is
/// renamed or deleted. The handler reads them from the account; the aggregate keeps them as given.
/// </summary>
public sealed record EvidencePerson(Guid UserId, string Name, string? Number)
{
    /// <summary>The person with the name and number trimmed, or a refusal when they cannot be recorded.</summary>
    public static EvidencePerson Checked(EvidencePerson? person, string role)
    {
        if (person is null || person.UserId == Guid.Empty)
            throw new DomainException("evidence.person", $"The {role} must be named.");
        var name = person.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > EvidenceCustodyEvent.NameMaxLength)
            throw new DomainException("evidence.person-name",
                $"The {role}'s name is 1 to {EvidenceCustodyEvent.NameMaxLength} characters.");
        var number = string.IsNullOrWhiteSpace(person.Number) ? null : person.Number.Trim();
        if (number is { Length: > EvidenceCustodyEvent.NumberMaxLength })
            throw new DomainException("evidence.person-number",
                $"The {role}'s badge or staff number is at most {EvidenceCustodyEvent.NumberMaxLength} characters.");
        return new EvidencePerson(person.UserId, name, number);
    }
}

/// <summary>
/// An outside party holding an item (D7): the party (a value of the agency's <c>EvidenceExternalParty</c> picklist), the person
/// who received it as typed, and their organisation's staff or badge number, never a government identity document's.
/// </summary>
public sealed record EvidenceOutsideParty(string PartyCode, string PersonName, string? PersonNumber)
{
    public static EvidenceOutsideParty Checked(EvidenceOutsideParty? party)
    {
        if (party is null)
            throw new DomainException("evidence.party", "Name the outside party.");
        var code = party.PartyCode?.Trim();
        if (string.IsNullOrEmpty(code) || code.Length > EvidenceCustodyEvent.CodeMaxLength)
            throw new DomainException("evidence.party", "Name the outside party.");
        var name = party.PersonName?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > EvidenceCustodyEvent.NameMaxLength)
            throw new DomainException("evidence.party-person",
                $"Name the person at the outside party who received it, in 1 to {EvidenceCustodyEvent.NameMaxLength} characters.");
        var number = string.IsNullOrWhiteSpace(party.PersonNumber) ? null : party.PersonNumber.Trim();
        if (number is { Length: > EvidenceCustodyEvent.NumberMaxLength })
            throw new DomainException("evidence.party-number",
                $"Their staff or badge number is at most {EvidenceCustodyEvent.NumberMaxLength} characters.");
        return new EvidenceOutsideParty(code, name, number);
    }
}

/// <summary>A storage location as an event keeps it: its id and its path as it was (codes and names, D10).</summary>
public sealed record EvidenceLocationRef(Guid Id, string Path);

/// <summary>
/// A storage location as the aggregate is given it: what the event keeps, and the facts the rules read (whether it is a temporary
/// location and still active) as they are now.
/// </summary>
public sealed record EvidencePlace(Guid Id, string Path, bool IsTemporary, bool IsActive)
{
    /// <summary>What stands between two levels of a path.</summary>
    public const string PathSeparator = " / ";

    /// <summary>
    /// <paramref name="location"/> with its path: the code and name of each location from the top of the tree down to it
    /// (<paramref name="ancestors"/> are the locations above it, in any order).
    /// </summary>
    public static EvidencePlace Of(EvidenceStorageLocation location, IEnumerable<EvidenceStorageLocation> ancestors)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(ancestors);
        var byId = ancestors.ToDictionary(a => a.Id);
        byId[location.Id] = location;
        var levels = location.AncestorsAndSelf()
            .Select(id => byId.TryGetValue(id, out var level)
                ? level
                : throw new ArgumentException("Every location above this one is needed for its path.", nameof(ancestors)))
            .Select(level => $"{level.Code} {level.Name}");
        return new EvidencePlace(location.Id, string.Join(PathSeparator, levels), location.IsTemporary, location.IsActive);
    }

    public EvidenceLocationRef Ref => new(Id, Path);
}

/// <summary>Where an item came from or went to: a storage location, an agency user or an outside party; exactly one.</summary>
public sealed record EvidenceEndpoint
{
    public EvidenceLocationRef? Location { get; private init; }
    public EvidencePerson? User { get; private init; }
    public EvidenceOutsideParty? Party { get; private init; }

    /// <summary>The location with its facts as they are now, when the endpoint was made from one (a correction's right to).</summary>
    internal EvidencePlace? Place { get; private init; }

    private EvidenceEndpoint() { }

    public static EvidenceEndpoint At(EvidenceLocationRef location) => new() { Location = location };
    public static EvidenceEndpoint At(EvidencePlace place) => new() { Location = place.Ref, Place = place };
    public static EvidenceEndpoint With(EvidencePerson user) => new() { User = user };
    public static EvidenceEndpoint With(EvidenceOutsideParty party) => new() { Party = party };

    /// <summary>True when both name the same location, user or party (the path and names as recorded may differ).</summary>
    public bool SamePlaceAs(EvidenceEndpoint? other) => other is not null && (
        Location is not null ? other.Location?.Id == Location.Id
        : User is not null ? other.User?.UserId == User.UserId
        : Party is not null && other.Party == Party);

    internal static EvidenceEndpoint? Read(Guid? locationId, string? locationPath, Guid? userId, string? userName, string? userNumber,
        string? partyCode, string? partyPerson, string? partyNumber)
    {
        if (locationId is { } location)
            return At(new EvidenceLocationRef(location, locationPath ?? string.Empty));
        if (userId is { } user)
            return With(new EvidencePerson(user, userName ?? string.Empty, userNumber));
        if (partyCode is not null)
            return With(new EvidenceOutsideParty(partyCode, partyPerson ?? string.Empty, partyNumber));
        return null;
    }
}

/// <summary>The weight units of a drug item's gross weight (the spec's field table).</summary>
public static class EvidenceWeightUnits
{
    public const string Grams = "g";
    public const string Kilograms = "kg";
    public const string Ounces = "oz";
    public const string Pounds = "lb";

    public static readonly IReadOnlyList<string> All = [Grams, Kilograms, Ounces, Pounds];

    /// <summary>The unit named <paramref name="value"/> in any letter case, or null.</summary>
    public static string? Find(string? value) =>
        All.FirstOrDefault(u => string.Equals(u, value?.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// What was sealed in the bag (D4): quantity, packaging (a value of the agency's <c>EvidencePackaging</c> picklist), seal number,
/// a counted amount for currency and an optional gross weight for drugs. Entered at submission, confirmed or corrected at
/// acceptance, then fixed: changed only by a witnessed recount or reseal.
/// </summary>
public sealed record EvidencePackage(
    int Quantity,
    string? PackagingCode,
    string? SealNumber,
    decimal? CurrencyAmount,
    decimal? GrossWeight,
    string? WeightUnit)
{
    public const int MaxQuantity = 999_999;
    public const int SealNumberMaxLength = 30;
    public const decimal MaxCurrencyAmount = 99_999_999.99m;

    /// <summary>The scale of the amount column: cents.</summary>
    public const int CurrencyScale = 2;

    /// <summary>The scale of the weight column: a thousandth of the unit.</summary>
    public const int WeightScale = 3;
    public const decimal MaxGrossWeight = 999_999_999.999m;

    /// <summary>
    /// The values with codes and numbers trimmed, or a refusal: quantity 1 to 999,999; a seal number of at most 30 characters; an
    /// amount only for class <c>Currency</c> (and required there), 0 to 99,999,999.99 in cents; a weight only for class
    /// <c>Drugs</c>, over 0, in thousandths, with its unit (g, kg, oz or lb). An amount or weight finer than its column is refused,
    /// not rounded, so the value read back is the value entered.
    /// </summary>
    public static EvidencePackage Checked(EvidencePackage? values, string retentionClass)
    {
        if (values is null)
            throw new DomainException("evidence.values", "Enter the quantity.");
        if (values.Quantity is < 1 or > MaxQuantity)
            throw new DomainException("evidence.quantity", $"The quantity is 1 to {MaxQuantity:N0}.");

        var packaging = string.IsNullOrWhiteSpace(values.PackagingCode) ? null : values.PackagingCode.Trim();
        if (packaging is { Length: > EvidenceCustodyEvent.CodeMaxLength })
            throw new DomainException("evidence.packaging", "Choose the packaging from the list.");

        var seal = string.IsNullOrWhiteSpace(values.SealNumber) ? null : values.SealNumber.Trim().ToUpperInvariant();
        if (seal is { Length: > SealNumberMaxLength })
            throw new DomainException("evidence.seal", $"A seal number is at most {SealNumberMaxLength} characters.");

        var amount = Normal(values.CurrencyAmount);
        if (retentionClass == EvidenceRetentionClasses.Currency)
        {
            if (amount is null)
                throw new DomainException("evidence.amount", "Enter the counted amount of the currency.");
            if (amount is < 0 or > MaxCurrencyAmount || Scale(amount.Value) > CurrencyScale)
                throw new DomainException("evidence.amount", $"The amount is 0 to {MaxCurrencyAmount:N2}, in cents.");
        }
        else if (amount is not null)
            throw new DomainException("evidence.amount", "A counted amount is recorded only for currency.");

        var weight = Normal(values.GrossWeight);
        var unit = values.WeightUnit is null ? null : EvidenceWeightUnits.Find(values.WeightUnit);
        if (weight is not null)
        {
            if (retentionClass != EvidenceRetentionClasses.Drugs)
                throw new DomainException("evidence.weight", "A gross weight is recorded only for drugs.");
            if (weight is <= 0 or > MaxGrossWeight || Scale(weight.Value) > WeightScale)
                throw new DomainException("evidence.weight", "The gross weight is over 0, to a thousandth of the unit.");
            if (unit is null)
                throw new DomainException("evidence.weight-unit", "Give the weight's unit: g, kg, oz or lb.");
        }
        else if (values.WeightUnit is not null)
            throw new DomainException("evidence.weight-unit", "Give a weight with its unit, or neither.");

        return new EvidencePackage(values.Quantity, packaging, seal, amount, weight, weight is null ? null : unit);
    }

    /// <summary>True when only the counts (quantity, amount, weight) differ from <paramref name="other"/>.</summary>
    internal bool SameSealAs(EvidencePackage other) => PackagingCode == other.PackagingCode && SealNumber == other.SealNumber;

    /// <summary>True when only the packaging and seal differ from <paramref name="other"/>.</summary>
    internal bool SameCountAs(EvidencePackage other) =>
        Quantity == other.Quantity && CurrencyAmount == other.CurrencyAmount && GrossWeight == other.GrossWeight && WeightUnit == other.WeightUnit;

    private static int Scale(decimal value) => (decimal.GetBits(value)[3] >> 16) & 0xFF;

    /// <summary>The value without trailing zeros, so 12.50 and 12.5 are one value however it was read.</summary>
    private static decimal? Normal(decimal? value) => value is { } v ? v / 1.000000000000000000000000000000000m : null;
}

/// <summary>
/// What decides an item's rules (D2, D12): the custody reason, the category (a value of the agency's <c>EvidenceCategory</c>
/// picklist), the retention class, and in a state that records them the seizure basis of a firearm or weapon and whether a
/// stolen item came from a pawnshop. Fixed at intake; changed only by a confirmed reclassification.
/// </summary>
public sealed record EvidenceClassification(
    EvidenceCustodyReason Reason,
    string CategoryCode,
    string RetentionClass,
    EvidenceSeizureBasis? SeizureBasis,
    bool? IsFromPawnshop)
{
    /// <summary>
    /// The classification with codes trimmed, or a refusal: a known reason and class and a category; a seizure basis only where
    /// the state offers it and only on a firearm or weapon, where it is then required; a pawnshop flag only where the state records
    /// it and only on an item the agency recorded as stolen, or as recovered, where it is then required (D2; the handler says which the
    /// item is).
    /// </summary>
    public static EvidenceClassification Checked(EvidenceClassification? value, EvidenceStateRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (value is null || !Enum.IsDefined(value.Reason))
            throw new DomainException("evidence.reason", "Choose why the item is held.");
        var category = value.CategoryCode?.Trim();
        if (string.IsNullOrEmpty(category) || category.Length > EvidenceCustodyEvent.CodeMaxLength)
            throw new DomainException("evidence.category", "Choose the item's category.");
        if (EvidenceRetentionClasses.Find(value.RetentionClass) is not { } retentionClass)
            throw new DomainException("evidence.class", "The item's retention class is not one of the fixed classes.");

        var armed = retentionClass is EvidenceRetentionClasses.Firearm or EvidenceRetentionClasses.Weapon;
        if (value.SeizureBasis is { } basis)
        {
            if (!rules.SeizureBases.Contains(basis))
                throw new DomainException("evidence.seizure-basis", "The agency's state records no seizure basis of that kind.");
            if (!armed)
                throw new DomainException("evidence.seizure-basis", "A seizure basis is recorded only for a firearm or weapon.");
        }
        else if (armed && rules.SeizureBases.Count > 0)
            throw new DomainException("evidence.seizure-basis", "Record why the firearm or weapon was seized.");

        if (value.IsFromPawnshop is not null)
        {
            if (!rules.RecordsPawnshop)
                throw new DomainException("evidence.pawnshop", "The agency's state does not record whether an item came from a pawnshop.");
            if (!rules.RecordedStolen)
                throw new DomainException("evidence.pawnshop", "Whether it came from a pawnshop is recorded only for an item recorded as stolen or recovered.");
        }
        else if (rules.RecordsPawnshop && rules.RecordedStolen)
            throw new DomainException("evidence.pawnshop", "Record whether the stolen item came from a pawnshop.");

        return new EvidenceClassification(value.Reason, category, retentionClass, value.SeizureBasis, value.IsFromPawnshop);
    }
}

/// <summary>
/// The facts outside the item that the intake fields depend on (D2): the seizure bases and the pawnshop flag the agency's state
/// records (<c>StateProfile.EvidenceSeizureBases</c>, <c>StateProfile.RecordsEvidencePawnshopFlag</c>), and whether the agency
/// recorded the property item as stolen, or as recovered.
/// </summary>
public sealed record EvidenceStateRules(IReadOnlyCollection<EvidenceSeizureBasis> SeizureBases, bool RecordsPawnshop, bool RecordedStolen)
{
    public static EvidenceStateRules For(StateProfile state, bool recordedStolen)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new EvidenceStateRules(state.EvidenceSeizureBases, state.RecordsEvidencePawnshopFlag, recordedStolen);
    }
}

/// <summary>
/// Who acts, when (D8), and why: <paramref name="OccurredAtUtc"/> is when it happened, entered, or null for now (the server's
/// time, <paramref name="NowUtc"/>). The events of one batch are given one act, so they share one occurred and one recorded time.
/// </summary>
public sealed record EvidenceAct(EvidencePerson By, DateTime NowUtc, DateTime? OccurredAtUtc = null, string? Reason = null);

/// <summary>Where an officer submits an item (D5): into a temporary location (a drop locker), or to a named custodian.</summary>
public sealed record EvidenceDropOff
{
    public EvidencePlace? Place { get; private init; }
    public EvidencePerson? Custodian { get; private init; }

    private EvidenceDropOff() { }

    public static EvidenceDropOff IntoLocation(EvidencePlace place) => new() { Place = place };
    public static EvidenceDropOff ToCustodian(EvidencePerson custodian) => new() { Custodian = custodian };
}
