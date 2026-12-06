using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Abstractions;

/// <summary>
/// What the current user may see of the agency's records, as every list, search, count and related-record query
/// applies it through <c>WhereVisibleTo</c> (roadmap 1.3). Today: the active agency, which record types the user
/// can read, so a record type whose module is switched off, or whose read permission the user's roles lack,
/// disappears from every surface that shows it, not only from its own pages; and which types' deleted records the
/// user may see (D30). Record restrictions and scopes extend this snapshot in later slices of 1.3.
/// </summary>
/// <remarks>
/// A snapshot: take it once per query (<see cref="IApplicationDbContext.Access"/>). A case is readable only with
/// both <see cref="Permissions.CaseRead"/> and <see cref="Permissions.IncidentRead"/>, because a case is the
/// follow-up of one incident and shows it.
/// <para>
/// Deleted records (D30): a soft-deleted record of a type is visible only to a user who holds that type's delete
/// permission (which also restores it) besides its read permission, and is absent for everyone else wherever it could
/// surface, answered as "not found" like an id that does not exist. <see cref="DeletedRecordCatalog"/> lists every
/// soft-deletable type and the permission that sees it; a case follows its incident.
/// </para>
/// <para>
/// Record restrictions (D11 to D21): an incident, arrest or citation carrying a restriction (<see cref="RestrictedRecord"/>)
/// is visible only to a user who holds the permission for each of its categories (<see cref="Qualifies"/>), or who took
/// part in it (a <see cref="RecordAccessGrant"/>); a case and the children of a record follow it. Anyone else gets "not
/// found" (D17). The context supplies the tables the check reads (<see cref="WithRestrictionSources"/>); outside system
/// mode a user with no id takes part in nothing.
/// </para>
/// </remarks>
public sealed class RecordAccess
{
    private RecordAccess(
        Guid agencyId,
        Guid userId,
        bool incidents,
        bool arrests,
        bool citations,
        bool cases,
        bool names,
        bool locations,
        bool protectionOrders,
        bool release,
        bool property,
        bool warrants,
        bool sealedWarrants,
        bool courtOrders,
        bool vehicles,
        DeletedRecordTypes deleted,
        RecordRestrictions qualifies = AllRestrictions,
        IQueryable<RestrictedRecord>? restrictedRecords = null,
        IQueryable<RecordAccessGrant>? grants = null,
        Lazy<IReadOnlyList<Guid>>? coveringUnits = null,
        IQueryable<RecordAccessListEntry>? accessLists = null,
        IQueryable<JuvenileOnlyNameRecord>? juvenileOnlyNames = null)
    {
        AgencyId = agencyId;
        UserId = userId;
        CanReadIncidents = incidents;
        CanReadArrests = arrests;
        CanReadCitations = citations;
        CanReadCases = cases;
        CanReadNames = names;
        CanReadLocations = locations;
        CanReadProtectionOrders = protectionOrders;
        CanReadRelease = release;
        CanReadProperty = property;
        CanReadWarrants = warrants;
        CanReadSealedWarrants = warrants && sealedWarrants;
        CanReadCourtOrders = courtOrders;
        CanReadVehicles = vehicles;
        _deleted = deleted;
        Qualifies = qualifies;
        RestrictedRecords = restrictedRecords;
        Grants = grants;
        _coveringUnits = coveringUnits ?? NoUnits;
        AccessLists = accessLists;
        JuvenileOnlyNames = juvenileOnlyNames;
    }

    private readonly DeletedRecordTypes _deleted;

    private const RecordRestrictions AllRestrictions =
        RecordRestrictions.Juvenile | RecordRestrictions.Sealed | RecordRestrictions.Sensitive | RecordRestrictions.Internal;

    /// <summary>
    /// The restriction categories the user sees without taking part in the record: <see cref="Permissions.RestrictedJuvenile"/>,
    /// <see cref="Permissions.RestrictedSensitive"/> and <see cref="Permissions.RestrictedInternal"/>. Sealed is never
    /// qualified for by a role (D11: inspection by court order, roadmap 1.20).
    /// </summary>
    public RecordRestrictions Qualifies { get; }

    /// <summary>The categories the user does not qualify for, as the bits the visibility check tests.</summary>
    public int UnqualifiedRestrictions => (int)(AllRestrictions & ~Qualifies);

