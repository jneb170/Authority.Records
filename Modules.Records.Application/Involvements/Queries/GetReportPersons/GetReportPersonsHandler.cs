using Modules.Records.Application.Common.Extensions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.ReportPersons;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Involvements.Queries.GetReportPersons;

public sealed class GetReportPersonsHandler : IRequestHandler<GetReportPersonsQuery, ReportPersonsDto>
{
    private static readonly ReportPersonsDto Empty = new([], []);

    private readonly IApplicationDbContext _dbContext;
    private readonly ICurrentUserContext _currentUser;

    public GetReportPersonsHandler(IApplicationDbContext dbContext, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
    }

    public async Task<ReportPersonsDto> Handle(GetReportPersonsQuery request, CancellationToken cancellationToken)
    {
        // The agency filter hides another agency's report, and its involvements with it.
        if (!await AgencyRecordAccess.CanAccessOwnerAsync(_dbContext, request.OwnerType, request.OwnerId, cancellationToken))
            return Empty;

        // The incident's version, read before the people and the pseudonyms screening them (roadmap 1.27 follow-up).
        var incidentVersion = await IncidentEntryVersions.ReadAsync(_dbContext, request.OwnerType, request.OwnerId, cancellationToken);

        // The report's own record of each person is shown to any reader of the report; what comes from the name index
        // (its record numbers, whether the record changed or was deleted since) only to a reader of names (roadmap 1.3,
        // 1.25 slice F), as an arrest's answer withholds them.
        var canReadNames = _dbContext.Access.CanReadNames;

        var involvements = await _dbContext.NameInvolvements
            .AsNoTracking()
            .Where(x => x.OwnerType == request.OwnerType && x.OwnerId == request.OwnerId)
            .ToListAsync(cancellationToken);

        // The report keeps its people even when a name record is deleted (as a duplicate, say):
        // it has its own copy of each, and its numbers ("Victim 1") are never reused, so dropping
        // one would leave a gap. Deleted names are read past the soft-delete filter and marked; the deleted
        // record's number goes only to a reader who may see deleted names (roadmap 1.3, D30).
        var canSeeDeletedNames = _dbContext.Access.CanSeeDeletedNames;
        var nameIds = involvements.Select(x => x.NameId).Distinct().ToList();
        var names = nameIds.Count == 0
            ? new Dictionary<Guid, Name>()
            : await _dbContext.Names.AsNoTracking()
                .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(n => nameIds.Contains(n.Id))
                .ToDictionaryAsync(n => n.Id, cancellationToken);
        var homes = await PrimaryLocationsAsync(names.Values.Where(n => !n.IsDeleted), cancellationToken);
        var reportDate = await ReportPersonRules.ReportLocalDateAsync(_dbContext, request.OwnerType, request.OwnerId, cancellationToken);

        var arrestees = request.OwnerType == InvolvementOwnerTypes.Incident
            ? await LinkedArresteesAsync(request.OwnerId, canReadNames, cancellationToken)
            : [];

        // The copy of an address begins with its place's name, which can name somebody protected on another report (roadmap 1.12).
        string? AddressNow(Guid nameId) => LocationAddressText.Format(homes.GetValueOrDefault(nameId), PlaceWords.AsRecorded);
        var address = request.AsRecorded ? (_, _, left) => left : await ScreenPseudonyms.ForCopiedAddressesAsync(_dbContext, _currentUser,
            involvements.SelectMany(x => new[] { ((Guid?)x.NameId, x.Snapshot?.Address), (x.NameId, AddressNow(x.NameId)) }), cancellationToken);

        var labelIds = involvements.Select(x => x.RoleId)
            .Concat(involvements.Where(x => x.Snapshot is not null).SelectMany(x => SnapshotPicklistIds(x.Snapshot!)))
            .Concat(arrestees.SelectMany(a => new[] { a.SexId, a.RaceId }).Where(id => id.HasValue).Select(id => id!.Value))
            .Distinct()
            .ToList();
        var labels = labelIds.Count == 0
            ? new Dictionary<Guid, (string Value, string Label)>()
            : (await _dbContext.PicklistItems.AsNoTracking()
                .Where(p => labelIds.Contains(p.Id))
                .Select(p => new { p.Id, p.Value, p.Label })
                .ToListAsync(cancellationToken))
                .ToDictionary(p => p.Id, p => (p.Value, p.Label));

        string? Label(Guid? id) => id is { } value && labels.TryGetValue(value, out var item) ? item.Label : null;

        var people = involvements
            .Where(x => names.ContainsKey(x.NameId))
            .Select(x =>
            {
                var name = names[x.NameId];
                labels.TryGetValue(x.RoleId, out var role);
                // A deleted record is not compared: there is nothing to refresh the copy from. Nor is an address that differs only in what the
                // caller is not shown: that it does would say something is hidden.
                var addressNow = AddressNow(name.Id);
                if (address(name.Id, addressNow, addressNow) == address(name.Id, x.Snapshot?.Address, x.Snapshot?.Address))
                    addressNow = x.Snapshot?.Address;
                var differs = canReadNames && !name.IsDeleted
                    && (x.Snapshot is null || !x.Snapshot.HasSameValuesAs(ReportPersonSnapshot.Of(name, addressNow, Guid.Empty)));
                var hidden = name.IsDeleted && !canSeeDeletedNames;
                return new ReportPersonDto(
                    x.Id,
                    x.NameId,
                    canReadNames && !hidden ? name.RecordNumber : null,
                    canReadNames && name.IsDeleted,
                    x.RoleId,
                    role.Value,
                    role.Label,
                    x.SequenceNumber,
                    x.InvolvedOn,
                    x.Snapshot is null ? null : ToDto(x.Snapshot, Label, canReadNames, hidden ? name.RecordNumber : null),
                    x.AgeOn(reportDate),
                    x.StatementTaken,
                    x.EstimatedAgeLow,
                    x.EstimatedAgeHigh,
                    x.DescriptionAtTime,
                    differs,
                    x.LinkedAtUtc)
                {
                    OrganizationType = canReadNames && !hidden && name.NameType == NameTypes.Business ? name.OrganizationTypeCode : null,
                    IncidentVersion = incidentVersion,
                };
            })
            .OrderBy(p => p.RoleLabel ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.SequenceNumber)
            .ToList();

        var arresteeDtos = arrestees
            .Select(a => new LinkedArresteeDto(
                a.RecordType, a.RecordId, a.RecordNumber, a.RecordNum, a.Date, a.NameId, a.NameRecordNumber,
                a.DisplayName, a.DateOfBirth, PersonAge.On(a.DateOfBirth, a.Date), Label(a.SexId), Label(a.RaceId))
            {
                NameType = a.NameType,
                NameNotInIndex = a.NameNotInIndex,
            })
            .OrderBy(a => a.Date)
            .ThenBy(a => a.RecordNumber)
            .ToList();

        if (request.AsRecorded || (people.Count == 0 && arresteeDtos.Count == 0))
            return new ReportPersonsDto(people, arresteeDtos);

        // Victim pseudonyms (roadmap 1.27): a person with one in force on the incident (or on an incident the arrest or
        // citation is linked to) is shown by it, unless the caller may see the true name, which is audited.
        var incidents = await ScreenPseudonyms.IncidentsOfAsync(_dbContext, request.OwnerType, request.OwnerId, cancellationToken);
        var screen = (await ScreenPseudonyms.LoadAsync(_dbContext, _currentUser, incidents, cancellationToken)).For(incidents);
        var recorded = involvements.ToDictionary(x => x.Id, x => x.Snapshot?.Address);
        return new ReportPersonsDto(
            // The report's own pseudonyms first: they say who, where the other rule only leaves a name out.
            people.Select(p => Screen(p, screen))
                .Select(p => p.Snapshot is { } copy ? p with { Snapshot = copy with { Address = address(p.NameId, recorded[p.InvolvementId], copy.Address) } } : p).ToList(),
            arresteeDtos.Select(a => Screen(a, screen)).ToList());
    }

