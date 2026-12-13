using Modules.Records.Application.Roles;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>The cache behind every permission check (roadmap 1.3): when it reloads an agency's roles.</summary>
public sealed class AgencyRoleCacheTests
{
    private static readonly StoredRoles Before = Roles("incident.read");
    private static readonly StoredRoles After = Roles("incident.write");

    [Fact]
    public void An_agencys_roles_are_loaded_once_and_reloaded_after_a_change()
    {
        var cache = new AgencyRoleCache();
        var agency = Guid.NewGuid();
        var loads = 0;

        cache.Get(agency, _ => { loads++; return Before; });
        Assert.Same(Before, cache.Get(agency, _ => { loads++; return After; }));
        Assert.Equal(1, loads);

        cache.Invalidate(agency);
        Assert.Same(After, cache.Get(agency, _ => { loads++; return After; }));
        Assert.Equal(2, loads);
    }

    [Fact]
    public void A_load_that_overlaps_a_change_is_used_once_but_not_kept()
    {
        var cache = new AgencyRoleCache();
        var agency = Guid.NewGuid();

        // A save lands while the roles are being read: what was read may predate it.
        var first = cache.Get(agency, a => { cache.Invalidate(a); return Before; });
        var second = cache.Get(agency, _ => After);

        Assert.Same(Before, first);
        Assert.Same(After, second);
    }

    [Fact]
    public void Roles_expire_after_the_lifetime_as_a_backstop_for_another_process()
    {
        var clock = new ManualClock();
        var cache = new AgencyRoleCache(clock);
        var agency = Guid.NewGuid();
        cache.Get(agency, _ => Before);

        clock.Now += AgencyRoleCache.Lifetime - TimeSpan.FromSeconds(1);
        Assert.Same(Before, cache.Get(agency, _ => After));

        clock.Now += TimeSpan.FromSeconds(2);
        Assert.Same(After, cache.Get(agency, _ => After));
    }

    [Fact]
    public void A_change_in_one_agency_leaves_another_cached()
    {
        var cache = new AgencyRoleCache();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        cache.Get(a, _ => Before);
        cache.Get(b, _ => Before);

        cache.Invalidate(a);

        Assert.Same(After, cache.Get(a, _ => After));
        Assert.Same(Before, cache.Get(b, _ => After));
    }

    private static StoredRoles Roles(string permission)
        => new(new Dictionary<string, IReadOnlySet<string>> { ["Officer"] = new HashSet<string> { permission } },
            new Dictionary<string, IReadOnlyDictionary<string, Modules.Records.Application.Abstractions.PermissionScope>>(),
            new HashSet<string>(), ["Officer"], new Dictionary<string, string>());

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 26, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
