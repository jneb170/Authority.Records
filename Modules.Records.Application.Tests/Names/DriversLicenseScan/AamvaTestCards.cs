using System.Text;

namespace Modules.Records.Application.Tests.Names.DriversLicenseScan;

/// <summary>
/// Builds AAMVA DL/ID barcode payloads the way an issuer encodes them: compliance indicator,
/// separators, "ANSI " header with a correct subfile directory, then the subfiles. The people
/// and numbers are invented.
/// </summary>
internal static class AamvaTestCards
{
    public const string Lf = "\n";
    public const string Rs = "\u001e";
    public const string Cr = "\r";

    /// <summary>A version 10 (2020 standard) Texas driver licence for an invented person.</summary>
    public static readonly (string Id, string Value)[] Version10Elements =
    [
        ("DCA", "C"),
        ("DCB", "NONE"),
        ("DCD", "NONE"),
        ("DBA", "04152030"),
        ("DCS", "SAMPLE"),
        ("DAC", "JOHN"),
        ("DAD", "QUINCY"),
        ("DBD", "04152022"),
        ("DBB", "01311990"),
        ("DBC", "1"),
        ("DAY", "BRO"),
        ("DAU", "070 IN"),
        ("DAG", "123 MAIN ST"),
        ("DAH", "APT 4"),
        ("DAI", "AUSTIN"),
        ("DAJ", "TX"),
        ("DAK", "787011234  "),
        ("DAQ", "41872256"),
        ("DCF", "20220415102345678901"),
        ("DCG", "USA"),
        ("DDE", "N"),
        ("DDF", "N"),
        ("DDG", "N"),
        ("DAZ", "BLK"),
        ("DCU", "JR"),
        ("DAW", "180"),
        ("DDA", "F"),
        ("DDB", "07162021"),
    ];

    public static string Version10() =>
        Build(version: 10, jurisdictionVersion: 0, iin: "636015", Version10Elements,
            jurisdictionSubfile: ("ZT", [("ZTA", "TEXAS ONLY"), ("ZTB", "X")]));

    /// <summary>
    /// A complete payload. <paramref name="version"/> 1 writes the version 1 header, which has no
    /// jurisdiction version number.
    /// </summary>
    public static string Build(
        int version,
        int jurisdictionVersion,
        string iin,
        IEnumerable<(string Id, string Value)> elements,
        string documentType = "DL",
        (string Type, (string Id, string Value)[] Elements)? jurisdictionSubfile = null)
    {
        var subfiles = new List<(string Type, string Body)>
        {
            (documentType, documentType + string.Concat(elements.Select(e => e.Id + e.Value + Lf)).TrimEnd('\n') + Cr)
        };
        if (jurisdictionSubfile is { } z)
            subfiles.Add((z.Type, z.Type + string.Concat(z.Elements.Select(e => e.Id + e.Value + Lf)).TrimEnd('\n') + Cr));

        var preamble = "@" + Lf + Rs + Cr + "ANSI " + iin + version.ToString("00")
            + (version >= 2 ? jurisdictionVersion.ToString("00") : string.Empty)
            + subfiles.Count.ToString("00");
        var headerLength = preamble.Length + 10 * subfiles.Count;

        var directory = new StringBuilder();
        var offset = headerLength;
        foreach (var (type, body) in subfiles)
        {
            directory.Append(type).Append(offset.ToString("0000")).Append(body.Length.ToString("0000"));
            offset += body.Length;
        }

        return preamble + directory + string.Concat(subfiles.Select(s => s.Body));
    }

    /// <summary>The version 10 elements with some replaced or added.</summary>
    public static (string Id, string Value)[] With(params (string Id, string Value)[] changes)
    {
        var list = Version10Elements.Where(e => changes.All(c => c.Id != e.Id)).ToList();
        list.AddRange(changes.Where(c => c.Value is not null));
        return list.ToArray();
    }

    /// <summary>The version 10 elements without the given identifiers.</summary>
    public static (string Id, string Value)[] Without(params string[] ids) =>
        Version10Elements.Where(e => !ids.Contains(e.Id)).ToArray();
}
