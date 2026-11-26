using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Common.Extensions;

/// <summary>
/// Limits agency-owned records (incidents, arrests, citations, cases, and the involvements that belong to their
/// report's agency) to what the current user may see (<see cref="RecordAccess"/>): the active agency, and only the
/// record types the user can read, so a type whose module is switched off or whose read permission the user lacks is
/// absent from every list, count and related-record query, not only from its own pages (roadmap 1.3). Names and
/// locations are a master index shared by every agency in the jurisdiction (issue #118), so they are limited by the
/// read permission alone. The aggregates are also covered by the Agency global query filter on AppDbContext.
/// <para>
/// Deleted records (D30): a deleted record is kept only for a user who may see that type's deleted records
/// (<see cref="RecordAccess.CanSeeDeletedIncidents"/> and the like). The incident read model keeps deleted incidents,
/// so this is what hides them; the aggregates' SoftDelete filter hides deleted rows already, so the rule matters on an
/// aggregate query that switches it off (<c>IgnoreQueryFilters([QueryFilterNames.SoftDelete])</c>) to reach deleted
/// records: such a query applies <c>WhereVisibleTo</c> to keep them for those who may see them only.
/// </para>
/// </summary>
/// <remarks>Take the access once per query: <c>var access = db.Access;</c>.</remarks>
internal static class AgencyScopeExtensions
{
    public static IQueryable<IncidentReadModel> WhereVisibleTo(this IQueryable<IncidentReadModel> query, RecordAccess access)
    {
        if (!access.CanReadIncidents || access.AgencyId == Guid.Empty)
            return query.Where(_ => false);
        var agencyId = access.AgencyId;
        return access.CanSeeDeletedIncidents
            ? query.Where(x => x.AgencyId == agencyId)
            : query.Where(x => x.AgencyId == agencyId && !x.IsDeleted);
    }

    public static IQueryable<ArrestReadModel> WhereVisibleTo(this IQueryable<ArrestReadModel> query, RecordAccess access)
        => !access.CanReadArrests || access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.Where(x => x.AgencyId == access.AgencyId);

    public static IQueryable<CitationReadModel> WhereVisibleTo(this IQueryable<CitationReadModel> query, RecordAccess access)
        => !access.CanReadCitations || access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.Where(x => x.AgencyId == access.AgencyId);

    public static IQueryable<CaseReadModel> WhereVisibleTo(this IQueryable<CaseReadModel> query, RecordAccess access)
        => !access.CanReadCases || access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.Where(x => x.AgencyId == access.AgencyId);

    /// <summary>
    /// Involvements of the agency's reports, only on report types the user can read, and only of names and locations
    /// when the user can read that index. Other indices (vehicles, property) gate their involvements with their own
    /// read permission when they are built.
    /// </summary>
    public static IQueryable<InvolvementReadModel> WhereVisibleTo(this IQueryable<InvolvementReadModel> query, RecordAccess access)
    {
        var types = access.ReadableReportTypes;
        if (access.AgencyId == Guid.Empty || types.Count == 0)
            return query.Where(_ => false);

        var names = access.CanReadNames;
        var locations = access.CanReadLocations;
        return query.Where(x => x.AgencyId == access.AgencyId
                                && types.Contains(x.OwnerType)
                                && (names || x.IndexType != MasterIndexTypes.Name)
                                && (locations || x.IndexType != MasterIndexTypes.Location));
    }

    /// <summary>The shared name index, for users who can read names.</summary>
    public static IQueryable<NameReadModel> WhereVisibleTo(this IQueryable<NameReadModel> query, RecordAccess access)
        => access.CanReadNames ? query : query.Where(_ => false);

    /// <summary>The shared location index, for users who can read locations.</summary>
    public static IQueryable<LocationReadModel> WhereVisibleTo(this IQueryable<LocationReadModel> query, RecordAccess access)
        => access.CanReadLocations ? query : query.Where(_ => false);

    public static IQueryable<Incident> WhereVisibleTo(this IQueryable<Incident> query, RecordAccess access)
    {
        if (!access.CanReadIncidents || access.AgencyId == Guid.Empty)
            return query.Where(_ => false);
        var agencyId = access.AgencyId;
        return access.CanSeeDeletedIncidents
            ? query.Where(x => x.AgencyId == agencyId)
            : query.Where(x => x.AgencyId == agencyId && !x.IsDeleted);
    }

    public static IQueryable<Arrest> WhereVisibleTo(this IQueryable<Arrest> query, RecordAccess access)
    {
        if (!access.CanReadArrests || access.AgencyId == Guid.Empty)
            return query.Where(_ => false);
        var agencyId = access.AgencyId;
        return access.CanSeeDeletedArrests
            ? query.Where(x => x.AgencyId == agencyId)
            : query.Where(x => x.AgencyId == agencyId && !x.IsDeleted);
    }

    public static IQueryable<Citation> WhereVisibleTo(this IQueryable<Citation> query, RecordAccess access)
    {
        if (!access.CanReadCitations || access.AgencyId == Guid.Empty)
            return query.Where(_ => false);
        var agencyId = access.AgencyId;
        return access.CanSeeDeletedCitations
            ? query.Where(x => x.AgencyId == agencyId)
            : query.Where(x => x.AgencyId == agencyId && !x.IsDeleted);
    }

    /// <summary>
    /// The shared name index (D29) for users who can read names; a deleted name only for those who may see deleted
    /// names (D30), jurisdiction-wide. For a query that switches the SoftDelete filter off to reach deleted names.
    /// </summary>
    public static IQueryable<Name> WhereVisibleTo(this IQueryable<Name> query, RecordAccess access)
    {
        if (!access.CanReadNames)
            return query.Where(_ => false);
        return access.CanSeeDeletedNames ? query : query.Where(x => !x.IsDeleted);
    }

    /// <summary>The shared location index (D29); a deleted location only for those who may see deleted locations (D30).</summary>
    public static IQueryable<Location> WhereVisibleTo(this IQueryable<Location> query, RecordAccess access)
    {
        if (!access.CanReadLocations)
            return query.Where(_ => false);
        return access.CanSeeDeletedLocations ? query : query.Where(x => !x.IsDeleted);
    }

    /// <summary>
    /// Narratives, by deletion alone (D30): a deleted narrative only for those who may see deleted narratives. Who may
    /// read a narrative at all is its owner's question (<c>AgencyRecordAccess.CanAccessNarrativeAsync</c>).
    /// </summary>
    public static IQueryable<Narrative> WhereVisibleTo(this IQueryable<Narrative> query, RecordAccess access)
        => access.CanSeeDeletedNarratives ? query : query.Where(x => !x.IsDeleted);
}
