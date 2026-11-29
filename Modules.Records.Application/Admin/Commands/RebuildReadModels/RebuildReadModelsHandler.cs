using System.Diagnostics;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Names.Duplicates;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Involvements.DomainEventHandlers;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Admin.Commands.RebuildReadModels;

public sealed class RebuildReadModelsHandler
    : IRequestHandler<RebuildReadModelsCommand, RebuildReadModelsResult>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;

    private readonly IRecordRestrictionMaintenance? _restrictions;

    public RebuildReadModelsHandler(IApplicationDbContext db, ITenantProvider tenantProvider, IRecordRestrictionMaintenance? restrictions = null)
    {
        _db             = db;
        _tenantProvider = tenantProvider;
        _restrictions   = restrictions;
    }

    public async Task<RebuildReadModelsResult> Handle(
        RebuildReadModelsCommand request,
        CancellationToken cancellationToken)
    {
        // Every record's read model is rebuilt, restricted ones included, whoever asks (roadmap 1.3, D19).
        using var system = SystemAccess.Begin();
        var sw  = Stopwatch.StartNew();
        var jid = _tenantProvider.GetJurisdictionId();

        // ── 1. Clear all read model rows for this jurisdiction ──────────────
        await _db.NameReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        await _db.ArrestReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        await _db.CitationReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        await _db.IncidentReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        await _db.IncidentArrestLinkReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        await _db.IncidentCitationLinkReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        await _db.MugshotLinkReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        await _db.MugshotReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        await _db.CaseReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        await _db.NameMatchKeyReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        await _db.InvolvementReadModels
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);

        // ── 2. Rebuild Names (global filter excludes soft-deleted) ───────────
        // With the aliases, dates of birth and identifiers the match keys are built from.
        var names = await _db.Names
            .AsNoTracking()
            .Where(n => n.JurisdictionId == jid)
            .WithMatchDetail()
            .ToListAsync(cancellationToken);
        var nameById = names.ToDictionary(n => n.Id);

        var nameReadModels = names.Select(n =>
        {
            var rm = NameReadModel.Create(
                id:                    n.Id,
                recordNumber:          n.RecordNumber,
                jurisdictionId:        n.JurisdictionId,
                agencyId:              n.AgencyId,
                nameType:              n.NameType,
                lastOrBusinessName:    n.LastOrBusinessName,
                firstName:             n.FirstName,
                middleName:            n.MiddleName,
                sexId:                 n.SexId,
                raceId:                n.RaceId,
                dateOfBirth:           n.DateOfBirth,
                driversLicenseNumber:  n.DriversLicenseNumber,
                driversLicenseStateId: n.DriversLicenseStateId,
                heightInches:          n.HeightInches,
                weightLbs:             n.WeightLbs,
                hairColorId:           n.HairColorId,
                eyeColorId:            n.EyeColorId,
                suffixId:              n.SuffixId,
                placeOfBirth:          n.PlaceOfBirth,
                fbiNumber:             n.FbiNumber,
                localNumber:           n.LocalNumber,
                primaryPhone:          n.PrimaryPhone,
                primaryPhoneExtension: n.PrimaryPhoneExtension,
                workPhone:             n.WorkPhone,
                workPhoneExtension:    n.WorkPhoneExtension,
                otherPhone:            n.OtherPhone,
                otherPhoneExtension:   n.OtherPhoneExtension,
                socialSecurityNumber:  n.SocialSecurityNumber,
                isCitizen:             n.IsCitizen,
                  deceasedDate:          n.DeceasedDate,
                 createdAtUtc:          n.CreatedAt,
                 createdBy:             n.CreatedBy);
            rm.ApplyIndexDetail(n.EthnicityId, n.SkinToneId, n.IsUnidentified, n.FingerprintClassification, n.ModusOperandi);
            rm.ApplyLocationChanged(n.PrimaryLocationId, n.SecondaryLocationId);
            rm.ApplyModifiedAudit(n.ModifiedBy, n.ModifiedAt, n.CreatedAt);
            rm.ApplyMerge(n.MergedIntoNameId, n.MergedAtUtc);
            return rm;
        }).ToList();

        _db.NameReadModels.AddRange(nameReadModels);
        await _db.SaveChangesAsync(cancellationToken);

        // ── 2a. Rebuild name match keys (search before create) ───────────────
        var stateIdTypeIds = await NameMatchKeyLoader.StateIdTypeIdsAsync(_db, jid, cancellationToken);
        var nameMatchKeys = names.Where(n => !n.IsRetired).SelectMany(n => NameMatchKeyReadModel.KeysFor(n, stateIdTypeIds)).ToList();
        _db.NameMatchKeyReadModels.AddRange(nameMatchKeys);
        // The keys were cleared and rebuilt (new kinds of key included after an upgrade), and a
        // scan running meanwhile saw them part-built, so the next duplicate scan looks at every name.
        await NameDuplicateScanRequests.RequestFullScanAsync(_db, jid, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);

        // ── 3. Rebuild Arrests ───────────────────────────────────────────────
        // The rebuild clears every agency's read models for the jurisdiction above, so it must
        // reload every agency's aggregates too, even when a signed-in user triggered it (#118).
        var arrests = await _db.Arrests
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .AsNoTracking()
            .Where(a => a.JurisdictionId == jid)
            .ToListAsync(cancellationToken);
        var arrestById = arrests.ToDictionary(a => a.Id);

        var arrestReadModels = arrests.Select(a =>
        {
            var rm = ArrestReadModel.Create(
                id:             a.Id,
                recordNumber:   a.RecordNumber,
                jurisdictionId: a.JurisdictionId,
                agencyId:       a.AgencyId,
                nameId:         a.NameId,
                arrestedAt:     a.ArrestedAt,
                createdAtUtc:   a.CreatedAt,
                 createdBy:      a.CreatedBy,
                 arrestNum:      a.ArrestNum,
                 primaryIncidentId: a.PrimaryIncidentId);
            rm.ApplyOwningUnit(a.OwningUnitId);
            rm.ApplyDetailsChanged(a.NameId, a.ArrestedAt, a.ArrestTypeId, a.ArrestNum, a.PrimaryIncidentId);
            rm.ApplyLocationChanged(a.LocationId);
            rm.ApplyRecordedTime(a.ArrestedAtUtc, a.ArrestedAtOffsetMinutes, a.TimeZoneId, a.ArrestedAtTimeUnknown);
            rm.ApplyStatusChange(a.Status.ToString());
            rm.ApplyModifiedAudit(a.ModifiedBy, a.ModifiedAt, a.CreatedAt);
            return rm;
        }).ToList();

        _db.ArrestReadModels.AddRange(arrestReadModels);
        await _db.SaveChangesAsync(cancellationToken);

        // ── 4. Rebuild Citations ─────────────────────────────────────────────
        var citations = await _db.Citations
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .AsNoTracking()
            .Where(c => c.JurisdictionId == jid)
            .ToListAsync(cancellationToken);

        var citationReadModels = citations.Select(c =>
        {
            var rm = CitationReadModel.Create(
                id:             c.Id,
                recordNumber:   c.RecordNumber,
                jurisdictionId: c.JurisdictionId,
                agencyId:       c.AgencyId,
                description:    c.Description,
                issueDate:      c.IssueDate,
                createdAtUtc:   c.CreatedAt,
                 createdBy:      c.CreatedBy,
                 citationNum:    c.CitationNum);
            rm.ApplyOwningUnit(c.OwningUnitId);
            rm.ApplyDetailsChanged(c.Description, c.IssueDate, c.CourtId, c.CitationNum, c.DefendantNameId);
            rm.ApplyLocationChanged(c.LocationId);
            rm.ApplyRecordedTime(c.IssuedAtUtc, c.IssuedAtOffsetMinutes, c.TimeZoneId, c.CourtAppearanceTimeZoneId, c.IssuedAtTimeUnknown);
            if (c.IsIssued) rm.ApplyIssued();
            rm.ApplyModifiedAudit(c.ModifiedBy, c.ModifiedAt, c.CreatedAt);
            return rm;
        }).ToList();

        _db.CitationReadModels.AddRange(citationReadModels);
        await _db.SaveChangesAsync(cancellationToken);

        // ── 5. Rebuild Incidents (include soft-deleted — they stay in read model as IsDeleted=true) ──
        var incidents = await _db.AllIncidentsWithDeleted
            .AsNoTracking()
            .Where(i => i.JurisdictionId == jid)
            .ToListAsync(cancellationToken);

        // Pre-compute arrest/citation link counts per incident
        var arrestCountByIncident = await _db.IncidentArrestLinks
            .AsNoTracking()
            .Where(l => l.JurisdictionId == jid)
            .GroupBy(l => l.IncidentId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);

        var citationCountByIncident = await _db.IncidentCitationLinks
            .AsNoTracking()
            .Where(l => l.JurisdictionId == jid)
            .GroupBy(l => l.IncidentId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);

        var incidentReadModels = incidents.Select(i =>
        {
            var rm = IncidentReadModel.Create(
                id:             i.Id,
                recordNumber:   i.RecordNumber,
                jurisdictionId: i.JurisdictionId,
                agencyId:       i.AgencyId,
                details:        new IncidentDetails
                {
                    IncidentNum = i.IncidentNum,
                    LocalNum    = i.LocalNum,
                    Description = i.Description,
                    CFSNum      = i.CFSNum,
                },
                status:         i.Status,
                 createdAtUtc:   i.CreatedAt,
                 createdBy:      i.CreatedBy);
            rm.ApplyOwningUnit(i.OwningUnitId);

            rm.ApplyLocationChanged(i.LocationId);
            rm.ApplyOccurredOnChanged(i.OccurredOn);
            rm.ApplyRecordedTime(i.OccurredOnOffsetMinutes, i.TimeZoneId);
            rm.ApplyReviewStatus(i.ReviewStatus);
            if (i.IsDeleted) rm.ApplyDeleted();
            if (i.Status == RecordStatus.Voided)
                rm.ApplyVoided(i.VoidReason ?? string.Empty, i.VoidedAtUtc ?? i.ModifiedAt ?? i.CreatedAt, i.VoidedByUserId ?? Guid.Empty);
            if (i.ReopenedAtUtc.HasValue)
                rm.ApplyReopened(i.ReopenReason ?? string.Empty, i.ReopenedAtUtc.Value, i.ReopenedByUserId ?? Guid.Empty);
            rm.ApplyModifiedAudit(i.ModifiedBy, i.ModifiedAt);

            // Set denormalised counts directly via multiple increments would be slow;
            // use a helper method instead.
            var arrestCount  = arrestCountByIncident.GetValueOrDefault(i.Id);
            var citationCount = citationCountByIncident.GetValueOrDefault(i.Id);
            for (var x = 0; x < arrestCount;  x++) rm.IncrementArrestCount();
            for (var x = 0; x < citationCount; x++) rm.IncrementCitationCount();
            rm.ApplyModifiedAudit(i.ModifiedBy, i.ModifiedAt, i.CreatedAt);

            return rm;
        }).ToList();

        _db.IncidentReadModels.AddRange(incidentReadModels);
        await _db.SaveChangesAsync(cancellationToken);

        // ── 5b. Rebuild Cases (every agency's, like the incidents they hang off) ──
        var cases = await _db.Cases
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .AsNoTracking()
            .Where(c => c.JurisdictionId == jid)
            .ToListAsync(cancellationToken);
        var incidentById = await CaseIncident.ReadForCasesAsync(_db, jid, cancellationToken);
        var progressByCase = await CaseActivityClock.ReadAsync(_db, cases, jid, cancellationToken);
        var filingByCase = await CaseFilingClock.ReadAsync(_db, cases, jid, cancellationToken);
        var caseReadModels = cases
            .Select(c => CaseReadModel.From(
                c,
                incidentById.GetValueOrDefault(c.IncidentId),
                (progressByCase.GetValueOrDefault(c.Id) ?? CaseProgress.None) with
                {
                    Filing = filingByCase.GetValueOrDefault(c.Id) ?? CaseFilingState.None,
                }))
            .ToList();

        _db.CaseReadModels.AddRange(caseReadModels);
        await _db.SaveChangesAsync(cancellationToken);

        // ── 6. Rebuild Arrest Links ──────────────────────────────────────────
        var arrestLinks = await _db.IncidentArrestLinks
            .AsNoTracking()
            .Where(l => l.JurisdictionId == jid)
            .ToListAsync(cancellationToken);

        var incidentLookup = incidentReadModels.ToDictionary(r => r.Id);

        var arrestLinkReadModels = arrestLinks.Select(l =>
        {
            incidentLookup.TryGetValue(l.IncidentId, out var inc);
            return IncidentArrestLinkReadModel.Create(
                id:                    l.Id,
                jurisdictionId:        l.JurisdictionId,
                incidentId:            l.IncidentId,
                incidentRecordNumber:  inc?.RecordNumber ?? 0,
                incidentNum:           inc?.IncidentNum  ?? string.Empty,
                arrestId:              l.ArrestId,
                linkedAtUtc:           l.LinkedAtUtc);
        }).ToList();

        _db.IncidentArrestLinkReadModels.AddRange(arrestLinkReadModels);
        await _db.SaveChangesAsync(cancellationToken);

        // ── 7. Rebuild Citation Links ────────────────────────────────────────
        var citationLinks = await _db.IncidentCitationLinks
            .AsNoTracking()
            .Where(l => l.JurisdictionId == jid)
            .ToListAsync(cancellationToken);

        var citationLinkReadModels = citationLinks.Select(l =>
        {
            incidentLookup.TryGetValue(l.IncidentId, out var inc);
            return IncidentCitationLinkReadModel.Create(
                id:                    l.Id,
                jurisdictionId:        l.JurisdictionId,
                incidentId:            l.IncidentId,
                incidentRecordNumber:  inc?.RecordNumber ?? 0,
                incidentNum:           inc?.IncidentNum  ?? string.Empty,
                citationId:            l.CitationId,
                linkedAtUtc:           l.LinkedAtUtc);
        }).ToList();

        _db.IncidentCitationLinkReadModels.AddRange(citationLinkReadModels);
        await _db.SaveChangesAsync(cancellationToken);

        // ── 8. Rebuild Mugshots ────────────────────────────────────────────────
        var mugshots = await _db.Mugshots
            .AsNoTracking()
            .Where(m => m.JurisdictionId == jid)
            .ToListAsync(cancellationToken);

        var mugshotReadModels = mugshots.Select(m => MugshotReadModel.Create(
            m.Id,
            m.JurisdictionId,
            m.AgencyId,
            m.FileName,
            m.ContentType,
            m.FileSizeBytes,
            m.StoragePath,
            m.PublicUrl,
            m.CapturedAtUtc,
            m.CreatedBy,
            m.CreatedAt)).ToList();

        _db.MugshotReadModels.AddRange(mugshotReadModels);
        await _db.SaveChangesAsync(cancellationToken);

        // ── 9. Rebuild Mugshot Links and owner previews ───────────────────────
        var mugshotLinks = await _db.MugshotLinks
            .AsNoTracking()
            .Where(l => l.JurisdictionId == jid)
            .ToListAsync(cancellationToken);

        var mugshotLinkReadModels = mugshotLinks.Select(l => MugshotLinkReadModel.Create(
            l.Id,
            l.JurisdictionId,
            l.MugshotId,
            l.OwnerType,
            l.OwnerId,
            l.IsPrimary,
            l.DisplayOrder,
            l.LinkedAtUtc)).ToList();

        _db.MugshotLinkReadModels.AddRange(mugshotLinkReadModels);
        await _db.SaveChangesAsync(cancellationToken);

        var mugshotUrlLookup = mugshotReadModels.ToDictionary(m => m.Id, m => m.PublicUrl);

        foreach (var group in mugshotLinkReadModels.GroupBy(l => new { l.OwnerType, l.OwnerId }))
        {
            var primaryLink = group
                .OrderByDescending(l => l.IsPrimary)
                .ThenBy(l => l.DisplayOrder)
                .ThenBy(l => l.LinkedAtUtc)
                .FirstOrDefault();

            var primaryUrl = primaryLink is not null
                ? mugshotUrlLookup.GetValueOrDefault(primaryLink.MugshotId)
                : null;

            if (group.Key.OwnerType == Domain.Common.MugshotOwnerTypes.Name)
            {
                var nameReadModel = nameReadModels.FirstOrDefault(n => n.Id == group.Key.OwnerId);
                nameReadModel?.ApplyPrimaryMugshot(primaryUrl);
            }
            else if (group.Key.OwnerType == Domain.Common.MugshotOwnerTypes.Arrest)
            {
                var arrestReadModel = arrestReadModels.FirstOrDefault(a => a.Id == group.Key.OwnerId);
                arrestReadModel?.ApplyPrimaryMugshot(primaryUrl);
            }
        }

        foreach (var nameReadModel in nameReadModels)
        {
            if (nameById.TryGetValue(nameReadModel.Id, out var name))
            {
                nameReadModel.ApplyModifiedAudit(name.ModifiedBy, name.ModifiedAt, name.CreatedAt);
            }
        }

        foreach (var arrestReadModel in arrestReadModels)
        {
            if (arrestById.TryGetValue(arrestReadModel.Id, out var arrest))
            {
                arrestReadModel.ApplyModifiedAudit(arrest.ModifiedBy, arrest.ModifiedAt, arrest.CreatedAt);
            }
        }

        await _db.SaveChangesAsync(cancellationToken);

        // ── 10. Rebuild involvements (every index, every agency) ─────────────
        // Unlinked involvements are soft-deleted and stay out of the read model.
        var nameInvolvements = await _db.NameInvolvements
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .AsNoTracking()
            .Where(x => x.JurisdictionId == jid)
            .ToListAsync(cancellationToken);
        var locationInvolvements = await _db.LocationInvolvements
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .AsNoTracking()
            .Where(x => x.JurisdictionId == jid)
            .ToListAsync(cancellationToken);

        var propertyInvolvements = await _db.PropertyInvolvements
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .AsNoTracking()
            .Where(x => x.JurisdictionId == jid)
            .ToListAsync(cancellationToken);

        var involvementReadModels = nameInvolvements.Cast<InvolvementLink>()
            .Concat(locationInvolvements)
            .Concat(propertyInvolvements)
            .Select(InvolvementProjectionHandler.ToReadModel)
            .ToList();

        _db.InvolvementReadModels.AddRange(involvementReadModels);
        await _db.SaveChangesAsync(cancellationToken);

        // ── 11. Rebuild the property index (every agency's items) ────────────
        // Agency filter off: an item that cannot be told apart is its agency's only (roadmap 1.10,
        // D6), and the rebuild must keep every agency's. Deleted items have no row.
        await _db.PropertyItemReadModels
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);
        var propertyItems = await _db.PropertyItems
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .AsNoTracking()
            .Where(p => p.JurisdictionId == jid)
            .ToListAsync(cancellationToken);
        _db.PropertyItemReadModels.AddRange(propertyItems.Select(PropertyItemReadModel.From));
        await _db.SaveChangesAsync(cancellationToken);

        // ── 12. Rebuild the vehicle index (every agency's vehicles) ──────────
        // Agency filter off: an unidentified vehicle is its agency's only (roadmap 1.9, D1), and the rebuild
        // must keep every agency's. Deleted vehicles have no row.
        await _db.VehicleReadModels
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(r => r.JurisdictionId == jid)
            .ExecuteDeleteAsync(cancellationToken);
        var vehicles = await _db.Vehicles
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .AsNoTracking()
            .Include(v => v.Plates)
            .Where(v => v.JurisdictionId == jid)
            .ToListAsync(cancellationToken);
        _db.VehicleReadModels.AddRange(vehicles.Select(VehicleReadModel.From));
        await _db.SaveChangesAsync(cancellationToken);

        // Restrictions and access grants are recomputed from the records too (roadmap 1.3, D14).
        if (_restrictions is not null)
            await _restrictions.RecomputeAsync(jid, cancellationToken);

        sw.Stop();
        return new RebuildReadModelsResult(
            NamesRebuilt:          nameReadModels.Count,
            ArrestsRebuilt:        arrestReadModels.Count,
            CitationsRebuilt:      citationReadModels.Count,
            IncidentsRebuilt:      incidentReadModels.Count,
            ArrestLinksRebuilt:    arrestLinkReadModels.Count,
            CitationLinksRebuilt:  citationLinkReadModels.Count,
            MugshotsRebuilt:       mugshotReadModels.Count,
            MugshotLinksRebuilt:   mugshotLinkReadModels.Count,
            CasesRebuilt:          caseReadModels.Count,
            InvolvementsRebuilt:   involvementReadModels.Count,
            NameMatchKeysRebuilt:  nameMatchKeys.Count,
            PropertyItemsRebuilt:  propertyItems.Count,
            VehiclesRebuilt:       vehicles.Count,
            Elapsed:               sw.Elapsed);
    }
}
