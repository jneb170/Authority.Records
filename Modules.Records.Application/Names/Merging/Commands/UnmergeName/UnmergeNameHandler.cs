using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Merging.Commands.UnmergeName;

public sealed class UnmergeNameHandler : IRequestHandler<UnmergeNameCommand, UnmergeNameResult>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;

    public UnmergeNameHandler(IApplicationDbContext db, ITenantProvider tenantProvider, IModificationContext modificationContext)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
    }

    public async Task<UnmergeNameResult> Handle(UnmergeNameCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var userId = _modificationContext.UserId;

        var merge = await _db.NameMerges
            .Include(m => m.Entries)
            .FirstOrDefaultAsync(m => m.Id == request.MergeId && m.JurisdictionId == jurisdictionId, cancellationToken)
            ?? throw new DomainException("name.merge.not-found", "That merge was not found.");

        var survivor = await NameMergeLoading.LoadAsync(_db, _tenantProvider, merge.SurvivorNameId, cancellationToken);
        var retired = await NameMergeLoading.LoadAsync(_db, _tenantProvider, merge.RetiredNameId, cancellationToken);

        var locks = new MergeLocks(_db, _tenantProvider.GetAgencyId());
        var nameLockTimeout = await locks.TimeoutForAsync(_tenantProvider.GetAgencyId(), cancellationToken);
        var result = survivor.Unmerge(retired, merge, request.Reason, _modificationContext, nameLockTimeout);

        var survivorId = survivor.Id;
        var retiredId = retired.Id;
        int movedBack = 0, kept = 0;

        void Count(bool moved)
        {
            if (moved) movedBack++;
            else kept++;
        }

        var arrestIds = Ids(merge, NameMergeEntryKinds.Arrest);
        foreach (var arrest in await _db.Arrests
                     .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
                     .Where(a => a.JurisdictionId == jurisdictionId && arrestIds.Contains(a.Id))
                     .ToListAsync(cancellationToken))
        {
            var moved = arrest.NameId == survivorId;
            if (moved)
            {
                var timeout = await locks.TimeoutForAsync(arrest.AgencyId, cancellationToken);
                locks.Move(arrest.AgencyId, () => arrest.MoveNameLink(survivorId, retiredId, merge.Id, null, userId, timeout));
            }
            Count(moved);
        }

        var citationIds = Ids(merge, NameMergeEntryKinds.Citation);
        foreach (var citation in await _db.Citations
                     .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
                     .Where(c => c.JurisdictionId == jurisdictionId && citationIds.Contains(c.Id))
                     .ToListAsync(cancellationToken))
        {
            var moved = citation.DefendantNameId == survivorId;
            if (moved)
            {
                var timeout = await locks.TimeoutForAsync(citation.AgencyId, cancellationToken);
                locks.Move(citation.AgencyId, () => citation.MoveDefendantLink(survivorId, retiredId, merge.Id, null, userId, timeout));
            }
            Count(moved);
        }

        var filingIds = Ids(merge, NameMergeEntryKinds.CaseFiling);
        foreach (var filing in await _db.CaseFilings
                     .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
                     .Where(f => f.JurisdictionId == jurisdictionId && filingIds.Contains(f.Id))
                     .ToListAsync(cancellationToken))
        {
            var moved = filing.DefendantNameId == survivorId;
            if (moved)
                filing.MoveDefendantLink(survivorId, retiredId, merge.Id, null, userId);
            Count(moved);
        }

        // A NIBRS victim or offender removed since the merge, or relinked away from the survivor,
        // or whose incident has since gained the retired person in the same segment, stays.
        var victimIds = Ids(merge, NameMergeEntryKinds.IncidentVictim);
        var offenderIds = Ids(merge, NameMergeEntryKinds.IncidentOffender);
        var nibrsFound = 0;
        if (victimIds.Count + offenderIds.Count > 0)
        {
            var incidents = await _db.Incidents
                .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
                .Where(i => i.JurisdictionId == jurisdictionId
                            && (i.Victims.Any(v => victimIds.Contains(v.Id)) || i.Offenders.Any(o => offenderIds.Contains(o.Id))))
                .ToListAsync(cancellationToken);
            foreach (var incident in incidents)
            {
                var timeout = await locks.TimeoutForAsync(incident.AgencyId, cancellationToken);
                foreach (var victim in incident.Victims.Where(v => victimIds.Contains(v.Id)))
                {
                    nibrsFound++;
                    var moved = victim.NameId == survivorId && !incident.HasVictimNamed(retiredId);
                    if (moved)
                        locks.Move(incident.AgencyId, () => incident.MoveVictimNameLink(victim.Id, survivorId, retiredId, merge.Id, null, userId, timeout));
                    Count(moved);
                }

                foreach (var offender in incident.Offenders.Where(o => offenderIds.Contains(o.Id)))
                {
                    nibrsFound++;
                    var moved = offender.NameId == survivorId && !incident.HasOffenderNamed(retiredId);
                    if (moved)
                        locks.Move(incident.AgencyId, () => incident.MoveOffenderNameLink(offender.Id, survivorId, retiredId, merge.Id, null, userId, timeout));
                    Count(moved);
                }
            }
        }
        kept += victimIds.Count + offenderIds.Count - nibrsFound;

        // An involvement unlinked since the merge stays as history with the survivor.
        var involvementIds = Ids(merge, NameMergeEntryKinds.Involvement);
        var involvements = await _db.NameInvolvements
            .IgnoreQueryFilters([QueryFilterNames.Agency, QueryFilterNames.SoftDelete])
            .Where(i => i.JurisdictionId == jurisdictionId && involvementIds.Contains(i.Id))
            .ToListAsync(cancellationToken);
        foreach (var involvement in involvements)
        {
            var moved = !involvement.IsDeleted && involvement.NameId == survivorId;
            if (moved)
                involvement.MoveToName(survivorId, retiredId, merge.Id, null, userId);
            Count(moved);
        }
        kept += involvementIds.Count - involvements.Count;

        var photoEntries = merge.EntriesOf(NameMergeEntryKinds.Mugshot).ToDictionary(e => e.ItemId!.Value);
        var photoIds = photoEntries.Keys.ToList();
        var photos = await _db.MugshotLinks
            .Where(l => l.JurisdictionId == jurisdictionId && photoIds.Contains(l.Id))
            .ToListAsync(cancellationToken);
        foreach (var link in photos)
        {
            var moved = link.OwnerType == MugshotOwnerTypes.Name && link.OwnerId == survivorId;
            if (moved)
            {
                var (wasPrimary, order) = PhotoPlacement(photoEntries[link.Id].Detail);
                link.MoveToOwner(retiredId, wasPrimary, order, userId);
            }
            Count(moved);
        }
        kept += photoIds.Count - photos.Count;

        var employerEntries = merge.EntriesOf(NameMergeEntryKinds.EmployerReference).ToList();
        var ownerIds = employerEntries
            .Select(e => Guid.TryParse(e.Detail, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();
        var owners = await _db.Names
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(n => n.JurisdictionId == jurisdictionId && ownerIds.Contains(n.Id))
            .Include(n => n.Employers)
            .ToListAsync(cancellationToken);
        foreach (var entry in employerEntries)
        {
            var owner = owners.FirstOrDefault(o => o.Employers.Any(e => e.Id == entry.ItemId));
            var row = owner?.Employers.First(e => e.Id == entry.ItemId);
            var moved = owner is { IsRetired: false } && row?.EmployerNameId == survivorId;
            if (moved)
                owner!.MoveEmployerLink(row!.Id, survivorId, retiredId, merge.Id, userId);
            Count(moved);
        }

        var nowUtc = DateTime.UtcNow;
        var pairs = await _db.NameDuplicateCandidates
            .Where(c => c.JurisdictionId == jurisdictionId
                        && (c.Id == merge.DuplicateCandidateId
                            || (c.FirstNameId == survivorId && c.SecondNameId == retiredId)
                            || (c.FirstNameId == retiredId && c.SecondNameId == survivorId)))
            .ToListAsync(cancellationToken);
        foreach (var pair in pairs)
            pair.ReturnAfterUnmerge(userId, nowUtc);

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new DomainException("name.merge.concurrent",
                "One of the records changed while the merge was being undone. Reload and try again.", ex);
        }

        return new UnmergeNameResult(
            survivor.RecordNumber,
            retired.RecordNumber,
            result.FieldsRestored,
            result.FieldsKept,
            movedBack + merge.EntriesOf(NameMergeEntryKinds.ProfileItem).Count() - result.RowsKept,
            kept + result.RowsKept);
    }

    private static List<Guid> Ids(NameMerge merge, string kind) =>
        merge.EntriesOf(kind).Where(e => e.ItemId.HasValue).Select(e => e.ItemId!.Value).ToList();

    /// <summary>"1,3": was primary, display order 3.</summary>
    private static (bool WasPrimary, int Order) PhotoPlacement(string? detail)
    {
        var parts = (detail ?? string.Empty).Split(',');
        var wasPrimary = parts.Length > 0 && parts[0] == "1";
        var order = parts.Length > 1 && int.TryParse(parts[1], out var o) ? o : 0;
        return (wasPrimary, order);
    }
}
