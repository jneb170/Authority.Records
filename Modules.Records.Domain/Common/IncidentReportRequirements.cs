using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Common;

/// <summary>
/// What an incident report must contain before it leaves Draft, and again before it is closed
/// (issue #123). Each agency chooses the list with <see cref="ConfigurationKeys.IncidentRequiredFields"/>;
/// <see cref="Default"/> applies when the setting is unset. The same check decides what the
/// incident page offers and what the Open and Close commands accept.
/// </summary>
public static class IncidentReportRequirements
{
    public const string OccurredOn  = "OccurredOn";
    public const string Location    = "Location";
    public const string Description = "Description";
    public const string Narrative   = "Narrative";
    public const string Charge      = "Charge";

    /// <summary>
    /// The family violence section (post-MVP item 7), on a report that shows signs of family violence or says it is: whether it is, who
    /// the victims are, and that each was given the written notice or why not.
    /// </summary>
    public const string FamilyViolence = "FamilyViolence";

    /// <summary>Setting value that requires nothing.</summary>
    public const string None = "None";

    public static readonly IReadOnlyList<string> All = [OccurredOn, Location, Description, Narrative, Charge, FamilyViolence];

    /// <summary>
    /// Occurred time, location and a narrative. A charge is not required by default because
    /// agencies take reports with no offense (collisions, welfare checks, found property);
    /// an agency that wants one switches it on. This is every state's default; <see cref="DefaultFor"/> adds what one state's law asks.
    /// </summary>
    public static readonly IReadOnlyList<string> Default = [OccurredOn, Location, Narrative];

    private static readonly IReadOnlyList<string> DefaultWithFamilyViolence = [.. Default, FamilyViolence];

    /// <summary>
    /// The list of an agency in <paramref name="state"/> that has chosen none: the family violence section too where the state's law has an
    /// officer write it (<see cref="StateProfile.RequiresFamilyViolenceSection"/>; the owner's ruling of 23 December 2026). It is owed only by
    /// a report that shows signs of family violence.
    /// </summary>
    public static IReadOnlyList<string> DefaultFor(StateProfile state) =>
        state.RequiresFamilyViolenceSection ? DefaultWithFamilyViolence : Default;

    public static string Label(string code) => code switch
    {
        OccurredOn  => "the occurred date and time",
        Location    => "a location",
        Description => "a description",
        Narrative   => "a narrative",
        Charge      => "a charge",
        FamilyViolence => "the family violence section, with the notice to each victim",
        _           => code,
    };

    /// <summary>
    /// Parses a comma-separated list of codes, or <see cref="None"/>. Codes are matched without
    /// regard to case and returned in <see cref="All"/> order.
    /// </summary>
    public static bool TryParse(string? value, out IReadOnlyList<string> codes, out string? error)
    {
        codes = [];
        error = null;

        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            error = $"Give a comma-separated list of {string.Join(", ", All)}, or {None}.";
            return false;
        }

        if (string.Equals(trimmed, None, StringComparison.OrdinalIgnoreCase))
            return true;

        var parsed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in trimmed.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var code = All.FirstOrDefault(c => string.Equals(c, part, StringComparison.OrdinalIgnoreCase));
            if (code is null)
            {
                error = $"'{part}' is not a known field. Use {string.Join(", ", All)}, or {None}.";
                return false;
            }
            parsed.Add(code);
        }

        codes = All.Where(parsed.Contains).ToList();
        return true;
    }

    /// <summary>The agency's list, or its state's (<see cref="DefaultFor"/>) when the value is unset or invalid.</summary>
    public static IReadOnlyList<string> FromSetting(string? value, StateProfile state) =>
        value is not null && TryParse(value, out var codes, out _) ? codes : DefaultFor(state);

    public static IReadOnlyList<string> Missing(IEnumerable<string> required, IncidentReportFacts facts) =>
        required.Where(code => !IsPresent(code, facts)).ToList();

    /// <summary>Throws when something required is missing. <paramref name="action"/> is "open" or "close".</summary>
    public static void EnsureComplete(IEnumerable<string> required, IncidentReportFacts facts, string action)
    {
        var missing = Missing(required, facts);
        if (missing.Count == 0)
            return;

        throw new DomainException(
            "incident.incomplete",
            $"Before you {action} this incident, add {JoinLabels(missing)}.");
    }

    /// <summary>"a, b and c".</summary>
    public static string JoinLabels(IReadOnlyList<string> codes)
    {
        var labels = codes.Select(Label).ToList();
        return labels.Count switch
        {
            0 => string.Empty,
            1 => labels[0],
            _ => string.Join(", ", labels.Take(labels.Count - 1)) + " and " + labels[^1],
        };
    }

    private static bool IsPresent(string code, IncidentReportFacts facts) => code switch
    {
        OccurredOn  => facts.HasOccurredOn,
        Location    => facts.HasLocation,
        Description => facts.HasDescription,
        Narrative   => facts.WrittenNarrativeCount > 0,
        Charge      => facts.ChargeCount > 0,
        FamilyViolence => !facts.FamilyViolenceIncomplete,
        _           => true,
    };
}

/// <summary>
/// What an incident report contains, for <see cref="IncidentReportRequirements"/>.
/// <paramref name="WrittenNarrativeCount"/> counts narratives with text, not empty ones.
/// <paramref name="FamilyViolenceIncomplete"/> is true where the report's family violence section is owed and not filled in.
/// </summary>
public sealed record IncidentReportFacts(
    bool HasOccurredOn,
    bool HasLocation,
    bool HasDescription,
    int WrittenNarrativeCount,
    int ChargeCount,
    bool FamilyViolenceIncomplete = false);
