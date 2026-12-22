using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>What an agency gives the people of a role, and the agency's own lock (roadmap 3.11, D20 and D22).</summary>
public sealed class AgencyRoleSettingTests
{
    private static readonly Guid User = Guid.NewGuid();

    private static AgencyRoleSetting Setting(bool locked = false) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "custom-abcdef123456", "StartingScreen", "Search", locked, "Night shift");

    private static AgencyRoleSettingChangedDomainEvent LastChange(AgencyRoleSetting setting) =>
        Assert.IsType<AgencyRoleSettingChangedDomainEvent>(setting.DomainEvents.Last());

    [Fact]
    public void A_new_value_is_a_change_from_the_agencys()
    {
        var setting = Setting(locked: true);

        Assert.Equal(("Search", true), (setting.Value, setting.Locked));
        var change = Assert.IsType<AgencyRoleSettingChangedDomainEvent>(Assert.Single(setting.DomainEvents));
        Assert.Equal((setting.Id, setting.AgencyId, "custom-abcdef123456", "Night shift", "StartingScreen", "Search", null, true, false),
            (change.AgencyRoleSettingId, change.AgencyId, change.RoleName, change.RoleDisplayName, change.Key, change.Value, change.PreviousValue, change.Locked, change.WasLocked));
    }

    [Fact]
    public void Saving_what_is_there_already_is_no_change()
    {
        var setting = Setting();

        setting.SetValue("Search", locked: false, User);

        Assert.Single(setting.DomainEvents);
    }

    [Fact]
    public void A_value_taken_away_takes_its_lock_and_neither_comes_back_with_the_next_one()
    {
        var setting = Setting(locked: true);

        setting.Reset(User);
        Assert.Equal((true, false), (setting.IsDeleted, setting.Locked));
        Assert.Equal((null, "Search", false, true), (LastChange(setting).Value, LastChange(setting).PreviousValue, LastChange(setting).Locked, LastChange(setting).WasLocked));
        var changes = setting.DomainEvents.Count;
        setting.Reset(User);
        Assert.Equal(changes, setting.DomainEvents.Count);

        setting.SetValue("Search", locked: false, User);
        Assert.Equal((false, false), (setting.IsDeleted, setting.Locked));
        Assert.Equal(("Search", null, false), (LastChange(setting).Value, LastChange(setting).PreviousValue, LastChange(setting).WasLocked));
    }

    // ---- The agency's own lock ----

    private static AgencyConfiguration Agency(bool locked = false) => new(Guid.NewGuid(), Guid.NewGuid(), "HotkeySave", "Alt+G", locked);

    private static bool? LockChange(AgencyConfiguration setting) =>
        Assert.IsType<AgencyConfigurationSetDomainEvent>(setting.DomainEvents.Last()).LockChangedTo;

    [Fact]
    public void A_change_of_an_agencys_value_leaves_its_lock_unless_it_says()
    {
        var setting = Agency();
        Assert.Null(LockChange(setting));

        setting.Update("Alt+G", locked: true);
        Assert.Equal((true, true), (setting.Locked, LockChange(setting)));
        setting.Update("Alt+H");
        Assert.Equal((true, null), (setting.Locked, LockChange(setting)));
        setting.ApplyImported("Alt+J", User);
        Assert.Equal((true, null), (setting.Locked, LockChange(setting)));
        setting.ApplyImported("Alt+J", User, locked: false);
        Assert.Equal((false, false), (setting.Locked, LockChange(setting)));
        Assert.Equal(true, LockChange(Agency(locked: true)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_reset_takes_an_agencys_lock_away_and_setting_it_again_does_not_bring_it_back(bool imported)
    {
        var setting = Agency(locked: true);

        if (imported)
            setting.ApplyImported(null, User);
        else
            setting.SoftDelete(User);
        Assert.False(setting.Locked);
        Assert.True(Assert.IsType<AgencyConfigurationDeletedDomainEvent>(setting.DomainEvents.Last()).WasLocked);

        if (imported)
            setting.ApplyImported("Alt+G", User);
        else
            setting.RestoreWith("Alt+G", User);
        Assert.Equal((false, null), (setting.Locked, LockChange(setting)));
    }
}
