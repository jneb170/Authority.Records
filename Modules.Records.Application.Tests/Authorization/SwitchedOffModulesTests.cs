using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Roadmap 1.3: which modules an agency does not use, and why, as the refusal and /auth/me report them. A module is off
/// by its own switch or because one it depends on is off; a core module, an agency in use and no agency are never off.
/// </summary>
public sealed class SwitchedOffModulesTests
{
    private static readonly Guid Agency = Guid.NewGuid();

    private sealed class Switches(params string[] off) : IAgencyModules
    {
        public bool IsSwitchedOn(Guid agencyId, string moduleKey) => !off.Contains(moduleKey);
        public bool IsEnabled(Guid agencyId, string moduleKey) =>
            IsSwitchedOn(agencyId, moduleKey) && ModuleCatalog.DependenciesOf(moduleKey).All(d => IsSwitchedOn(agencyId, d));
        public bool Allows(Guid agencyId, string permission) => true;
        public bool Allows(Guid agencyId, Guid userId, string permission) => true;
        public IReadOnlySet<Guid>? LimitedTo(Guid agencyId, string moduleKey) => null;
        public void Invalidate(Guid agencyId) { }
    }

    private static ModuleInfo Module(string key) => ModuleCatalog.Find(key)!;

    [Fact]
    public void A_module_switched_off_is_its_own_cause_and_one_that_needs_it_names_it()
    {
        var modules = new Switches(ModuleCatalog.Incidents);

        Assert.Equal(ModuleCatalog.Incidents, modules.CauseOf(Agency, Module(ModuleCatalog.Incidents))?.Key);
        Assert.Equal(ModuleCatalog.Incidents, modules.CauseOf(Agency, Module(ModuleCatalog.Cases))?.Key);
        Assert.Null(modules.CauseOf(Agency, Module(ModuleCatalog.Arrests)));
        Assert.Equal([ModuleCatalog.Incidents, ModuleCatalog.Cases],
            SwitchedOffModules.Of(modules, Agency).Select(m => m.Module.Key).ToList());
    }

    [Fact]
    public void A_core_module_or_no_agency_is_never_reported_off()
    {
        var modules = new Switches(ModuleCatalog.Administration, ModuleCatalog.Arrests);

        Assert.Null(modules.CauseOf(Agency, Module(ModuleCatalog.Administration)));
        Assert.Null(modules.CauseOf(Guid.Empty, Module(ModuleCatalog.Arrests)));
        Assert.Empty(SwitchedOffModules.Of(modules, Guid.Empty));
    }

    [Fact]
    public void The_refusal_says_which_module_is_off_and_why()
    {
        Assert.Equal("Arrests is switched off for this agency.",
            new ModuleSwitchedOffException(Module(ModuleCatalog.Arrests), Module(ModuleCatalog.Arrests)).Message);
        var cases = new ModuleSwitchedOffException(Module(ModuleCatalog.Cases), Module(ModuleCatalog.Incidents));
        Assert.Equal("Cases is switched off for this agency, because it needs Incidents, which is switched off.", cases.Message);
        Assert.IsAssignableFrom<UnauthorizedAccessException>(cases);
    }

    [Fact]
    public void A_handlers_refusal_names_the_module_when_it_is_off_and_keeps_its_own_message_otherwise()
    {
        var off = Assert.IsType<ModuleSwitchedOffException>(
            PermissionRefusal.For(new Switches(ModuleCatalog.Incidents), Agency, Permissions.IncidentRead));
        Assert.Equal(ModuleCatalog.Incidents, off.Module.Key);

        var role = PermissionRefusal.For(new Switches(), Agency, Permissions.IncidentWrite, "You need incident.write to move this.");
        Assert.Equal(typeof(UnauthorizedAccessException), role.GetType());
        Assert.Equal("You need incident.write to move this.", role.Message);
        Assert.Equal(PermissionRefusal.RoleMessage, PermissionRefusal.For(new Switches(), Agency, Permissions.IncidentRead).Message);
    }

    [Fact]
    public void A_refusal_stays_a_refusal_when_the_agencys_modules_cannot_be_read()
    {
        var refusal = PermissionRefusal.For(new Unreadable(), Agency, Permissions.IncidentRead);
        Assert.Equal(typeof(UnauthorizedAccessException), refusal.GetType());
        Assert.Equal(PermissionRefusal.RoleMessage, refusal.Message);
    }

    private sealed class Unreadable : IAgencyModules
    {
        public bool IsSwitchedOn(Guid agencyId, string moduleKey) => throw new InvalidOperationException("The database is unavailable.");
        public bool IsEnabled(Guid agencyId, string moduleKey) => throw new InvalidOperationException("The database is unavailable.");
        public bool Allows(Guid agencyId, string permission) => false;
        public bool Allows(Guid agencyId, Guid userId, string permission) => false;
        public IReadOnlySet<Guid>? LimitedTo(Guid agencyId, string moduleKey) => null;
        public void Invalidate(Guid agencyId) { }
    }

    /// <summary>Every switchable module, so a module added to the catalogue is covered without a row of its own.</summary>
    public static TheoryData<string> SwitchableModules()
    {
        var data = new TheoryData<string>();
        foreach (var module in ModuleCatalog.All.Where(m => m.Switchable))
            data.Add(module.Key);
        return data;
    }

    [Theory]
    [MemberData(nameof(SwitchableModules))]
    public void Every_permission_of_a_switched_off_module_is_refused_naming_that_module(string key)
    {
        var permissions = Permissions.All.Where(p => ModuleCatalog.ForPermission(p)?.Key == key).ToList();
        Assert.NotEmpty(permissions);
        foreach (var permission in permissions)
        {
            var refusal = Assert.IsType<ModuleSwitchedOffException>(PermissionRefusal.For(new Switches(key), Agency, permission));
            Assert.Equal(key, refusal.Module.Key);
            Assert.Equal(key, refusal.Cause.Key);
        }

        // And each module that needs it is refused naming it as the cause.
        foreach (var dependant in ModuleCatalog.DependantsOf(key))
        foreach (var permission in Permissions.All.Where(p => ModuleCatalog.ForPermission(p)?.Key == dependant))
            Assert.Equal(key, Assert.IsType<ModuleSwitchedOffException>(
                PermissionRefusal.For(new Switches(key), Agency, permission)).Cause.Key);
    }
}
