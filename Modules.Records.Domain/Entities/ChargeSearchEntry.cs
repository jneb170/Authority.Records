using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities;

/// <summary>What a <see cref="ChargeSearchEntry"/> is.</summary>
public enum ChargeSearchEntryKind
{
    /// <summary>Words the agency's officers type and what they find, or a supplied shorthand the agency switched off or changed.</summary>
    Shorthand = 1,

    /// <summary>A charge the agency moved up its list.</summary>
    MovedUp = 2,
}

/// <summary>
/// One line of what an agency set for finding a charge (post-MVP item 11, <c>Documents/specs/charge-search.md</c>): a shorthand of
/// its own, a supplied shorthand it switched off or gave another meaning (the agency's row with the same words replaces the
/// supplied one), or a charge it moved up. A charge is named by its state code, or by its statute and name, never by a row's
/// id: a new state list closes rows and adds others. Holds no record and no person. Removing a line deletes it; the audit log
/// keeps who changed it, what it was and what it became (<c>ChargeSearchChangeRows</c>).
/// </summary>
public sealed class ChargeSearchEntry : IMultiTenant
{
    /// <summary>The most shorthand lines an agency keeps, supplied ones it changed included.</summary>
    public const int MaxShorthands = 200;

    /// <summary>The most charges an agency moves up.</summary>
    public const int MaxMovedUp = 50;

    /// <summary>Room for <see cref="ChargeShorthand.MaxFinds"/> targets, one per line.</summary>
    public const int FindsMaxLength = ChargeShorthand.MaxFinds * (ChargeTarget.MaxLength + 1);

    /// <summary>As wide as a charge's name (<c>ChargeConfiguration</c>).</summary>
    public const int OffenseNameMaxLength = 200;

    /// <summary>Room for the longest <see cref="ChargeKey"/>: a statute code, a section and a name.</summary>
    public const int KeyMaxLength = 300;

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public ChargeSearchEntryKind Kind { get; private set; }

    /// <summary>
    /// What makes the line the only one of its kind in the agency: a shorthand's words as <see cref="ChargeShorthand.Normalize"/>
    /// reads them, or a moved-up charge's <see cref="ChargeKey"/>.
    /// </summary>
    public string Key { get; private set; } = string.Empty;

    /// <summary>A shorthand's words as typed; empty for a charge moved up.</summary>
    public string Words { get; private set; } = string.Empty;

    /// <summary>What a shorthand finds, one <see cref="ChargeTarget"/> per line, in order; empty when it is only switched off.</summary>
    public string Finds { get; private set; } = string.Empty;

    /// <summary>False for a shorthand switched off: its words find nothing by it, the supplied one of the same words included.</summary>
    public bool IsEnabled { get; private set; }

    /// <summary>A moved-up charge's state code, if it has one.</summary>
    public string? StateCode { get; private set; }

    /// <summary>A moved-up charge's statute code and section, kept beside its name for a charge without a state code.</summary>
    public string? StatuteCode { get; private set; }
    public string? StatuteCitation { get; private set; }

    /// <summary>A moved-up charge's name when it was moved, to show a line whose charge is no longer in the catalog.</summary>
    public string OffenseName { get; private set; } = string.Empty;

    /// <summary>A moved-up charge's place, from 1; 0 for a shorthand.</summary>
    public int Place { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    private ChargeSearchEntry() { } // EF

    public IReadOnlyList<ChargeTarget> FindList => ParseFinds(Finds);

    public static ChargeSearchEntry Shorthand(
        Guid jurisdictionId, Guid agencyId, string words, IEnumerable<ChargeTarget> finds, bool isEnabled, DateTime nowUtc)
    {
        Require(jurisdictionId, agencyId);
        var typed = (words ?? string.Empty).Trim();
        var key = ChargeShorthand.Normalize(typed);
        if (key.Length == 0 || typed.Length > ChargeShorthand.MaxWordsLength)
            throw new ArgumentException($"A shorthand needs words of at most {ChargeShorthand.MaxWordsLength} characters.", nameof(words));

        var entry = new ChargeSearchEntry
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Kind = ChargeSearchEntryKind.Shorthand,
            Key = key,
            Words = typed,
        };
        entry.SetShorthand(finds, isEnabled, nowUtc);
        return entry;
    }

