using Modules.Records.Domain.Common;

namespace Modules.Records.Application.DTOs;

public sealed record ChargeDto(
    Guid Id,
    Guid JurisdictionId,
    Guid AgencyId,
    string OffenseName,
    string UcrCategory,
    string NibrsGroup,
    string CrimeAgainst,
    string UcrCode,
    string ChargeLevel,
    string? StateClass,
    bool IsCitationEligible,
    bool IsActive,
    OffenseLevel? OffenseLevel = null,
    string? StatuteCode = null,
    string? StatuteCitation = null,
    string? DpsOffenseCode = null,
    DateOnly? EffectiveFrom = null,
    DateOnly? EffectiveTo = null,
    int? DpsListVersion = null)
{
    public bool IsAgencyDefined => DpsListVersion is null;

    /// <summary>"Felony, 2nd degree", "Class B misdemeanor", or the legacy level text.</summary>
    public string LevelLabel => ChargeLabels.Level(OffenseLevel, ChargeLevel, StateClass);

    /// <summary>"PC 30.02(c)(2)", or null when the row has no statute.</summary>
    public string? StatuteLabel => ChargeLabels.Statute(StatuteCode, StatuteCitation);
}

public static class ChargeLabels
{
    public static string Level(OffenseLevel? level, string chargeLevel, string? stateClass) =>
        level?.Label()
        ?? (string.IsNullOrWhiteSpace(stateClass) ? chargeLevel : $"{chargeLevel}, {stateClass}");

    public static string? Statute(string? statuteCode, string? statuteCitation) =>
        string.IsNullOrWhiteSpace(statuteCitation) && string.IsNullOrWhiteSpace(statuteCode)
            ? null
            : $"{statuteCode} {statuteCitation}".Trim();
}
