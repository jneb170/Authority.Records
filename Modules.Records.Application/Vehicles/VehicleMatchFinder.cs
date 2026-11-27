using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Vehicles;

/// <summary>A scored candidate, before it becomes a DTO.</summary>
internal sealed record ScoredVehicleCandidate(VehicleReadModel Candidate, VehicleMatchResult Result)
{
    /// <summary>The candidate's plates not removed, current and past, as the finder read them.</summary>
    public IReadOnlyList<string> PlateNumbers { get; init; } = [];

    /// <summary>Whether the evidence includes a plate.</summary>
    public bool HasPlateEvidence => Result.Evidence.Any(e => PlateEvidence.Contains(e));

    private static readonly MatchEvidence[] PlateEvidence =
    [
        VehicleMatchEvidence.SamePlateCurrent, VehicleMatchEvidence.SamePlatePast,
        VehicleMatchEvidence.SamePlateNoState, VehicleMatchEvidence.SameDealerPlate
    ];

    /// <summary>Same conforming VIN (D10's VIN rule).</summary>
    public bool HasSameVin => Result.Evidence.Contains(VehicleMatchEvidence.SameVin);

    /// <summary>A make or model year that says this is not the same vehicle.</summary>
    public bool IsContradicted => Result.Evidence.Any(e => e.Strength == MatchStrength.Conflict);
}

/// <summary>
/// Finds the vehicles in the jurisdiction that may be the vehicle described (roadmap 1.9, D11). It narrows the
/// index with indexed lookups on the VIN, its look-alike key, the owner-applied number and the plate numbers,
/// scores what it finds with <see cref="VehicleMatcher"/> and ranks it. Every read goes through the vehicle read
/// model's filters, so another agency's unidentified vehicles and deleted vehicles are never candidates; plates
/// are read only for vehicles the read model returned, and never a removed one.
/// </summary>
internal sealed class VehicleMatchFinder
{
    /// <summary>The most rows read for scoring.</summary>
    internal const int MaxCandidatesRead = 500;

    /// <summary>The most candidates returned.</summary>
    internal const int MaxCandidatesReturned = 10;

    private readonly IApplicationDbContext _db;

    public VehicleMatchFinder(IApplicationDbContext db) => _db = db;

    public static VehicleMatchProfile ProfileOf(Vehicle vehicle) => new()
    {
        IsIdentified = vehicle.IsIdentified,
        Vin = vehicle.VinState == VehicleVinStates.Known ? vehicle.Vin : null,
        OwnerAppliedNumber = vehicle.OwnerAppliedNumber,
        MakeCode = vehicle.MakeCode,
        ModelYear = vehicle.ModelYear,
        Plates = vehicle.Plates
            .Where(p => !p.IsRemoved)
            .Select(p => new VehicleMatchPlate(p.Number, p.StateCode, p.IsCurrent, p.PlateTypeCode))
            .ToList()
    };

