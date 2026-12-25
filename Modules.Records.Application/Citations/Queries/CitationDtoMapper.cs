using Modules.Records.Application.FieldContacts;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Citations;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Application.Common.Extensions;

namespace Modules.Records.Application.Citations.Queries;

internal static class CitationDtoMapper
{
    /// <param name="user">Who is shown them: the addresses copied with the defendant are without what names a protected person they may not know (<see cref="CopiedAddressWords"/>).</param>
    /// <param name="asRecorded">For an output that has its own rule for a protected person's name (a print, the citation form), never for a screen.</param>
    public static async Task<IReadOnlyList<CitationDto>> ToDtosAsync(
        IReadOnlyList<CitationReadModel> citations,
        IApplicationDbContext dbContext,
        ICurrentUserContext user,
        CancellationToken cancellationToken,
        bool asRecorded = false)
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

        // The name index's name and record numbers only for a reader who can read names (roadmap 1.3, D41), as ArrestDtoMapper
        // gives them. Without name.read the citation says who it was of in its own words: defendantName is its record of the
        // person (atTimeOfName), and no record number of the index is given, the snapshot's and the officer's own included.
        // The ids stay: the saves need them, and they open nothing without name.read.
        var canReadNames = dbContext.Access.CanReadNames;
        var names = defendantNameIds.Count > 0 && canReadNames
            ? await dbContext.NameReadModels
                .AsNoTracking()
                // D15 (roadmap 1.3): the defendant of a citation the reader sees is never hidden by it.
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
        var copies = snapshots.ToDictionary(s => s.Key, s => CitationNameSnapshotBuilder.ToDto(s.Value));
        var addresses = asRecorded
            ? CopiedAddressWords.AsRecorded
            : await ScreenPseudonyms.ForCopiedAddressesAsync(dbContext, user, copies.Values, cancellationToken);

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
                var (atTimeOfName, addressesShown) = addresses.Shown(copies.GetValueOrDefault(c.Id));
                if (!canReadNames && atTimeOfName is not null)
                    atTimeOfName = atTimeOfName with { SourceNameRecordNumber = null };
                officerProfiles.TryGetValue(c.Id, out var officerProfile);
                vehicles.TryGetValue(c.Id, out var vehicle);
                texasDetails.TryGetValue(c.Id, out var texasDetail);
                offenseDetails.TryGetValue(c.Id, out var offenseDetail);
                violationFlags.TryGetValue(c.Id, out var flags);

                var dto = c.ToDto(
                    defendantName: canReadNames ? FormatName(name) : FormatSnapshotName(snapshots.GetValueOrDefault(c.Id)),
                    defendantNameRecordNumber: name?.RecordNumber,
                    atTimeOfName: atTimeOfName,
                    officerProfile: officerProfile is null
                        ? null
                        : new CitationOfficerProfileDto(
                            officerProfile.SourceNameId,
                            canReadNames ? officerProfile.SourceNameRecordNumber : null,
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
                    AddressesShown = addressesShown,
                };
                return addressesShown is null || dto.Version == Guid.Empty
                    ? dto
                    : dto with { Version = PlaceWords.VersionShown(dto.Version, addressesShown) };
            })
            .ToList();
    }

    private static string? FormatName(NameReadModel? name) =>
        name is null ? null : FormatName(name.NameType, name.LastOrBusinessName, name.FirstName);

    /// <summary>The citation's own record of the defendant, formatted as the index's name is.</summary>
    private static string? FormatSnapshotName(CitationNameSnapshot? snapshot) =>
        snapshot is null ? null : FormatName(snapshot.NameType, snapshot.LastOrBusinessName, snapshot.FirstName);

    private static string? FormatName(string? nameType, string? lastOrBusinessName, string? firstName) =>
        nameType == NameTypes.Business || string.IsNullOrWhiteSpace(firstName)
            ? lastOrBusinessName
            : $"{lastOrBusinessName}, {firstName}".Trim();
}
