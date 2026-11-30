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
    string? DpsOffenseCode = null,
    NibrsMappingKind? NibrsMappingKind = null,
    string? NibrsCandidateCodes = null)
{
    public string LevelLabel => ChargeLabels.Level(OffenseLevel, ChargeLevel, StateClass);

    public string? StatuteLabel => ChargeLabels.Statute(StatuteCode, StatuteCitation);

    /// <summary>False for a row that cites no statute (see <see cref="ChargeDto.CitesStatute"/>).</summary>
    public bool CitesStatute => Charges.ChargeStatutes.Cites(StatuteCode, StatuteCitation);

    public string? NibrsLabel => ChargeLabels.Nibrs(UcrCode, NibrsMappingKind, NibrsCandidateCodes);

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
            charge.DpsOffenseCode,
            charge.NibrsMappingKind,
            charge.NibrsCandidateCodes);
}