    /// <summary>
    /// True when no restricted record is hidden from the user: they qualify for every category a role can qualify for,
    /// or the context has no restriction tables (design time, hand-built test contexts). Sealed records do not exist
    /// before roadmap 1.20, which must close this short-cut before it applies one (see <see cref="QualifiesForEveryRestriction"/>).
    /// </summary>
    public bool SeesEveryRestriction => RestrictedRecords is null || Grants is null || QualifiesForEveryRestriction;

    /// <summary>
    /// The units whose place on a record's access list lets the user see it (PR 4c): the units the user is assigned to
    /// today and every unit above them, since a unit on the list covers its members and the units beneath it. Worked out
    /// on first use only: a save's own steps take this snapshot inside their transaction, and the agency's structure is
    /// read with a context of its own, which must not wait on that transaction for nothing.
    /// </summary>
    public IReadOnlyList<Guid> CoveringUnitIds => _coveringUnits.Value;

    private readonly Lazy<IReadOnlyList<Guid>> _coveringUnits;

    private static readonly Lazy<IReadOnlyList<Guid>> NoUnits = new(() => []);

    /// <summary>The access-list entries of the context this snapshot was taken from; null for a context without them.</summary>
    public IQueryable<RecordAccessListEntry>? AccessLists { get; }

    /// <summary>True when the user holds the permission for every category a role can qualify for (Sealed is 1.20's).</summary>
    public bool QualifiesForEveryRestriction => (UnqualifiedRestrictions & ~(int)RecordRestrictions.Sealed) == 0;

    /// <summary>The restricted records of the context this snapshot was taken from; null for a context without them.</summary>
    public IQueryable<RestrictedRecord>? RestrictedRecords { get; }

    /// <summary>The access grants of the context this snapshot was taken from; null for a context without them.</summary>
    public IQueryable<RecordAccessGrant>? Grants { get; }

    /// <summary>
    /// The names that are only a juvenile subject, with their records (D15), of the context this snapshot was taken from;
    /// null for a context without them.
    /// </summary>
    public IQueryable<JuvenileOnlyNameRecord>? JuvenileOnlyNames { get; }

    /// <summary>True when the user qualifies for Juvenile (<see cref="Permissions.RestrictedJuvenile"/>).</summary>
    public bool QualifiesForJuvenile => (Qualifies & RecordRestrictions.Juvenile) != 0;

    /// <summary>
    /// True when no name of the index is hidden from the user by D15: they qualify for Juvenile, or the context has no
    /// juvenile-only names or restriction tables to decide with (design time, hand-built test contexts).
    /// </summary>
    public bool SeesEveryName => QualifiesForJuvenile || JuvenileOnlyNames is null || RestrictedRecords is null || Grants is null;

    /// <summary>The agency-owned record types whose deleted records the user may see (D30), for an <c>IN</c> list in SQL.</summary>
    public IReadOnlyList<string> DeletedReportTypesSeen
    {
        get
        {
            var types = new List<string>(3);
            if (CanSeeDeletedIncidents) types.Add("Incident");
            if (CanSeeDeletedArrests) types.Add("Arrest");
            if (CanSeeDeletedCitations) types.Add("Citation");
            return types;
        }
    }

    /// <summary>
    /// This snapshot, checking restrictions against <paramref name="restrictedRecords"/> and <paramref name="grants"/>: the
    /// sets of the database context the queries run on, which must be the context that took the snapshot.
    /// </summary>
    public RecordAccess WithRestrictionSources(
        IQueryable<RestrictedRecord> restrictedRecords,
        IQueryable<RecordAccessGrant> grants,
        IQueryable<RecordAccessListEntry>? accessLists = null,
        IQueryable<JuvenileOnlyNameRecord>? juvenileOnlyNames = null) =>
        new(AgencyId, UserId, CanReadIncidents, CanReadArrests, CanReadCitations, CanReadCases, CanReadNames, CanReadLocations,
            CanReadProtectionOrders, CanReadRelease, CanReadProperty, CanReadWarrants, CanReadSealedWarrants, CanReadCourtOrders,
            CanReadVehicles, _deleted, Qualifies, restrictedRecords, grants, _coveringUnits, accessLists, juvenileOnlyNames);

    /// <summary>The active agency; <see cref="Guid.Empty"/> matches no agency-owned record.</summary>
    public Guid AgencyId { get; }

    /// <summary>The signed-in user; <see cref="Guid.Empty"/> when there is none.</summary>
    public Guid UserId { get; }

    public bool CanReadIncidents { get; }
    public bool CanReadArrests { get; }
    public bool CanReadCitations { get; }
    public bool CanReadCases { get; }
    public bool CanReadNames { get; }
    public bool CanReadLocations { get; }

