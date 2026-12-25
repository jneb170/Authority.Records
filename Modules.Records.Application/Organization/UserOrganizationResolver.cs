using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Organization;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.Organization;

/// <summary>
/// Reads an agency's units and assignments through a short-lived context, with filters off and the agency named
/// explicitly (the result is shared by every user of the agency), and answers <see cref="IUserOrganization"/> from
/// <see cref="AgencyOrganizationCache"/>.
/// </summary>
internal sealed class UserOrganizationResolver(
    IApplicationDbContextFactory contexts,
    AgencyOrganizationCache cache,
    TimeProvider? time = null) : IUserOrganization
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public UserOrganization For(Guid agencyId, Guid userId)
        => agencyId == Guid.Empty || userId == Guid.Empty
            ? UserOrganization.Unassigned(agencyId, userId, DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime))
            : For(agencyId, userId, TodayIn(agencyId));

    public UserOrganization For(Guid agencyId, Guid userId, DateOnly on)
    {
        if (agencyId == Guid.Empty || userId == Guid.Empty)
            return UserOrganization.Unassigned(agencyId, userId, on);

        var structure = cache.Get(agencyId, Load);
        if (!structure.AssignmentsByUser.TryGetValue(userId, out var assignments))
            return UserOrganization.Unassigned(agencyId, userId, on);

        var current = assignments.Where(a => a.IsCurrentOn(on) && structure.Units.ContainsKey(a.UnitId)).ToList();
        if (current.Count == 0)
            return UserOrganization.Unassigned(agencyId, userId, on);

        var units = current.Select(a => a.UnitId).ToHashSet();
        var supervised = current.Where(a => a.Position == AssignmentPosition.Supervisor).Select(a => a.UnitId).ToHashSet();
        var primary = current.FirstOrDefault(a => a.Kind == AssignmentKind.Primary)?.UnitId;

        return new UserOrganization(
            agencyId, userId, on, primary, units, supervised,
            structure.SubtreeOf(units),
            structure.SubtreeOf(supervised),
            structure.SubtreeOf(units.Select(structure.DivisionOf)),
            structure.AncestorsAndSelfOf(units));
    }

    // The agency's zone is cached with its structure, so a permission check of a module limited to units does not read
    // the agency's settings each time.
    public DateOnly TodayIn(Guid agencyId)
    {
        var zone = agencyId == Guid.Empty ? AgencyTimeZone.FromConfigValue(null) : cache.Get(agencyId, Load).TimeZone;
        return DateOnly.FromDateTime(AgencyTimeZone.ToAgencyTime(_time.GetUtcNow().UtcDateTime, zone));
    }

    public bool ScopesByUnit(Guid agencyId) => agencyId != Guid.Empty && cache.Get(agencyId, Load).ScopesByUnit;

    public bool NondisclosureByPermissionOnly(Guid agencyId) => agencyId == Guid.Empty || cache.Get(agencyId, Load).NondisclosureByPermissionOnly;

    public FieldContactRetention? FieldContactRetention(Guid agencyId)
        => agencyId == Guid.Empty ? null : cache.Get(agencyId, Load).FieldContactRetention;

    public FieldContactCutoffs FieldContactCutoffs(Guid agencyId)
        => FieldContactRetention(agencyId)?.At(_time.GetUtcNow().UtcDateTime) ?? Domain.FieldContacts.FieldContactCutoffs.Unknown;

    public void Invalidate(Guid agencyId) => cache.Invalidate(agencyId);

    private AgencyStructure Load(Guid agencyId)
    {
        using var lease = contexts.Create();
        var db = lease.Context;

        var units = db.OrgUnits
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(u => u.AgencyId == agencyId && !u.IsDeleted)
            .Select(u => new UnitNode(u.Id, u.ParentId, u.Kind, u.Path, u.IsActive))
            .ToList();

        // Owned assignments load with their owner.
        var assignments = db.Personnel
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => p.AgencyId == agencyId && !p.IsDeleted)
            .ToList()
            .ToDictionary(
                p => p.UserId,
                p => (IReadOnlyList<UnitAssignment>)p.Assignments.Where(a => !a.IsCancelled).ToList());

        // The agency's zone, and its OrganizationScope setting (D8): anything but Units is the default, AgencyWide.
        var settings = AgencySettings.Read(db, agencyId, anyJurisdiction: true);
        var zone = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));
        var scopesByUnit = settings.Effective(ConfigurationKeys.OrganizationScope) == OrganizationScopes.Units;

        // Who sees a record under an order of nondisclosure (roadmap 1.20; 3.3 D15): everyone who could read it, by default.
        var byPermissionOnly = settings.Effective(ConfigurationKeys.NondisclosureAccess) != NondisclosureAccesses.AllReaders;

        // How long the agency keeps its field contacts (roadmap 1.17, D19).
        var retention = new FieldContactRetention(
            FieldContactSettings.RetentionMonths(settings.Effective(ConfigurationKeys.FieldContactRetentionMonths)),
            FieldContactSettings.JuvenileRetentionMonths(settings.Effective(ConfigurationKeys.FieldContactJuvenileRetentionMonths)),
            zone);

        return new AgencyStructure(units.ToDictionary(u => u.Id), assignments, zone, scopesByUnit, byPermissionOnly, retention);
    }
}

