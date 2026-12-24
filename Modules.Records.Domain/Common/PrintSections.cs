namespace Modules.Records.Domain.Common;

/// <summary>
/// The optional sections of each printed report (1.7). The front page always prints and is not listed. An agency
/// chooses which sections print by default, stored as the sections it leaves out
/// (<see cref="ConfigurationKeys.IncidentPrintSectionsOff"/> and the arrest and case equivalents), so a section added
/// later prints for every agency until it turns it off; the user can choose other sections for one print. A section the
/// viewer may not see is left out whatever is chosen.
/// </summary>
public static class PrintSections
{
    /// <summary>The front page: always printed, never a choice.</summary>
    public const string Front = "front";

    // Incident report
    public const string Persons = "persons";
    public const string Offenses = "offenses";
    public const string Property = "property";
    public const string Narratives = "narratives";
    public const string Links = "links";
    public const string Case = "case";

    /// <summary>The family violence section (post-MVP item 7), after the offenses. A report whose section is neither answered nor called for prints none.</summary>
    public const string FamilyViolence = "family-violence";

    /// <summary>
    /// The record's files, listed as an index (roadmap 1.8, D25): in the incident, arrest and case reports, after the
    /// narratives (the case's after its filings), never the files themselves.
    /// </summary>
    public const string Attachments = "attachments";

    // Arrest report (also Narratives)
    public const string Photo = "photo";
    public const string Charges = "charges";
    public const string Incidents = "incidents";

    // Case report
    public const string Screening = "screening";
    public const string Activities = "activities";
    public const string Tasks = "tasks";
    public const string Filings = "filings";

    /// <summary>The value that ticks no optional section.</summary>
    public const string None = "none";

    public static readonly IReadOnlyList<string> Incident = [Persons, Offenses, FamilyViolence, Property, Narratives, Attachments, Links, Case];
    public static readonly IReadOnlyList<string> Arrest = [Photo, Charges, Incidents, Narratives, Attachments];
    public static readonly IReadOnlyList<string> CaseReport = [Screening, Activities, Tasks, Filings, Attachments];

    public static string Label(string code) => code switch
    {
        Front => "Front page",
        Persons => "Persons",
        Offenses => "Offenses and charges",
        FamilyViolence => "Family violence",
        Property => "Property",
        Narratives => "Narratives",
        Links => "Arrests and citations",
        Case => "Case",
        Photo => "Photo",
        Charges => "Charges",
        Incidents => "Incidents",
        Screening => "Screening and solvability",
        Activities => "Activity log",
        Tasks => "Tasks",
        Filings => "Prosecutor filings",
        Attachments => "Attachments",
        _ => code,
    };

    /// <summary>
    /// Parses a comma-separated list of <paramref name="allowed"/> codes, or <see cref="None"/>. Codes match without
    /// regard to case and come back in <paramref name="allowed"/> order, without repeats.
    /// </summary>
    public static bool TryParse(string? value, IReadOnlyList<string> allowed, out IReadOnlyList<string> codes, out string? error)
    {
        codes = [];
        error = null;
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            error = $"Give a comma-separated list of {string.Join(", ", allowed)}, or {None}.";
            return false;
        }

        if (string.Equals(trimmed, None, StringComparison.OrdinalIgnoreCase))
            return true;

        var chosen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in trimmed.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var match = allowed.FirstOrDefault(a => string.Equals(a, part, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                error = $"'{part}' is not a section of this report. Use {string.Join(", ", allowed)}, or {None}.";
                return false;
            }
            chosen.Add(match);
        }

        if (chosen.Count == 0)
        {
            error = $"Give a comma-separated list of {string.Join(", ", allowed)}, or {None}.";
            return false;
        }

        codes = allowed.Where(chosen.Contains).ToArray();
        return true;
    }

    /// <summary>
    /// The agency's default sections, from its setting of the sections it leaves out: every section of
    /// <paramref name="all"/> the setting does not list, in report order. Unset or invalid leaves none out.
    /// </summary>
    public static IReadOnlyList<string> PrintedByDefault(string? leftOut, IReadOnlyList<string> all) =>
        leftOut is not null && TryParse(leftOut, all, out var off, out _) ? all.Where(code => !off.Contains(code)).ToArray() : all;
}