    public async Task<IReadOnlyList<ScoredVehicleCandidate>> FindAsync(
        Guid jurisdictionId, VehicleMatchProfile probe, Guid? excludeVehicleId, CancellationToken cancellationToken)
    {
        if (!probe.IsIdentified)
            return [];

        var vin = string.IsNullOrEmpty(probe.Vin) ? null : probe.Vin;
        var vinLookAlike = vin is not null && vin.Length >= VehicleMatcher.UncheckedVinMinLength
            ? VehicleNumbers.LookAlikeKey(vin) : null;
        var oan = Matchable(probe.OwnerAppliedNumber);
        var plateNumbers = probe.Plates.Select(p => Matchable(p.Number)).OfType<string>().Distinct().ToList();
        if (vin is null && oan is null && plateNumbers.Count == 0)
            return [];

        var byPlate = _db.VehiclePlates
            .Where(p => p.JurisdictionId == jurisdictionId && p.RemovedAtUtc == null && plateNumbers.Contains(p.Number))
            .Select(p => p.VehicleId);

        var rows = await _db.VehicleReadModels
            .AsNoTracking()
            .Where(r => r.JurisdictionId == jurisdictionId && r.IsIdentified)
            .Where(r => excludeVehicleId == null || r.Id != excludeVehicleId)
            .Where(r => (vin != null && (r.Vin == vin || (vinLookAlike != null && r.VinLookAlikeKey == vinLookAlike)))
                     || (oan != null && r.OwnerAppliedNumber == oan)
                     || (plateNumbers.Count > 0 && byPlate.Contains(r.Id)))
            // A same-VIN or same owner-applied number row is read first, so a plate shared by many vehicles (a
            // dealer plate) cannot push it past the cap and let a VIN already indexed through D10 unseen.
            .OrderByDescending(r => vin != null && r.Vin == vin ? 2 : oan != null && r.OwnerAppliedNumber == oan ? 1 : 0)
            .ThenByDescending(r => r.RecordNumber)
            .Take(MaxCandidatesRead)
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
            return [];

        var ids = rows.Select(r => r.Id).ToList();
        var plates = (await _db.VehiclePlates
                .AsNoTracking()
                .Where(p => p.JurisdictionId == jurisdictionId && p.RemovedAtUtc == null && ids.Contains(p.VehicleId))
                .Select(p => new { p.VehicleId, p.Number, p.StateCode, p.ToDate, p.PlateTypeCode })
                .ToListAsync(cancellationToken))
            .ToLookup(p => p.VehicleId, p => new VehicleMatchPlate(p.Number, p.StateCode, p.ToDate is null, p.PlateTypeCode));

        return rows
            .Select(r => new ScoredVehicleCandidate(r, VehicleMatcher.Compare(probe, new VehicleMatchProfile
            {
                IsIdentified = r.IsIdentified,
                Vin = r.VinState == VehicleVinStates.Known ? r.Vin : null,
                OwnerAppliedNumber = r.OwnerAppliedNumber,
                MakeCode = r.MakeCode,
                ModelYear = r.ModelYear,
                Plates = plates[r.Id].ToList()
            }))
            {
                PlateNumbers = plates[r.Id].Select(p => p.Number).ToList()
            })
            .Where(s => s.Result.IsCandidate)
            // Strength first: a cross-reference with another VIN can score as high as a strong match but is only supporting.
            .OrderByDescending(s => s.Result.Strength)
            .ThenByDescending(s => s.Result.Score)
            .ThenByDescending(s => s.Candidate.RecordNumber)
            .ToList();
    }

    public static async Task<IReadOnlyList<VehicleMatchCandidateDto>> ToDtosAsync(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        ICaseAssigneeDirectory directory,
        IEnumerable<ScoredVehicleCandidate> scored,
        CancellationToken cancellationToken,
        int max = MaxCandidatesReturned)
    {
        var list = scored.Take(max).ToList();
        var labels = await VehicleRules.LabelsAsync(db, tenantProvider,
            list.SelectMany(s => new (string, string?)[]
            {
                (PicklistTypes.VehicleMake, s.Candidate.MakeCode), (PicklistTypes.VehicleColor, s.Candidate.PrimaryColorCode)
            }),
            cancellationToken);

        var candidates = list.Select(s => new VehicleMatchCandidateDto(
            s.Candidate.Id,
            s.Candidate.RecordNumber,
            s.Candidate.ModelYear,
            s.Candidate.MakeCode,
            labels(PicklistTypes.VehicleMake, s.Candidate.MakeCode),
            s.Candidate.Model,
            s.Candidate.StyleCode,
            s.Candidate.PrimaryColorCode,
            labels(PicklistTypes.VehicleColor, s.Candidate.PrimaryColorCode),
            s.Candidate.VehicleTypeCode,
            s.Result.Score,
            s.Result.Strength,
            s.IsContradicted,
            s.Result.Evidence.Select(MatchEvidenceDto.From).ToList())).ToList();

        // Every list of matches carries the notices other agencies let be known (D7): on a search, on cross-references,
        // on a save's or a plate record's result and on a refusal alike, so none shows a stolen vehicle without its notice.
        return await VehicleStatusNotices.WithNoticesAsync(db, directory, candidates, tenantProvider.GetAgencyId(), cancellationToken);
    }

    private static string? Matchable(string? normalized) =>
        normalized is not null && normalized.Length >= VehicleNumbers.MinimumPlateMatchLength ? normalized : null;
}
