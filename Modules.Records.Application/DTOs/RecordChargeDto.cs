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
    /// <summary>What an arrest says of the charge (post-MVP item 5); null on a citation's or an incident's charge.</summary>
    public ArrestChargeLineDto? ArrestLine { get; init; }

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

/// <summary>One charge line of an arrest: what the arrest says of the catalog charge.</summary>
/// <param name="LineId">Names the line in a save of the arrest's charges and in its tracking numbers.</param>
/// <param name="Sequence">Its place on the arrest, from 1; null on a line from before charges were ordered.</param>
/// <param name="FamilyViolence">Null when it was not answered.</param>
public sealed record ArrestChargeLineDto(Guid LineId, int? Sequence, int Counts, DateOnly? OffenseDate, bool? FamilyViolence);