    /// <summary>The agency's protection orders (roadmap 1.18): the module switched on and <see cref="Permissions.ProtectionOrderRead"/> held.</summary>
    public bool CanReadProtectionOrders { get; }

    /// <summary>The agency's warrants (roadmap 1.16): the module switched on and <see cref="Permissions.WarrantRead"/> held.</summary>
    public bool CanReadWarrants { get; }

    /// <summary>Sealed warrants too (roadmap 1.16, D21): <see cref="Permissions.WarrantConfidential"/> held as well.</summary>
    public bool CanReadSealedWarrants { get; }

    /// <summary>The public information request log and release copies (roadmap 1.19, <see cref="Permissions.ReleaseRead"/>).</summary>
    public bool CanReadRelease { get; }

    /// <summary>The court order register (roadmap 1.20, <see cref="Permissions.CourtOrderRead"/>).</summary>
    public bool CanReadCourtOrders { get; }

    /// <summary>Property on reports (roadmap 1.10): <see cref="Permissions.PropertyRead"/> held.</summary>
    public bool CanReadProperty { get; }

    /// <summary>The vehicle index and vehicles on reports (roadmap 1.9): <see cref="Permissions.VehicleRead"/> held.</summary>
    public bool CanReadVehicles { get; }

    /// <summary>Deleted incidents, and the cases on them (D30): <see cref="Permissions.IncidentDelete"/> with the read.</summary>
    public bool CanSeeDeletedIncidents => (_deleted & DeletedRecordTypes.Incidents) != 0;

    /// <summary>Deleted arrests (D30): <see cref="Permissions.ArrestDelete"/> with the read.</summary>
    public bool CanSeeDeletedArrests => (_deleted & DeletedRecordTypes.Arrests) != 0;

    /// <summary>Deleted citations (D30): <see cref="Permissions.CitationDelete"/> with the read.</summary>
    public bool CanSeeDeletedCitations => (_deleted & DeletedRecordTypes.Citations) != 0;

    /// <summary>Deleted narratives (D30): <see cref="Permissions.RecordsDelete"/>; the owner must still be readable (D5).</summary>
    public bool CanSeeDeletedNarratives => (_deleted & DeletedRecordTypes.Narratives) != 0;

    /// <summary>Deleted names, jurisdiction-wide like the index (D29, D30): <see cref="Permissions.NameDelete"/> with the read.</summary>
    public bool CanSeeDeletedNames => (_deleted & DeletedRecordTypes.Names) != 0;

    /// <summary>Deleted locations, jurisdiction-wide (D29, D30): <see cref="Permissions.LocationDelete"/> with the read.</summary>
    public bool CanSeeDeletedLocations => (_deleted & DeletedRecordTypes.Locations) != 0;

    /// <summary>Deleted property items, jurisdiction-wide (D29, D30): <see cref="Permissions.PropertyDelete"/> with the read.</summary>
    public bool CanSeeDeletedPropertyItems => (_deleted & DeletedRecordTypes.PropertyItems) != 0;

