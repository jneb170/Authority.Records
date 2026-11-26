using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities.Organization;

/// <summary>
/// Roadmap 1.3, "Module limited to units": the stored limit is the sorted, distinct unit ids; null means not limited and
/// an empty list means limited to nobody (fails closed). Each change is recorded; one that changes nothing is not.
/// </summary>
public sealed class AgencyModuleUnitLimitTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();

    [Fact]
    public void A_module_is_not_limited_until_it_is()
    {
        var module = AgencyModule.Create(Jurisdiction, Agency, "arrests");
        Assert.Null(module.LimitedToUnits);
        Assert.Null(module.LimitedToUnitIds);
    }

    [Fact]
    public void A_limit_stores_each_unit_once_in_a_stable_order_and_is_recorded()
    {
        var module = AgencyModule.Create(Jurisdiction, Agency, "arrests");
        var a = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000000");
        var b = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000000");

        module.LimitToUnits([b, a, a, Guid.Empty]);

        Assert.Equal($"{a:N} {b:N}", module.LimitedToUnits);
        Assert.Equal(new HashSet<Guid> { a, b }, module.LimitedToUnitIds);
        var changed = Assert.IsType<AgencyModuleUnitsChangedDomainEvent>(Assert.Single(module.DomainEvents));
        Assert.Equal(("arrests", Agency), (changed.ModuleKey, changed.AgencyId));
        Assert.Equal(new HashSet<Guid> { a, b }, changed.UnitIds!.ToHashSet());

        // The same units in another order change nothing.
        module.LimitToUnits([a, b]);
        Assert.Single(module.DomainEvents);
    }

    [Fact]
    public void A_limit_to_no_unit_hides_the_module_from_everyone_and_lifting_it_is_recorded()
    {
        var module = AgencyModule.Create(Jurisdiction, Agency, "citations");

        module.LimitToUnits([]);
        Assert.Equal(string.Empty, module.LimitedToUnits);
        Assert.Empty(module.LimitedToUnitIds!);
        Assert.Empty(Assert.IsType<AgencyModuleUnitsChangedDomainEvent>(Assert.Single(module.DomainEvents)).UnitIds!);

        module.LimitToUnits(null);
        Assert.Null(module.LimitedToUnits);
        Assert.Null(module.LimitedToUnitIds);
        Assert.Null(Assert.IsType<AgencyModuleUnitsChangedDomainEvent>(module.DomainEvents.Last()).UnitIds);

        // Lifting a limit it no longer has changes nothing.
        module.LimitToUnits(null);
        Assert.Equal(2, module.DomainEvents.Count);
    }

    [Fact]
    public void A_limit_has_a_size_limit()
    {
        var module = AgencyModule.Create(Jurisdiction, Agency, "arrests");
        var fits = Enumerable.Range(0, 100).Select(_ => Guid.NewGuid()).ToList();
        module.LimitToUnits(fits);
        Assert.Equal(100, module.LimitedToUnitIds!.Count);

        Assert.Throws<ArgumentException>(() => module.LimitToUnits([.. fits, Guid.NewGuid()]));
        Assert.Equal(100, module.LimitedToUnitIds!.Count);
    }
}
