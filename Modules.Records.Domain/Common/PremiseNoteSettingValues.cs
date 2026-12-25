namespace Modules.Records.Domain.Common;

/// <summary>Where a premise hazard note was learned (roadmap 1.12, D17): fixed codes, since a source report is asked for with one of them.</summary>
public static class PremiseNoteSources
{
    /// <summary>A report of the agency, which the note names: one that names none lost it to a court order.</summary>
    public const string Report = "Report";

    /// <summary>What an officer saw or was told there.</summary>
    public const string Officer = "Officer";

    /// <summary>The owner or whoever keeps the premises.</summary>
    public const string Owner = "Owner";

    public const string Other = "Other";

    public static readonly IReadOnlyList<string> All = [Report, Officer, Owner, Other];

    /// <summary>The code as it is kept, or null when it is none of them.</summary>
    public static string? Find(string? code) =>
        All.FirstOrDefault(known => string.Equals(known, code?.Trim(), StringComparison.OrdinalIgnoreCase));
}
