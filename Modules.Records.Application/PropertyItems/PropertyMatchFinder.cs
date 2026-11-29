using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.PropertyItems;

/// <summary>A scored candidate, before it becomes a DTO.</summary>
internal sealed record ScoredPropertyCandidate(PropertyItemReadModel Candidate, PropertyMatchResult Result);

/// <summary>
/// Finds the items in the jurisdiction that may be the item described (roadmap 1.10, D8). It
/// narrows the index with indexed lookups on the normalised serial, its look-alike key and the
/// owner-applied number, scores what it finds with <see cref="PropertyMatcher"/> and ranks it.
/// Reads through the query filters, so another agency's items that cannot be told apart are never
/// candidates (and are not compared anyway).
/// </summary>
internal sealed class PropertyMatchFinder
{
    /// <summary>The most rows read for scoring.</summary>
    internal const int MaxCandidatesRead = 500;

    /// <summary>The most candidates returned.</summary>
    internal const int MaxCandidatesReturned = 10;

    private readonly IApplicationDbContext _db;

    public PropertyMatchFinder(IApplicationDbContext db) => _db = db;

    public static PropertyMatchProfile ProfileOf(PropertyItem item) => new()
    {
        PropertyDescriptionCode = item.PropertyDescriptionCode,
        IsIdentifiable = item.IsIdentifiable,
        Make = PropertyNumbers.NormalizeMake(item.Make),
        GunMakeCode = item.GunMakeCode,
        SerialNumber = item.SerialNumber,
        OwnerAppliedNumber = item.OwnerAppliedNumber
    };

    public static PropertyMatchProfile ProfileOf(PropertyItemReadModel item) => new()
    {
        PropertyDescriptionCode = item.PropertyDescriptionCode,
        IsIdentifiable = item.IsIdentifiable,
        Make = item.MakeKey,
        GunMakeCode = item.GunMakeCode,
        SerialNumber = item.SerialNumber,
        OwnerAppliedNumber = item.OwnerAppliedNumber
    };

    /// <summary>
    /// The candidates for a stored or about-to-be-stored item. An item that names a vehicle record (roadmap 1.9 D24)
    /// has none: it carries no number of its own, and its duplicate check is the vehicle index's.
    /// </summary>
    public Task<IReadOnlyList<ScoredPropertyCandidate>> FindForItemAsync(
        PropertyItem item, Guid? excludeItemId, CancellationToken cancellationToken) =>
        item.VehicleId is not null
            ? Task.FromResult<IReadOnlyList<ScoredPropertyCandidate>>([])
            : FindAsync(item.JurisdictionId, ProfileOf(item), excludeItemId, cancellationToken);

    public async Task<IReadOnlyList<ScoredPropertyCandidate>> FindAsync(
        Guid jurisdictionId, PropertyMatchProfile probe, Guid? excludeItemId, CancellationToken cancellationToken)
    {
        if (!probe.IsIdentifiable)
            return [];

        var serial = PropertyNumbers.IsMatchable(probe.SerialNumber) ? probe.SerialNumber : null;
        var lookAlike = serial is null ? null : PropertyNumbers.LookAlikeKey(serial);
        var oan = PropertyNumbers.IsMatchable(probe.OwnerAppliedNumber) ? probe.OwnerAppliedNumber : null;
        if (serial is null && oan is null)
            return [];

        var rows = await _db.PropertyItemReadModels
            .AsNoTracking()
            .Where(r => r.JurisdictionId == jurisdictionId && r.IsIdentifiable)
            // An item that names a vehicle is never a candidate (D24); it holds no number of its own anyway.
            .Where(r => r.VehicleId == null)
            .Where(r => excludeItemId == null || r.Id != excludeItemId)
            .Where(r => (serial != null && (r.SerialNumber == serial || r.SerialLookAlikeKey == lookAlike))
                     || (oan != null && r.OwnerAppliedNumber == oan))
            .OrderByDescending(r => r.RecordNumber)
            .Take(MaxCandidatesRead)
            .ToListAsync(cancellationToken);

        return rows
            .Select(r => new ScoredPropertyCandidate(r, PropertyMatcher.Compare(probe, ProfileOf(r))))
            .Where(s => s.Result.IsCandidate)
            .OrderByDescending(s => s.Result.Score)
            .ThenByDescending(s => s.Candidate.RecordNumber)
            .ToList();
    }

    public static PropertyMatchCandidateDto ToDto(ScoredPropertyCandidate scored) => new(
        scored.Candidate.Id,
        scored.Candidate.RecordNumber,
        scored.Candidate.PropertyDescriptionCode,
        PropertyItemRules.DescriptionLabel(scored.Candidate.PropertyDescriptionCode),
        scored.Candidate.Make,
        scored.Candidate.Model,
        scored.Result.Score,
        scored.Result.Strength,
        scored.Result.Evidence.Any(e => e.Strength == MatchStrength.Conflict),
        scored.Result.Evidence.Select(MatchEvidenceDto.From).ToList(),
        []);
}
