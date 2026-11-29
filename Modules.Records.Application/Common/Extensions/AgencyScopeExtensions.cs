using Microsoft.EntityFrameworkCore;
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

    /// <summary>The agency's protection orders (roadmap 1.18), for users who can read them.</summary>
    public static IQueryable<ProtectionOrder> WhereVisibleTo(this IQueryable<ProtectionOrder> query, RecordAccess access)
        => !access.CanReadProtectionOrders || access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.Where(x => x.AgencyId == access.AgencyId);

    /// <summary>
    /// The agency's warrants (roadmap 1.16), for users who can read them; a sealed warrant only for users who may read
    /// sealed warrants (D21).
    /// </summary>
    public static IQueryable<Warrant> WhereVisibleTo(this IQueryable<Warrant> query, RecordAccess access)
        => !access.CanReadWarrants || access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : access.CanReadSealedWarrants
                ? query.Where(x => x.AgencyId == access.AgencyId)
                : query.Where(x => x.AgencyId == access.AgencyId && !x.IsSealed);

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
    /// The active agency's NIBRS report states (roadmap 1.2) whose source record type the user can read: an incident's
    /// report needs <c>incident.read</c>, a Group B report <c>arrest.read</c> or <c>citation.read</c>, as its source.
    /// A report stays listed after its source is deleted, which is when the state must be asked to delete it.
    /// </summary>
    public static IQueryable<NibrsReportState> WhereVisibleTo(this IQueryable<NibrsReportState> query, RecordAccess access)
    {
        if (access.AgencyId == Guid.Empty || !(access.CanReadIncidents || access.CanReadArrests || access.CanReadCitations))
            return query.Where(_ => false);

        var incidents = access.CanReadIncidents;
        var arrests = access.CanReadArrests;
        var citations = access.CanReadCitations;
        return query.Where(x => x.AgencyId == access.AgencyId
                                && ((incidents && x.SourceKind == Domain.Common.Nibrs.NibrsReportSourceKind.Incident)
                                    || (arrests && x.SourceKind == Domain.Common.Nibrs.NibrsReportSourceKind.Arrest)
                                    || (citations && x.SourceKind == Domain.Common.Nibrs.NibrsReportSourceKind.Citation)));
    }

    /// <summary>The active agency's public information requests, for users who can read the request log (roadmap 1.19).</summary>
    public static IQueryable<ReleaseRequest> WhereVisibleTo(this IQueryable<ReleaseRequest> query, RecordAccess access)
        => !access.CanReadRelease || access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.Where(x => x.AgencyId == access.AgencyId);

    /// <summary>
    /// The active agency's victim pseudonyms on incidents the user can read. To decide a protection (a release copy, a
    /// print), use <see cref="ReadToDecide(IQueryable{VictimPseudonym}, RecordAccess)"/> instead.
    /// </summary>
    public static IQueryable<VictimPseudonym> WhereVisibleTo(this IQueryable<VictimPseudonym> query, RecordAccess access)
        => !access.CanReadIncidents || access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.Where(x => x.AgencyId == access.AgencyId && x.OwnerType == InvolvementOwnerTypes.Incident);

    // ---- Reads to decide, not to show ----
    //
    // A protective check (withholding a juvenile's row, marking a print JUVENILE, a restriction decided from a linked
    // record) must not weaken because the caller sees less. ReadToDecide reads what the check needs whatever the
    // caller's read permissions and module switches, deleted rows included (a deleted name still holds a true date of
    // birth), but never outside the jurisdiction or, for agency-owned records, the caller's active agency. Its values
    // decide and are never shown: never select them into a DTO, a page, a CSV or a PDF, and take the ids from rows the
    // caller already got. Without an active agency nothing agency-owned is read, so the check must fail closed
    // (withhold) when it cannot decide. Prefer it to a bare IgnoreQueryFilters, so every such read is greppable.

    /// <summary>The active agency's incidents, deleted ones included, read only to decide a protective check.</summary>
    public static IQueryable<Incident> ReadToDecide(this IQueryable<Incident> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>The active agency's arrests, deleted ones included, read only to decide a protective check.</summary>
    public static IQueryable<Arrest> ReadToDecide(this IQueryable<Arrest> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>The active agency's citations, deleted ones included, read only to decide a protective check.</summary>
    public static IQueryable<Citation> ReadToDecide(this IQueryable<Citation> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? query.Where(_ => false)
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>
    /// The jurisdiction's names (a shared index, D29), deleted ones included, read only to decide a protective check.
    /// <paramref name="access"/> is taken for symmetry and so a later restriction can narrow it.
    /// </summary>
    public static IQueryable<Name> ReadToDecide(this IQueryable<Name> query, RecordAccess access)
        => query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]);

    /// <summary>
    /// The active agency's release copies, read only to decide (roadmap 1.19, D8): whether an issued copy under a request
    /// withholds under an exception that needs a ruling, whatever incidents the caller can see.
    /// </summary>
    /// <exception cref="InvalidOperationException">Without an active agency: an empty read would look like no copy.</exception>
    public static IQueryable<ReleaseCopy> ReadToDecide(this IQueryable<ReleaseCopy> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? throw new InvalidOperationException("Protections cannot be read without an active agency.")
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>
    /// The active agency's victim pseudonyms in force or withdrawn, read only to decide a protection (roadmap 1.19):
    /// a pseudonym victim's name is substituted whatever the caller can read. Filter to those in force.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Without an active agency. "No pseudonym" is the usual answer, so an empty read could not fail closed.
    /// </exception>
    public static IQueryable<VictimPseudonym> ReadToDecide(this IQueryable<VictimPseudonym> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? throw new InvalidOperationException("Protections cannot be read without an active agency.")
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>
    /// The active agency's person involvements, read only to decide a protection (roadmap 1.19): a juvenile or a
    /// protected victim on an incident is found whatever the caller can read. Unlinked rows are the caller's to filter.
    /// </summary>
    /// <exception cref="InvalidOperationException">Without an active agency: an empty read would look like no one on the report.</exception>
    public static IQueryable<NameInvolvement> ReadToDecide(this IQueryable<NameInvolvement> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? throw new InvalidOperationException("Protections cannot be read without an active agency.")
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>
    /// The jurisdiction's locations (a shared index), deleted ones included, read only to decide a protection (roadmap
    /// 1.19: a protected person's recorded address). <paramref name="access"/> is taken for symmetry, as for names.
    /// </summary>
    public static IQueryable<Location> ReadToDecide(this IQueryable<Location> query, RecordAccess access)
        => query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]);

    /// <summary>The active agency's arrest name copies, read only to decide a protection (a juvenile arrestee, D12).</summary>
    public static IQueryable<ArrestNameSnapshot> ReadToDecide(this IQueryable<ArrestNameSnapshot> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? throw new InvalidOperationException("Protections cannot be read without an active agency.")
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>The active agency's citation name copies, read only to decide a protection (a juvenile cited, D12).</summary>
    public static IQueryable<CitationNameSnapshot> ReadToDecide(this IQueryable<CitationNameSnapshot> query, RecordAccess access)
        => access.AgencyId == Guid.Empty
            ? throw new InvalidOperationException("Protections cannot be read without an active agency.")
            : query.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => x.AgencyId == access.AgencyId);

    /// <summary>The active agency's release copies the caller may read (roadmap 1.19); the incident's own visibility is checked by the handler.</summary>
    public static IQueryable<ReleaseCopy> WhereVisibleTo(this IQueryable<ReleaseCopy> query, RecordAccess access)
        => access.CanReadRelease && access.AgencyId != Guid.Empty
            ? query.Where(x => x.AgencyId == access.AgencyId)
            : query.Where(_ => false);
}
