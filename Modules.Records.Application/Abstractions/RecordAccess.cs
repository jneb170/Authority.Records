using Modules.Records.Application.ReadModels;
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
/// <para>
/// Scopes (roadmap 1.3, PR 5): the scope at which the user reads incidents, arrests, citations and cases
/// (<see cref="ReadScopeOf"/>) narrows which of the type's records they see, record by record: their own (an author grant),
/// those they are assigned to (an investigator or task assignee grant), or those owned by their units or division, or by no
/// unit (D9). Unit and division scope reach as far as agency scope while the agency's <c>OrganizationScope</c> is
/// <c>AgencyWide</c> (D8), and every grant stored before scopes is agency scope (D24), so nothing narrows until an agency
/// gives a role a narrower scope.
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
        IQueryable<JuvenileOnlyNameRecord>? juvenileOnlyNames = null,
        Lazy<ReadScopes>? readScopes = null,
        Lazy<ScopeUnits>? scopeUnits = null,
        RecordUnitSources? recordUnits = null)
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
        _readScopes = readScopes ?? AgencyWideScopes;
        _scopeUnits = scopeUnits ?? NoScopeUnits;
        RecordUnits = recordUnits;
    }

    private readonly DeletedRecordTypes _deleted;

    // Worked out on first use, as the covering units are: whether unit and division scope reach agency-wide needs the agency's
    // OrganizationScope, read with the structure through a context of its own, which a save's own steps must not wait on.
    private readonly Lazy<ReadScopes> _readScopes;
    private readonly Lazy<ScopeUnits> _scopeUnits;
    private static readonly Lazy<ScopeUnits> NoScopeUnits = new(() => ScopeUnits.None);
    private static readonly Lazy<ReadScopes> AgencyWideScopes = new(() => ReadScopes.AgencyWide);

    /// <summary>
    /// The scope at which the user reads records of <paramref name="recordType"/> (<c>Incident</c>, <c>Arrest</c>,
    /// <c>Citation</c> or <c>Case</c>), as it applies in the agency (roadmap 1.3, PR 5): unit and division become agency
    /// while the agency's <c>OrganizationScope</c> is <c>AgencyWide</c> (D8). Agency for a type the user does not read at
    /// all (the type's read permission keeps them out of it) and for any other type.
    /// </summary>
    public PermissionScope ReadScopeOf(string recordType) => recordType switch
    {
        RestrictableRecordTypes.Incident => _readScopes.Value.Incident,
        RestrictableRecordTypes.Arrest => _readScopes.Value.Arrest,
        RestrictableRecordTypes.Citation => _readScopes.Value.Citation,
        CaseRecordType => _readScopes.Value.Case,
        _ => PermissionScope.Agency,
    };

    /// <summary>The record type <see cref="ReadScopeOf"/> takes for a case.</summary>
    public const string CaseRecordType = "Case";

    /// <summary>True when the user reads every type agency-wide: no scope narrows what they see (every user before PR 5).</summary>
    public bool ReadsAgencyWide => _readScopes.Value == ReadScopes.AgencyWide;

    /// <summary>
    /// What unit scope covers for the user: their units today and every unit beneath them (<c>IUserOrganization</c>).
    /// Worked out on first use, and only for a user who reads something at unit or division scope.
    /// </summary>
    public IReadOnlyList<Guid> UnitSubtree => _scopeUnits.Value.UnitSubtree;

    /// <summary>What division scope covers for the user: each of their units' divisions and everything beneath them.</summary>
    public IReadOnlyList<Guid> DivisionSubtree => _scopeUnits.Value.DivisionSubtree;

    /// <summary>
    /// The read models a scope looks a record's owning unit up in, where the row at hand does not carry it (a person on a
    /// report, a NIBRS report, a case's incident); null for a context without them.
    /// </summary>
    public RecordUnitSources? RecordUnits { get; }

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
        IQueryable<JuvenileOnlyNameRecord>? juvenileOnlyNames = null,
        RecordUnitSources? recordUnits = null) =>
        new(AgencyId, UserId, CanReadIncidents, CanReadArrests, CanReadCitations, CanReadCases, CanReadNames, CanReadLocations,
            CanReadProtectionOrders, CanReadRelease, CanReadProperty, CanReadWarrants, CanReadSealedWarrants, CanReadCourtOrders,
            CanReadVehicles, _deleted, Qualifies, restrictedRecords, grants, _coveringUnits, accessLists, juvenileOnlyNames,
            _readScopes, _scopeUnits, recordUnits);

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
    /// <param name="scopeOf">
    /// The scope at which the user holds a permission (<c>ICurrentUserContext.ScopeOf</c>); every permission agency-wide when
    /// null, as before scopes.
    /// </param>
    /// <param name="scopeUnits">
    /// The agency's <c>OrganizationScope</c> and the user's unit and division subtrees, asked for only when a read is held at
    /// unit or division scope. When null, or when it answers null, such a read covers no unit: only unowned records and those
    /// the user is assigned to (fails closed).
    /// </param>
    public static RecordAccess For(
        Guid agencyId, Guid userId, Func<string, bool> hasPermission, Func<IReadOnlyCollection<Guid>?>? coveringUnits = null,
        Func<string, PermissionScope?>? scopeOf = null, Func<ScopeUnits?>? scopeUnits = null)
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

        // Read scopes (PR 5). A type the user does not read is left agency-wide here: its read permission keeps them out.
        // A permission held by the first answer but with no scope by the second (the roles changed between the two) is
        // held at own scope: the narrowest, so a change caught half-way never reaches further than either answer.
        PermissionScope Held(string permission, bool isHeld)
            => !isHeld || scopeOf is null ? PermissionScope.Agency : scopeOf(permission) ?? PermissionScope.Own;
        var cases = incidents && hasPermission(Permissions.CaseRead);
        var heldScopes = new ReadScopes(
            Held(Permissions.IncidentRead, incidents),
            Held(Permissions.ArrestRead, arrests),
            Held(Permissions.CitationRead, citations),
            Held(Permissions.CaseRead, cases));
        var units = new Lazy<ScopeUnits>(() => scopeUnits?.Invoke() ?? ScopeUnits.Unknown);
        // Unit and division reach agency-wide until the agency organises access by unit (D8); the agency's setting is read
        // only for a user who holds a read at one of them.
        PermissionScope Effective(PermissionScope scope)
            => scope is PermissionScope.Unit or PermissionScope.Division && !units.Value.ByUnit ? PermissionScope.Agency : scope;
        var readScopes = heldScopes == ReadScopes.AgencyWide
            ? AgencyWideScopes
            : new Lazy<ReadScopes>(() => new ReadScopes(
                Effective(heldScopes.Incident), Effective(heldScopes.Arrest), Effective(heldScopes.Citation), Effective(heldScopes.Case)));

        return new RecordAccess(
            agencyId,
            userId,
            incidents,
            arrests,
            citations,
            cases,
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
            coveringUnits: coveringUnits is null ? null : new Lazy<IReadOnlyList<Guid>>(() => coveringUnits() is { } covering ? [.. covering] : []),
            readScopes: readScopes,
            scopeUnits: units);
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

