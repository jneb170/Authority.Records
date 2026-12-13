using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Roles;

/// <summary>
/// The separation-of-duties catalogue (roadmap 1.3 PR 7c, D27; the table in "Separation of duties and user roles (PR 7)" of
/// <c>Documents/specs/1.3-permissions-remaining.md</c>, in code). Each rule keeps two duties apart:
/// <list type="bullet">
/// <item><see cref="NoSelfAssignment"/> (fixed): nobody changes their own roles or assignments, refused by
/// <c>UserRoleAssignment</c> and the assignment commands;</item>
/// <item><see cref="AuthorApprover"/> and <see cref="ClosureRequesterApprover"/> (on or off): listed over the settings that hold
/// them (<see cref="ConfigurationKeys.ReportApprovalMode"/>, <see cref="ConfigurationKeys.CaseClosureApproval"/>), which the
/// approval paths read through <see cref="IsOn(string, AgencySettings)"/>;</item>
/// <item><see cref="UserAdminRestricted"/> (<see cref="SeparationModes"/>, default Warn,
/// <see cref="ConfigurationKeys.UserAdminRestrictedMode"/>): a role or user holding <c>admin.users</c> or <c>admin.roles</c>
/// together with restricted access (<see cref="RolePermissions.RestrictedAccess"/>) is in conflict;</item>
/// <item>an agency's own pairs of permissions (<c>PermissionConflict</c>), with the same modes.</item>
/// </list>
/// The checks of the last two are <see cref="ISeparationOfDuties"/>'s. Evidence custody pairs (1.11) and release preparation
/// versus approval (1.19) are added by those items.
/// </summary>
public static class SeparationRules
{
    public const string NoSelfAssignment = "no-self-assignment";
    public const string AuthorApprover = "author-approver";
    public const string ClosureRequesterApprover = "closure-requester-approver";
    public const string UserAdminRestricted = "user-admin-restricted";

    /// <summary>The mode of a fixed rule.</summary>
    public const string Always = "Always";

    /// <summary>The modes of a rule that is on or off.</summary>
    public const string On = "On";
    public const string Off = SeparationModes.Off;

    /// <summary>The side of <see cref="UserAdminRestricted"/> that administers users and roles.</summary>
    public static IReadOnlySet<string> UserAdministration { get; } =
        new HashSet<string>([Permissions.AdminUsers, Permissions.AdminRoles], StringComparer.Ordinal);

    /// <summary>The catalogue's own rules, in the spec's order.</summary>
    public static IReadOnlyList<SeparationRule> Named { get; } =
    [
        new(NoSelfAssignment, SeparationRuleKind.Fixed,
            "Nobody changes their own roles",
            "Nobody gives themselves a role or takes one away, nor changes their own unit assignments. Editing a role one holds "
            + "is allowed (an agency's administrators all hold the Admin role).",
            null, [Always], Always),
        new(AuthorApprover, SeparationRuleKind.OnOff,
            "Author and approver",
            "On: someone who did not write or change a report approves it. Off: a reviewer may approve a report they wrote, "
            + "recorded as a self-approval. The agency's ReportApprovalMode setting.",
            ConfigurationKeys.ReportApprovalMode, [On, Off], On),
        new(ClosureRequesterApprover, SeparationRuleKind.OnOff,
            "Closure requester and approver",
            "On: an investigator asks to suspend or close their case and a supervisor who is not working it decides. Off: the "
            + "investigator suspends or closes their own case. The agency's CaseClosureApproval setting.",
            ConfigurationKeys.CaseClosureApproval, [On, Off], On),
        new(UserAdminRestricted, SeparationRuleKind.Mode,
            "User administration and restricted access",
            "A role or user holding admin.users or admin.roles together with restricted access (juvenile, sensitive, internal "
            + "and the other restricted-access permissions) is in conflict. Warn lists them, and records first, as a warning "
            + "row, a grant of restricted access the administrator does not hold (a role, a reactivation, or a reset of the "
            + "user's password, authenticator app or email). Enforce refuses a role or user save that adds to a conflict, and "
            + "each of those grants. Off does neither.",
            ConfigurationKeys.UserAdminRestrictedMode, SeparationModes.All, SeparationModes.Default),
    ];

    /// <summary>The named rule <paramref name="id"/>, or null.</summary>
    public static SeparationRule? Find(string? id) =>
        Named.FirstOrDefault(r => string.Equals(r.Id, id?.Trim(), StringComparison.Ordinal));

