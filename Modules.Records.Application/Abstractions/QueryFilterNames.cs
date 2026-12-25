namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Names of the EF Core global query filters on AppDbContext, so a query can switch off one
/// filter (<c>IgnoreQueryFilters([QueryFilterNames.Agency])</c>) while keeping the others.
/// </summary>
public static class QueryFilterNames
{
    /// <summary>Hides soft-deleted aggregates.</summary>
    public const string SoftDelete = "SoftDelete";

    /// <summary>Restricts every aggregate to the current jurisdiction (tenant).</summary>
    public const string Jurisdiction = "Jurisdiction";

    /// <summary>
    /// Restricts agency-owned aggregates (incidents, arrests, citations) to the signed-in user's
    /// active agency. Only jurisdiction-wide maintenance, such as the read-model rebuild, may
    /// switch it off.
    /// </summary>
    public const string Agency = "Agency";

    /// <summary>
    /// Hides an incident, arrest, citation, field contact or case whose restrictions the current user does not qualify for and did not
    /// take part in (roadmap 1.3, D18). Off only in system mode (<see cref="SystemAccess"/>). A protective check that
    /// must read past it uses <c>ReadToDecide</c>; nothing else switches it off.
    /// </summary>
    public const string Visibility = "Visibility";

    /// <summary>
    /// Hides a field contact that was disposed of (roadmap 1.17, D20), on in system mode too: nothing is left on it to show, correct or find
    /// anybody by, and nothing brings it back. Only what counts the coded answers of past stops switches it off (3.7, amendment A10).
    /// </summary>
    public const string Disposed = "Disposed";
}