    public static ChargeSearchEntry MovedUp(
        Guid jurisdictionId, Guid agencyId, string? stateCode, string? statuteCode, string? statuteCitation, string offenseName,
        int place, DateTime nowUtc)
    {
        Require(jurisdictionId, agencyId);
        if (string.IsNullOrWhiteSpace(offenseName))
            throw new ArgumentException("A charge moved up has a name.", nameof(offenseName));
        if (place < 1)
            throw new ArgumentOutOfRangeException(nameof(place), "Places start at 1.");

        return new ChargeSearchEntry
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Kind = ChargeSearchEntryKind.MovedUp,
            Key = ChargeKey.Of(stateCode, statuteCode, statuteCitation, offenseName),
            StateCode = Blank(stateCode),
            StatuteCode = Blank(statuteCode)?.ToUpperInvariant(),
            StatuteCitation = Blank(statuteCitation),
            OffenseName = offenseName.Trim(),
            IsEnabled = true,
            Place = place,
            UpdatedAtUtc = nowUtc,
        };
    }

    /// <summary>Changes what a shorthand finds and whether it is on. One that is on finds something.</summary>
    public void SetShorthand(IEnumerable<ChargeTarget> finds, bool isEnabled, DateTime nowUtc)
    {
        if (Kind != ChargeSearchEntryKind.Shorthand)
            throw new InvalidOperationException("Only a shorthand has a meaning.");

        var list = (finds ?? []).Distinct().ToList();
        if (list.Count > ChargeShorthand.MaxFinds)
            throw new ArgumentException($"A shorthand finds at most {ChargeShorthand.MaxFinds} codes or sections.", nameof(finds));
        if (isEnabled && list.Count == 0)
            throw new ArgumentException("A shorthand that is on finds at least one code or section.", nameof(finds));

        Finds = string.Join('\n', list.Select(t => t.ToString()));
        IsEnabled = isEnabled;
        UpdatedAtUtc = nowUtc;
    }

    public void MoveTo(int place, DateTime nowUtc)
    {
        if (Kind != ChargeSearchEntryKind.MovedUp)
            throw new InvalidOperationException("Only a charge moved up has a place.");
        if (place < 1)
            throw new ArgumentOutOfRangeException(nameof(place), "Places start at 1.");
        if (Place == place)
            return;
        Place = place;
        UpdatedAtUtc = nowUtc;
    }

    /// <summary>
    /// Keeps a moved-up charge moved up when its own row is renamed or given another statute or code: the line is for the
    /// charge, and the key follows it.
    /// </summary>
    public void Follow(string? stateCode, string? statuteCode, string? statuteCitation, string offenseName, DateTime nowUtc)
    {
        if (Kind != ChargeSearchEntryKind.MovedUp)
            throw new InvalidOperationException("Only a charge moved up follows a charge.");
        if (string.IsNullOrWhiteSpace(offenseName))
            throw new ArgumentException("A charge moved up has a name.", nameof(offenseName));

        Key = ChargeKey.Of(stateCode, statuteCode, statuteCitation, offenseName);
        StateCode = Blank(stateCode);
        StatuteCode = Blank(statuteCode)?.ToUpperInvariant();
        StatuteCitation = Blank(statuteCitation);
        OffenseName = offenseName.Trim();
        UpdatedAtUtc = nowUtc;
    }

    public static IReadOnlyList<ChargeTarget> ParseFinds(string? finds)
    {
        var list = new List<ChargeTarget>();
        foreach (var line in (finds ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (ChargeTarget.TryParse(line, out var target))
                list.Add(target);
        }
        return list;
    }

    private static void Require(Guid jurisdictionId, Guid agencyId)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty)
            throw new ArgumentException("A charge search entry belongs to an agency.");
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>
/// What tells one charge from another across versions of a state's list: its state code, else its statute and name. Use is
/// counted by it and a moved-up charge is kept by it, never by a row's id.
/// </summary>
public static class ChargeKey
{
    public static string Of(string? stateCode, string? statuteCode, string? statuteCitation, string? offenseName) =>
        !string.IsNullOrWhiteSpace(stateCode)
            ? "C:" + stateCode.Trim().ToUpperInvariant()
            : $"S:{statuteCode?.Trim().ToUpperInvariant()}|{statuteCitation?.Trim().ToLowerInvariant()}|{offenseName?.Trim().ToLowerInvariant()}";
}
