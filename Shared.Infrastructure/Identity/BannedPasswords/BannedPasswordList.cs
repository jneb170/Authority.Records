using System.IO.Compression;
using System.Text;

namespace Shared.Infrastructure.Identity.BannedPasswords;

/// <summary>
/// The banned password list bundled with the application (roadmap 1.5 PR 6a, D13; CJIS IA-5(1)(a)(1), (10) to (13)):
/// passwords common enough in published breach corpora that an attacker tries them first. Loaded once per process from
/// the embedded <c>passwords.txt.gz</c> into a hash set of lower-case entries; its source, licence and date are in the
/// embedded <c>version.txt</c>, whose <c>Version</c> line is <see cref="Version"/>. It needs no network, so it applies on a
/// server that may reach nothing outside. Refreshed each quarter (the runbook's "Refresh the banned password list").
/// </summary>
public sealed class BannedPasswordList
{
    private const string ResourcePrefix = "Shared.Infrastructure.Identity.BannedPasswords.";

    private static readonly Lazy<BannedPasswordList> Bundled = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    private static int _loads;

    private readonly HashSet<string> _entries;

    private BannedPasswordList(HashSet<string> entries, string version)
    {
        _entries = entries;
        Version = version;
    }

    /// <summary>The bundled list, read from the assembly the first time it is asked for and kept for the process.</summary>
    public static BannedPasswordList Instance => Bundled.Value;

    /// <summary>How many times the bundled list has been read in this process: once at most (a test pins it).</summary>
    internal static int Loads => Volatile.Read(ref _loads);

    /// <summary>The list's version, the date of its download (<c>version.txt</c>'s <c>Version</c> line), for example "2026-12-12".</summary>
    public string Version { get; }

    public int Count => _entries.Count;

    /// <summary>The bundled entries, for the test that each is already in the form <see cref="Normalise"/> gives.</summary>
    internal IEnumerable<string> Entries => _entries;

    /// <summary>
    /// Passwords this repository published as a default or an example before roadmap 1.5 PR 6a (the configuration example's
    /// <c>Change-Me-1!</c>, the old local demo, development seed and test defaults) and the shared demo account's
    /// <c>Demo@1234</c>: anyone can read them, so no account may have one. Refused as if listed; the demo exemption (D16)
    /// lets the shared demo account keep <c>Demo@1234</c> while the demo runs. The current local demo and CI defaults
    /// (<c>scripts/run-local-demo.sh</c>) are not here, since the local demo and CI sign in with them; the deployment guide
    /// and <c>deploy/aws/app.env.example</c> say never to reuse them on a server.
    /// </summary>
    public static readonly IReadOnlyList<string> PublishedHere =
    [
        "Demo@1234", "DemoAdmin@1234", "Change-Me-1!", "Local-Admin-1!", "Local-Super-1!", "Local-Auditor-1!",
        "Super@1234", "Test@1234", "Passw0rd!",
    ];

    private static readonly HashSet<string> Published = PublishedHere.Select(Normalise).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// True when <paramref name="password"/>, compared as <see cref="Normalise"/> gives it, is on the list or is one of
    /// <see cref="PublishedHere"/>.
    /// </summary>
    public bool Contains(string password)
    {
        var normalised = Normalise(password);
        return _entries.Contains(normalised) || Published.Contains(normalised);
    }

    /// <summary>
    /// The form both a password and an entry are compared in: Unicode compatibility composition (NFKC, so a full-width or
    /// ligature spelling matches the plain one), without invisible format characters (a zero-width space added to a listed
    /// password does not hide it), lower case (each character's simple mapping, as <c>scripts/refresh-banned-passwords.py</c>
    /// builds the entries) and no surrounding white space. The caller has checked that the text is well-formed
    /// (<see cref="RecordsPasswordValidator"/>); text that is not is compared as it is.
    /// </summary>
    public static string Normalise(string text)
    {
        string composed;
        try
        {
            composed = text.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            composed = text;
        }

        // By code point, so a format character outside the Basic Multilingual Plane (a tag character) goes too; a broken
        // surrogate is read as U+FFFD, which the caller has refused anyway.
        var visible = new StringBuilder(composed.Length);
        foreach (var rune in composed.EnumerateRunes())
            if (Rune.GetUnicodeCategory(rune) != System.Globalization.UnicodeCategory.Format)
                visible.Append(rune.ToString());
        return visible.ToString().ToLowerInvariant().Trim();
    }

    private static BannedPasswordList Load()
    {
        Interlocked.Increment(ref _loads);
        var assembly = typeof(BannedPasswordList).Assembly;

        string version;
        using (var stream = Resource(assembly, "version.txt"))
        using (var reader = new StreamReader(stream, Encoding.UTF8))
        {
            version = ReadVersion(reader.ReadToEnd());
        }

        var entries = new HashSet<string>(150_000, StringComparer.Ordinal);
        using (var stream = Resource(assembly, "passwords.txt.gz"))
        using (var gzip = new GZipStream(stream, CompressionMode.Decompress))
        using (var reader = new StreamReader(gzip, Encoding.UTF8))
        {
            while (reader.ReadLine() is { } line)
                if (line.Length > 0)
                    entries.Add(line);
        }

        return new BannedPasswordList(entries, version);
    }

    private static Stream Resource(System.Reflection.Assembly assembly, string name) =>
        assembly.GetManifestResourceStream(ResourcePrefix + name)
        ?? throw new InvalidOperationException($"The banned password list's {name} is not embedded in {assembly.GetName().Name}.");

    /// <summary>The value of the first <c>Version:</c> line.</summary>
    internal static string ReadVersion(string versionFile)
    {
        foreach (var line in versionFile.Split('\n'))
            if (line.StartsWith("Version:", StringComparison.Ordinal))
                return line["Version:".Length..].Trim();
        throw new InvalidOperationException("The banned password list's version.txt has no Version line.");
    }
}