    /// <summary>The mode <paramref name="rule"/> has in an agency with <paramref name="settings"/>.</summary>
    public static string ModeOf(SeparationRule rule, AgencySettings settings) => rule.Id switch
    {
        NoSelfAssignment => Always,
        AuthorApprover or ClosureRequesterApprover => IsOn(rule.Id, settings) ? On : Off,
        UserAdminRestricted => SeparationModes.FromConfigValue(settings.Effective(ConfigurationKeys.UserAdminRestrictedMode)),
        _ => throw new ArgumentOutOfRangeException(nameof(rule), rule.Id, "Not a rule of the catalogue."),
    };

    /// <summary>
    /// Whether the on-or-off rule <paramref name="ruleId"/> is on in an agency with <paramref name="settings"/>, as its setting
    /// says (the default when unset or unknown): the reading of 1.1's approval and the case closure paths.
    /// </summary>
    public static bool IsOn(string ruleId, AgencySettings settings) => ruleId switch
    {
        AuthorApprover => IsOn(ruleId, settings.Effective(ConfigurationKeys.ReportApprovalMode)),
        ClosureRequesterApprover => IsOn(ruleId, settings.Effective(ConfigurationKeys.CaseClosureApproval)),
        _ => throw new ArgumentOutOfRangeException(nameof(ruleId), ruleId, "Not a rule that is on or off."),
    };

    /// <summary>Whether the on-or-off rule <paramref name="ruleId"/> is on when its setting holds <paramref name="settingValue"/>.</summary>
    public static bool IsOn(string ruleId, string? settingValue) => ruleId switch
    {
        AuthorApprover => ReportApprovalModes.FromConfigValue(settingValue) != ReportApprovalModes.SelfApproval,
        ClosureRequesterApprover => !CaseClosureApprovalModes.AllowsSelfApproval(settingValue),
        _ => throw new ArgumentOutOfRangeException(nameof(ruleId), ruleId, "Not a rule that is on or off."),
    };

    /// <summary>The value of <paramref name="rule"/>'s setting that gives it <paramref name="mode"/> (one of its modes).</summary>
    public static string SettingValueFor(SeparationRule rule, string mode) => rule.Id switch
    {
        AuthorApprover => mode == On ? ReportApprovalModes.Supervisor : ReportApprovalModes.SelfApproval,
        ClosureRequesterApprover => mode == On ? CaseClosureApprovalModes.Supervisor : CaseClosureApprovalModes.SelfApproval,
        UserAdminRestricted => mode,
        _ => throw new ArgumentOutOfRangeException(nameof(rule), rule.Id, "Not a rule an agency sets."),
    };

    /// <summary>The <see cref="UserAdminRestricted"/> rule in an agency, with its mode there.</summary>
    public static ConflictRule UserAdminRestrictedIn(string mode) =>
        new(UserAdminRestricted, Find(UserAdminRestricted)!.Title, UserAdministration, RolePermissions.RestrictedAccess, mode, null);
}

/// <summary>How a rule of the catalogue is set.</summary>
public enum SeparationRuleKind
{
    /// <summary>Always applies; no agency changes it.</summary>
    Fixed,

    /// <summary>On or off, through the setting that holds it.</summary>
    OnOff,

    /// <summary>Off, Warn or Enforce (<see cref="SeparationModes"/>).</summary>
    Mode,

    /// <summary>A pair of permissions the agency added, with the modes of <see cref="Mode"/>.</summary>
    AgencyPair,
}

/// <summary>A rule of the catalogue.</summary>
/// <param name="SettingKey">The setting that holds it; null for a fixed rule.</param>
/// <param name="Modes">The modes it may have.</param>
/// <param name="DefaultMode">Its mode in an agency that never set it.</param>
public sealed record SeparationRule(
    string Id, SeparationRuleKind Kind, string Title, string Description, string? SettingKey, IReadOnlyList<string> Modes, string DefaultMode);

