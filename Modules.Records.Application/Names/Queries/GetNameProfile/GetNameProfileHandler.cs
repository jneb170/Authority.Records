using Modules.Records.Application.Release.Pseudonyms;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Organizations.People;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Queries.GetNameProfile;

/// <summary>
/// Reads the detail rows through the name, which carries the jurisdiction and soft-delete
/// filters, so a deleted name returns null. Removed rows are left out. The rows hold ids only; labels, addresses and
/// report numbers are looked up here. Source reports are resolved through the reader's
/// agency scope, so a report from another agency shows its type and no number, and a row whose report is closed to the
/// reader by a mark (a sealed one above all) is left out whole.
/// </summary>
public sealed class GetNameProfileHandler : IRequestHandler<GetNameProfileQuery, NameProfileDto?>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly IAgencyWallClock _clock;

    public GetNameProfileHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser, IAgencyWallClock clock)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser    = currentUser;
        _clock          = clock;
    }

    public async Task<NameProfileDto?> Handle(GetNameProfileQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        // The Visibility filter leaves out a name that is only a juvenile subject the reader may not see (roadmap 1.3, D15).
        var nameQuery = _dbContext.Names.AsNoTracking()
            .Where(n => n.Id == request.NameId && n.JurisdictionId == jurisdictionId);

        if (!await nameQuery.AnyAsync(cancellationToken))
            return null;

        // A row learned from a report closed to the reader (sealed, or marked otherwise) is not theirs to see, value or source (3.3 D18).
        var access = _dbContext.Access;

        // One small query per kind, rather than one query joining eight collections.
        var aliases = await nameQuery.SelectMany(n => n.Aliases).Where(i => i.RemovedAtUtc == null).WhereSourceAllows(access, i => i.SourceOwnerId).ToListAsync(cancellationToken);
        var datesOfBirth = await nameQuery.SelectMany(n => n.AdditionalDatesOfBirth).Where(i => i.RemovedAtUtc == null).WhereSourceAllows(access, i => i.SourceOwnerId).ToListAsync(cancellationToken);
        var identifiers = await nameQuery.SelectMany(n => n.Identifiers).Where(i => i.RemovedAtUtc == null).WhereSourceAllows(access, i => i.SourceOwnerId).ToListAsync(cancellationToken);
        var smts = await nameQuery.SelectMany(n => n.ScarsMarksTattoos).Where(i => i.RemovedAtUtc == null).WhereSourceAllows(access, i => i.SourceOwnerId).ToListAsync(cancellationToken);
        var addresses = await nameQuery.SelectMany(n => n.Addresses).Where(i => i.RemovedAtUtc == null).WhereSourceAllows(access, i => i.SourceOwnerId).ToListAsync(cancellationToken);
        var emails = await nameQuery.SelectMany(n => n.Emails).Where(i => i.RemovedAtUtc == null).WhereSourceAllows(access, i => i.SourceOwnerId).ToListAsync(cancellationToken);
        var employersList = await nameQuery.SelectMany(n => n.Employers).Where(i => i.RemovedAtUtc == null).WhereSourceAllows(access, i => i.SourceOwnerId).ToListAsync(cancellationToken);
        // The parts this name plays for organizations (roadmap 1.13, D15): other organizations' contact rows naming it, or
        // a record merged into it (a row a merge left, D14), through the name aggregate (its filters apply to the organization
        // and to the merged records). Never this name's own contacts (A3).
        var today = DateOnly.FromDateTime(_clock.Now);
        var namedIds = new HashSet<Guid> { request.NameId };
        var mergedFrom = new List<Guid> { request.NameId };
        for (var hop = 0; hop < 5 && mergedFrom.Count > 0; hop++)
        {
            var into = mergedFrom;
            mergedFrom = (await _dbContext.Names.AsNoTracking()
                    .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId != null && into.Contains(n.MergedIntoNameId.Value))
                    .Select(n => n.Id)
                    .ToListAsync(cancellationToken))
                .Where(namedIds.Add)
                .ToList();
        }
        var namedIdList = namedIds.ToList();
        var contactRows = (await _dbContext.Names.AsNoTracking()
                .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId == null && !namedIdList.Contains(n.Id))
                .SelectMany(n => n.OrganizationContacts)
                .Where(c => namedIdList.Contains(c.ContactNameId) && c.RemovedAtUtc == null)
                .WhereSourceAllows(access, c => c.SourceOwnerId)
                .ToListAsync(cancellationToken))
            // One part per organization and role, as the people view shows it: the row held today, else the one naming this
            // name directly, else the one that ended last.
            .GroupBy(c => (c.NameId, c.RoleCode))
            .Select(g => g
                .OrderByDescending(c => c.IsCurrentOn(today))
                .ThenByDescending(c => c.ContactNameId == request.NameId)
                .ThenByDescending(c => c.ToDate ?? DateTime.MaxValue)
                .ThenBy(c => c.Id)
                .First())
            .ToList();
        var contactOrganizationIds = contactRows.Select(c => c.NameId).Distinct().ToList();
        var contactOrganizations = contactOrganizationIds.Count == 0
            ? []
            : await _dbContext.NameReadModels.AsNoTracking()
                .WhereVisibleTo(_dbContext.Access)
                .Where(n => contactOrganizationIds.Contains(n.Id) && n.MergedIntoNameId == null)
                .Select(n => new { n.Id, n.RecordNumber, n.LastOrBusinessName, n.OrganizationTypeCode, n.ClosedOn })
                .ToDictionaryAsync(n => n.Id, cancellationToken);
        contactRows = contactRows.Where(c => contactOrganizations.ContainsKey(c.NameId)).ToList();
        var timeline = new DatedHistory<NameDescriptorEntry>(
            await nameQuery.SelectMany(n => n.DescriptorHistory).WhereSourceAllows(access, e => e.SourceOwnerId).ToListAsync(cancellationToken));

        var items = new List<NameProfileItem>();
        items.AddRange(aliases);
        items.AddRange(datesOfBirth);
        items.AddRange(identifiers);
        items.AddRange(smts);
        items.AddRange(addresses);
        items.AddRange(emails);
        items.AddRange(employersList);
        items.AddRange(contactRows);

        var labels = await PicklistLabelsAsync(items, timeline.Entries, cancellationToken);
        var sources = await SourceNumbersAsync(
            items.Select(i => (i.SourceOwnerType, i.SourceOwnerId))
                .Concat(timeline.Entries.Select(e => (e.SourceOwnerType, e.SourceOwnerId))),
            cancellationToken);

        var locationIds = addresses.Select(a => a.LocationId).Distinct().ToList();
        var locations = await _dbContext.LocationReadModels.AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .Where(l => locationIds.Contains(l.Id))
            .Select(l => new { l.Id, l.RecordNumber, l.Address, l.StreetNumber, l.StreetAddress, l.City })
            .ToDictionaryAsync(l => l.Id, cancellationToken);

        var employerIds = employersList.Where(e => e.EmployerNameId.HasValue).Select(e => e.EmployerNameId!.Value).Distinct().ToList();
        var employers = await _dbContext.NameReadModels.AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .Where(n => employerIds.Contains(n.Id))
            .Select(n => new { n.Id, n.RecordNumber })
            .ToDictionaryAsync(n => n.Id, n => n.RecordNumber, cancellationToken);

        // A source of a type the reader cannot read (roadmap 1.3) is not named at all: "from another agency's arrest"
        // would tell them the person has one, and would be wrong for their own agency's.
        // Victim pseudonyms (roadmap 1.27): a detail that came from a report on which this person is a victim with one in
        // force does not name that report to a reader who may not see the true name, as an unreadable source is not named.
        var sourceOwners = items.Select(i => (i.SourceOwnerType, i.SourceOwnerId))
            .Concat(timeline.Entries.Select(e => (e.SourceOwnerType, e.SourceOwnerId)))
            .Where(x => x.SourceOwnerType is not null && x.SourceOwnerId is not null)
            .Select(x => (Type: x.SourceOwnerType!, Id: x.SourceOwnerId!.Value)).Distinct().ToList();
        var incidentsOf = new Dictionary<Guid, IReadOnlyList<Guid?>>();
        foreach (var (type, id) in sourceOwners)
            incidentsOf[id] = await ScreenPseudonyms.IncidentsOfAsync(_dbContext, type, id, cancellationToken);
        var screen = await ScreenPseudonyms.LoadAsync(_dbContext, _currentUser, incidentsOf.Values.SelectMany(x => x), cancellationToken);
        NameDetailProvenanceDto Provenance(DateTime recordedAt, Guid recordedBy, string? ownerType, Guid? ownerId)
        {
            if (ownerType is not null && !access.CanReadOwner(ownerType))
                return new NameDetailProvenanceDto(recordedAt, recordedBy, null, null, null, null);
            if (ownerId is { } sourceId && incidentsOf.TryGetValue(sourceId, out var protecting)
                && screen.For(protecting).Person(request.NameId) is { Hide: true })
                return new NameDetailProvenanceDto(recordedAt, recordedBy, null, null, null, null);
            var visible = ownerId is { } id && sources.TryGetValue(id, out var source) ? source : default((long, string?)?);
            return new NameDetailProvenanceDto(
                recordedAt, recordedBy, ownerType,
                visible.HasValue ? ownerId : null,
                visible?.Item1,
                visible?.Item2);
        }

        NameDetailProvenanceDto Of(NameProfileItem i) => Provenance(i.RecordedAtUtc, i.RecordedByUserId, i.SourceOwnerType, i.SourceOwnerId);
        string? Label(Guid? id) => id is { } x && labels.TryGetValue(x, out var l) ? l.Label : null;

        var agencyId = _tenantProvider.GetAgencyId();
        var review = contactRows.Count == 0
            ? new OrganizationPeopleRules.ReviewRule(0, today, _clock.EntryZone(null))
            : await OrganizationPeopleRules.ReviewRuleAsync(_dbContext, _tenantProvider, _clock, cancellationToken);
        // Who recorded a contact is shown only to the agency that recorded it (D15).
        OrganizationRowProvenanceDto ContactProvenance(NameOrganizationContact c)
        {
            var p = Of(c);
            return new OrganizationRowProvenanceDto(p.RecordedAtUtc, c.RecordedByAgencyId == agencyId ? p.RecordedByUserId : null,
                p.SourceOwnerType, p.SourceOwnerId, p.SourceRecordNumber, p.SourceNumber);
        }

        var current = timeline.Current;
        return new NameProfileDto(
            request.NameId,
            aliases
                .OrderBy(a => a.LastOrBusinessName).ThenBy(a => a.FirstName)
                .Select(a => new NameAliasDto(a.Id, a.AliasTypeId, Label(a.AliasTypeId),
                    a.LastOrBusinessName, a.FirstName, a.MiddleName, Of(a),
                    a.AliasTypeId is { } typeId && labels.TryGetValue(typeId, out var aliasType) ? aliasType.Value : null,
                    a.FromDate, a.ToDate))
                .ToList(),
            datesOfBirth
                .OrderBy(d => d.DateOfBirth)
                .Select(d => new NameAdditionalDateOfBirthDto(d.Id, d.DateOfBirth, Of(d)))
                .ToList(),
            identifiers
                .OrderBy(i => Label(i.IdentifierTypeId)).ThenBy(i => i.Value)
                .Select(i => new NameIdentifierDto(i.Id, i.IdentifierTypeId,
                    labels.TryGetValue(i.IdentifierTypeId, out var t) ? t.Value : null, Label(i.IdentifierTypeId),
                    i.Value, i.IssuingAuthority, Of(i)))
                .ToList(),
            smts
                .OrderBy(s => s.RecordedAtUtc)
                .Select(s => new NameScarMarkTattooDto(s.Id, s.TypeId, Label(s.TypeId),
                    s.BodyLocationId, Label(s.BodyLocationId), s.Description, Of(s)))
                .ToList(),
            addresses
                .OrderBy(a => a.ToDate.HasValue).ThenByDescending(a => a.FromDate ?? a.RecordedAtUtc)
                .Select(a =>
                {
                    locations.TryGetValue(a.LocationId, out var loc);
                    var text = loc is null ? null
                        : !string.IsNullOrWhiteSpace(loc.Address) ? loc.Address
                        : string.Join(", ", new[] { $"{loc.StreetNumber} {loc.StreetAddress}".Trim(), loc.City }
                            .Where(p => !string.IsNullOrWhiteSpace(p)));
                    return new NameAddressDto(a.Id, a.LocationId, loc?.RecordNumber, text,
                        a.AddressTypeId, Label(a.AddressTypeId), a.FromDate, a.ToDate, Of(a));
                })
                .ToList(),
            emails
                .OrderBy(e => e.Address)
                .Select(e => new NameEmailDto(e.Id, e.Address, Of(e)))
                .ToList(),
            employersList
                .OrderBy(e => e.ToDate.HasValue).ThenByDescending(e => e.FromDate ?? e.RecordedAtUtc)
                .Select(e => new NameEmployerDto(e.Id, e.EmployerName, e.EmployerNameId,
                    e.EmployerNameId is { } eid && employers.TryGetValue(eid, out var rn) ? rn : null,
                    e.Occupation, e.FromDate, e.ToDate, Of(e)))
                .ToList(),
            timeline.Entries
                .AsEnumerable()
                .Reverse()
                .Select(e => new NameDescriptorEntryDto(e.Id, e.EffectiveDate, ReferenceEquals(e, current),
                    e.HeightInches, e.WeightLbs,
                    e.HairColorId, Label(e.HairColorId),
                    e.EyeColorId, Label(e.EyeColorId),
                    e.SkinToneId, Label(e.SkinToneId),
                    Provenance(e.RecordedAtUtc, e.RecordedByUserId, e.SourceOwnerType, e.SourceOwnerId)))
                .ToList(),
            contactRows
                .Select(c => (Row: c, Organization: contactOrganizations[c.NameId]))
                .OrderByDescending(x => x.Row.IsCurrentOn(today))
                .ThenBy(x => x.Organization.LastOrBusinessName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => OrganizationContactRoles.All.ToList().IndexOf(x.Row.RoleCode))
                .Select(x => new NameOrganizationRoleDto(
                    x.Row.Id, x.Organization.Id, x.Organization.RecordNumber, x.Organization.LastOrBusinessName,
                    x.Organization.OrganizationTypeCode, x.Organization.ClosedOn,
                    x.Row.RoleCode, OrganizationContactRoles.Label(x.Row.RoleCode),
                    x.Row.FromDate, x.Row.ToDate, x.Row.IsCurrentOn(today), x.Row.Phone, x.Row.ReviewedOn,
                    review.DueSince(x.Row),
                    ContactProvenance(x.Row)))
                .ToList());
    }

    private async Task<Dictionary<Guid, (string Value, string Label)>> PicklistLabelsAsync(
        IEnumerable<NameProfileItem> items,
        IEnumerable<NameDescriptorEntry> descriptors,
        CancellationToken cancellationToken)
    {
        var ids = new HashSet<Guid>();
        foreach (var item in items)
        {
            switch (item)
            {
                case NameAlias a when a.AliasTypeId is { } x: ids.Add(x); break;
                case NameIdentifier i: ids.Add(i.IdentifierTypeId); break;
                case NameScarMarkTattoo s:
                    if (s.TypeId is { } t) ids.Add(t);
                    if (s.BodyLocationId is { } b) ids.Add(b);
                    break;
                case NameAddress a when a.AddressTypeId is { } x: ids.Add(x); break;
            }
        }

        foreach (var e in descriptors)
        {
            if (e.HairColorId is { } h) ids.Add(h);
            if (e.EyeColorId is { } y) ids.Add(y);
            if (e.SkinToneId is { } s) ids.Add(s);
        }

        if (ids.Count == 0)
            return [];

        return await _dbContext.PicklistItems.AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.Value, p.Label })
            .ToDictionaryAsync(p => p.Id, p => (p.Value, p.Label), cancellationToken);
    }

    /// <summary>Report numbers for the source reports the reader's agency can see.</summary>
    private async Task<Dictionary<Guid, (long RecordNumber, string? Number)>> SourceNumbersAsync(
        IEnumerable<(string? OwnerType, Guid? OwnerId)> sources,
        CancellationToken cancellationToken)
    {
        var byType = sources
            .Where(s => s.OwnerType is not null && s.OwnerId.HasValue)
            .GroupBy(s => s.OwnerType!)
            .ToDictionary(g => g.Key, g => g.Select(s => s.OwnerId!.Value).Distinct().ToList());

        var result = new Dictionary<Guid, (long, string?)>();
        if (byType.Count == 0)
            return result;


        if (byType.TryGetValue(InvolvementOwnerTypes.Incident, out var incidentIds))
            foreach (var x in await _dbContext.IncidentReadModels.AsNoTracking().WhereVisibleTo(_dbContext.Access)
                         .Where(i => incidentIds.Contains(i.Id) && !i.IsDeleted)
                         .Select(i => new { i.Id, i.RecordNumber, i.IncidentNum })
                         .ToListAsync(cancellationToken))
                result[x.Id] = (x.RecordNumber, x.IncidentNum);

        if (byType.TryGetValue(InvolvementOwnerTypes.Arrest, out var arrestIds))
            foreach (var x in await _dbContext.ArrestReadModels.AsNoTracking().WhereVisibleTo(_dbContext.Access)
                         .Where(a => arrestIds.Contains(a.Id))
                         .Select(a => new { a.Id, a.RecordNumber, a.ArrestNum })
                         .ToListAsync(cancellationToken))
                result[x.Id] = (x.RecordNumber, x.ArrestNum);

        if (byType.TryGetValue(InvolvementOwnerTypes.Citation, out var citationIds))
            foreach (var x in await _dbContext.CitationReadModels.AsNoTracking().WhereVisibleTo(_dbContext.Access)
                         .Where(c => citationIds.Contains(c.Id))
                         .Select(c => new { c.Id, c.RecordNumber, c.CitationNum })
                         .ToListAsync(cancellationToken))
                result[x.Id] = (x.RecordNumber, x.CitationNum);

        return result;
    }
}
