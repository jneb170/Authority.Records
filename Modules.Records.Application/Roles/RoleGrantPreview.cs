using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles.Queries;
using Modules.Records.Application.Roles.Queries.PreviewRoleGrants;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Roles;

/// <summary>
/// What a role's grants mean in an agency, in plain words (roadmap 1.3R, R7), read from what decides access: the grants as
/// <see cref="RoleGrants.Held(Domain.Entities.AgencyRole)"/> holds them, the agency's modules and unit limits
/// (<see cref="IAgencyModules"/>), the requirements of each permission (D34) and the separation rules. A line without
/// <see cref="PreviewLineDto.NotHeldBecause"/> is one <see cref="IAgencyRolePermissions.IsGranted(Guid, Guid, string, Func{string, bool})"/>
/// grants to somebody who holds this role alone (and is in the units, where the module is limited to some);
/// <c>RoleGrantPreviewResolutionTests</c> holds the two together for every permission and scope.
/// </summary>
internal static class RoleGrantPreview
{
    /// <summary>What a preview is read from.</summary>
    /// <param name="Role">The role's key; null for grants that belong to no role yet.</param>
    /// <param name="Grants">The grants previewed: the role's own, or a list not saved yet.</param>
    /// <param name="Current">What the role holds now, which a list for it would change; null to read the grants as given from nothing.</param>
    /// <param name="CallerHolds">What the caller's roles grant, with the widest scope of each (D37).</param>
    /// <param name="UnitNames">The names of the units modules are limited to.</param>
    /// <param name="ScopesByUnit">Whether unit and division scope follow the structure (D8).</param>
    internal sealed record Source(
        Guid AgencyId,
        string? Role,
        string? DisplayName,
        bool IsRetired,
        IReadOnlyDictionary<string, PermissionScope> Grants,
        IReadOnlyDictionary<string, PermissionScope>? Current,
        IReadOnlyDictionary<string, PermissionScope> CallerHolds,
        IAgencyModules Modules,
        IReadOnlyDictionary<Guid, string> UnitNames,
        AgencySeparation Separation,
        bool ScopesByUnit,
        StateProfile State);

    /// <summary>
    /// Acts that need their area's read and are not about the records it covers: the storage locations, which hold no item of
    /// their own (roadmap 1.11, D23), and the agency's one queue of expired field contacts (1.17, D19 and D20).
    /// </summary>
    private static readonly IReadOnlySet<string> NotAboutARecordRead =
        new HashSet<string>([Permissions.EvidenceManage, Permissions.FieldContactManage], StringComparer.Ordinal);

    /// <summary>
    /// The reads a restricted-access permission adds to (<see cref="RecordAccess"/>): with none of them, the reports it is named
    /// for stay closed to the role. It can still open something elsewhere (a call about a closed report, an audit row that names
    /// one), so the note speaks of these alone. Empty for a permission that adds to no read.
    /// </summary>
    private static IReadOnlyList<string> AddsTo(string permission) => permission switch
    {
        Permissions.RestrictedJuvenile or Permissions.RestrictedSensitive or Permissions.RestrictedInternal
            or Permissions.RestrictedNondisclosure or Permissions.RestrictedSealed
            => [Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead, Permissions.FieldContactRead],
        Permissions.WarrantConfidential => [Permissions.WarrantRead],
        Permissions.ProtectionOrderConfidential => [Permissions.ProtectionOrderRead],
        Permissions.CallRemarks => [Permissions.CallRead],
        _ => [],
    };

    private static readonly IReadOnlyDictionary<string, PermissionScope> Nothing = new Dictionary<string, PermissionScope>(StringComparer.Ordinal);

