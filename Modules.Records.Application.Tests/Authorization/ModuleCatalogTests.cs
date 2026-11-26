using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Roadmap 1.3, "Modules": every agency permission belongs to exactly one module, so switching a module off takes
/// away a known set of permissions and no permission is left in no module (which nothing could switch off).
/// </summary>
public sealed class ModuleCatalogTests
{
    [Fact]
    public void Every_agency_permission_belongs_to_exactly_one_module()
    {
        foreach (var permission in Permissions.Agency)
        {
            var owners = ModuleCatalog.All.Where(m => m.Areas.Contains(ModuleCatalog.AreaOf(permission))).ToList();
            Assert.True(owners.Count == 1,
                $"{permission} must belong to exactly one module in ModuleCatalog; it belongs to {owners.Count}. " +
                "A new permission area joins an existing module or gets a module of its own.");
            Assert.Same(owners[0], ModuleCatalog.ForPermission(permission));
        }
    }

    [Fact]
    public void The_super_role_powers_belong_to_no_module()
    {
        foreach (var permission in Permissions.All.Where(Permissions.IsJurisdictionLevel))
            Assert.Null(ModuleCatalog.ForPermission(permission));
    }

    [Fact]
    public void Every_module_owns_at_least_one_permission_and_areas_are_not_shared()
    {
        foreach (var module in ModuleCatalog.All)
            Assert.Contains(Permissions.Agency, p => ModuleCatalog.ForPermission(p)?.Key == module.Key);

        var areas = ModuleCatalog.All.SelectMany(m => m.Areas).ToList();
        Assert.Equal(areas.Count, areas.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(ModuleCatalog.All.Count, ModuleCatalog.All.Select(m => m.Key).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Dependencies_name_known_modules_without_a_cycle()
    {
        foreach (var module in ModuleCatalog.All)
        {
            foreach (var dependency in module.DependsOn)
                Assert.NotNull(ModuleCatalog.Find(dependency));

            // Throws on a cycle.
            Assert.DoesNotContain(module.Key, ModuleCatalog.DependenciesOf(module.Key));
        }
    }

    [Fact]
    public void A_core_module_does_not_depend_on_a_switchable_one()
    {
        // A core module cannot be switched off, so it must not depend on one that can.
        foreach (var core in ModuleCatalog.All.Where(m => !m.Switchable))
            Assert.All(ModuleCatalog.DependenciesOf(core.Key), d => Assert.False(ModuleCatalog.Find(d)!.Switchable));
    }

    [Theory]
    [InlineData(ModuleCatalog.Names)]
    [InlineData(ModuleCatalog.Locations)]
    [InlineData(ModuleCatalog.Records)]
    [InlineData(ModuleCatalog.Reference)]
    [InlineData(ModuleCatalog.Administration)]
    [InlineData(ModuleCatalog.Audit)]
    public void Core_modules_cannot_be_switched_off(string key)
        => Assert.False(ModuleCatalog.Find(key)!.Switchable);

    [Fact]
    public void The_roles_and_modules_administration_is_in_a_core_module()
    {
        // Otherwise an agency could switch off the module it needs to switch modules back on.
        Assert.False(ModuleCatalog.ForPermission(Permissions.AdminRoles)!.Switchable);
        Assert.False(ModuleCatalog.ForPermission(Permissions.AdminUsers)!.Switchable);
    }

    [Fact]
    public void Cases_need_incidents()
    {
        Assert.Equal([ModuleCatalog.Incidents], ModuleCatalog.DependenciesOf(ModuleCatalog.Cases));
        Assert.Equal([ModuleCatalog.Cases], ModuleCatalog.DependantsOf(ModuleCatalog.Incidents));
        Assert.Empty(ModuleCatalog.DependantsOf(ModuleCatalog.Arrests));
    }
}
