using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Scopes;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Printing;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

/// <summary>
/// The records each audit row names, as the viewer works them out (roadmap 1.3, PR 4c): its subject, the record stamped on
/// it when it was written, every id in its payload, and the record a part it is about is on.
/// </summary>
/// <param name="Of">Each row's records, by row id; a row naming none is absent.</param>
/// <param name="Undecided">Rows naming a record that could not be worked out (another agency's, by number or a case).</param>
/// <param name="CaseOf">
/// For a row about a case, or a filing of one, of the reader's agency with an assigned unit: the case's incident and that unit,
/// which covers the reader as the case itself is seen (the owner's ruling of 6 December 2026, 15:41 UTC).
/// </param>
internal sealed record AuditRowRecords(
    IReadOnlyDictionary<Guid, HashSet<Guid>> Of,
    IReadOnlySet<Guid> Undecided,
    IReadOnlyDictionary<Guid, (Guid IncidentId, Guid AssignedUnitId)> CaseOf)
{
    public static readonly AuditRowRecords None = new(
        new Dictionary<Guid, HashSet<Guid>>(), new HashSet<Guid>(), new Dictionary<Guid, (Guid IncidentId, Guid AssignedUnitId)>());

    /// <summary>
    /// Of each row's records, those that only the old and new values beside its event name (<see cref="AuditLogValues"/>), by row id. Who may not see a
    /// protected name is shown no record's values, whatever the entry, so what they name marks no entry as one of such an incident's.
    /// </summary>
    public IReadOnlyDictionary<Guid, HashSet<Guid>> ByValuesAlone { get; init; } = new Dictionary<Guid, HashSet<Guid>>();

    /// <summary>These, with <paramref name="records"/> named by none of <paramref name="rows"/>.</summary>
    public AuditRowRecords Without(IReadOnlySet<Guid> records, IReadOnlySet<Guid> rows) => rows.Count == 0
        ? this
        : this with { Of = Of.ToDictionary(r => r.Key, r => rows.Contains(r.Key) ? r.Value.Except(records).ToHashSet() : r.Value) };
}

/// <summary>
/// Victim pseudonyms in the audit log (roadmap 1.27 PR 3; the owner's ruling of 7 December 2026 on #569, question 1; Texas:
/// Code Crim. Proc. arts. 58.103(d)(1), 58.153(c)(1), 58.253(c)(1)). A change row carries free text and names as they were
/// written, and an access row the record it read, so a row tied to an incident with a pseudonym in force would show its
/// victim's true name, and a search for that name would find the report, to an audit reader who sees only the pseudonym
/// on the incident's screens. Where the incident's agency shows pseudonyms on its screens (<see cref="PseudonymScreens"/>),
/// such a row keeps its time, user, record type, action, number and link, and its message and payload are withheld from a
/// reader who does not hold <see cref="Permissions.RecordsPseudonym"/> at a scope covering that incident, as a restricted
/// record's rows are; the text search does not match them for that reader.
/// </summary>
/// <remarks>
/// A row is tied to an incident when it names it (as its subject, stamped on it, or by id in its payload), is about a part of
/// it (a case, a filing, a narrative, a person on it, a photo, a release copy of it, a victim's pseudonym on it), is about
/// a part of an arrest linked to it (a person, a narrative or a vehicle on the arrest), which the screens show under the
/// arrest's incidents, or names a field contact linked to it, to such an arrest or to a citation on it (roadmap 1.17), whose own screen
/// shows its texts and the reasons typed on it under the incident's pseudonyms. An arrest's and a citation's own rows keep their text unless they name the
/// incident (an arrest created for it, a link to it), as their own screens keep the true name (the owner's rulings of
/// 7 December 2026), but for an arrest's that hold an amendment reason (<see cref="ArrestReviewRows"/>), which its screens
/// show under those incidents since the ruling of 24 December. The rows about name records are withheld together,
/// whichever name they are about (<see cref="WithholdsNameRows"/>, <see cref="AuditLogNameRows"/>).
/// The pseudonyms, the links, the cases and the copies are read past the tenant filters, only to decide, so the super-user's
/// viewer, which has no agency, decides the same rows; a holder's grant covers only their own agency's incidents.
/// </remarks>
internal sealed class AuditLogPseudonyms
{
    /// <summary>Nothing to withhold: no pseudonym is in force where the reader may not see the true name.</summary>
    public static readonly AuditLogPseudonyms None = new(null, null, new HashSet<Guid>(), withholdsNameRows: false);