    public static RoleGrantPreviewDto Build(Source source)
    {
        // As a stored role holds them: its locked permissions always, agency-wide.
        var grants = new Dictionary<string, PermissionScope>(source.Grants, StringComparer.Ordinal);
        foreach (var locked in RolePermissions.LockedFor(source.Role ?? ""))
            grants[locked] = PermissionScope.Agency;
        var held = Permissions.Agency.Where(grants.ContainsKey).ToList();

        // From here on what the role would hold: one another role alone can hold is refused in it, and counts for nothing.
        var canHold = held.Where(p => RolePermissions.CanHold(source.Role ?? "", p)).ToHashSet(StringComparer.Ordinal);

        return new RoleGrantPreviewDto(
            source.Role,
            source.DisplayName,
            source.IsRetired,
            source.ScopesByUnit ? OrganizationScopes.Units : OrganizationScopes.AgencyWide,
            ModuleCatalog.All
                .Select(m => ModuleOf(m, held.Where(p => ModuleCatalog.ForPermission(p)?.Key == m.Key).ToList()))
                .Where(m => m.Lines.Count > 0)
                .ToList(),
            held.Where(RolePermissions.RestrictedAccess.Contains)
                .Select(p => (Permission: p, Reads: RestrictedAccessTexts.Of(p, source.State)))
                .Select(r => new PreviewRestrictedDto(r.Permission, r.Reads.Category, r.Reads.Text))
                .ToList(),
            held.Select(p => new PreviewRequirementDto(p, Missing(p)))
                .Where(r => r.Needs.Count > 0)
                .ToList(),
            source.Separation.Listed
                .Select(r => (Rule: r, Conflict: r.ConflictIn(held)))
                .Where(r => r.Conflict is not null)
                .Select(r => new PreviewSeparationDto(r.Rule.Id, r.Rule.Title, r.Rule.Mode, SeparationText(r.Rule, r.Conflict!.Value)))
                .ToList(),
            RoleGrants.BeyondEditor(RoleGrants.Widened(source.Current ?? Nothing, grants), source.CallerHolds)
                .Select(g => new PreviewCannotGrantDto(
                    g.Permission, PermissionScopes.NameOf(g.Scope), g.Held is { } own ? PermissionScopes.NameOf(own) : null))
                .ToList());

        IReadOnlyList<string> Missing(string permission)
            => PermissionCatalog.Requires(permission).Where(r => !canHold.Contains(r)).Order(StringComparer.Ordinal).ToList();

        PreviewModuleDto ModuleOf(ModuleInfo module, IReadOnlyList<string> permissions)
        {
            var off = source.Modules.CauseOf(source.AgencyId, module);
            var limits = UserAccessReading.LimitsOf(source.Modules, source.AgencyId, module);
            var toNobody = limits.FirstOrDefault(l => l.Units.Count == 0).Module;
            return new PreviewModuleDto(
                module.Key,
                module.Name,
                off is not null ? PreviewModuleStates.Off : limits.Count > 0 ? PreviewModuleStates.Limited : PreviewModuleStates.On,
                off is not null ? OffNote(module, off) : limits.Count > 0 ? string.Join(" ", limits.Select(l => LimitNote(module, l.Module, l.Units))) : null,
                limits.Select(l => new PreviewLimitDto(l.Module.Key, l.Module.Name, UnitsOf(l.Units))).ToList(),
                permissions.Select(p => new PreviewLineDto(
                    p,
                    PermissionCatalog.Describe(p).Description,
                    PermissionScopes.NameOf(grants[p]),
                    PermissionScopeTexts.Of(p, grants[p], source.ScopesByUnit),
                    WhyNot(p, module, off, toNobody),
                    NoteOf(p, module))).ToList());
        }

        // Why nobody holds the permission through this role, in the order the check asks: retired (R5), another role's alone (3.3
        // D18), what it requires (D34), its module.
        string? WhyNot(string permission, ModuleInfo module, ModuleInfo? off, ModuleInfo? limitedToNobody)
        {
            if (source.IsRetired)
                return "The role is retired: it grants nothing until it is reinstated.";
            if (RolePermissions.CannotHold(source.Role ?? "", [permission]) is { } anotherRole)
                return anotherRole;
            if (Missing(permission) is { Count: > 0 } missing)
                return $"It needs {string.Join(" and ", missing)}, which the role does not hold.";
            if (off is not null)
                return OffNote(module, off);
            return limitedToNobody is not null ? LimitNote(module, limitedToNobody, new HashSet<Guid>()) : null;
        }

        // What stops a permission short of its own scope, which the check of the permission alone does not say: a record is reached
        // only where it is read.
        string? NoteOf(string permission, ModuleInfo module)
        {
            var notes = new List<string>();
            // A case is read only with its incident (RecordAccess), so a case permission without incident.read is granted and
            // reaches no case.
            var withCases = UserAccessReading.ReadOnlyWith(module);
            if (withCases is not null && !canHold.Contains(withCases))
                notes.Add($"A case is read only with its incident: without {withCases}, which the role does not hold, it reaches no case.");
            if (AddsTo(permission) is { Count: > 0 } reads && !reads.Any(canHold.Contains))
                notes.Add(reads.Count == 1
                    ? $"It adds to what {reads[0]} shows, which the role does not hold."
                    : $"It opens a closed report only where the role reads reports of that kind, and the role holds none of {string.Join(", ", reads.SkipLast(1))} and {reads[^1]}.");
            // An act, and a case, reach only what the role reads (the Visibility filter), so a narrower read is as far as they go.
            if (!NotAboutARecordRead.Contains(permission))
                notes.AddRange(PermissionCatalog.Requires(permission).Order(StringComparer.Ordinal)
                    .Concat(withCases is null ? [] : [withCases])
                    .Where(read => canHold.Contains(read) && Effective(grants[read]) < Effective(grants[permission]))
                    .Select(read => $"It reaches only what the role reads, and {read} covers {PermissionScopeTexts.Of(read, grants[read], source.ScopesByUnit)}."));
            return notes.Count == 0 ? null : string.Join(" ", notes);
        }

        // Unit and division scope reach the whole agency until it organizes access by unit (D8), as RecordAccess.Effective.
        PermissionScope Effective(PermissionScope scope)
            => scope is PermissionScope.Unit or PermissionScope.Division && !source.ScopesByUnit ? PermissionScope.Agency : scope;

        string LimitNote(ModuleInfo module, ModuleInfo limited, IReadOnlySet<Guid> units)
        {
            var subject = limited.Key == module.Key ? $"{module.Name} is" : $"{module.Name} needs {limited.Name}, which is";
            return units.Count == 0
                ? $"{subject} limited to units, and none is chosen, so nobody uses it."
                : $"{subject} limited to {string.Join(", ", UnitsOf(units).Select(u => u.Name))}: only people assigned there, or to a unit beneath, hold these permissions.";
        }

        IReadOnlyList<PreviewUnitDto> UnitsOf(IReadOnlySet<Guid> units)
            => units.Select(id => new PreviewUnitDto(id, source.UnitNames.GetValueOrDefault(id, "a unit no longer listed")))
                .OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ThenBy(u => u.Id)
                .ToList();
    }

    // As AuthorizationBehavior and the access reads name it: the module itself, or one it needs.
    private static string OffNote(ModuleInfo module, ModuleInfo off)
        => off.Key == module.Key
            ? $"{module.Name} is switched off for this agency."
            : $"{module.Name} needs {off.Name}, which is switched off for this agency.";

    private static string SeparationText(ConflictRule rule, (IReadOnlyList<string> A, IReadOnlyList<string> B) conflict)
        => $"{(rule.IsEnforced ? "The agency refuses a change that adds to this conflict" : "The agency lists this as a conflict")}: {ConflictRule.Describe(conflict)}.";
}
