namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// The order in which an agency ranks the drug types it seized (roadmap 1.10N, D7; setting
/// <see cref="ConfigurationKeys.NibrsDrugPriority"/>). Past three drug entries the FBI reports "the two most important
/// drugs (as determined by the reporting agency based on the quantity, value, and deadliness)" and X in the third
/// occurrence of DE 20; the two are the first entries in this order, after the incident's own choice
/// (<see cref="Entities.Incident.NibrsDrugPriority"/>). The setting lists the seventeen reportable DE 20 codes, A to P
/// and U, each once; X is not a drug type of its own.
/// </summary>
public static class NibrsDrugPriorities
{
    /// <summary>The DE 20 codes a drug line can hold and the setting ranks: A to P and U (X is the projection's).</summary>
    public static readonly IReadOnlyList<string> ReportableCodes =
        ["A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M", "N", "O", "P", NibrsCodes.DrugUnknown];

    /// <summary>
    /// The national default: heroin and other narcotics first, then crack, cocaine, amphetamines and the other drugs by
    /// how deadly they are, hashish and marijuana last before an unknown type.
    /// </summary>
    public static readonly IReadOnlyList<string> National =
        ["D", "H", "A", "B", "L", "F", "G", "J", "I", "K", "M", "N", "O", "P", "C", "E", NibrsCodes.DrugUnknown];

    /// <summary>
    /// The default where the state has the Texas DPS addendum: as <see cref="National"/>, with P third, because DPS lists
    /// synthetic narcotics such as fentanyl under P (the FBI's P is antidepressants, tranquilizers and steroids).
    /// </summary>
    public static readonly IReadOnlyList<string> Texas =
        ["D", "H", "P", "A", "B", "L", "F", "G", "J", "I", "K", "M", "N", "O", "C", "E", NibrsCodes.DrugUnknown];

    /// <summary>At most this many drug types are chosen on an incident: the two DE 20 occurrences before X.</summary>
    public const int MaxIncidentChoice = 2;

    /// <summary>The stored form: the codes separated by commas.</summary>
    public static string Join(IEnumerable<string> codes) => string.Join(',', codes);

    /// <summary>
    /// Reads an order: the seventeen reportable codes, each once, separated by commas, semicolons or spaces, in any case.
    /// Returns false with a message for anything else.
    /// </summary>
    public static bool TryParse(string? value, out IReadOnlyList<string> order, out string? error)
    {
        order = [];
        var codes = (value ?? string.Empty)
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => c.ToUpperInvariant())
            .ToList();

        if (codes.FirstOrDefault(c => !ReportableCodes.Contains(c)) is { } invalid)
        {
            error = $"\"{invalid}\" is not a drug type: use the NIBRS codes A to P and U.";
            return false;
        }

        if (codes.GroupBy(c => c, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            error = $"{twice.Key} is listed more than once.";
            return false;
        }

        var missing = ReportableCodes.Where(c => !codes.Contains(c)).ToList();
        if (missing.Count > 0)
        {
            error = $"List every drug type once, A to P and U; missing: {string.Join(", ", missing)}.";
            return false;
        }

        order = codes;
        error = null;
        return true;
    }

    /// <summary>The stored form of a valid order ("D,H,A,..."), or null when it does not parse.</summary>
    public static string? Canonical(string? value) => TryParse(value, out var order, out _) ? Join(order) : null;

    /// <summary>The agency's order: the setting when it parses, otherwise the state's default.</summary>
    public static IReadOnlyList<string> FromConfigValue(string? value, StateProfile state) =>
        value is not null && TryParse(value, out var order, out _) ? order : state.DefaultNibrsDrugPriority;

    /// <summary>
    /// The order the projection ranks drug entries by (D7): the incident's choice first, in its order, then the agency's
    /// order without those codes. A code the agency's order lacks (it never does once parsed) ranks after the rest.
    /// </summary>
    public static IReadOnlyList<string> Effective(IReadOnlyList<string> incidentChoice, IReadOnlyList<string> agencyOrder) =>
        incidentChoice.Concat(agencyOrder.Where(c => !incidentChoice.Contains(c))).ToList();
}