    /// <summary>The text shown instead of a row's own when it is tied to an incident with a pseudonym in force.</summary>
    public const string WithheldMessage =
        "A victim on this record has a pseudonym. The details are shown only to those who may see the victim's name.";

    /// <summary>
    /// The arrest's own rows that hold what was typed in its review: why an approved report was changed. A takeover's reason is an amendment's
    /// too, on an approved report. No row holds what a reviewer wrote: the events of a decision leave it out, and the row of a refused request
    /// to change a record keeps no criteria (<see cref="Common.Audit.AuditRequestRule.KeepsCriteria"/>).
    /// </summary>
    internal static readonly IReadOnlySet<string> ArrestReviewRows = new HashSet<string>(StringComparer.Ordinal)
    {
        AuditEventTypeFormatter.FromType(typeof(ArrestAmendmentStartedDomainEvent)),
        AuditEventTypeFormatter.FromType(typeof(LockOverriddenDomainEvent<Arrest>)),
    };

    private readonly RecordAccess? _reader;
    private readonly ICurrentUserContext? _user;
    private readonly IReadOnlySet<Guid> _agencies;

    private AuditLogPseudonyms(
        RecordAccess? reader, ICurrentUserContext? user, IReadOnlySet<Guid> agencies, bool withholdsNameRows)
    {
        _reader = reader;
        _user = user;
        _agencies = agencies;
        WithholdsNameRows = withholdsNameRows;
    }

    /// <summary>
    /// Whether the rows about name records, every one alike, are withheld from this reader (<see cref="AuditLogNameRows"/>):
    /// their own agency's screens show pseudonyms, one is in force, and they do not hold
    /// <see cref="Permissions.RecordsPseudonym"/> agency-wide. A narrowed grant does not lift it, as it does not for a file's
    /// earlier reference (roadmap 1.8): lifting it for some names would mark the others.
    /// </summary>
    public bool WithholdsNameRows { get; }

    /// <summary>
    /// Whether any row may be withheld from this reader: a pseudonym is in force, in an agency whose screens show pseudonyms,
    /// on an incident the reader's grant of <see cref="Permissions.RecordsPseudonym"/> does not cover agency-wide.
    /// </summary>
    public bool MayHide => _agencies.Count > 0;

    /// <param name="jurisdictionId">The jurisdiction the viewer reads; null for the super-user's viewer of every one.</param>
    /// <param name="ownAgency">
    /// True for an agency's viewer, false for the super-user's. Another agency's pseudonym does not withhold name rows from an
    /// agency's reader, whose own name searches and screens show that person (roadmap 1.14, Risks); any agency's does from the
    /// super-user's viewer.
    /// </param>
    public static async Task<AuditLogPseudonyms> ForAsync(
        IApplicationDbContext db, RecordAccess reader, ICurrentUserContext? user, Guid? jurisdictionId, bool ownAgency,
        CancellationToken cancellationToken)
    {
        var inForce = InForce(db, jurisdictionId);
        // A holder agency-wide sees every true name of their own agency; another agency's incident is not theirs to see.
        if (HoldsAgencyWide(reader, user))
        {
            var own = reader.AgencyId;
            inForce = inForce.Where(p => p.AgencyId != own);
        }
        var agencies = await inForce.Select(p => p.AgencyId).Distinct().ToListAsync(cancellationToken);
        var showing = new HashSet<Guid>();
        foreach (var agencyId in agencies)
            if (await ScreensShowPseudonymsAsync(db, agencyId, cancellationToken))
                showing.Add(agencyId);
        return showing.Count == 0
            ? None
            : new AuditLogPseudonyms(reader, user, showing, withholdsNameRows: !ownAgency || showing.Contains(reader.AgencyId));
    }

