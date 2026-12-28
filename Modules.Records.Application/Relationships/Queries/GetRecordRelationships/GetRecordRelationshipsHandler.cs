using Modules.Records.Application.Common;
using Modules.Records.Application.Release.Pseudonyms;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Relationships.Queries.GetRecordRelationships;

public sealed class GetRecordRelationshipsHandler(
    IApplicationDbContext dbContext,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser)
    : IRequestHandler<GetRecordRelationshipsQuery, RecordRelationshipsDto?>
{
    // One snapshot of what the reader may see for the whole request, so every group is filtered alike.
    private RecordAccess? _access;
    private RecordAccess Access => _access ??= dbContext.Access;

    public Task<RecordRelationshipsDto?> Handle(
        GetRecordRelationshipsQuery request,
        CancellationToken cancellationToken)
    {
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var activeAgencyId = tenantProvider.GetAgencyId();

        return request.RecordType switch
        {
            RecordRelationshipRecordTypes.Incident => LoadIncidentAsync(jurisdictionId, activeAgencyId, request.RecordNumber, cancellationToken),
            RecordRelationshipRecordTypes.Arrest => LoadArrestAsync(jurisdictionId, activeAgencyId, request.RecordNumber, cancellationToken),
            RecordRelationshipRecordTypes.Citation => LoadCitationAsync(jurisdictionId, activeAgencyId, request.RecordNumber, cancellationToken),
            RecordRelationshipRecordTypes.Name => LoadNameAsync(jurisdictionId, activeAgencyId, request.RecordNumber, cancellationToken),
            RecordRelationshipRecordTypes.Location => LoadLocationAsync(jurisdictionId, activeAgencyId, request.RecordNumber, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(request.RecordType), request.RecordType, "Unsupported record type.")
        };
    }

    private async Task<RecordRelationshipsDto?> LoadIncidentAsync(
        Guid jurisdictionId,
        Guid activeAgencyId,
        long recordNumber,
        CancellationToken cancellationToken)
    {
        var incident = await dbContext.IncidentReadModels
            .AsNoTracking()
            .WhereVisibleTo(Access)
            .FirstOrDefaultAsync(
                x => x.JurisdictionId == jurisdictionId && x.RecordNumber == recordNumber,
                cancellationToken);

        if (incident is null)
            return null;

        var groups = new List<RecordRelationshipGroupDto>();

        if (incident.LocationId.HasValue)
        {
            var location = await dbContext.LocationReadModels
                .AsNoTracking()
                .WhereVisibleTo(Access)
                .FirstOrDefaultAsync(
                    x => x.JurisdictionId == jurisdictionId && x.Id == incident.LocationId.Value,
                    cancellationToken);

            AddGroup(groups, "Location", location is null
                ? []
                : [await LocationItemAsync(location, "Incident location", cancellationToken)]);
        }

        var arrests = await dbContext.IncidentArrestLinkReadModels
            .AsNoTracking()
            .Where(x => x.JurisdictionId == jurisdictionId && x.IncidentId == incident.Id)
            .Join(
                dbContext.ArrestReadModels.AsNoTracking().WhereVisibleTo(Access),
                link => link.ArrestId,
                arrest => arrest.Id,
                (_, arrest) => arrest)
            .OrderBy(x => x.RecordNumber)
            .ToListAsync(cancellationToken);

        var arrestNames = await LoadNamesAsync(
            jurisdictionId,
            arrests.Where(x => x.NameId.HasValue).Select(x => x.NameId!.Value),
            cancellationToken);

        // Victim pseudonyms (roadmap 1.27): an arrested victim (a dual arrest) is shown on the incident by the pseudonym.
        var screen = (await ScreenPseudonyms.LoadAsync(dbContext, currentUser, [incident.Id], cancellationToken, asking: arrests.Select(x => x.NameId))).For(incident.Id);
        AddGroup(groups, "Linked Arrests", arrests
            .Select(x => CreateArrestItem(x,
                screen.Person(x.NameId) is { Hide: true } shown ? shown.NameCell : GetNameValue(arrestNames, x.NameId), "Linked arrest"))
            .ToList());

        var citations = await dbContext.IncidentCitationLinkReadModels
            .AsNoTracking()
            .Where(x => x.JurisdictionId == jurisdictionId && x.IncidentId == incident.Id)
            .Join(
                dbContext.CitationReadModels.AsNoTracking().WhereVisibleTo(Access),
                link => link.CitationId,
                citation => citation.Id,
                (_, citation) => citation)
            .OrderBy(x => x.RecordNumber)
            .ToListAsync(cancellationToken);

        AddGroup(groups, "Linked Citations", citations
            .Select(x => CreateCitationItem(x, "Linked citation"))
            // The citation's description, with a pseudonym victim's details replaced for a caller who may not see them.
            .Select(item => item with { Subtitle = screen.Text(item.Subtitle) })
            .ToList());

        // The incident's own description, as the caller may see it.
        var source = CreateSource(incident);
        return new RecordRelationshipsDto(
            source with { Subtitle = screen.Text(source.Subtitle) },
            groups);
    }

    private async Task<RecordRelationshipsDto?> LoadArrestAsync(
        Guid jurisdictionId,
        Guid activeAgencyId,
        long recordNumber,
        CancellationToken cancellationToken)
    {
        var arrest = await dbContext.ArrestReadModels
            .AsNoTracking()
            .WhereVisibleTo(Access)
            .FirstOrDefaultAsync(
                x => x.JurisdictionId == jurisdictionId && x.RecordNumber == recordNumber,
                cancellationToken);

        if (arrest is null)
            return null;

        var groups = new List<RecordRelationshipGroupDto>();

        if (arrest.PrimaryIncidentId.HasValue)
        {
            var primaryIncident = await dbContext.IncidentReadModels
                .AsNoTracking()
                .WhereVisibleTo(Access)
                .FirstOrDefaultAsync(
                    x => x.JurisdictionId == jurisdictionId && x.Id == arrest.PrimaryIncidentId.Value,
                    cancellationToken);

            AddGroup(groups, "Primary Incident", primaryIncident is null
                ? []
                : await IncidentItemsAsync([primaryIncident], "Primary incident", cancellationToken));
        }

        var linkedIncidents = await dbContext.IncidentArrestLinkReadModels
            .AsNoTracking()
            .Where(x => x.JurisdictionId == jurisdictionId && x.ArrestId == arrest.Id)
            .Join(
                dbContext.IncidentReadModels.AsNoTracking().WhereVisibleTo(Access),
                link => link.IncidentId,
                incident => incident.Id,
                (_, incident) => incident)
            .OrderBy(x => x.RecordNumber)
            .ToListAsync(cancellationToken);

        AddGroup(groups, "Linked Incidents", await IncidentItemsAsync(linkedIncidents, "Linked incident", cancellationToken));

        if (arrest.NameId.HasValue)
        {
            var name = await dbContext.NameReadModels
                .AsNoTracking()
                .WhereVisibleTo(Access)
                .FirstOrDefaultAsync(
                    x => x.JurisdictionId == jurisdictionId && x.Id == arrest.NameId.Value,
                    cancellationToken);

            AddGroup(groups, "Suspect", name is null
                ? []
                : [CreateNameItem(name, "Suspect")]);
        }

        if (arrest.LocationId.HasValue)
        {
            var location = await dbContext.LocationReadModels
                .AsNoTracking()
                .WhereVisibleTo(Access)
                .FirstOrDefaultAsync(
                    x => x.JurisdictionId == jurisdictionId && x.Id == arrest.LocationId.Value,
                    cancellationToken);

            AddGroup(groups, "Location", location is null
                ? []
                : [await LocationItemAsync(location, "Arrest location", cancellationToken)]);
        }

        var suspectName = arrest.NameId.HasValue
            ? GetNameValue(await LoadNamesAsync(jurisdictionId, [arrest.NameId.Value], cancellationToken), arrest.NameId)
            : null;

        return new RecordRelationshipsDto(
            CreateSource(arrest, suspectName),
            groups);
    }

    private async Task<RecordRelationshipsDto?> LoadCitationAsync(
        Guid jurisdictionId,
        Guid activeAgencyId,
        long recordNumber,
        CancellationToken cancellationToken)
    {
        var citation = await dbContext.CitationReadModels
            .AsNoTracking()
            .WhereVisibleTo(Access)
            .FirstOrDefaultAsync(
                x => x.JurisdictionId == jurisdictionId && x.RecordNumber == recordNumber,
                cancellationToken);

        if (citation is null)
            return null;

        var groups = new List<RecordRelationshipGroupDto>();

        var linkedIncidents = await dbContext.IncidentCitationLinkReadModels
            .AsNoTracking()
            .Where(x => x.JurisdictionId == jurisdictionId && x.CitationId == citation.Id)
            .Join(
                dbContext.IncidentReadModels.AsNoTracking().WhereVisibleTo(Access),
                link => link.IncidentId,
                incident => incident.Id,
                (_, incident) => incident)
            .OrderBy(x => x.RecordNumber)
            .ToListAsync(cancellationToken);

        AddGroup(groups, "Linked Incidents", await IncidentItemsAsync(linkedIncidents, "Linked incident", cancellationToken));

        if (citation.LocationId.HasValue)
        {
            var location = await dbContext.LocationReadModels
                .AsNoTracking()
                .WhereVisibleTo(Access)
                .FirstOrDefaultAsync(
                    x => x.JurisdictionId == jurisdictionId && x.Id == citation.LocationId.Value,
                    cancellationToken);

            AddGroup(groups, "Location", location is null
                ? []
                : [await LocationItemAsync(location, "Citation location", cancellationToken)]);
        }

        return new RecordRelationshipsDto(
            CreateSource(citation),
            groups);
    }

    private async Task<RecordRelationshipsDto?> LoadNameAsync(
        Guid jurisdictionId,
        Guid activeAgencyId,
        long recordNumber,
        CancellationToken cancellationToken)
    {
        // Names are the jurisdiction's shared master index, so any agency can see the name;
        // only the arrests and citations below are limited to the active agency (#118).
        var name = await dbContext.NameReadModels
            .AsNoTracking()
            .WhereVisibleTo(Access)
            .FirstOrDefaultAsync(
                x => x.JurisdictionId == jurisdictionId && x.RecordNumber == recordNumber,
                cancellationToken);

        if (name is null)
            return null;

        var groups = new List<RecordRelationshipGroupDto>();

        var arrests = await dbContext.ArrestReadModels
            .AsNoTracking()
            .WhereVisibleTo(Access)
            .Where(x => x.JurisdictionId == jurisdictionId && x.NameId == name.Id)
            .OrderBy(x => x.RecordNumber)
            .ToListAsync(cancellationToken);

        AddGroup(groups, "Related Arrests", arrests
            .Select(x => CreateArrestItem(x, FormatName(name), "Suspect named in arrest"))
            .ToList());

        var citations = await dbContext.CitationReadModels
            .AsNoTracking()
            .WhereVisibleTo(Access)
            .Where(x => x.JurisdictionId == jurisdictionId && x.DefendantNameId == name.Id)
            .OrderBy(x => x.RecordNumber)
            .ToListAsync(cancellationToken);

        AddGroup(groups, "Related Citations", citations
            .Select(x => CreateCitationItem(x, "Defendant named in citation"))
            .ToList());

        if (name.PrimaryLocationId.HasValue)
        {
            var primaryLocation = await dbContext.LocationReadModels
                .AsNoTracking()
                .WhereVisibleTo(Access)
                .FirstOrDefaultAsync(
                    x => x.JurisdictionId == jurisdictionId && x.Id == name.PrimaryLocationId.Value,
                    cancellationToken);

            AddGroup(groups, "Primary Location", primaryLocation is null
                ? []
                : [await LocationItemAsync(primaryLocation, "Primary location", cancellationToken)]);
        }

        if (name.SecondaryLocationId.HasValue)
        {
            var secondaryLocation = await dbContext.LocationReadModels
                .AsNoTracking()
                .WhereVisibleTo(Access)
                .FirstOrDefaultAsync(
                    x => x.JurisdictionId == jurisdictionId && x.Id == name.SecondaryLocationId.Value,
                    cancellationToken);

            AddGroup(groups, "Secondary Location", secondaryLocation is null
                ? []
                : [await LocationItemAsync(secondaryLocation, "Secondary location", cancellationToken)]);
        }

        return new RecordRelationshipsDto(
            CreateSource(name),
            groups);
    }

    private async Task<RecordRelationshipsDto?> LoadLocationAsync(
        Guid jurisdictionId,
        Guid activeAgencyId,
        long recordNumber,
        CancellationToken cancellationToken)
    {
        var location = await dbContext.LocationReadModels
            .AsNoTracking()
            .WhereVisibleTo(Access)
            .FirstOrDefaultAsync(
                x => x.JurisdictionId == jurisdictionId && x.RecordNumber == recordNumber,
                cancellationToken);

        if (location is null)
            return null;

        var groups = new List<RecordRelationshipGroupDto>();

        var incidents = await dbContext.IncidentReadModels
            .AsNoTracking()
            .WhereVisibleTo(Access)
            .Where(x => x.JurisdictionId == jurisdictionId && x.LocationId == location.Id)
            .OrderBy(x => x.RecordNumber)
            .ToListAsync(cancellationToken);

        AddGroup(groups, "Related Incidents", await IncidentItemsAsync(incidents, "Incident at this location", cancellationToken));

        var arrests = await dbContext.ArrestReadModels
            .AsNoTracking()
            .WhereVisibleTo(Access)
            .Where(x => x.JurisdictionId == jurisdictionId && x.LocationId == location.Id)
            .OrderBy(x => x.RecordNumber)
            .ToListAsync(cancellationToken);

        var arrestNames = await LoadNamesAsync(
            jurisdictionId,
            arrests.Where(x => x.NameId.HasValue).Select(x => x.NameId!.Value),
            cancellationToken);

        AddGroup(groups, "Related Arrests", arrests
            .Select(x => CreateArrestItem(x, GetNameValue(arrestNames, x.NameId), "Arrest at this location"))
            .ToList());

        var citations = await dbContext.CitationReadModels
            .AsNoTracking()
            .WhereVisibleTo(Access)
            .Where(x => x.JurisdictionId == jurisdictionId && x.LocationId == location.Id)
            .OrderBy(x => x.RecordNumber)
            .ToListAsync(cancellationToken);

        AddGroup(groups, "Related Citations", citations
            .Select(x => CreateCitationItem(x, "Citation at this location"))
            .ToList());

        var names = await dbContext.NameReadModels
            .AsNoTracking()
            .WhereVisibleTo(Access)
            .Where(x => x.JurisdictionId == jurisdictionId &&
                (x.PrimaryLocationId == location.Id || x.SecondaryLocationId == location.Id))
            .OrderBy(x => x.RecordNumber)
            .ToListAsync(cancellationToken);

        AddGroup(groups, "Related Names", names
            .Select(x => CreateNameItem(
                x,
                x.PrimaryLocationId == location.Id && x.SecondaryLocationId == location.Id
                    ? "Primary and secondary location"
                    : x.PrimaryLocationId == location.Id
                        ? "Primary location"
                        : "Secondary location"))
            .ToList());

        return new RecordRelationshipsDto(
            CreateSource(location, await WordsAsync(location, cancellationToken)),
            groups);
    }

    private async Task<Dictionary<Guid, string>> LoadNamesAsync(
        Guid jurisdictionId,
        IEnumerable<Guid> nameIds,
        CancellationToken cancellationToken)
    {
        return await dbContext.NameReadModels
            .AsNoTracking()
            .WhereVisibleTo(Access)
            .Where(x => x.JurisdictionId == jurisdictionId && nameIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, FormatName, cancellationToken);
    }

    private static void AddGroup(
        ICollection<RecordRelationshipGroupDto> groups,
        string title,
        IReadOnlyList<RecordRelationshipItemDto> items)
    {
        if (items.Count > 0)
        {
            groups.Add(new RecordRelationshipGroupDto(title, items));
        }
    }

    private static RecordRelationshipSourceDto CreateSource(IncidentReadModel incident) =>
        new(
            RecordRelationshipRecordTypes.Incident,
            incident.RecordNumber,
            BuildIncidentTitle(incident),
            NullIfWhiteSpace(incident.Description),
            RecordRelationshipAddresses.Of(RecordRelationshipRecordTypes.Incident, incident.RecordNumber));

    private static RecordRelationshipSourceDto CreateSource(ArrestReadModel arrest, string? suspectName) =>
        new(
            RecordRelationshipRecordTypes.Arrest,
            arrest.RecordNumber,
            BuildArrestTitle(arrest),
            NullIfWhiteSpace(suspectName),
            RecordRelationshipAddresses.Of(RecordRelationshipRecordTypes.Arrest, arrest.RecordNumber));

    private static RecordRelationshipSourceDto CreateSource(CitationReadModel citation) =>
        new(
            RecordRelationshipRecordTypes.Citation,
            citation.RecordNumber,
            BuildCitationTitle(citation),
            NullIfWhiteSpace(citation.Description),
            RecordRelationshipAddresses.Of(RecordRelationshipRecordTypes.Citation, citation.RecordNumber));

    private static RecordRelationshipSourceDto CreateSource(NameReadModel name) =>
        new(
            RecordRelationshipRecordTypes.Name,
            name.RecordNumber,
            FormatName(name),
            name.NameType,
            RecordRelationshipAddresses.Of(RecordRelationshipRecordTypes.Name, name.RecordNumber));

    private static RecordRelationshipSourceDto CreateSource(LocationReadModel location, PlaceWords words) =>
        new(
            RecordRelationshipRecordTypes.Location,
            location.RecordNumber,
            BuildLocationTitle(location, words),
            BuildLocationSubtitle(location, words),
            RecordRelationshipAddresses.Of(RecordRelationshipRecordTypes.Location, location.RecordNumber));

    /// <summary>
    /// The incidents as items, each one's description with the details of a victim with a pseudonym on it replaced for a
    /// caller who may not see them (roadmap 1.27).
    /// </summary>
    private async Task<IReadOnlyList<RecordRelationshipItemDto>> IncidentItemsAsync(
        IReadOnlyList<IncidentReadModel> incidents, string relationshipLabel, CancellationToken cancellationToken)
    {
        var screens = await ScreenPseudonyms.LoadAsync(dbContext, currentUser, incidents.Select(x => (Guid?)x.Id), cancellationToken);
        return incidents.Select(x =>
        {
            var item = CreateIncidentItem(x, relationshipLabel);
            return item with { Subtitle = screens.For(x.Id).Text(item.Subtitle) };
        }).ToList();
    }

    private static RecordRelationshipItemDto CreateIncidentItem(IncidentReadModel incident, string relationshipLabel) =>
        new(
            RecordRelationshipRecordTypes.Incident,
            incident.RecordNumber,
            BuildIncidentTitle(incident),
            NullIfWhiteSpace(incident.Description),
            RecordRelationshipAddresses.Of(RecordRelationshipRecordTypes.Incident, incident.RecordNumber),
            relationshipLabel);

    private static RecordRelationshipItemDto CreateArrestItem(ArrestReadModel arrest, string? suspectName, string relationshipLabel) =>
        new(
            RecordRelationshipRecordTypes.Arrest,
            arrest.RecordNumber,
            BuildArrestTitle(arrest),
            NullIfWhiteSpace(suspectName),
            RecordRelationshipAddresses.Of(RecordRelationshipRecordTypes.Arrest, arrest.RecordNumber),
            relationshipLabel);

    private static RecordRelationshipItemDto CreateCitationItem(CitationReadModel citation, string relationshipLabel) =>
        new(
            RecordRelationshipRecordTypes.Citation,
            citation.RecordNumber,
            BuildCitationTitle(citation),
            NullIfWhiteSpace(citation.Description),
            RecordRelationshipAddresses.Of(RecordRelationshipRecordTypes.Citation, citation.RecordNumber),
            relationshipLabel);

    private static RecordRelationshipItemDto CreateNameItem(NameReadModel name, string relationshipLabel) =>
        new(
            RecordRelationshipRecordTypes.Name,
            name.RecordNumber,
            FormatName(name),
            name.NameType,
            RecordRelationshipAddresses.Of(RecordRelationshipRecordTypes.Name, name.RecordNumber),
            relationshipLabel);

    private async Task<RecordRelationshipItemDto> LocationItemAsync(
        LocationReadModel location, string relationshipLabel, CancellationToken cancellationToken)
    {
        var words = await WordsAsync(location, cancellationToken);
        return new(
            RecordRelationshipRecordTypes.Location,
            location.RecordNumber,
            BuildLocationTitle(location, words),
            BuildLocationSubtitle(location, words),
            RecordRelationshipAddresses.Of(RecordRelationshipRecordTypes.Location, location.RecordNumber),
            relationshipLabel);
    }

    /// <summary>What this caller is shown of the place's words: not a protected person's name (roadmap 1.12).</summary>
    private Task<PlaceWords> WordsAsync(LocationReadModel location, CancellationToken cancellationToken) =>
        ScreenPseudonyms.ForPlacesAsync(dbContext, currentUser, [location], cancellationToken);

    private static string BuildIncidentTitle(IncidentReadModel incident) =>
        string.IsNullOrWhiteSpace(incident.IncidentNum)
            ? $"Incident #{incident.RecordNumber}"
            : incident.IncidentNum;

    private static string BuildArrestTitle(ArrestReadModel arrest) =>
        string.IsNullOrWhiteSpace(arrest.ArrestNum)
            ? $"Arrest #{arrest.RecordNumber}"
            : arrest.ArrestNum;

    private static string BuildCitationTitle(CitationReadModel citation) =>
        string.IsNullOrWhiteSpace(citation.CitationNum)
            ? $"Citation #{citation.RecordNumber}"
            : citation.CitationNum;

    private static string FormatName(NameReadModel name)
    {
        if (name.NameType == NameTypes.Person)
        {
            var parts = new List<string> { name.LastOrBusinessName };
            if (!string.IsNullOrWhiteSpace(name.FirstName))
            {
                parts.Add($", {name.FirstName}");
            }

            if (!string.IsNullOrWhiteSpace(name.MiddleName))
            {
                parts.Add($" {name.MiddleName}");
            }

            return string.Concat(parts);
        }

        return name.LastOrBusinessName;
    }

    private static string BuildLocationTitle(LocationReadModel location, PlaceWords words) =>
        words.FirstName(location.Id, location.CommonPlaceName) is { } name && !string.IsNullOrWhiteSpace(name)
            ? name
            : LocationAddressText.PlaceLabel(location, words) is { } place
                ? place
                : AddressOf(location, words);

    private static string AddressOf(LocationReadModel location, PlaceWords words) =>
        words.AddressInLine(location.Id, location.Address) is { } address && !string.IsNullOrWhiteSpace(address)
            ? address
            : string.Join(", ", new[] { location.StreetAddress, location.City }.Where(part => !string.IsNullOrWhiteSpace(part)));

    private static string? BuildLocationSubtitle(LocationReadModel location, PlaceWords words)
    {
        // A place that is not a street address (roadmap 1.12): what the title leaves out of its name, description, streets and address.
        if (location.Kind != LocationKinds.Address)
        {
            var title = BuildLocationTitle(location, words);
            var rest = new[] { LocationAddressText.PlaceLabel(location, words), LocationAddressText.PlaceDetail(location, words) }.Where(t => t is not null && t != title);
            return NullIfWhiteSpace(string.Join(", ", rest)) ?? NullIfWhiteSpace(location.City);
        }

        var address = AddressOf(location, words);
        return NullIfWhiteSpace(address == BuildLocationTitle(location, words) ? location.City : address);
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? GetNameValue(IReadOnlyDictionary<Guid, string> names, Guid? nameId) =>
        nameId.HasValue && names.TryGetValue(nameId.Value, out var name)
            ? name
            : null;
}
