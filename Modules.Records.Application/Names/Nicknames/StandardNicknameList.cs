using System.Reflection;

namespace Modules.Records.Application.Names.Nicknames;

/// <summary>
/// The standard nickname list loaded into every jurisdiction's nickname table. It is the
/// <c>names.csv</c> file of the "nicknames" project by Old Dominion University's Web Science and
/// Digital Libraries Research Group, licensed under the Apache License 2.0, embedded with its contents unchanged (line endings are LF here).
/// The licence is next to the file (<c>StandardNicknames.LICENSE.txt</c>) and the attribution is
/// in <c>THIRD-PARTY-NOTICES.md</c> at the repository root.
/// <para>
/// The list was built from a genealogy page, so it holds older names as well as current ones
/// and its own README says it leans towards traditionally African American names. Names from
/// other traditions may be missing; administrators add local pairs on the Nicknames page.
/// </para>
/// </summary>
public static class StandardNicknameList
{
    public const string SourceName = "nicknames (Old Dominion University WS-DL)";
    public const string SourceUrl = "https://github.com/carltonnorthern/nicknames";
    public const string SourceCommit = "ed160b3af2d17e1af8ebd570f10a10e4dade4ff4";
    public const string Licence = "Apache License 2.0";

    private const string ResourceName = "Modules.Records.Application.StandardNicknames.csv";

    private static readonly Lazy<IReadOnlyList<(string GivenName, string Nickname)>> LazyPairs = new(Read);

    /// <summary>Every (given name, nickname) pair in the list, in file order.</summary>
    public static IReadOnlyList<(string GivenName, string Nickname)> Pairs => LazyPairs.Value;

    private static IReadOnlyList<(string GivenName, string Nickname)> Read()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The embedded resource {ResourceName} is missing.");
        using var reader = new StreamReader(stream);

        var pairs = new List<(string, string)>();
        var header = reader.ReadLine();
        if (header?.Trim() != "name1,relationship,name2")
            throw new InvalidOperationException("The standard nickname list does not have the expected header.");

        while (reader.ReadLine() is { } line)
        {
            // The file is a plain three-column list with no quoting: name1,relationship,name2.
            var parts = line.Split(',');
            if (parts.Length != 3 || parts[1].Trim() != "has_nickname")
                continue;

            var given = parts[0].Trim();
            var nickname = parts[2].Trim();
            if (given.Length > 0 && nickname.Length > 0)
                pairs.Add((given, nickname));
        }

        return pairs;
    }
}
