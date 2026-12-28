using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Vehicles;

/// <summary>
/// Stops a vehicle create, or a save that sets or changes a VIN, while strong candidates have not been reviewed,
/// a reason the agency asks for is missing, or the VIN is already another vehicle's and nothing contradicts it
/// (roadmap 1.9, D10). The message names record numbers only, never a VIN, plate or owner-applied number.
/// </summary>
public sealed class PossibleDuplicateVehicleException : Exception, IAuditSubjects
{
    public PossibleDuplicateVehicleException(
        IReadOnlyList<VehicleMatchCandidateDto> matches, bool reasonRequired, bool reasonMissing, bool vinIndexed, bool blocked)
        : base(BuildMessage(matches, reasonMissing, blocked))
    {
        Matches = matches;
        ReasonRequired = reasonRequired;
        ReasonMissing = reasonMissing;
        VinIndexed = vinIndexed;
        Blocked = blocked;
    }

    /// <summary>The candidates the user has to review; when <see cref="Blocked"/>, the vehicles that already have the VIN.</summary>
    public IReadOnlyList<VehicleMatchCandidateDto> Matches { get; }

    /// <summary>A reason is needed to save past these matches.</summary>
    public bool ReasonRequired { get; }

    /// <summary>Every candidate was reviewed, but the reason was missing.</summary>
    public bool ReasonMissing { get; }

    /// <summary>Another vehicle has the same conforming VIN.</summary>
    public bool VinIndexed { get; }

    /// <summary>The agency refuses a second vehicle with this VIN: use the existing one. No reason overrides it.</summary>
    public bool Blocked { get; }

    /// <summary>The vehicles the check showed the caller, for the refused command's audit row (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => Matches.Select(m => m.GetAuditSubject());

    private static string BuildMessage(IReadOnlyList<VehicleMatchCandidateDto> matches, bool reasonMissing, bool blocked)
    {
        var numbers = string.Join(", ", matches.Select(m => $"No. {m.RecordNumber}"));
        if (blocked)
            return $"This VIN is already on vehicle {numbers}, and nothing sets the two apart. Use that vehicle rather than keep two records of one vehicle.";
        return reasonMissing
            ? $"Give a reason for saving this vehicle although it matches vehicle {numbers}."
            : $"This vehicle may already be in the vehicle index as vehicle {numbers}. Check each one, then use it or confirm this is a different vehicle.";
    }
}

/// <summary>D10 on a create or a VIN change: the two duplicate settings applied to the scored candidates.</summary>
internal static class VehicleDuplicateCheck
{
    /// <summary>
    /// Under <see cref="VehicleDuplicateVinMatchModes.Block"/>, a candidate with the same conforming VIN and nothing
    /// contradicting it refuses the save outright. Any other same-VIN candidate needs the user to review it and give
    /// a reason, whatever <see cref="ConfigurationKeys.VehicleDuplicateMatch"/> says. Otherwise, under Confirm or
    /// RequireReason, a strong or better candidate the user has not reviewed stops the save, and so does a missing
    /// reason under RequireReason; under Advise nothing stops it, but saving past a strong candidate is audited all
    /// the same. A candidate that has appeared since the user looked (another user's entry) is shown before anything
    /// is saved. Returns the strong candidates saved past, for the audit entry.
    /// </summary>
    public static async Task<VehicleDuplicateCheckResult> CheckAsync(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        ICaseAssigneeDirectory directory,
        VehicleSettings settings,
        IReadOnlyList<ScoredVehicleCandidate> scored,
        IReadOnlyList<Guid>? reviewedIds,
        string? reason,
        CancellationToken cancellationToken)
    {
        var sameVin = scored.Where(s => s.HasSameVin).ToList();
        if (settings.DuplicateVinMatch == VehicleDuplicateVinMatchModes.Block && sameVin.Any(s => !s.IsContradicted))
        {
            var existing = await VehicleMatchFinder.ToDtosAsync(db, tenantProvider, directory, sameVin.Where(s => !s.IsContradicted), cancellationToken);
            throw new PossibleDuplicateVehicleException(existing, reasonRequired: false, reasonMissing: false, vinIndexed: true, blocked: true);
        }

        // Every gated candidate is shown, reviewed and audited (up to as many as a save may name as reviewed), not
        // only the first page of cross-references, so none is saved past unseen. Past that many, the strongest are
        // shown, and the audit entry says how many there were in all.
        var allGated = sameVin.Concat(scored.Where(s => !s.HasSameVin && s.Result.Strength >= MatchStrength.Strong)).ToList();
        var gated = await VehicleMatchFinder.ToDtosAsync(db, tenantProvider, directory, allGated, cancellationToken,
            max: Commands.VehicleCommandSupport.MaxReviewedMatches);
        if (gated.Count == 0)
            return VehicleDuplicateCheckResult.None;
        var result = new VehicleDuplicateCheckResult(gated, allGated.Count);

        var vinRule = sameVin.Count > 0;
        if (settings.DuplicateMatch == VehicleDuplicateMatchModes.Advise && !vinRule)
            return result; // saved at once, and audited as saved past these matches

        var reasonRequired = vinRule || settings.DuplicateMatch == VehicleDuplicateMatchModes.RequireReason;
        var reviewed = reviewedIds ?? [];
        if (gated.Any(m => !reviewed.Contains(m.VehicleId)))
            throw new PossibleDuplicateVehicleException(gated, reasonRequired, reasonMissing: false, vinIndexed: vinRule, blocked: false);

        if (reasonRequired && string.IsNullOrWhiteSpace(reason))
            throw new PossibleDuplicateVehicleException(gated, reasonRequired, reasonMissing: true, vinIndexed: vinRule, blocked: false);

        return result;
    }
}

