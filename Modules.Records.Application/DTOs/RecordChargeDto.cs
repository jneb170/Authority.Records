using Modules.Records.Domain.Common;

namespace Modules.Records.Application.DTOs;

public sealed record RecordChargeDto(
    Guid ChargeId,
    string OffenseName,
    string UcrCode,
    string ChargeLevel,
    string? StateClass,
    bool IsCitationEligible,
    bool IsActive,
    DateTime LinkedAtUtc,
    OffenseLevel? OffenseLevel = null,
    string? StatuteCode = null,
    string? StatuteCitation = null,
    string? DpsOffenseCode = null)
{
    public string LevelLabel => ChargeLabels.Level(OffenseLevel, ChargeLevel, StateClass);

    public string? StatuteLabel => ChargeLabels.Statute(StatuteCode, StatuteCitation);

    public static RecordChargeDto FromCharge(ChargeDto charge, DateTime linkedAtUtc) =>
        new(
            charge.Id,
            charge.OffenseName,
            charge.UcrCode,
            charge.ChargeLevel,
            charge.StateClass,
            charge.IsCitationEligible,
            charge.IsActive,
            linkedAtUtc,
            charge.OffenseLevel,
            charge.StatuteCode,
            charge.StatuteCitation,
            charge.DpsOffenseCode);
}
