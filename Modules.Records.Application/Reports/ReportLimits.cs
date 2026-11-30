namespace Modules.Records.Application.Reports;

/// <summary>
/// Limits fixed in code, not agency settings (roadmap 1.21, D34): a report over them is refused, never cut short.
/// </summary>
public static class ReportLimits
{
    /// <summary>The longest period one run may cover, in years.</summary>
    public const int MaxPeriodYears = 10;

    /// <summary>
    /// The most areas, codes and units one run may name. Small enough that the run's audit row keeps every parameter whole
    /// (D30): the criteria a row keeps are cut to a note of their length past 4,000 characters, and to 50 items a list.
    /// </summary>
    public const int MaxAreas = 30;

    /// <inheritdoc cref="MaxAreas"/>
    public const int MaxCodes = 50;

    /// <inheritdoc cref="MaxAreas"/>
    public const int MaxOwningUnits = 20;

    /// <summary>The longest area name: a ZIP code or a city (D6).</summary>
    public const int MaxAreaLength = 40;

    /// <summary>The longest code: a NIBRS offense code, a charge's code, or a DPS offense code (D44).</summary>
    public const int MaxCodeLength = 20;
}
