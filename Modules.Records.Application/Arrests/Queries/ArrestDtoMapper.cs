using Modules.Records.Application.Arrests.Tracking;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.FieldContacts;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Arrests.Queries;

internal static class ArrestDtoMapper
{
    public static async Task<IReadOnlyList<ArrestDto>> ToDtosAsync(
        IReadOnlyList<ArrestReadModel> arrests,
        IApplicationDbContext dbContext,
        CancellationToken cancellationToken)
    {
        if (arrests.Count == 0)
            return [];

        var nameIds = arrests
            .Where(a => a.NameId.HasValue)
            .Select(a => a.NameId!.Value)
            .Distinct()
            .ToList();

        var incidentIds = arrests
            .Where(a => a.PrimaryIncidentId.HasValue)
            .Select(a => a.PrimaryIncidentId!.Value)
            .Distinct()
            .ToList();

        var arrestIds = arrests
            .Select(a => a.Id)
            .Distinct()
            .ToList();

        // The name index's name and record number only for a reader who can read names (roadmap 1.3; the citations
        // session's finding, 1.25). Without name.read the arrest says who it was of in its own words: suspectName is the
        // arrest's record of the person (atTimeOfName), and no record number of the index is given, the snapshot's own
        // included. nameId stays: the saves need it, and it opens nothing without name.read.
        var canReadNames = dbContext.Access.CanReadNames;
        var names = nameIds.Count > 0 && canReadNames
            ? await dbContext.NameReadModels
                .AsNoTracking()
                .WhereVisibleTo(dbContext.Access)
                .Where(n => nameIds.Contains(n.Id))
                .ToDictionaryAsync(n => n.Id, cancellationToken)
            : new Dictionary<Guid, NameReadModel>();

        // The primary incident's number only for a reader who can read incidents (roadmap 1.3), so an agency with
        // the incidents module switched off does not see them on its arrests; a deleted one only for a reader who may
        // see deleted incidents (D30), and a restricted one only for a reader the restriction allows (D17): the arrest
        // keeps the link, and this reader is shown neither the incident's number nor its id.
        var canReadIncidents = dbContext.Access.CanReadIncidents;
        var incidents = incidentIds.Count > 0 && canReadIncidents
            ? await dbContext.IncidentReadModels
                .AsNoTracking()
                .WhereVisibleTo(dbContext.Access)
                .Where(i => incidentIds.Contains(i.Id))
                .ToDictionaryAsync(i => i.Id, cancellationToken)
            : new Dictionary<Guid, IncidentReadModel>();

        var snapshots = arrestIds.Count > 0
            ? await dbContext.ArrestNameSnapshots
                .AsNoTracking()
                .Where(snapshot => arrestIds.Contains(snapshot.ArrestId))
                .ToDictionaryAsync(snapshot => snapshot.ArrestId, cancellationToken)
            : new Dictionary<Guid, ArrestNameSnapshot>();

        var finalized = (await dbContext.Arrests
                .AsNoTracking()
                .Where(a => arrestIds.Contains(a.Id) && a.IsFinalized)
                .Select(a => a.Id)
                .ToListAsync(cancellationToken))
            .ToHashSet();

        // A list is of the active agency's arrests.
        var stops = await StopRecords.AnswersAsync(dbContext, dbContext.Access.AgencyId, InvolvementOwnerTypes.Arrest, arrestIds, cancellationToken);
        var lacking = await ArrestsLackingNumber.AmongAsync(
            dbContext, await AgencySettings.ReadAsync(dbContext, dbContext.Access.AgencyId, cancellationToken), arrestIds, cancellationToken);

        return arrests
            .Select(a =>
            {
                names.TryGetValue(a.NameId ?? Guid.Empty, out var name);
                incidents.TryGetValue(a.PrimaryIncidentId ?? Guid.Empty, out var incident);
                snapshots.TryGetValue(a.Id, out var snapshot);

                var atTimeOfName = snapshot is null ? null : ArrestNameSnapshotBuilder.ToDto(snapshot);
                if (!canReadNames && atTimeOfName is not null)
                    atTimeOfName = atTimeOfName with { SourceNameRecordNumber = null };
                var dto = a.ToDto(
                    suspectName: canReadNames ? FormatName(name) : FormatSnapshotName(snapshot),
                    nameRecordNumber: name?.RecordNumber,
                    primaryIncidentRecordNumber: incident?.RecordNumber,
                    primaryIncidentNum: incident?.IncidentNum,
                    atTimeOfName: atTimeOfName)
                    with
                    {
                        IsFinalized = finalized.Contains(a.Id),
                        FromMotorVehicleStop = stops.GetValueOrDefault(a.Id)?.FromMotorVehicleStop,
                        StopDataMissing = stops.GetValueOrDefault(a.Id)?.DataMissing == true,
                        TrackingMissing = lacking.Contains(a.Id),
                    };
                // Nor that there is one: the saves keep the arrest's primary incident for such a reader. The same for a
                // primary incident this reader may not see, restricted (D17) or deleted (D30): its id would say that there
                // is one and which, so it is withheld with the number, and a save that sends none keeps it.
                return canReadIncidents && (a.PrimaryIncidentId is null || incident is not null)
                    ? dto
                    : dto with { PrimaryIncidentId = null };
            })
            .ToList();
    }

    /// <summary>The arrest's own record of the person, formatted as the index's name is.</summary>
    internal static string? FormatSnapshotName(ArrestNameSnapshot? snapshot)
    {
        if (snapshot is null)
            return null;

        if (snapshot.NameType == NameTypes.Business || string.IsNullOrWhiteSpace(snapshot.FirstName))
            return snapshot.LastOrBusinessName;

        return $"{snapshot.LastOrBusinessName}, {snapshot.FirstName}".Trim();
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
