namespace Modules.Records.Domain.Matching;

/// <summary>
/// Given names and their nicknames (William: Bill, Billy, Will), for the "nickname equivalence
/// and same date of birth" signal in the rms-data-entry skill (references/master-indices.md).
/// Names are compared in their normalised form (<see cref="MatchNormalizer.Name"/>).
/// <para>
/// Two first names are equivalent when one is a nickname of the other, or when both are
/// nicknames of the same given name (Bill and Billy, both nicknames of William). The relation
/// is not chained further: Bill is a nickname of both William and Robert, but William and
/// Robert are not equivalent.
/// </para>
/// </summary>
public sealed class NicknameTable
{
    private readonly Dictionary<string, HashSet<string>> _givenNamesOf = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _nicknamesOf = new(StringComparer.Ordinal);

    public static NicknameTable Empty { get; } = new([]);

    /// <param name="pairs">Given name and nickname pairs, in any case and punctuation.</param>
    public NicknameTable(IEnumerable<(string GivenName, string Nickname)> pairs)
    {
        ArgumentNullException.ThrowIfNull(pairs);

        foreach (var (givenName, nickname) in pairs)
        {
            var given = MatchNormalizer.Name(givenName);
            var nick = MatchNormalizer.Name(nickname);
            if (given.Length == 0 || nick.Length == 0 || given == nick)
                continue;

            Add(_givenNamesOf, nick, given);
            Add(_nicknamesOf, given, nick);
        }
    }

    /// <summary>The number of distinct given-name and nickname pairs.</summary>
    public int Count => _nicknamesOf.Values.Sum(n => n.Count);

    /// <summary>True when two different first names are nickname equivalents.</summary>
    public bool AreEquivalent(string? firstName, string? otherFirstName)
    {
        var a = MatchNormalizer.Name(firstName);
        var b = MatchNormalizer.Name(otherFirstName);
        if (a.Length == 0 || b.Length == 0 || a == b)
            return false;

        return Roots(a).Overlaps(Roots(b));
    }

    /// <summary>
    /// Every first name equivalent to <paramref name="firstName"/>, in normalised form and
    /// including the name itself, for narrowing the index before scoring. Empty when the name
    /// has no letters.
    /// </summary>
    public IReadOnlySet<string> EquivalentsOf(string? firstName)
    {
        var name = MatchNormalizer.Name(firstName);
        if (name.Length == 0)
            return new HashSet<string>(StringComparer.Ordinal);

        var roots = Roots(name);
        var result = new HashSet<string>(roots, StringComparer.Ordinal);
        foreach (var root in roots)
        {
            if (_nicknamesOf.TryGetValue(root, out var nicknames))
                result.UnionWith(nicknames);
        }

        return result;
    }

    /// <summary>The name and every given name it is a nickname of.</summary>
    private HashSet<string> Roots(string name)
    {
        var roots = new HashSet<string>(StringComparer.Ordinal) { name };
        if (_givenNamesOf.TryGetValue(name, out var givenNames))
            roots.UnionWith(givenNames);
        return roots;
    }

    private static void Add(Dictionary<string, HashSet<string>> map, string key, string value)
    {
        if (!map.TryGetValue(key, out var set))
        {
            set = new HashSet<string>(StringComparer.Ordinal);
            map[key] = set;
        }

        set.Add(value);
    }
}