internal sealed record UnitNode(Guid Id, Guid? ParentId, OrgUnitKind Kind, string Path, bool IsActive);

/// <summary>One agency's units and assignments, as the resolver reads them.</summary>
internal sealed class AgencyStructure(
    IReadOnlyDictionary<Guid, UnitNode> units,
    IReadOnlyDictionary<Guid, IReadOnlyList<UnitAssignment>> assignmentsByUser,
    TimeZoneInfo timeZone,
    bool scopesByUnit = false,
    bool nondisclosureByPermissionOnly = false,
    FieldContactRetention? fieldContactRetention = null)
{
    /// <summary>The agency's retention periods for field contacts (roadmap 1.17, D19).</summary>
    public FieldContactRetention? FieldContactRetention { get; } = fieldContactRetention;

    /// <summary>The agency's <c>NondisclosureAccess</c> is <c>PermissionOnly</c> (roadmap 1.20; 3.3 D15).</summary>
    public bool NondisclosureByPermissionOnly { get; } = nondisclosureByPermissionOnly;

    /// <summary>The agency's <c>OrganizationScope</c> is <c>Units</c> (roadmap 1.3, D8).</summary>
    public bool ScopesByUnit { get; } = scopesByUnit;

    /// <summary>The agency's time zone, which decides what "today" is for its assignments.</summary>
    public TimeZoneInfo TimeZone { get; } = timeZone;

    public IReadOnlyDictionary<Guid, UnitNode> Units { get; } = units;
    public IReadOnlyDictionary<Guid, IReadOnlyList<UnitAssignment>> AssignmentsByUser { get; } = assignmentsByUser;

    /// <summary>The units and every unit beneath them.</summary>
    public IReadOnlySet<Guid> SubtreeOf(IEnumerable<Guid> roots)
    {
        var prefixes = roots.Where(Units.ContainsKey).Select(r => Units[r].Path).Distinct().ToList();
        return Units.Values
            .Where(u => prefixes.Any(p => u.Path.StartsWith(p, StringComparison.Ordinal)))
            .Select(u => u.Id)
            .ToHashSet();
    }

    /// <summary>The units and every unit above them.</summary>
    public IReadOnlySet<Guid> AncestorsAndSelfOf(IEnumerable<Guid> units)
        => units.Where(Units.ContainsKey)
            .SelectMany(u => Units[u].Path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse))
            .ToHashSet();

    /// <summary>The nearest unit of kind Division at or above <paramref name="unitId"/>; else its top-level ancestor.</summary>
    public Guid DivisionOf(Guid unitId)
    {
        var node = Units[unitId];
        var top = node.Id;
        for (var current = node; current is not null; current = current.ParentId is { } p && Units.TryGetValue(p, out var parent) ? parent : null)
        {
            if (current.Kind == OrgUnitKind.Division)
                return current.Id;
            top = current.Id;
        }
        return top;
    }
}

/// <summary>
/// Each agency's structure, shared by every circuit and request: dropped by the commands that change it, and expiring
/// after <see cref="Lifetime"/> as a backstop for a change made by another process.
/// </summary>
internal sealed class AgencyOrganizationCache(TimeProvider time)
{
    public AgencyOrganizationCache() : this(TimeProvider.System) { }

    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();
    private readonly ConcurrentDictionary<Guid, long> _generations = new();

    private sealed record Entry(AgencyStructure Structure, long Generation, DateTimeOffset LoadedAt);

    public AgencyStructure Get(Guid agencyId, Func<Guid, AgencyStructure> load)
    {
        var generation = _generations.GetValueOrDefault(agencyId);
        if (_entries.TryGetValue(agencyId, out var entry)
            && entry.Generation == generation
            && time.GetUtcNow() - entry.LoadedAt < Lifetime)
            return entry.Structure;

        var structure = load(agencyId);
        if (_generations.GetValueOrDefault(agencyId) == generation)
            _entries[agencyId] = new Entry(structure, generation, time.GetUtcNow());
        return structure;
    }

    public void Invalidate(Guid agencyId)
    {
        _generations.AddOrUpdate(agencyId, 1, (_, g) => g + 1);
        _entries.TryRemove(agencyId, out _);
    }
}
