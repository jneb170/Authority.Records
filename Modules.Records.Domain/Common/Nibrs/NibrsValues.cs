using System.Globalization;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>DE 13: one weapon or force, with the automatic weapon indicator for firearms.</summary>
public sealed record NibrsWeapon(string Code, bool Automatic = false)
{
    /// <summary>The weapon as the Offense Segment writes it: the code, then "A" when automatic.</summary>
    public override string ToString() => Automatic ? Code + "A" : Code;

    public static NibrsWeapon Parse(string token) =>
        token.Length == 3 && token[2] == 'A' ? new NibrsWeapon(token[..2], true) : new NibrsWeapon(token);
}

/// <summary>DE 34 and DE 35: the victim's relationship to one numbered offender.</summary>
public sealed record NibrsRelationship(int OffenderSequenceNumber, string Code)
{
    public override string ToString() =>
        OffenderSequenceNumber.ToString("00", CultureInfo.InvariantCulture) + Code;

    public static NibrsRelationship Parse(string token) =>
        new(int.Parse(token[..2], CultureInfo.InvariantCulture), token[2..]);
}

/// <summary>
/// The structural checks every multi-valued NIBRS element shares: valid codes (204/404/504), no
/// duplicates (206/406), how many may be entered, and values that cannot be combined with others
/// (207/407/456). They describe data the FBI could never accept, whatever else the incident says,
/// so they are enforced when the value is saved. Conditional rules (a value required or not
/// allowed because of the offense) are reported by the incident's NIBRS check instead.
/// </summary>
public static class NibrsCodeRules
{
    public static string? Single(NibrsCodeList list, string? code)
    {
        var value = Normalize(code);
        if (value is null)
            return null;

        if (!list.Contains(value))
            throw Invalid(list, value);

        return value;
    }

    public static IReadOnlyList<string> Many(NibrsCodeList list, IEnumerable<string?>? codes, int maxCount)
    {
        var values = (codes ?? []).Select(Normalize).OfType<string>().ToList();

        foreach (var value in values)
        {
            if (!list.Contains(value))
                throw Invalid(list, value);
        }

        if (values.Distinct(StringComparer.Ordinal).Count() != values.Count)
        {
            throw new DomainException("nibrs.value.duplicate",
                $"{list.Label}: the same value is entered twice.");
        }

        if (values.Count > maxCount)
        {
            throw new DomainException("nibrs.value.too-many",
                $"{list.Label}: enter at most {maxCount} values.");
        }

        if (values.Count > 1 && values.FirstOrDefault(v => list.MutuallyExclusive.Contains(v)) is { } exclusive)
        {
            throw new DomainException("nibrs.value.mutually-exclusive",
                $"{list.Label}: {list.Describe(exclusive)} can't be entered with any other value.");
        }

        return values;
    }

    /// <summary>DE 12: N (None/Unknown gang involvement) cannot be entered with J or G.</summary>
    public static IReadOnlyList<string> CriminalActivities(IEnumerable<string?>? codes)
    {
        var values = Many(NibrsCodes.CriminalActivity, codes, 3);
        if (values.Contains("N") && (values.Contains("J") || values.Contains("G")))
        {
            throw new DomainException("nibrs.value.mutually-exclusive",
                "DE 12 Type Criminal Activity/Gang Information: N = None/Unknown can't be entered with J = Juvenile Gang or G = Other Gang.");
        }

        return values;
    }

    /// <summary>DE 13: up to three weapons; the automatic indicator only on a firearm (edit 255).</summary>
    public static IReadOnlyList<NibrsWeapon> Weapons(IEnumerable<NibrsWeapon>? weapons)
    {
        var list = (weapons ?? []).Select(w => w with { Code = Normalize(w.Code) ?? string.Empty })
            .Where(w => w.Code.Length > 0)
            .ToList();

        Many(NibrsCodes.WeaponForce, list.Select(w => w.Code), 3);

        if (list.FirstOrDefault(w => w.Automatic && !NibrsCodes.FirearmWeapons.Contains(w.Code)) is { } notFirearm)
        {
            throw new DomainException("nibrs.weapon.automatic-not-firearm",
                $"DE 13: only a firearm can be marked automatic, not {NibrsCodes.WeaponForce.Describe(notFirearm.Code)}.");
        }

        return list;
    }

    /// <summary>DE 31: up to two values; 10 alone; negligent-manslaughter and justifiable-homicide values alone (edit 456).</summary>
    public static IReadOnlyList<string> Circumstances(IEnumerable<string?>? codes)
    {
        var values = Many(NibrsCodes.Circumstances, codes, 2);
        if (values.Count == 2 && values.Any(v => NibrsCircumstanceCategory(v) != NibrsCircumstanceCategory(values[0]) || NibrsCircumstanceCategory(v) != "assault"))
        {
            throw new DomainException("nibrs.value.mutually-exclusive",
                "DE 31: two circumstances can be entered only for an aggravated assault or murder (codes 01 to 09). "
                + "Negligent manslaughter (30 to 34) and justifiable homicide (20, 21) take one value.");
        }

        return values;
    }

    /// <summary>"assault" for 01-10, "justifiable" for 20-21, "negligent" for 30-34.</summary>
    public static string NibrsCircumstanceCategory(string code) => code switch
    {
        "20" or "21" => "justifiable",
        "30" or "31" or "32" or "33" or "34" => "negligent",
        _ => "assault",
    };

    public static string Join(IEnumerable<string> values) => string.Join(',', values);

    public static IReadOnlyList<string> Split(string? stored) =>
        string.IsNullOrEmpty(stored) ? [] : stored.Split(',');

    private static string? Normalize(string? code)
    {
        var value = code?.Trim().ToUpperInvariant();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static DomainException Invalid(NibrsCodeList list, string value) =>
        new("nibrs.value.invalid", $"{list.Label}: \"{value}\" is not a valid value.");
}
