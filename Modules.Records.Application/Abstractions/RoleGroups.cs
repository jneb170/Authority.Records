namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Comma-separated role lists for <see cref="RequiresRoleAttribute"/>, so a whole family of
/// commands is widened or narrowed in one place. Each group matches what the UI already
/// offers that role today: this is the server-side copy of the page and menu guards, not a
/// new access policy (see the agency-structure-and-permissions skill, migration step 1).
/// </summary>
public static class RoleGroups
{
    /// <summary>
    /// Every role that works an agency's records (the records section of the nav menu).
    /// Excludes <see cref="RoleNames.Super"/>, which provisions jurisdictions and has no
    /// agency records access, and any user without a role.
    /// </summary>
    public const string AgencyStaff =
        RoleNames.Admin + "," + RoleNames.Supervisor + "," + RoleNames.Officer + "," +
        RoleNames.Dispatcher + "," + RoleNames.Records;

    /// <summary>Agency administration that supervisors share (picklists, test data).</summary>
    public const string AdminOrSupervisor = RoleNames.Admin + "," + RoleNames.Supervisor;
}
