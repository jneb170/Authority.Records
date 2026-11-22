using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One given name and one of its nicknames (William and Bill), for name matching
/// (<see cref="NicknameTable"/>). The table belongs to the jurisdiction, like the Master Name
/// Index it serves, so every agency's searches use the same pairs.
/// <para>
/// Most pairs come from a licensed public list (<see cref="IsStandard"/>); see
/// <c>THIRD-PARTY-NOTICES.md</c> for its source and licence. An administrator can add local
/// pairs and switch any pair off. Pairs are never deleted, so the history of what was
/// matched on stays explainable.
/// </para>
/// </summary>
public sealed class NameNickname : AggregateRoot, IMultiTenant
{
    public const int MaxNameLength = 50;

    public Guid JurisdictionId { get; private set; }

    /// <summary>The given name as entered or listed ("William").</summary>
    public string GivenName { get; private set; } = string.Empty;

    /// <summary>The nickname as entered or listed ("Bill").</summary>
    public string Nickname { get; private set; } = string.Empty;

    /// <summary>The given name in its matching form (<see cref="MatchNormalizer.Name"/>).</summary>
    public string GivenNameKey { get; private set; } = string.Empty;

    /// <summary>The nickname in its matching form.</summary>
    public string NicknameKey { get; private set; } = string.Empty;

    public bool IsActive { get; private set; }

    /// <summary>True when the pair came from the licensed standard list rather than an administrator.</summary>
    public bool IsStandard { get; private set; }

    private NameNickname()
    {
    }

    private NameNickname(Guid jurisdictionId, string givenName, string nickname, bool isStandard)
    {
        if (jurisdictionId == Guid.Empty)
            throw new DomainException("nickname.jurisdiction", "A nickname pair needs a jurisdiction.");

        var given = Clean(givenName, "given name");
        var nick = Clean(nickname, "nickname");
        var givenKey = MatchNormalizer.Name(given);
        var nickKey = MatchNormalizer.Name(nick);
        if (givenKey.Length == 0 || nickKey.Length == 0)
            throw new DomainException("nickname.letters", "A given name and a nickname need at least one letter each.");
        if (givenKey == nickKey)
            throw new DomainException("nickname.same", "A nickname must differ from the given name.");

        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        GivenName = given;
        Nickname = nick;
        GivenNameKey = givenKey;
        NicknameKey = nickKey;
        IsActive = true;
        IsStandard = isStandard;
    }

    /// <summary>A pair an administrator adds. Raises an event, so it is audited.</summary>
    public static NameNickname Add(Guid jurisdictionId, string givenName, string nickname)
    {
        var pair = new NameNickname(jurisdictionId, givenName, nickname, isStandard: false);
        pair.AddDomainEvent(new NameNicknameAddedDomainEvent(pair.Id, pair.JurisdictionId, pair.GivenName, pair.Nickname));
        return pair;
    }

    /// <summary>
    /// A pair loaded from the standard list. Raises no event of its own: loading the list raises
    /// one <see cref="NameNicknamesLoadedDomainEvent"/> for the whole batch, so a load of
    /// thousands of pairs does not write thousands of outbox and audit rows.
    /// </summary>
    public static NameNickname FromStandardList(Guid jurisdictionId, string givenName, string nickname) =>
        new(jurisdictionId, givenName, nickname, isStandard: true);

    /// <summary>
    /// The standard pairs a jurisdiction does not have yet, skipping any whose matching form it
    /// already holds (active or not, so a pair an administrator switched off stays off). The
    /// first new pair carries the one <see cref="NameNicknamesLoadedDomainEvent"/> for the batch.
    /// </summary>
    public static IReadOnlyList<NameNickname> LoadStandardList(
        Guid jurisdictionId,
        IEnumerable<(string GivenName, string Nickname)> standardPairs,
        IEnumerable<(string GivenNameKey, string NicknameKey)> existingKeys)
    {
        ArgumentNullException.ThrowIfNull(standardPairs);
        ArgumentNullException.ThrowIfNull(existingKeys);

        var held = existingKeys.ToHashSet();
        var added = new List<NameNickname>();
        foreach (var (givenName, nickname) in standardPairs)
        {
            var key = (MatchNormalizer.Name(givenName), MatchNormalizer.Name(nickname));
            if (key.Item1.Length == 0 || key.Item2.Length == 0 || key.Item1 == key.Item2 || !held.Add(key))
                continue;

            added.Add(FromStandardList(jurisdictionId, givenName, nickname));
        }

        if (added.Count > 0)
            added[0].AddDomainEvent(new NameNicknamesLoadedDomainEvent(jurisdictionId, added.Count));

        return added;
    }

    public void Deactivate()
    {
        if (!IsActive)
            return;

        IsActive = false;
        AddDomainEvent(new NameNicknameDeactivatedDomainEvent(Id, JurisdictionId));
    }

    public void Activate()
    {
        if (IsActive)
            return;

        IsActive = true;
        AddDomainEvent(new NameNicknameActivatedDomainEvent(Id, JurisdictionId));
    }

    public override void SoftDelete(Guid userId) =>
        throw new DomainException("nickname.delete", "Nickname pairs are switched off, not deleted.");

    private static string Clean(string? value, string field)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
            throw new DomainException("nickname.required", $"The {field} is required.");
        if (trimmed.Length > MaxNameLength)
            throw new DomainException("nickname.length", $"The {field} can be at most {MaxNameLength} characters.");
        return trimmed;
    }
}
