using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common.Violations;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Citations;

/// <summary>
/// Writes what a citation save keeps beside the citation, in tables of their own. Each step answers whether it changed
/// anything, so the save can give the citation a new content version only when its content changed (1.25 slice C).
/// </summary>
internal static class CitationSupplementalDataWriter
{
    /// <summary>
    /// The officer's name record number to save. A reader who cannot read names is not shown it (<c>CitationDtoMapper</c>;
    /// roadmap 1.3, D41), so none sent with the name record the citation already has keeps the number stored.
    /// </summary>
    public static long? OfficerRecordNumber(
        IApplicationDbContext dbContext, CitationOfficerProfileInput sent, Guid? storedNameId, long? storedNumber) =>
        sent is { SourceNameRecordNumber: null, SourceNameId: { } nameId } && nameId == storedNameId && !dbContext.Access.CanReadNames
            ? storedNumber
            : sent.SourceNameRecordNumber;

    public static async Task<bool> ApplyOfficerProfileAsync(
        IApplicationDbContext dbContext,
        Citation citation,
        CitationOfficerProfileInput? input,
        CancellationToken cancellationToken)
    {
        var existing = await dbContext.CitationOfficerProfiles
            .FirstOrDefaultAsync(profile => profile.CitationId == citation.Id, cancellationToken);

        if (input is null)
        {
            if (existing is null)
                return false;

            dbContext.CitationOfficerProfiles.Remove(existing);
            return true;
        }

        if (existing is null)
        {
            dbContext.CitationOfficerProfiles.Add(new CitationOfficerProfile(
                citation.JurisdictionId,
                citation.AgencyId,
                citation.Id,
                input.SourceNameId,
                input.SourceNameRecordNumber,
                input.OfficerName,
                input.Title,
                input.BadgeOrIdentifier,
                input.UnitNumber));
            return true;
        }

        var before = (existing.SourceNameId, existing.SourceNameRecordNumber, existing.OfficerName, existing.Title, existing.BadgeOrIdentifier, existing.UnitNumber);
        existing.UpdateDetails(
            input.SourceNameId,
            OfficerRecordNumber(dbContext, input, existing.SourceNameId, existing.SourceNameRecordNumber),
            input.OfficerName,
            input.Title,
            input.BadgeOrIdentifier,
            input.UnitNumber);
        return before != (existing.SourceNameId, existing.SourceNameRecordNumber, existing.OfficerName, existing.Title, existing.BadgeOrIdentifier, existing.UnitNumber);
    }

    public static async Task<bool> ApplyVehicleAsync(
        IApplicationDbContext dbContext,
        Citation citation,
        CitationVehicleInput? input,
        CancellationToken cancellationToken)
    {
        var existing = await dbContext.CitationVehicles
            .FirstOrDefaultAsync(vehicle => vehicle.CitationId == citation.Id, cancellationToken);

        if (input is null)
        {
            if (existing is null)
                return false;

            dbContext.CitationVehicles.Remove(existing);
            return true;
        }

        if (existing is null)
        {
            dbContext.CitationVehicles.Add(new CitationVehicle(
                citation.JurisdictionId,
                citation.AgencyId,
                citation.Id,
                input.PlateNumber,
                input.PlateStateId,
                input.PlateYear,
                input.ModelYear,
                input.Make,
                input.Style,
                input.Color,
                input.IsCommercial,
                input.CarriesHazardousMaterial));
            return true;
        }

        var before = Vehicle(existing);
        existing.UpdateDetails(
            input.PlateNumber,
            input.PlateStateId,
            input.PlateYear,
            input.ModelYear,
            input.Make,
            input.Style,
            input.Color,
            input.IsCommercial,
            input.CarriesHazardousMaterial);
        return Vehicle(existing) != before;
    }

    private static CitationVehicleInput Vehicle(CitationVehicle v) => new(
        v.PlateNumber, v.PlateStateId, v.PlateYear, v.ModelYear, v.Make, v.Style, v.Color, v.IsCommercial, v.CarriesHazardousMaterial);

    public static async Task<bool> ApplyTexasDetailsAsync(
        IApplicationDbContext dbContext,
        Citation citation,
        CitationTexasDetailsInput? input,
        CancellationToken cancellationToken)
    {
        // Docket and page number belong to the Texas UTC form. Outside Texas they are neither written
        // nor removed: rows from when the agency was in Texas are kept as they were.
        var settings = await AgencyStateSettings.GetAsync(dbContext, citation.AgencyId, cancellationToken);
        if (!settings.State.HasTexasCitationForm)
            return false;

        var existing = await dbContext.CitationTexasDetails
            .FirstOrDefaultAsync(details => details.CitationId == citation.Id, cancellationToken);

        if (input is null)
        {
            if (existing is null)
                return false;

            dbContext.CitationTexasDetails.Remove(existing);
            return true;
        }

        if (existing is null)
        {
            dbContext.CitationTexasDetails.Add(new CitationTexasDetails(
                citation.JurisdictionId,
                citation.AgencyId,
                citation.Id,
                input.DocketNumber,
                input.PageNumber));
            return true;
        }

        var before = (existing.DocketNumber, existing.PageNumber);
        existing.UpdateDetails(
            input.DocketNumber,
            input.PageNumber);
        return before != (existing.DocketNumber, existing.PageNumber);
    }