    /// <summary>Access as the user's permissions give it, asked through <paramref name="hasPermission"/>.</summary>
    /// <param name="coveringUnits">See <see cref="CoveringUnitIds"/>, asked for on first use; none when null or when it answers null.</param>
    public static RecordAccess For(
        Guid agencyId, Guid userId, Func<string, bool> hasPermission, Func<IReadOnlyCollection<Guid>?>? coveringUnits = null)
    {
        var incidents = hasPermission(Permissions.IncidentRead);
        var arrests = hasPermission(Permissions.ArrestRead);
        var citations = hasPermission(Permissions.CitationRead);
        var names = hasPermission(Permissions.NameRead);
        var locations = hasPermission(Permissions.LocationRead);

        // A type's delete permission sees its deleted records (D30), only beside its read: deleting is not reading.
        var deleted = DeletedRecordTypes.None;
        if (incidents && hasPermission(Permissions.IncidentDelete)) deleted |= DeletedRecordTypes.Incidents;
        if (arrests && hasPermission(Permissions.ArrestDelete)) deleted |= DeletedRecordTypes.Arrests;
        if (citations && hasPermission(Permissions.CitationDelete)) deleted |= DeletedRecordTypes.Citations;
        if (hasPermission(Permissions.RecordsDelete)) deleted |= DeletedRecordTypes.Narratives;
        if (names && hasPermission(Permissions.NameDelete)) deleted |= DeletedRecordTypes.Names;
        if (locations && hasPermission(Permissions.LocationDelete)) deleted |= DeletedRecordTypes.Locations;
        if (hasPermission(Permissions.PropertyRead) && hasPermission(Permissions.PropertyDelete)) deleted |= DeletedRecordTypes.PropertyItems;

        var qualifies = RecordRestrictions.None;
        if (hasPermission(Permissions.RestrictedJuvenile)) qualifies |= RecordRestrictions.Juvenile;
        if (hasPermission(Permissions.RestrictedSensitive)) qualifies |= RecordRestrictions.Sensitive;
        if (hasPermission(Permissions.RestrictedInternal)) qualifies |= RecordRestrictions.Internal;

        return new RecordAccess(
            agencyId,
            userId,
            incidents,
            arrests,
            citations,
            incidents && hasPermission(Permissions.CaseRead),
            names,
            locations,
            hasPermission(Permissions.ProtectionOrderRead),
            hasPermission(Permissions.ReleaseRead),
            hasPermission(Permissions.PropertyRead),
            hasPermission(Permissions.WarrantRead),
            hasPermission(Permissions.WarrantConfidential),
            hasPermission(Permissions.CourtOrderRead),
            hasPermission(Permissions.VehicleRead),
            deleted,
            qualifies,
            coveringUnits: coveringUnits is null ? null : new Lazy<IReadOnlyList<Guid>>(() => coveringUnits() is { } units ? [.. units] : []));
    }

    /// <summary>
    /// Every record type of <paramref name="agencyId"/>, deleted and restricted ones included: what a context with no
    /// user-aware access sees (design time, tests that build a context by hand). The request guard still refuses a user
    /// without the permission.
    /// </summary>
    public static RecordAccess AllOf(Guid agencyId, Guid userId = default) =>
        new(agencyId, userId, true, true, true, true, true, true, true, true, true, true, true, true, true, DeletedRecordTypes.All,
            RecordRestrictions.Juvenile | RecordRestrictions.Sensitive | RecordRestrictions.Internal);

    /// <summary>
    /// True when the user can read records of <paramref name="ownerType"/>, one of the owner types narratives,
    /// mugshots and involvements hang off (<c>Incident</c>, <c>Arrest</c>, <c>Citation</c>, <c>Name</c>). False for
    /// an owner type it does not know.
    /// </summary>
    public bool CanReadOwner(string? ownerType) => ownerType switch
    {
        "Incident" => CanReadIncidents,
        "Arrest" => CanReadArrests,
        "Citation" => CanReadCitations,
        "Name" => CanReadNames,
        "Location" => CanReadLocations,
        "Property" => CanReadProperty,
        "Vehicle" => CanReadVehicles,
        _ => false,
    };

    /// <summary>
    /// True when the user may see a deleted record of <paramref name="ownerType"/> (D30): one of the owner types
    /// narratives, mugshots, involvements and charge links hang off. False for a type it does not know.
    /// </summary>
    public bool CanSeeDeletedOwner(string? ownerType) => ownerType switch
    {
        "Incident" => CanSeeDeletedIncidents,
        "Arrest" => CanSeeDeletedArrests,
        "Citation" => CanSeeDeletedCitations,
        "Name" => CanSeeDeletedNames,
        "Location" => CanSeeDeletedLocations,
        "Property" => CanSeeDeletedPropertyItems,
        _ => false,
    };

    /// <summary>The agency-owned owner types the user can read, for an <c>IN</c> list in SQL.</summary>
    public IReadOnlyList<string> ReadableReportTypes
    {
        get
        {
            var types = new List<string>(3);
            if (CanReadIncidents) types.Add("Incident");
            if (CanReadArrests) types.Add("Arrest");
            if (CanReadCitations) types.Add("Citation");
            return types;
        }
    }

    [Flags]
    private enum DeletedRecordTypes
    {
        None = 0,
        Incidents = 1,
        Arrests = 2,
        Citations = 4,
        Narratives = 8,
        Names = 16,
        Locations = 32,
        PropertyItems = 64,
        All = Incidents | Arrests | Citations | Narratives | Names | Locations | PropertyItems,
    }
}

/// <summary>Supplies the current user's <see cref="RecordAccess"/> to the database context.</summary>
public interface IRecordAccessContext
{
    /// <summary>The current user's access now; computed on each read, so a role or module change applies at once.</summary>
    RecordAccess Current { get; }
}
