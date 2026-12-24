using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Roles;

/// <summary>
/// How far a grant reaches, in plain words (roadmap 1.3R, R7), as the scopes are enforced: the record scopes of
/// <c>ReadScopeExtensions</c> and <c>RecordScopeCheck</c>, evidence's (roadmap 1.11, D23) and the restricted-access
/// permissions' units. "They" are the people who hold the role.
/// </summary>
internal static class PermissionScopeTexts
{
    /// <summary>
    /// What <paramref name="permission"/> covers at <paramref name="scope"/>. Unit and division scope reach the whole agency while
    /// its <c>OrganizationScope</c> is <c>AgencyWide</c> (<paramref name="scopesByUnit"/> false; 1.3, D8), which the text says.
    /// </summary>
    public static string Of(string permission, PermissionScope scope, bool scopesByUnit)
    {
        if (scope is PermissionScope.Unit or PermissionScope.Division && !scopesByUnit)
            return "the whole agency, until the agency organizes access by unit";
        return scope switch
        {
            PermissionScope.Own => $"only {Own(permission)}",
            PermissionScope.Assigned => $"only {Assigned(permission)}",
            PermissionScope.Unit => ByUnit(permission, "their unit and the units under it"),
            PermissionScope.Division => ByUnit(permission, "their division and the units under it"),
            _ => Whole(permission),
        };
    }

    private static string Whole(string permission) => permission switch
    {
        // They follow the scope each record's type is read at (PermissionScopes.AgencyWideOnly).
        Permissions.RecordsRead => "every record they may see",
        Permissions.RecordsExport => "the records they may see",
        _ => ModuleOf(permission) is ModuleCatalog.Names or ModuleCatalog.Locations or ModuleCatalog.Property or ModuleCatalog.Vehicles
            ? "the whole index, which the agencies of the jurisdiction share"
            : "the whole agency",
    };

    // The author's grant, and the reporting or arresting officer's (post-MVP item 1); a case's are its report's.
    private static string Own(string permission) => ModuleOf(permission) switch
    {
        ModuleCatalog.Incidents => "reports they wrote or are the reporting officer of",
        ModuleCatalog.Arrests => "arrests they wrote or are the arresting officer of",
        ModuleCatalog.Citations => "citations they wrote",
        ModuleCatalog.FieldContacts => "field contacts they wrote",
        ModuleCatalog.Cases => "cases on reports they wrote or are the reporting officer of",
        ModuleCatalog.Evidence => "items they submitted, hold, or must receive or confirm",
        _ => "records they wrote or are the reporting or arresting officer of",
    };

    private static string Assigned(string permission) => ModuleOf(permission) switch
    {
        ModuleCatalog.Cases => $"cases they investigate or have an open task on, and {Own(permission)}",
        ModuleCatalog.Evidence => $"{Own(permission)}, and items of a report whose case they investigate or have an open task on",
        _ => $"{Own(permission)}, and those of a case they investigate or have an open task on",
    };

    private static string ByUnit(string permission, string units) => permission switch
    {
        // Qualifying for a restriction follows the unit alone: their own part in a record lets them see it already (D21).
        Permissions.RestrictedJuvenile or Permissions.RestrictedSensitive or Permissions.RestrictedInternal
            => $"records of {units}, and those no unit owns",
        // The scope covers the unit a record is moved to as well (D38).
        Permissions.RecordsRoute => $"records of {units}, those no unit owns, and those they wrote or are assigned to, moved only to one of those units",
        _ => $"{Noun(permission)} of {units}, those no unit owns, and those they {(ModuleOf(permission) == ModuleCatalog.Evidence ? "submitted, hold" : "wrote")} or are assigned to",
    };

    private static string Noun(string permission) => ModuleOf(permission) switch
    {
        ModuleCatalog.Incidents => "reports",
        ModuleCatalog.Arrests => "arrests",
        ModuleCatalog.Citations => "citations",
        ModuleCatalog.FieldContacts => "field contacts",
        ModuleCatalog.Cases => "cases",
        ModuleCatalog.Evidence => "items",
        _ => "records",
    };

    private static string? ModuleOf(string permission) => ModuleCatalog.ForPermission(permission)?.Key;
}