    /// <summary>A person as the screen shows them under <paramref name="screen"/> (roadmap 1.27).</summary>
    private static ReportPersonDto Screen(ReportPersonDto p, ScreenSubstitution screen)
    {
        var description = screen.Text(p.DescriptionAtTime);
        var screened = p with
        {
            DescriptionAtTime = description,
            DescriptionWithheld = !string.Equals(description, p.DescriptionAtTime, StringComparison.Ordinal),
        };
        var s = p.Snapshot;
        if (screen.Person(p.NameId, s is null ? null : PrintedName(s.FirstName, s.MiddleName, s.LastOrBusinessName), s?.DateOfBirth) is not { } shown)
            return screened with { Snapshot = Screen(s, screen, shown: null) };
        if (!shown.Hide)
            return screened with { Pseudonym = shown.PseudonymShown };
        return screened with
        {
            NameId = Guid.Empty,
            NameRecordNumber = null,
            NameRecordDiffers = false,
            OrganizationType = null,
            Pseudonym = shown.PseudonymShown,
            NameWithheld = true,
            Snapshot = Screen(s, screen, shown),
        };
    }

    /// <summary>
    /// A record's copy of a person as the screen shows it (roadmap 1.27), a field contact's too: nothing that identifies a hidden
    /// victim, and no copy of a victim's address or phone on someone else (a household member), as the print does.
    /// </summary>
    /// <param name="shown">How the person is shown when they are a victim with a pseudonym (<see cref="ScreenSubstitution.Person"/>); null for anyone else.</param>
    internal static ReportPersonSnapshotDto? Screen(ReportPersonSnapshotDto? copy, ScreenSubstitution screen, ScreenSubstitution.Shown? shown)
    {
        if (copy is not { } s || shown is { Hide: false })
            return copy;
        if (shown is null)
        {
            var hidesPhone = screen.HidesPhone(s.Phone);
            return s with
            {
                Address = screen.Address(s.Address),
                Phone = hidesPhone ? null : s.Phone,
                PhoneExtension = hidesPhone ? null : s.PhoneExtension,
            };
        }
        return s with
        {
            DisplayName = shown.NameCell,
            LastOrBusinessName = shown.PseudonymShown ?? PrintPseudonyms.NameWithheld,
            FirstName = null,
            MiddleName = null,
            Suffix = null,
            DateOfBirth = null,
            Address = null,
            Phone = null,
            PhoneExtension = null,
            SourceNameRecordNumber = null,
        };
    }