/// <summary>
/// A rule that keeps two sets of permissions apart in an agency, with its mode there: <see cref="SeparationRules.UserAdminRestricted"/>,
/// or a pair the agency added (<see cref="ConflictId"/>). Whoever holds a permission of each side is in conflict.
/// </summary>
public sealed record ConflictRule(
    string Id, string Title, IReadOnlySet<string> SideA, IReadOnlySet<string> SideB, string Mode, Guid? ConflictId)
{
    /// <summary>Whether the rule is enforced.</summary>
    public bool IsEnforced => Mode == SeparationModes.Enforce;

    /// <summary>
    /// The permissions of each side <paramref name="held"/> holds, when it holds one of each (in ordinal order); null when it
    /// is not in conflict.
    /// </summary>
    public (IReadOnlyList<string> A, IReadOnlyList<string> B)? ConflictIn(IEnumerable<string> held)
    {
        var set = held as IReadOnlySet<string> ?? held.ToHashSet(StringComparer.Ordinal);
        var a = SideA.Where(set.Contains).Order(StringComparer.Ordinal).ToList();
        var b = SideB.Where(set.Contains).Order(StringComparer.Ordinal).ToList();
        return a.Count > 0 && b.Count > 0 ? (a, b) : null;
    }

    /// <summary>
    /// Whether going from holding <paramref name="before"/> to holding <paramref name="after"/> adds to a conflict: after is in
    /// conflict and holds a permission of either side that before did not. Taking a permission away never does, so a
    /// conflict already there does not stop a save that leaves it as it is or narrows it.
    /// </summary>
    public bool AddsTo(IReadOnlySet<string> before, IReadOnlySet<string> after) =>
        ConflictIn(after) is { } conflict && conflict.A.Concat(conflict.B).Any(p => !before.Contains(p));

    /// <summary>How the conflict reads in a refusal: "admin.users together with restricted.juvenile".</summary>
    public static string Describe((IReadOnlyList<string> A, IReadOnlyList<string> B) conflict) =>
        $"{string.Join(", ", conflict.A)} together with {string.Join(", ", conflict.B)}";
}

/// <summary>An agency's conflict rules as they apply now: <see cref="SeparationRules.UserAdminRestricted"/>, then its own pairs.</summary>
public sealed record AgencySeparation(Guid AgencyId, IReadOnlyList<ConflictRule> Rules)
{
    /// <summary>The mode of <see cref="SeparationRules.UserAdminRestricted"/> in the agency.</summary>
    public string UserAdminRestrictedMode => Rules.First(r => r.Id == SeparationRules.UserAdminRestricted).Mode;

    /// <summary>The rules the agency enforces.</summary>
    public IEnumerable<ConflictRule> Enforced => Rules.Where(r => r.IsEnforced);

    /// <summary>The rules that list conflicts (Warn or Enforce).</summary>
    public IEnumerable<ConflictRule> Listed => Rules.Where(r => r.Mode != SeparationModes.Off);
}

/// <summary>
/// The checks of the separation rules that keep permissions apart (roadmap 1.3 PR 7c, D27): <see cref="SeparationRules.UserAdminRestricted"/>
/// and an agency's own pairs. What a role or user holds is read as stored, by role, before module switches and unit limits
/// (as D37 reads "holds"), and a permission held without one it requires (D34) still counts, so a check fails closed. An
/// inactive account holds nothing: a reactivation is held to the rules as a grant of everything the account's roles grant.
/// </summary>
public interface ISeparationOfDuties
{
    /// <summary>The conflict rules of <paramref name="agencyId"/> as they apply now.</summary>
    Task<AgencySeparation> ReadAsync(Guid agencyId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Refuses (<see cref="SeparationOfDutiesRefusedException"/>) changes of roles' permissions in <paramref name="agencyId"/>
    /// (each role by name, with what it holds before and after) that add to a conflict the agency enforces: in a role itself,
    /// or for an active account of the agency that holds a changed role, with every change applied and its other roles as
    /// they are. Writes nothing.
    /// </summary>
    Task ThrowIfRoleChangesConflictAsync(
        Guid agencyId, IReadOnlyDictionary<string, RolePermissionChange> changes, CancellationToken cancellationToken = default);

    /// <summary>
    /// Refuses (<see cref="SeparationOfDutiesRefusedException"/>) a change of a user's roles, agencies or active state from
    /// <paramref name="before"/> to <paramref name="after"/> that adds to a conflict enforced by an agency they belong to after
    /// it. Writes nothing.
    /// </summary>
    Task ThrowIfUserChangeConflictsAsync(UserRoleAccount before, UserRoleAccount after, CancellationToken cancellationToken = default);
}

/// <summary>The permissions a role holds before and after a change (names only: a scope does not make or end a conflict).</summary>
public sealed record RolePermissionChange(IReadOnlySet<string> Before, IReadOnlySet<string> After);

/// <summary>
/// A save refused by a separation rule the agency enforces (roadmap 1.3 PR 7c, D27). <c>/api/v1</c> answers 403 with the
/// problem code <see cref="Code"/> and the rule's id.
/// </summary>
public sealed class SeparationOfDutiesRefusedException(string rule, string message) : UnauthorizedAccessException(message)
{
    /// <summary>The problem code of this refusal.</summary>
    public const string Code = "separation-of-duties";

    /// <summary>The refusing rule: a rule of the catalogue, or the id of an agency's pair.</summary>
    public string Rule { get; } = rule;
}
