using Modules.Records.Application.FieldContacts;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Citations;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Application.Common.Extensions;

namespace Modules.Records.Application.Citations.Queries;

internal static class CitationDtoMapper
{
    public static async Task<IReadOnlyList<CitationDto>> ToDtosAsync(
        IReadOnlyList<CitationReadModel> citations,
        IApplicationDbContext dbContext,
        CancellationToken cancellationToken)
    {
        if (citations.Count == 0)
            return [];

        var defendantNameIds = citations
            .Where(c => c.DefendantNameId.HasValue)
            .Select(c => c.DefendantNameId!.Value)
            .Distinct()
            .ToList();

        var citationIds = citations
            .Select(c => c.Id)
            .Distinct()
            .ToList();

        // A list is of the active agency's citations.
        var stops = await StopRecords.AnswersAsync(dbContext, dbContext.Access.AgencyId, InvolvementOwnerTypes.Citation, citationIds, cancellationToken);

        var names = defendantNameIds.Count > 0
            ? await dbContext.NameReadModels
                .AsNoTracking()
                // D15 only (roadmap 1.3): the defendant of a citation the reader sees is never hidden by it, so this keeps
                // the answer as it was; whether the index name needs name.read here is D41's, unchanged.
                .WhereNameAllows(dbContext.Access, n => n.Id)
                .Where(n => defendantNameIds.Contains(n.Id))
                .ToDictionaryAsync(n => n.Id, cancellationToken)
            : new Dictionary<Guid, NameReadModel>();

        var snapshots = citationIds.Count > 0
            ? await dbContext.CitationNameSnapshots
                .AsNoTracking()
                .Where(snapshot => citationIds.Contains(snapshot.CitationId))
                .ToDictionaryAsync(snapshot => snapshot.CitationId, cancellationToken)
            : new Dictionary<Guid, CitationNameSnapshot>();

        var officerProfiles = citationIds.Count > 0
            ? await dbContext.CitationOfficerProfiles
                .AsNoTracking()
                .Where(profile => citationIds.Contains(profile.CitationId))
                .ToDictionaryAsync(profile => profile.CitationId, cancellationToken)
            : new Dictionary<Guid, CitationOfficerProfile>();

        var vehicles = citationIds.Count > 0
            ? await dbContext.CitationVehicles
                .AsNoTracking()
                .Where(vehicle => citationIds.Contains(vehicle.CitationId))
                .ToDictionaryAsync(vehicle => vehicle.CitationId, cancellationToken)
            : new Dictionary<Guid, CitationVehicle>();

        var texasDetails = citationIds.Count > 0
            ? await dbContext.CitationTexasDetails
                .AsNoTracking()
                .Where(details => citationIds.Contains(details.CitationId))
                .ToDictionaryAsync(details => details.CitationId, cancellationToken)
            : new Dictionary<Guid, CitationTexasDetails>();

        var offenseDetails = citationIds.Count > 0
            ? await dbContext.CitationOffenseDetails
                .AsNoTracking()
                .Where(details => citationIds.Contains(details.CitationId))
                .ToDictionaryAsync(details => details.CitationId, cancellationToken)
            : new Dictionary<Guid, CitationOffenseDetails>();

        var violationFlags = citationIds.Count > 0
            ? (await dbContext.CitationViolationFlags
                .AsNoTracking()
                .Where(flag => citationIds.Contains(flag.CitationId))
                .ToListAsync(cancellationToken))
                .GroupBy(flag => flag.CitationId)
                .ToDictionary(g => g.Key, g => g.ToList())
            : new Dictionary<Guid, List<CitationViolationFlag>>();

        // Issued citations that fail the legal minimum (#196: they stay issued, print as drafts and are in the "needs
        // correction" queue), by the list filter's own query, so the mark and the filter agree.
        var issuedIds = citations.Where(c => c.IsIssued).Select(c => c.Id).Distinct().ToList();
        var needingCorrection = issuedIds.Count > 0
            ? (await CitationIssueReadiness.IssuedNeedingCorrection(dbContext)
                .Where(id => issuedIds.Contains(id))
                .ToListAsync(cancellationToken)).ToHashSet()
            : [];

        return citations
            .Select(c =>
            {
                names.TryGetValue(c.DefendantNameId ?? Guid.Empty, out var name);
                snapshots.TryGetValue(c.Id, out var snapshot);
                officerProfiles.TryGetValue(c.Id, out var officerProfile);
                vehicles.TryGetValue(c.Id, out var vehicle);
                texasDetails.TryGetValue(c.Id, out var texasDetail);
                offenseDetails.TryGetValue(c.Id, out var offenseDetail);
                violationFlags.TryGetValue(c.Id, out var flags);

                return c.ToDto(
                    defendantName: FormatName(name),
                    defendantNameRecordNumber: name?.RecordNumber,
                    atTimeOfName: snapshot is null ? null : CitationNameSnapshotBuilder.ToDto(snapshot),
                    officerProfile: officerProfile is null
                        ? null
                        : new CitationOfficerProfileDto(
                            officerProfile.SourceNameId,
                            officerProfile.SourceNameRecordNumber,
                            officerProfile.OfficerName,
                            officerProfile.Title,
                            officerProfile.BadgeOrIdentifier,
                            officerProfile.UnitNumber),
                    vehicle: vehicle is null
                        ? null
                        : new CitationVehicleDto(
                            vehicle.PlateNumber,
                            vehicle.PlateStateId,
                            vehicle.PlateYear,
                            vehicle.ModelYear,
                            vehicle.Make,
                            vehicle.Style,
                            vehicle.Color,
                            vehicle.IsCommercial,
                            vehicle.CarriesHazardousMaterial),
                    texasDetails: texasDetail is null
                        ? null
                        : new CitationTexasDetailsDto(
                            texasDetail.DocketNumber,
                            texasDetail.PageNumber),
                    offenseDetails: offenseDetail is null
                        ? null
                        : new CitationOffenseDetailsDto(
                            offenseDetail.ViolationSourceTypeId,
                            offenseDetail.ViolationSection,
                            offenseDetail.ViolationGroupId,
                            offenseDetail.PrimaryViolationDescription,
                            offenseDetail.SpeedMph,
                            offenseDetail.ZoneMph,
                            offenseDetail.SpeedBandId,
                            offenseDetail.NarrativeOtherViolations,
                            offenseDetail.OccurredAtText,
                            offenseDetail.CourtAppearanceDateTime,
                            offenseDetail.CourtAppearanceLocationId,
                            offenseDetail.AffidavitSignedDate,
                            offenseDetail.ComplainantSignatureText,
                            offenseDetail.DefendantSignatureText,
                            offenseDetail.AcceptedBondNotes,
                            offenseDetail.ReceiptNumber,
                            offenseDetail.DefendantDemandedEarlierHearing),
                    violationFlags: flags is null
                        ? null
                        : flags
                            .Select(f => new CitationViolationFlagDto(f.Key, f.Source, f.SourceChargeLinkId))
                            .ToList()) with
                {
                    NeedsCorrection = needingCorrection.Contains(c.Id),
                    FromMotorVehicleStop = stops.GetValueOrDefault(c.Id)?.FromMotorVehicleStop,
                    StopDataMissing = stops.GetValueOrDefault(c.Id)?.DataMissing == true,
                };
            })
            .ToList();
    }

    private static string? FormatName(NameReadModel? name)
    {
        if (name is null)
            return null;

        if (name.NameType == NameTypes.Business)
            return name.LastOrBusinessName;

        if (string.IsNullOrWhiteSpace(name.FirstName))
            return name.LastOrBusinessName;

        return $"{name.LastOrBusinessName}, {name.FirstName}".Trim();
    }
}
