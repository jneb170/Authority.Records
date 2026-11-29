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
        bool import)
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
        CanReadImport = import;
    }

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

    /// <summary>
    /// The agency's legacy import projects and their files (roadmap 3.2): the module switched on and
    /// <see cref="Permissions.ImportPrepare"/> or <see cref="Permissions.ImportStagedData"/> held. The staged rows
    /// themselves need the second, which their request checks.
    /// </summary>
    public bool CanReadImport { get; }

    /// <summary>Access as the user's permissions give it, asked through <paramref name="hasPermission"/>.</summary>
    public static RecordAccess For(Guid agencyId, Guid userId, Func<string, bool> hasPermission)
    {
        var incidents = hasPermission(Permissions.IncidentRead);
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
            hasPermission(Permissions.ImportPrepare) || hasPermission(Permissions.ImportStagedData));
    }

    /// <summary>
    /// Every record type of <paramref name="agencyId"/>: what a context with no user-aware access sees (design time,
    /// tests that build a context by hand). The request guard still refuses a user without the permission.
    /// </summary>
    public static RecordAccess AllOf(Guid agencyId, Guid userId = default) => new(agencyId, userId, true, true, true, true, true, true, true, true, true);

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