/// <summary>
/// The strong candidates a save went past (as many as a save may name as reviewed, strongest first), and how many
/// there were in all.
/// </summary>
internal sealed record VehicleDuplicateCheckResult(IReadOnlyList<VehicleMatchCandidateDto> SavedPast, int MatchCount)
{
    public static VehicleDuplicateCheckResult None { get; } = new([], 0);
}

/// <summary>
/// Records that a vehicle was created, given a VIN, or given a make or year that a VIN rule applies to, although it
/// matched strong candidates: which ones, on what evidence (codes only, never a number), how many there were and the
/// reason given. Under Advise the save went ahead without showing them first. A shared record's history, so no agency
/// on the row, as for names and property: a vehicle with nothing to match on is never compared.
/// </summary>
public static class VehicleDuplicateOverrideAudit
{
    public const int ReasonMaxLength = 500;
    public const string EventType = "VehicleSavedDespiteMatches";
    public const string ActionType = "SavedDespiteMatches";
    public const string Message =
        "Vehicle saved although it matched existing vehicles in the index.";

    internal static void Add(
        IApplicationDbContext db,
        ITenantProvider tenantProvider,
        Vehicle vehicle,
        string action,
        VehicleDuplicateCheckResult check,
        string? reason)
    {
        if (check.SavedPast.Count == 0)
            return;
        db.AuditLogReadModels.Add(Row(
            vehicle.Id, vehicle.Version, vehicle.JurisdictionId, action,
            check.SavedPast.Select(m => new Other(m.VehicleId, m.RecordNumber, m.Evidence.Select(e => e.Code).ToList())).ToList(),
            check.MatchCount, reason, tenantProvider.GetUserId()));
    }

    /// <summary>A vehicle the saved one went past: its record, and the evidence as codes, never a number.</summary>
    internal sealed record Other(Guid VehicleId, long RecordNumber, IReadOnlyList<string> Evidence);

    /// <summary>The row itself, for a vehicle and the vehicles it went past, however they were found.</summary>
    internal static AuditLogReadModel Row(
        Guid vehicleId, long vehicleVersion, Guid jurisdictionId, string action, IReadOnlyList<Other> matches, int matchCount, string? reason, Guid userId) =>
        AuditLogReadModel.Create(
            id: Guid.NewGuid(),
            eventId: Guid.NewGuid(),
            eventType: EventType,
            severity: "Information",
            occurredOnUtc: DateTime.UtcNow,
            jurisdictionId: jurisdictionId,
            aggregateId: vehicleId,
            aggregateVersion: vehicleVersion,
            recordType: "Vehicle",
            actionType: ActionType,
            userId: userId == Guid.Empty ? null : userId,
            message: Message,
            payload: JsonSerializer.Serialize(new
            {
                VehicleId = vehicleId,
                Action = action,
                Matches = matches.Select(m => new { m.VehicleId, m.RecordNumber, m.Evidence }).ToList(),
                MatchCount = matchCount,
                Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim()
            }),
            agencyId: null);

    /// <summary>The <c>Action</c> values in the payload.</summary>
    public static class Actions
    {
        public const string Created = "Created";
        public const string VinChanged = "VinChanged";

        /// <summary>A save changed the make or model year of a vehicle whose VIN another vehicle has (D10).</summary>
        public const string MakeOrYearChanged = "MakeOrYearChanged";

        /// <summary>A deleted vehicle was restored although another vehicle has had its VIN since (D10).</summary>
        public const string Restored = "Restored";
    }
}
