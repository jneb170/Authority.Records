using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Abstractions;

/// <summary>
/// What the current user may see of the agency's records, as every list, search, count and related-record query
/// applies it through <c>WhereVisibleTo</c> (roadmap 1.3). Today: the active agency, and which record types the user
/// can read, so a record type whose module is switched off, or whose read permission the user's roles lack,
/// disappears from every surface that shows it, not only from its own pages. Record restrictions and scopes extend
/// this snapshot in later slices of 1.3.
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
        DeletedRecordTypes deleted,
        RecordRestrictions qualifies = AllRestrictions,
        IQueryable<RestrictedRecord>? restrictedRecords = null,
        IQueryable<RecordAccessGrant>? grants = null)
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
        _deleted = deleted;
        Qualifies = qualifies;
        RestrictedRecords = restrictedRecords;
        Grants = grants;
    }

    private readonly DeletedRecordTypes _deleted;

    private const RecordRestrictions AllRestrictions =
        RecordRestrictions.Juvenile | RecordRestrictions.Sealed | RecordRestrictions.Sensitive | RecordRestrictions.Internal;

    /// <summary>
    /// The restriction categories the user sees without taking part in the record: <see cref="Permissions.RestrictedJuvenile"/>
    /// and <see cref="Permissions.RestrictedSensitive"/>; Internal's permission comes with the category (PR 4c). Sealed is
    /// never qualified for by a role (D11: inspection by court order, roadmap 1.20).
    /// </summary>
    public RecordRestrictions Qualifies { get; }

    /// <summary>The categories the user does not qualify for, as the bits the visibility check tests.</summary>
    public int UnqualifiedRestrictions => (int)(AllRestrictions & ~Qualifies);

    /// <summary>
    /// True when no restricted record is hidden from the user: they qualify for every category a role can qualify for,
    /// or the context has no restriction tables (design time, hand-built test contexts). Sealed records do not exist
    /// before roadmap 1.20.
    /// </summary>
    public bool SeesEveryRestriction => RestrictedRecords is null || Grants is null || QualifiesForEveryRestriction;

    /// <summary>True when the user holds the permission for every category a role can qualify for (Sealed is 1.20's).</summary>
    public bool QualifiesForEveryRestriction => (UnqualifiedRestrictions & ~(int)RecordRestrictions.Sealed) == 0;

    /// <summary>The restricted records of the context this snapshot was taken from; null for a context without them.</summary>
    public IQueryable<RestrictedRecord>? RestrictedRecords { get; }

    /// <summary>The access grants of the context this snapshot was taken from; null for a context without them.</summary>
    public IQueryable<RecordAccessGrant>? Grants { get; }

    /// <summary>
    /// This snapshot, checking restrictions against <paramref name="restrictedRecords"/> and <paramref name="grants"/>: the
    /// sets of the database context the queries run on, which must be the context that took the snapshot.
    /// </summary>
    public RecordAccess WithRestrictionSources(IQueryable<RestrictedRecord> restrictedRecords, IQueryable<RecordAccessGrant> grants) =>
        new(AgencyId, UserId, CanReadIncidents, CanReadArrests, CanReadCitations, CanReadCases, CanReadNames, CanReadLocations,
            CanReadProtectionOrders, CanReadRelease, CanReadProperty, _deleted, Qualifies, restrictedRecords, grants);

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

    /// <summary>The public information request log and release copies (roadmap 1.19, <see cref="Permissions.ReleaseRead"/>).</summary>
    public bool CanReadRelease { get; }

    /// <summary>Access as the user's permissions give it, asked through <paramref name="hasPermission"/>.</summary>
    public static RecordAccess For(Guid agencyId, Guid userId, Func<string, bool> hasPermission)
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

        return new RecordAccess(
            agencyId,
            userId,
            incidents,
            hasPermission(Permissions.ArrestRead),
            hasPermission(Permissions.CitationRead),
            incidents && hasPermission(Permissions.CaseRead),
            hasPermission(Permissions.NameRead),
            hasPermission(Permissions.LocationRead),
            hasPermission(Permissions.ProtectionOrderRead),
            hasPermission(Permissions.ReleaseRead),
            hasPermission(Permissions.PropertyRead),
            deleted,
            qualifies);
    }

    /// <summary>
    /// Every record type of <paramref name="agencyId"/>, deleted and restricted ones included: what a context with no
    /// user-aware access sees (design time, tests that build a context by hand). The request guard still refuses a user
    /// without the permission.
    /// </summary>
    public static RecordAccess AllOf(Guid agencyId, Guid userId = default) =>
        new(agencyId, userId, true, true, true, true, true, true, true, true, true, DeletedRecordTypes.All,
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
}

/// <summary>Supplies the current user's <see cref="RecordAccess"/> to the database context.</summary>
public interface IRecordAccessContext
{
    /// <summary>The current user's access now; computed on each read, so a role or module change applies at once.</summary>
    RecordAccess Current { get; }
}
