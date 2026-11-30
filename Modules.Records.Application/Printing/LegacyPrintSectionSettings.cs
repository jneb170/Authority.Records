using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Printing;

/// <summary>
/// The print-section settings as they were stored before the sections left out were (#424, option 3):
/// <c>IncidentPrintSections</c>, <c>ArrestPrintSections</c> and <c>CasePrintSections</c> listed the sections an agency
/// kept, so a section added later, such as Property (#424), never reached an agency that had saved its own list. Each is
/// now its <c>...Off</c> key (<see cref="ConfigurationKeys.IncidentPrintSectionsOff"/> and the others).
/// <para>
/// The <c>PrintSectionsAsExclusions</c> migration converts the stored lists in SQL by this rule, and the import of a
/// configuration file exported before converts the file's lists the same way. A kept list's sections left out are the
/// sections the report had before #424 that the list does not keep, so Property, which came with #424, prints for an
/// agency that saved a list (the owner's choice). A list the old reader refused (it then printed every section) leaves
/// nothing out.
/// </para>
/// </summary>
public static class LegacyPrintSectionSettings
{
    /// <summary>
    /// One old key: its replacement, the sections its report had before Property was added (#424), and the codes an old
    /// list could hold. Written out, not read from <see cref="PrintSections"/>: a section added after the old keys were
    /// retired was never in an old list, and must not be left out by converting one.
    /// </summary>
    public sealed record Setting(string OldKey, string NewKey, IReadOnlyList<string> KnownBefore, IReadOnlyList<string> All);

    public static readonly IReadOnlyList<Setting> All =
    [
        new("IncidentPrintSections", ConfigurationKeys.IncidentPrintSectionsOff,
            ["persons", "offenses", "narratives", "links", "case"],
            ["persons", "offenses", "property", "narratives", "links", "case"]),
        new("ArrestPrintSections", ConfigurationKeys.ArrestPrintSectionsOff,
            ["photo", "charges", "incidents", "narratives"],
            ["photo", "charges", "incidents", "narratives"]),
        new("CasePrintSections", ConfigurationKeys.CasePrintSectionsOff,
            ["screening", "activities", "tasks", "filings"],
            ["screening", "activities", "tasks", "filings"]),
    ];

    /// <summary>The old key's conversion, or null when <paramref name="key"/> is not one of the old keys.</summary>
    public static Setting? Find(string? key) => All.FirstOrDefault(s => string.Equals(s.OldKey, key, StringComparison.Ordinal));

    /// <summary>
    /// The value of the new key for a list of kept sections stored under the old one: the sections known before #424
    /// that it does not keep, comma-separated in report order, or <see cref="PrintSections.None"/>. Null when the old
    /// reader refused the kept list; it then printed every section, which the migration keeps by leaving none out.
    /// </summary>
    public static string? LeftOut(Setting setting, string kept)
    {
        if (!PrintSections.TryParse(kept, setting.All, out var keptCodes, out _))
            return null;
        var off = setting.KnownBefore.Where(code => !keptCodes.Contains(code)).ToList();
        return off.Count == 0 ? PrintSections.None : string.Join(",", off);
    }
}
