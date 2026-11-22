namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Comma-separated role lists for <see cref="RequiresRoleAttribute"/> (and for page
/// <c>[Authorize(Roles = ...)]</c> attributes), so a whole family of commands is widened or
/// narrowed in one place (see the agency-structure-and-permissions skill, migration step 1).
/// </summary>
public static class RoleGroups
{
    /// <summary>
    /// Every role that can view an agency's records (the records section of the nav menu).
    /// Excludes <see cref="RoleNames.Super"/>, which provisions jurisdictions and has no
    /// agency records access, and any user without a role. Every records query requires it;
    /// the only command here is one that reading itself triggers (picklist default seeding).
    /// Changes use <see cref="RecordWriters"/>.
    /// </summary>
    public const string AgencyStaff =
        RoleNames.Admin + "," + RoleNames.Supervisor + "," + RoleNames.Officer + "," +
        RoleNames.Investigator + "," + RoleNames.Dispatcher + "," + RoleNames.Records;

    /// <summary>
    /// Roles that create and edit records. <see cref="RoleNames.Dispatcher"/> is read-only:
    /// it reads names, locations and events but does not write reports. Investigators write
    /// like officers (follow-up narratives, arrests and citations from their cases).
    /// </summary>
    public const string RecordWriters =
        RoleNames.Admin + "," + RoleNames.Supervisor + "," + RoleNames.Officer + "," +
        RoleNames.Investigator + "," + RoleNames.Records;

    /// <summary>
    /// Supervisory acts: deleting and restoring records, plus agency administration that
    /// supervisors share (picklists, charge seeding, test data).
    /// </summary>
    public const string AdminOrSupervisor = RoleNames.Admin + "," + RoleNames.Supervisor;

    /// <summary>
    /// Master Name Index upkeep: reviewing possible duplicate names now, and merging, unmerging
    /// and relinking them (phase 2c). Decided with the project owner on 2026-11-22.
    /// </summary>
    public const string NameIndexReviewers = RoleNames.Admin + "," + RoleNames.Supervisor + "," + RoleNames.Records;
}