    /// <param name="previousCourtAppearanceZone">
    /// The zone the stored appearance time was read in before this save (the citation's court appearance zone, else its
    /// own), so the audit entry names the old time in its own zone when this save moved the zone (#219).
    /// </param>
    public static async Task<bool> ApplyOffenseDetailsAsync(
        IApplicationDbContext dbContext,
        Citation citation,
        CitationOffenseDetailsInput? input,
        string? previousCourtAppearanceZone,
        CancellationToken cancellationToken)
    {
        var existing = await dbContext.CitationOffenseDetails
            .FirstOrDefaultAsync(details => details.CitationId == citation.Id, cancellationToken);

        if (input is null)
        {
            if (existing is not null)
            {
                citation.RecordCourtAppearanceChange(
                    existing.CourtAppearanceDateTime, null, existing.DefendantDemandedEarlierHearing, false,
                    previousCourtAppearanceZone);
                dbContext.CitationOffenseDetails.Remove(existing);
                return true;
            }

            return false;
        }

        // The demand for an earlier hearing is kept only where the state's law lets it lift the minimum days
        // (StateProfile.CitationMinimumWaivedOnEarlierHearingDemand): elsewhere it would mean nothing now and would
        // start waiving the minimum if the agency's state were later changed.
        var demandedEarlierHearing = input.DefendantDemandedEarlierHearing
            && (await AgencyStateSettings.GetAsync(dbContext, citation.AgencyId, cancellationToken)).State.CitationMinimumWaivedOnEarlierHearingDemand;

        // Neither the appearance time nor the demand raises an event on the offense details, so the citation records
        // the change for the audit trail (#219). Nothing is raised when both are unchanged.
        citation.RecordCourtAppearanceChange(
            existing?.CourtAppearanceDateTime,
            input.CourtAppearanceDateTime,
            existing?.DefendantDemandedEarlierHearing ?? false,
            demandedEarlierHearing,
            previousCourtAppearanceZone);

        if (existing is null)
        {
            dbContext.CitationOffenseDetails.Add(new CitationOffenseDetails(
                citation.JurisdictionId,
                citation.AgencyId,
                citation.Id,
                input.ViolationSourceTypeId,
                input.ViolationSection,
                input.ViolationGroupId,
                input.PrimaryViolationDescription,
                input.SpeedMph,
                input.ZoneMph,
                input.SpeedBandId,
                input.NarrativeOtherViolations,
                input.OccurredAtText,
                input.CourtAppearanceDateTime,
                input.CourtAppearanceLocationId,
                input.AffidavitSignedDate,
                input.ComplainantSignatureText,
                input.DefendantSignatureText,
                input.AcceptedBondNotes,
                input.ReceiptNumber,
                demandedEarlierHearing));
            return true;
        }

        var before = Offense(existing);
        existing.UpdateDetails(
            input.ViolationSourceTypeId,
            input.ViolationSection,
            input.ViolationGroupId,
            input.PrimaryViolationDescription,
            input.SpeedMph,
            input.ZoneMph,
            input.SpeedBandId,
            input.NarrativeOtherViolations,
            input.OccurredAtText,
            input.CourtAppearanceDateTime,
            input.CourtAppearanceLocationId,
            input.AffidavitSignedDate,
            input.ComplainantSignatureText,
            input.DefendantSignatureText,
            input.AcceptedBondNotes,
            input.ReceiptNumber,
            demandedEarlierHearing);
        return Offense(existing) != before;
    }

    private static CitationOffenseDetailsInput Offense(CitationOffenseDetails d) => new(
        d.ViolationSourceTypeId, d.ViolationSection, d.ViolationGroupId, d.PrimaryViolationDescription, d.SpeedMph, d.ZoneMph,
        d.SpeedBandId, d.NarrativeOtherViolations, d.OccurredAtText, d.CourtAppearanceDateTime, d.CourtAppearanceLocationId,
        d.AffidavitSignedDate, d.ComplainantSignatureText, d.DefendantSignatureText, d.AcceptedBondNotes, d.ReceiptNumber,
        d.DefendantDemandedEarlierHearing);

    /// <summary>
    /// Reconciles the Manual violation flags for a citation to exactly <paramref name="desiredKeys"/>.
    /// A null set leaves all flags untouched. Charge-derived flags (Source != Manual) are never
    /// added or removed here — they are owned by the (future) charge-derivation path.
    /// </summary>
    public static async Task<bool> ApplyViolationFlagsAsync(
        IApplicationDbContext dbContext,
        Citation citation,
        IReadOnlyCollection<ViolationFlagKey>? desiredKeys,
        CancellationToken cancellationToken)
    {
        if (desiredKeys is null)
            return false;

        var desired = desiredKeys.Distinct().ToHashSet();

        var existing = await dbContext.CitationViolationFlags
            .Where(flag => flag.CitationId == citation.Id)
            .ToListAsync(cancellationToken);

        var existingManual = existing.Where(flag => flag.Source == ViolationFlagSource.Manual).ToList();
        var existingManualKeys = existingManual.Select(flag => flag.Key).ToHashSet();

        // Remove manual flags the officer unticked.
        var toRemove = existingManual.Where(flag => !desired.Contains(flag.Key)).ToList();
        if (toRemove.Count > 0)
            dbContext.CitationViolationFlags.RemoveRange(toRemove);

        // Add manual flags the officer newly ticked (skip any already present from any source).
        var existingAnyKeys = existing.Select(flag => flag.Key).ToHashSet();
        var changed = toRemove.Count > 0;
        foreach (var key in desired.Where(key => !existingManualKeys.Contains(key) && !existingAnyKeys.Contains(key)))
        {
            changed = true;
            dbContext.CitationViolationFlags.Add(new CitationViolationFlag(
                citation.JurisdictionId,
                citation.AgencyId,
                citation.Id,
                key,
                ViolationFlagSource.Manual));
        }

        return changed;
    }
}
