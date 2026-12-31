namespace Modules.Records.Domain.Common;

/// <summary>
/// What an answer from the state and national files is held to (roadmap 1G.1, D13; CJIS Security Policy 4.2.1 to 4.2.3). <see cref="Protected"/> is the first
/// member so that whatever nobody classed is the strictest.
/// </summary>
public enum LookupAnswerClass
{
    /// <summary>Seen and never kept: the policy's restricted files, criminal history, and every file that is on neither list of <see cref="LookupFiles"/>.</summary>
    Protected = 0,

    /// <summary>A file the policy leaves unrestricted, named one by one.</summary>
    NonRestricted,

    /// <summary>The state's driver licence and vehicle registration records, as its profile names them.</summary>
    MotorVehicle,
}

/// <summary>One file an answer can come from.</summary>
/// <param name="Key">Stable key a connector states with each answer (<c>ncic.wanted-person</c>).</param>
/// <param name="NeedsConfirmation">A record of it is a hit, to be confirmed with the agency that entered it (D21).</param>
public sealed record LookupFile(string Key, string Name, LookupAnswerClass Class, bool NeedsConfirmation);

/// <summary>
/// The closed lists that decide an answer's class (D13): the national files the policy leaves unrestricted, held here, and the state's own, on its
/// <see cref="StateProfile"/>. A file on neither list is <see cref="LookupAnswerClass.Protected"/>, a state's confidential files among them. The lists are checked against
/// the manuals and the State's documents when a connector for a real switch is written.
/// </summary>
public static class LookupFiles
{
    /// <summary>The national files left unrestricted by the policy that the six kinds of lookup return (policy 4.2.2 names the ten restricted ones).</summary>
    public static readonly IReadOnlyList<LookupFile> National =
    [
        Hit("ncic.wanted-person", "NCIC wanted persons"),
        Hit("ncic.missing-person", "NCIC missing persons"),
        Hit("ncic.protection-order", "NCIC protection orders"),
        Hit("ncic.vehicle", "NCIC stolen vehicles"),
        Hit("ncic.license-plate", "NCIC license plates"),
        Hit("ncic.gun", "NCIC guns"),
        Hit("ncic.article", "NCIC articles"),
        Hit("ncic.boat", "NCIC boats"),
    ];

    /// <summary>The file named <paramref name="key"/> on either list, or null: then it is protected.</summary>
    /// <remarks>
    /// A missing person record that carries data on a person with information about the case is one of the policy's restricted files: a connector names it apart
    /// (<c>ncic.person-with-information</c>), and it is on no list.
    /// </remarks>
    public static LookupFile? Find(string? key, StateProfile state) =>
        key is null ? null : National.Concat(state.LookupFiles).FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.Ordinal));

    /// <summary>
    /// The class of an answer from <paramref name="fileKeys"/>. Protected when it names no file, a file on no list, or files of two classes: the whole answer then takes
    /// the strictest (D13).
    /// </summary>
    public static LookupAnswerClass ClassOf(IReadOnlyCollection<string?> fileKeys, StateProfile state)
    {
        var classes = fileKeys.Select(k => Find(k, state)?.Class ?? LookupAnswerClass.Protected).Distinct().ToList();
        return classes.Count == 1 ? classes[0] : LookupAnswerClass.Protected;
    }

    internal static LookupFile Hit(string key, string name) => new(key, name, LookupAnswerClass.NonRestricted, NeedsConfirmation: true);

    internal static LookupFile Vehicle(string key, string name) => new(key, name, LookupAnswerClass.MotorVehicle, NeedsConfirmation: false);
}