    private static LinkedArresteeDto Screen(LinkedArresteeDto a, ScreenSubstitution screen)
    {
        // The arrest's or citation's own copy is "LAST, First Middle"; its full name in either order is a victim's.
        if (screen.Person(a.NameId, a.DisplayName, a.DateOfBirth) is not { } shown)
            return a;
        return shown.Hide
            ? a with { NameId = null, NameRecordNumber = null, DisplayName = shown.NameCell, DateOfBirth = null, Pseudonym = shown.PseudonymShown, NameWithheld = true, NameNotInIndex = false }
            : a with { Pseudonym = shown.PseudonymShown };
    }

    private static string? PrintedName(string? first, string? middle, string? last) =>
        string.Join(' ', new[] { first, middle, last }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim())) is { Length: > 0 } name ? name : null;

    /// <summary>Each person's current address in the name index, by their name's id.</summary>
    private async Task<Dictionary<Guid, Location>> PrimaryLocationsAsync(IEnumerable<Name> names, CancellationToken cancellationToken)
    {
        var byLocation = names.Where(n => n.PrimaryLocationId.HasValue).ToList();
        var locationIds = byLocation.Select(n => n.PrimaryLocationId!.Value).Distinct().ToList();
        if (locationIds.Count == 0)
            return [];

        var locations = await _dbContext.Locations.AsNoTracking()
            .Where(l => locationIds.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, cancellationToken);

        return byLocation.Where(n => locations.ContainsKey(n.PrimaryLocationId!.Value))
            .ToDictionary(n => n.Id, n => locations[n.PrimaryLocationId!.Value]);
    }

    /// <summary>
    /// The people the incident's linked arrests and citations name, from each record's own copy
    /// of the person, or from the name record when the record has none. The agency filter keeps
    /// to the reader's agency's arrests and citations.
    /// </summary>
    /// <param name="canReadNames">False: each person from the record's own copy only, with no record number of the name
    /// index, and a record with no copy is left out rather than described from the index.</param>
    private async Task<List<Arrestee>> LinkedArresteesAsync(Guid incidentId, bool canReadNames, CancellationToken cancellationToken)
    {
        var result = new List<Arrestee>();

        // Only the record types the reader can read (roadmap 1.3); the agency filter keeps to their agency.
        var access = _dbContext.Access;
        var arrests = await (
                from link in _dbContext.IncidentArrestLinks.AsNoTracking()
                join arrest in _dbContext.Arrests.AsNoTracking().WhereVisibleTo(access) on link.ArrestId equals arrest.Id
                where link.IncidentId == incidentId
                select new { arrest.Id, arrest.RecordNumber, arrest.ArrestNum, arrest.ArrestedAt, arrest.NameId })
            .ToListAsync(cancellationToken);

        var citations = await (
                from link in _dbContext.IncidentCitationLinks.AsNoTracking()
                join citation in _dbContext.Citations.AsNoTracking().WhereVisibleTo(access) on link.CitationId equals citation.Id
                where link.IncidentId == incidentId
                select new { citation.Id, citation.RecordNumber, citation.CitationNum, citation.IssueDate, citation.DefendantNameId })
            .ToListAsync(cancellationToken);

        if (arrests.Count == 0 && citations.Count == 0)
            return result;

        var arrestIds = arrests.Select(a => a.Id).ToList();
        var arrestSnapshots = arrestIds.Count == 0
            ? []
            : await _dbContext.ArrestNameSnapshots.AsNoTracking()
                .Where(s => arrestIds.Contains(s.ArrestId))
                .ToDictionaryAsync(s => s.ArrestId, cancellationToken);

        var citationIds = citations.Select(c => c.Id).ToList();
        var citationSnapshots = citationIds.Count == 0
            ? []
            : await _dbContext.CitationNameSnapshots.AsNoTracking()
                .Where(s => citationIds.Contains(s.CitationId))
                .ToDictionaryAsync(s => s.CitationId, cancellationToken);

        var nameIds = arrests.Select(a => a.NameId).Concat(citations.Select(c => c.DefendantNameId))
            .Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();
        var names = nameIds.Count == 0 || !canReadNames
            ? new Dictionary<Guid, Name>()
            : await _dbContext.Names.AsNoTracking()
                .Where(n => nameIds.Contains(n.Id))
                .ToDictionaryAsync(n => n.Id, cancellationToken);
        long? IndexNumber(Name? name, long? source) => canReadNames ? name?.RecordNumber ?? source : null;

        // A name the record holds that the reader's name index does not find (deleted, or hidden from them): the row is the
        // record's own copy, and the name cannot be linked anywhere else (ActiveNames.FindAsync finds it no more).
        bool NotInIndex(Guid? nameId, Name? name) => canReadNames && nameId is not null && name is null;

        foreach (var a in arrests)
        {
            var name = a.NameId is { } id ? names.GetValueOrDefault(id) : null;
            arrestSnapshots.TryGetValue(a.Id, out var s);
            if (s is null && name is null)
                continue;

            result.Add(s is not null
                ? new Arrestee("Arrest", a.Id, a.RecordNumber, a.ArrestNum, a.ArrestedAt, a.NameId, IndexNumber(name, s.SourceNameRecordNumber),
                    DisplayName(s.NameType, s.LastOrBusinessName, s.FirstName, s.MiddleName), s.DateOfBirth, s.SexId, s.RaceId,
                    s.NameType, NotInIndex(a.NameId, name))
                : FromName("Arrest", a.Id, a.RecordNumber, a.ArrestNum, a.ArrestedAt, name!));
        }

        foreach (var c in citations)
        {
            var name = c.DefendantNameId is { } id ? names.GetValueOrDefault(id) : null;
            citationSnapshots.TryGetValue(c.Id, out var s);
            if (s is null && name is null)
                continue;

            result.Add(s is not null
                ? new Arrestee("Citation", c.Id, c.RecordNumber, c.CitationNum, c.IssueDate, c.DefendantNameId, IndexNumber(name, s.SourceNameRecordNumber),
                    DisplayName(s.NameType, s.LastOrBusinessName, s.FirstName, s.MiddleName), s.DateOfBirth, s.SexId, s.RaceId,
                    s.NameType, NotInIndex(c.DefendantNameId, name))
                : FromName("Citation", c.Id, c.RecordNumber, c.CitationNum, c.IssueDate, name!));
        }

        return result;
    }

    private static Arrestee FromName(string type, Guid id, long recordNumber, string? number, DateTime date, Name name) =>
        new(type, id, recordNumber, number, date, name.Id, name.RecordNumber,
            DisplayName(name.NameType, name.LastOrBusinessName, name.FirstName, name.MiddleName), name.DateOfBirth, name.SexId, name.RaceId,
            name.NameType, NameNotInIndex: false);

    internal static IEnumerable<Guid> SnapshotPicklistIds(ReportPersonSnapshot s) =>
        new[] { s.SuffixId, s.SexId, s.RaceId, s.EthnicityId, s.HairColorId, s.EyeColorId, s.SkinToneId }
            .Where(id => id.HasValue)
            .Select(id => id!.Value);

    /// <param name="hiddenRecordNumber">A deleted name record's number the reader may not see: the copy does not name it.</param>
    internal static ReportPersonSnapshotDto ToDto(
        ReportPersonSnapshot s, Func<Guid?, string?> label, bool canReadNames, long? hiddenRecordNumber) => new(
        s.NameType,
        DisplayName(s.NameType, s.LastOrBusinessName, s.FirstName, s.MiddleName),
        s.LastOrBusinessName,
        s.FirstName,
        s.MiddleName,
        label(s.SuffixId),
        label(s.SexId),
        label(s.RaceId),
        label(s.EthnicityId),
        s.DateOfBirth,
        s.HeightInches,
        s.WeightLbs,
        label(s.HairColorId),
        label(s.EyeColorId),
        label(s.SkinToneId),
        s.IsUnidentified,
        s.Address,
        s.Phone,
        s.PhoneExtension,
        canReadNames && s.SourceNameRecordNumber != hiddenRecordNumber ? s.SourceNameRecordNumber : null,
        s.CapturedAtUtc);

    /// <summary>"LAST, First Middle" for a person, the name alone for a business.</summary>
    internal static string DisplayName(string nameType, string last, string? first, string? middle)
    {
        if (nameType == NameTypes.Business || string.IsNullOrWhiteSpace(first))
            return last;
        return string.IsNullOrWhiteSpace(middle) ? $"{last}, {first}" : $"{last}, {first} {middle}";
    }

    private sealed record Arrestee(
        string RecordType,
        Guid RecordId,
        long RecordNumber,
        string? RecordNum,
        DateTime Date,
        Guid? NameId,
        long? NameRecordNumber,
        string DisplayName,
        DateTime? DateOfBirth,
        Guid? SexId,
        Guid? RaceId,
        string NameType,
        bool NameNotInIndex);
}