/// <summary>
/// The scope at which a user reads each record type (roadmap 1.3, PR 5), as it applies in the agency: unit and division only
/// where the agency's <c>OrganizationScope</c> is <c>Units</c>.
/// </summary>
public sealed record ReadScopes(PermissionScope Incident, PermissionScope Arrest, PermissionScope Citation, PermissionScope Case)
{
    /// <summary>Every type read agency-wide: what every user had before scopes.</summary>
    public static readonly ReadScopes AgencyWide =
        new(PermissionScope.Agency, PermissionScope.Agency, PermissionScope.Agency, PermissionScope.Agency);
}

/// <summary>
/// What unit and division scope cover for a user (roadmap 1.3, PR 5): whether the agency organises access by unit
/// (<c>OrganizationScope</c> = <c>Units</c>, D8), and the user's unit subtree and division subtree today.
/// </summary>
public sealed record ScopeUnits(bool ByUnit, IReadOnlyList<Guid> UnitSubtree, IReadOnlyList<Guid> DivisionSubtree)
{
    /// <summary>No structure to read (no user, no agency): unit and division scope reach agency-wide, as by default.</summary>
    public static readonly ScopeUnits None = new(false, [], []);

    /// <summary>The structure could not be read: unit and division scope cover no unit (fails closed).</summary>
    public static readonly ScopeUnits Unknown = new(true, [], []);
}

/// <summary>
/// The read models of the context an access was taken from, in which a scope looks up the unit that owns an incident,
/// arrest or citation when the row being filtered does not carry it (roadmap 1.3, PR 5).
/// </summary>
public sealed record RecordUnitSources(
    IQueryable<IncidentReadModel> Incidents,
    IQueryable<ArrestReadModel> Arrests,
    IQueryable<CitationReadModel> Citations);

/// <summary>Supplies the current user's <see cref="RecordAccess"/> to the database context.</summary>
public interface IRecordAccessContext
{
    /// <summary>The current user's access now; computed on each read, so a role or module change applies at once.</summary>
    RecordAccess Current { get; }
}
