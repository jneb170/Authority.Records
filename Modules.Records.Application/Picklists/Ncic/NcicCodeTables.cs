using System.Collections.Concurrent;
using System.Reflection;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Picklists.Ncic;

/// <summary>One NCIC code table the application can load into an agency's picklist.</summary>
/// <param name="PicklistType">The picklist the codes go into (see <see cref="PicklistTypes"/>).</param>
/// <param name="NcicField">The NCIC field the codes belong to, such as VMA for vehicle make.</param>
/// <param name="Title">The table's name as the NCIC Code Manual gives it.</param>
public sealed record NcicCodeTable(string PicklistType, string NcicField, string Title)
{
    /// <summary>The table's codes in published order: Value is the NCIC code, Label its text.</summary>
    public IReadOnlyList<(string Value, string Label)> Codes => NcicCodeTables.CodesFor(PicklistType);
}

/// <summary>
/// The NCIC code tables embedded in the application, taken from the FBI's NCIC code values as
/// NIEM publishes them (<see cref="SourceRelease"/>, Creative Commons Attribution 4.0; see
/// <c>THIRD-PARTY-NOTICES.md</c>). <c>scripts/ncic-codes/extract_niem_ncic.py</c> writes the
/// files under <c>Data</c>; its header lists the small changes made to the published text.
/// <para>
/// NIEM is a public copy and lags the FBI's technical updates. The agency's current NCIC Code
/// Manual, from its CJIS Systems Agency, is the authority, so the import adds codes and never
/// removes or relabels what an agency already has.
/// </para>
/// <para>
/// Not loaded from here, on purpose: state and country (NCIC uses NB for Nebraska, GM for Guam
/// and CD for Canada, where the picklists hold postal and ISO codes, so loading would put two
/// Nebraskas side by side; they need a code conversion first), scars, marks and tattoos (NCIC
/// SMT codes combine the type and the body location, which the picklists hold separately) and
/// vehicle model (NIEM publishes model codes without the make each belongs to).
/// </para>
/// </summary>
public static class NcicCodeTables
{
    public const string SourceName = "NIEM NCIC code list (xsd/codes/ncic.xsd)";
    public const string SourceRelease = "NIEM 6.0 (niemopen/niem-model 6.0-ps02, commit d6e74ac, 2025-04-29)";
    /// <summary>The release in a few words, for screens.</summary>
    public const string SourceSummary = "NIEM 6.0 (April 2025)";
    public const string SourceUrl = "https://github.com/niemopen/niem-model";
    public const string Licence = "Creative Commons Attribution 4.0";

    private const string ResourcePrefix = "Modules.Records.Application.NcicCodeTables.";
    private const string Header = "value\tlabel";

    /// <summary>Every table, in the order the picklist pages list them.</summary>
    public static readonly IReadOnlyList<NcicCodeTable> All =
    [
        new(PicklistTypes.Sex,          "SEX", "Sex"),
        new(PicklistTypes.Race,         "RAC", "Race"),
        new(PicklistTypes.Ethnicity,    "ETN", "Ethnicity"),
        new(PicklistTypes.HairColor,    "HAI", "Hair colour"),
        new(PicklistTypes.EyeColor,     "EYE", "Eye colour"),
        new(PicklistTypes.SkinTone,     "SKN", "Skin tone"),
        new(PicklistTypes.VehicleColor, "VCO", "Vehicle colour"),
        new(PicklistTypes.VehicleMake,  "VMA", "Vehicle make and brand name"),
        new(PicklistTypes.VehicleStyle, "VST", "Vehicle style"),
        new(PicklistTypes.PlateType,    "LIT", "Licence plate type"),
        new(PicklistTypes.GunType,      "TYP", "Gun type"),
        new(PicklistTypes.GunMake,      "MAK", "Gun make"),
        new(PicklistTypes.ArticleType,  "TYP", "Article type"),
    ];

    private static readonly ConcurrentDictionary<string, IReadOnlyList<(string Value, string Label)>> Cache = new();

    /// <summary>The table for a picklist type, or null when there is none.</summary>
    public static NcicCodeTable? For(string picklistType) =>
        All.FirstOrDefault(t => t.PicklistType == picklistType);

    internal static IReadOnlyList<(string Value, string Label)> CodesFor(string picklistType) =>
        Cache.GetOrAdd(picklistType, Read);

    private static IReadOnlyList<(string Value, string Label)> Read(string picklistType)
    {
        var resource = ResourcePrefix + picklistType + ".tsv";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"The embedded resource {resource} is missing.");
        using var reader = new StreamReader(stream);

        var codes = new List<(string, string)>();
        var sawHeader = false;
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith('#') || line.Length == 0)
                continue;
            if (!sawHeader)
            {
                if (line != Header)
                    throw new InvalidOperationException($"{resource} does not have the expected header.");
                sawHeader = true;
                continue;
            }

            var tab = line.IndexOf('\t');
            if (tab <= 0 || tab == line.Length - 1)
                throw new InvalidOperationException($"{resource} has a malformed line: {line}");
            codes.Add((line[..tab], line[(tab + 1)..]));
        }

        return codes;
    }
}