    /// <summary>
    /// Whether the agency's screens show pseudonyms, as <see cref="PseudonymScreens.IsOnAsync"/> decides it, with its settings
    /// read past the jurisdiction filter: the super-user's viewer decides for agencies of every jurisdiction, and a
    /// filtered read would give them the defaults instead of their own settings.
    /// </summary>
    private static async Task<bool> ScreensShowPseudonymsAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, anyJurisdiction: true, cancellationToken);
        return settings.Effective(ConfigurationKeys.PseudonymOnScreens) == PseudonymScreens.On;
    }

    /// <summary>
    /// The rows among <paramref name="rows"/> tied to an incident with a pseudonym in force that this reader may not see the
    /// victim's name on. A row about an incident or a case of such an agency whose record could not be worked out, and which
    /// was not stamped with one when written, is withheld too (fails closed).
    /// </summary>
    public async Task<HashSet<Guid>> WithheldRowsAsync(
        IApplicationDbContext db, IReadOnlyList<AuditLogReadModel> rows, AuditRowRecords named, CancellationToken cancellationToken)
    {
        var withheld = new HashSet<Guid>();
        if (!MayHide || rows.Count == 0)
            return withheld;

        // Only an agency with a pseudonym in force where its screens show it can have one on the record: another agency's
        // undecided rows are left to the restricted-record rule.
        foreach (var row in rows)
            if (named.Undecided.Contains(row.Id) && row.RestrictedRecordId is null
                && row.AgencyId is { } rowAgency && _agencies.Contains(rowAgency)
                && (row.RecordType == RestrictableRecordTypes.Incident || row.RecordType == AuditSubjects.Case))
                withheld.Add(row.Id);

        // Each row's incidents: those it names, and, for a row that is not an arrest's or a citation's own, the incidents of
        // an arrest it names (a person, narrative or vehicle on the arrest is shown under them) and of a field contact it names.
        // So for an arrest's own row that holds what was typed in its review.
        var incidentsOf = rows.ToDictionary(r => r.Id, r => named.Of.TryGetValue(r.Id, out var ids)
            ? named.ByValuesAlone.TryGetValue(r.Id, out var beside) ? ids.Except(beside).ToHashSet() : new HashSet<Guid>(ids) : []);
        var partRows = rows.Where(r => r.RecordType != RestrictableRecordTypes.Arrest && r.RecordType != RestrictableRecordTypes.Citation
            || ArrestReviewRows.Contains(AuditEventTypeFormatter.Format(r.EventType, r.RecordType))).ToList();
        var maybeLinked = partRows.SelectMany(r => incidentsOf[r.Id]).Distinct().ToList();
        if (maybeLinked.Count > 0)
        {
            var arrestIncidents = await IncidentsOfArrestsAsync(db, maybeLinked, cancellationToken);
            var contactIncidents = await IncidentsOfFieldContactsAsync(db, maybeLinked, cancellationToken);
            foreach (var row in partRows)
                foreach (var id in incidentsOf[row.Id].ToList())
                {
                    incidentsOf[row.Id].UnionWith(arrestIncidents[id]);
                    incidentsOf[row.Id].UnionWith(contactIncidents[id]);
                }
        }

        var candidates = incidentsOf.Values.SelectMany(v => v).Distinct().ToList();
        if (candidates.Count == 0)
            return withheld;
        var agencies = _agencies.ToList();
        var protecting = await InForce(db, null)
            .Where(p => candidates.Contains(p.OwnerId) && agencies.Contains(p.AgencyId))
            .Select(p => new { p.OwnerId, p.AgencyId })
            .Distinct()
            .ToListAsync(cancellationToken);
        var hidden = new HashSet<Guid>();
        foreach (var incident in protecting)
            if (!await CoversAsync(db, incident.OwnerId, incident.AgencyId, cancellationToken))
                hidden.Add(incident.OwnerId);
        if (hidden.Count == 0)
            return withheld;
        foreach (var (rowId, incidents) in incidentsOf)
            if (incidents.Overlaps(hidden))
                withheld.Add(rowId);
        return withheld;
    }

    /// <summary>Pseudonyms in force on incidents, read past the tenant filters only to decide.</summary>
    private static IQueryable<Domain.Entities.VictimPseudonym> InForce(IApplicationDbContext db, Guid? jurisdictionId)
    {
        var query = db.VictimPseudonyms.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
            .Where(p => p.OwnerType == InvolvementOwnerTypes.Incident && p.WithdrawnAtUtc == null);
        return jurisdictionId is { } jurisdiction ? query.Where(p => p.JurisdictionId == jurisdiction) : query;
    }

    private static bool HoldsAgencyWide(RecordAccess reader, ICurrentUserContext? user) =>
        user?.HasPermission(Permissions.RecordsPseudonym) == true
        && reader.AgencyId != Guid.Empty
        && reader.ScopeFor(Permissions.RecordsPseudonym) == PermissionScope.Agency;

    /// <summary>
    /// Whether the reader holds <see cref="Permissions.RecordsPseudonym"/> at a scope covering the incident, as the screens
    /// decide it (<see cref="ScreenPseudonyms"/>): only on an incident of their own agency.
    /// </summary>
    private async Task<bool> CoversAsync(IApplicationDbContext db, Guid incidentId, Guid agencyId, CancellationToken cancellationToken)
    {
        if (_user is null || _reader is null || _reader.AgencyId == Guid.Empty || agencyId != _reader.AgencyId)
            return false;
        if (HoldsAgencyWide(_reader, _user))
            return true;
        return await RecordScopeCheck.HoldsForAsync(db, _user, Permissions.RecordsPseudonym, RecordTarget.Incident(incidentId), cancellationToken);
    }

    /// <summary>
    /// The incidents each id is linked to as an arrest (its primary incident and its links), read past the tenant filters
    /// only to decide; an id that is not an arrest has none.
    /// </summary>
    private static async Task<Dictionary<Guid, List<Guid>>> IncidentsOfArrestsAsync(
        IApplicationDbContext db, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var result = ids.ToDictionary(id => id, _ => new List<Guid>());
        var primaries = await db.Arrests.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Visibility, QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
            .Where(a => ids.Contains(a.Id) && a.PrimaryIncidentId != null)
            .Select(a => new { a.Id, IncidentId = a.PrimaryIncidentId!.Value })
            .ToListAsync(cancellationToken);
        var links = await db.IncidentArrestLinks.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
            .Where(l => ids.Contains(l.ArrestId))
            .Select(l => new { Id = l.ArrestId, l.IncidentId })
            .ToListAsync(cancellationToken);
        foreach (var link in primaries.Concat(links))
            result[link.Id].Add(link.IncidentId);
        return result;
    }

    /// <summary>
    /// As <see cref="IncidentsOfArrestsAsync"/>, for the incidents each id is shown under as a field contact: those it is linked to, and
    /// those of the arrests and citations it is linked to (<see cref="PrintPseudonyms.IncidentsOfLinksAsync"/>).
    /// </summary>
    private static async Task<ILookup<Guid, Guid>> IncidentsOfFieldContactsAsync(
        IApplicationDbContext db, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var links = await db.FieldContacts.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete, QueryFilterNames.Visibility, QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
            .Where(c => ids.Contains(c.Id))
            .SelectMany(c => c.Links, (c, l) => new { c.Id, l.RecordType, l.RecordId })
            .ToListAsync(cancellationToken);
        List<Guid> To(string recordType) => links.Where(l => l.RecordType == recordType).Select(l => l.RecordId).Distinct().ToList();
        var arrests = await IncidentsOfArrestsAsync(db, To(InvolvementOwnerTypes.Arrest), cancellationToken);
        var cited = To(InvolvementOwnerTypes.Citation);
        var citations = (await db.IncidentCitationLinks.AsNoTracking()
                .IgnoreQueryFilters([QueryFilterNames.Jurisdiction, QueryFilterNames.Agency])
                .Where(l => cited.Contains(l.CitationId))
                .Select(l => new { l.CitationId, l.IncidentId })
                .ToListAsync(cancellationToken))
            .ToLookup(l => l.CitationId, l => l.IncidentId);
        return links.SelectMany(l => l.RecordType switch
            {
                InvolvementOwnerTypes.Incident => [l.RecordId],
                InvolvementOwnerTypes.Arrest => arrests[l.RecordId],
                InvolvementOwnerTypes.Citation => citations[l.RecordId],
                _ => (IEnumerable<Guid>)[],
            }, (l, incident) => (l.Id, incident))
            .ToLookup(l => l.Id, l => l.incident);
    }
}
