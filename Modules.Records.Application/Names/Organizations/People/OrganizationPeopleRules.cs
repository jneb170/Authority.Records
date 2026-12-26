using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Organizations.People;

/// <summary>
/// What the organization's people view (D15) and its location's organizations (D16) share: a name reached through an
/// organization is shown as the name index shows it to the reader, or not at all; a row's source report is screened by that
/// row's own person; who recorded a contact is shown only to the agency that recorded it; and "due for review" follows the
/// reader's agency's setting (A9).
/// </summary>
internal static class OrganizationPeopleRules
{
    /// <summary>How many merges a name is followed through to the record that holds it now.</summary>
    private const int MaxMergeHops = 5;

    /// <summary>A name as the people view shows it.</summary>
    public sealed record ShownName(
        Guid Id, long RecordNumber, string NameType, string LastOrBusinessName, string? FirstName, string? MiddleName, string? PrimaryPhone);

    /// <summary>
    /// The names <paramref name="nameIds"/> are now, as the reader may see them (roadmap 1.13, D15): each through the name
    /// index's filter (<c>WhereVisibleTo</c>: the reader reads names, and one that is only a juvenile subject only when they
    /// qualify), in the jurisdiction, and a name merged into another record as that record, followed through merges. A name
    /// the reader may not see, or deleted, is missing from the answer, so its row is not shown at all: a row with no name
    /// would still say that someone holds the part.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, ShownName>> NamesNowAsync(
        IApplicationDbContext db, Guid jurisdictionId, IEnumerable<Guid> nameIds, CancellationToken cancellationToken)
    {
        var shown = new Dictionary<Guid, ShownName>();
        var pending = nameIds.Distinct().ToDictionary(id => id, id => id); // asked id -> id to read next
        for (var hop = 0; hop <= MaxMergeHops && pending.Count > 0; hop++)
        {
            var ids = pending.Values.Distinct().ToList();
            var rows = await db.NameReadModels.AsNoTracking()
                .WhereVisibleTo(db.Access)
                .Where(n => n.JurisdictionId == jurisdictionId && ids.Contains(n.Id))
                .Select(n => new
                {
                    n.Id, n.RecordNumber, n.NameType, n.LastOrBusinessName, n.FirstName, n.MiddleName, n.PrimaryPhone, n.MergedIntoNameId,
                })
                .ToDictionaryAsync(n => n.Id, cancellationToken);

            var next = new Dictionary<Guid, Guid>();
            foreach (var (asked, current) in pending)
            {
                if (!rows.TryGetValue(current, out var row))
                    continue;
                if (row.MergedIntoNameId is { } survivor)
                    next[asked] = survivor;
                else
                    shown[asked] = new ShownName(row.Id, row.RecordNumber, row.NameType, row.LastOrBusinessName, row.FirstName,
                        row.MiddleName, row.PrimaryPhone);
            }

            pending = next;
        }

        return shown;
    }

    /// <summary>The reading agency's months before a contact is due for review (A9), its today and its zone.</summary>
    public static async Task<ReviewRule> ReviewRuleAsync(
        IApplicationDbContext db, ITenantProvider tenantProvider, IAgencyWallClock clock, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, tenantProvider.GetAgencyId(), cancellationToken);
        return new ReviewRule(
            settings.EffectiveInt(ConfigurationKeys.OrganizationContactReviewMonths), DateOnly.FromDateTime(clock.Now), clock.EntryZone(null));
    }

    /// <summary>
    /// The reading agency's review rule (D13, A9): <see cref="Months"/> before a contact is due, counted in its own calendar
    /// (<see cref="Zone"/>), so a row recorded late in the evening counts from that evening's date, not the next UTC day.
    /// </summary>
    public sealed record ReviewRule(int Months, DateOnly Today, TimeZoneInfo Zone)
    {
        public DateOnly? DueSince(NameOrganizationContact contact) =>
            OrganizationContactRoles.DueForReviewSince(contact.ReviewedOn, RecordedOn(contact.RecordedAtUtc), Months, Today);

        private DateOnly RecordedOn(DateTime recordedAtUtc) =>
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(recordedAtUtc, DateTimeKind.Utc), Zone));
    }

    /// <summary>
    /// The source reports of rows shown through an organization, screened as a name's profile screens its own rows' sources,
    /// but each by the row's own person (D15): a report of a type the reader cannot read is not named at all, another agency's
    /// (or one the reader may not see) shows its type only, and one where the row's person is a victim with a pseudonym in
    /// force is not named to a reader who may not see the true name (1.27).
    /// </summary>
    public sealed class SourceScreen
    {
        private readonly RecordAccess _access;
        private readonly IReadOnlyDictionary<Guid, (long RecordNumber, string? Number)> _visible;
        private readonly IReadOnlyDictionary<Guid, IReadOnlyList<Guid?>> _incidentsOf;
        private readonly ScreenPseudonyms _pseudonyms;

        private SourceScreen(
            RecordAccess access,
            IReadOnlyDictionary<Guid, (long, string?)> visible,
            IReadOnlyDictionary<Guid, IReadOnlyList<Guid?>> incidentsOf,
            ScreenPseudonyms pseudonyms)
        {
            _access = access;
            _visible = visible;
            _incidentsOf = incidentsOf;
            _pseudonyms = pseudonyms;
        }

        /// <param name="personIds">Everyone <see cref="Provenance"/> will be asked about.</param>
        public static async Task<SourceScreen> LoadAsync(
            IApplicationDbContext db, ICurrentUserContext user, IEnumerable<(string? OwnerType, Guid? OwnerId)> sources, IEnumerable<Guid?> personIds,
            CancellationToken cancellationToken)
        {
            var owners = sources
                .Where(s => s.OwnerType is not null && s.OwnerId is not null)
                .Select(s => (Type: s.OwnerType!, Id: s.OwnerId!.Value))
                .Distinct()
                .ToList();
            var incidentsOf = new Dictionary<Guid, IReadOnlyList<Guid?>>();
            foreach (var (type, id) in owners)
                incidentsOf[id] = await ScreenPseudonyms.IncidentsOfAsync(db, type, id, cancellationToken);
            var pseudonyms = await ScreenPseudonyms.LoadAsync(db, user, incidentsOf.Values.SelectMany(x => x), cancellationToken, asking: personIds);
            return new SourceScreen(db.Access, await VisibleNumbersAsync(db, owners, cancellationToken), incidentsOf, pseudonyms);
        }

        /// <summary>
        /// The row's provenance as the reader sees it. <paramref name="recordedByUserId"/> is null when the reader's agency did
        /// not record the row; <paramref name="personIds"/> are the row's own person, as stored and as shown now.
        /// </summary>
        public OrganizationRowProvenanceDto Provenance(
            DateTime recordedAtUtc, Guid? recordedByUserId, string? ownerType, Guid? ownerId, params Guid[] personIds)
        {
            if (ownerType is not null && !_access.CanReadOwner(ownerType))
                return new OrganizationRowProvenanceDto(recordedAtUtc, recordedByUserId, null, null, null, null);
            if (ownerId is { } sourceId && _incidentsOf.TryGetValue(sourceId, out var protecting))
            {
                var screen = _pseudonyms.For(protecting);
                if (personIds.Distinct().Any(id => screen.Person(id) is { Hide: true }))
                    return new OrganizationRowProvenanceDto(recordedAtUtc, recordedByUserId, null, null, null, null);
            }

            var visible = ownerId is { } id && _visible.TryGetValue(id, out var source) ? source : default((long, string?)?);
            return new OrganizationRowProvenanceDto(
                recordedAtUtc, recordedByUserId, ownerType,
                visible.HasValue ? ownerId : null,
                visible?.Item1,
                visible?.Item2);
        }

        /// <summary>Report numbers for the source reports the reader may see.</summary>
        private static async Task<IReadOnlyDictionary<Guid, (long, string?)>> VisibleNumbersAsync(
            IApplicationDbContext db, IReadOnlyList<(string Type, Guid Id)> owners, CancellationToken cancellationToken)
        {
            var result = new Dictionary<Guid, (long, string?)>();
            var incidentIds = owners.Where(o => o.Type == InvolvementOwnerTypes.Incident).Select(o => o.Id).ToList();
            var arrestIds = owners.Where(o => o.Type == InvolvementOwnerTypes.Arrest).Select(o => o.Id).ToList();
            var citationIds = owners.Where(o => o.Type == InvolvementOwnerTypes.Citation).Select(o => o.Id).ToList();

            if (incidentIds.Count > 0)
                foreach (var x in await db.IncidentReadModels.AsNoTracking().WhereVisibleTo(db.Access)
                             .Where(i => incidentIds.Contains(i.Id) && !i.IsDeleted)
                             .Select(i => new { i.Id, i.RecordNumber, i.IncidentNum })
                             .ToListAsync(cancellationToken))
                    result[x.Id] = (x.RecordNumber, x.IncidentNum);

            if (arrestIds.Count > 0)
                foreach (var x in await db.ArrestReadModels.AsNoTracking().WhereVisibleTo(db.Access)
                             .Where(a => arrestIds.Contains(a.Id))
                             .Select(a => new { a.Id, a.RecordNumber, a.ArrestNum })
                             .ToListAsync(cancellationToken))
                    result[x.Id] = (x.RecordNumber, x.ArrestNum);

            if (citationIds.Count > 0)
                foreach (var x in await db.CitationReadModels.AsNoTracking().WhereVisibleTo(db.Access)
                             .Where(c => citationIds.Contains(c.Id))
                             .Select(c => new { c.Id, c.RecordNumber, c.CitationNum })
                             .ToListAsync(cancellationToken))
                    result[x.Id] = (x.RecordNumber, x.CitationNum);

            return result;
        }
    }
}
