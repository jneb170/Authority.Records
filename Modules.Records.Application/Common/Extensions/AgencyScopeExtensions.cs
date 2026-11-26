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
/// </summary>
/// <remarks>Take the access once per query: <c>var access = db.Access;</c>.</remarks>
internal static class AgencyScopeExtensions
{
    public static IQueryable<IncidentReadModel> WhereVisibleTo(this IQueryable<IncidentReadModel> query, RecordAccess access)
        => !access.CanReadIncidents || access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.Where(x => x.AgencyId == access.AgencyId);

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
        => !access.CanReadIncidents || access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.Where(x => x.AgencyId == access.AgencyId);

    public static IQueryable<Arrest> WhereVisibleTo(this IQueryable<Arrest> query, RecordAccess access)
        => !access.CanReadArrests || access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.Where(x => x.AgencyId == access.AgencyId);

    public static IQueryable<Citation> WhereVisibleTo(this IQueryable<Citation> query, RecordAccess access)
        => !access.CanReadCitations || access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.Where(x => x.AgencyId == access.AgencyId);

    /// <summary>
    /// The agency's own records of a type, whatever the user may read: for a write that has already passed its own
    /// permission check and must find the record to change it (creating a record in the agency, linking to one).
    /// Never for a query that returns records to the user.
    /// </summary>
    public static IQueryable<Incident> WhereInAgency(this IQueryable<Incident> query, Guid agencyId)
        => agencyId == Guid.Empty ? query.Where(_ => false) : query.Where(x => x.AgencyId == agencyId);

    /// <inheritdoc cref="WhereInAgency(IQueryable{Incident}, Guid)"/>
    public static IQueryable<Arrest> WhereInAgency(this IQueryable<Arrest> query, Guid agencyId)
        => agencyId == Guid.Empty ? query.Where(_ => false) : query.Where(x => x.AgencyId == agencyId);

    /// <inheritdoc cref="WhereInAgency(IQueryable{Incident}, Guid)"/>
    public static IQueryable<Citation> WhereInAgency(this IQueryable<Citation> query, Guid agencyId)
        => agencyId == Guid.Empty ? query.Where(_ => false) : query.Where(x => x.AgencyId == agencyId);
}
