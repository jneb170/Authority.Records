using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Organization;

namespace Modules.Records.Domain.Tests.Entities.Organization;

/// <summary>
/// Roadmap 1.3: an agency's shifts, in agency-local time. A shift that ends before it starts crosses midnight. Name
/// uniqueness needs other rows and is checked by the application layer (integration tests).
/// </summary>
public sealed class ShiftTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();

    [Fact]
    public void A_new_shift_is_active_and_its_creation_names_its_hours()
    {
        var shift = Shift.Create(Jurisdiction, Agency, "  Days ", new TimeOnly(6, 0), new TimeOnly(14, 0));

        Assert.Equal(("Days", new TimeOnly(6, 0), new TimeOnly(14, 0), true, false),
            (shift.Name, shift.StartsAt, shift.EndsAt, shift.IsActive, shift.CrossesMidnight));
        var created = Assert.IsType<ShiftChangedDomainEvent>(Assert.Single(shift.DomainEvents));
        Assert.Equal((shift.Id, Agency, OrgUnitChanges.Created, "Days (06:00 to 14:00)"),
            (created.ShiftId, created.AgencyId, created.Change, created.Description));
    }

    [Theory]
    [InlineData(22, 0, 6, 0, true)]
    [InlineData(18, 0, 2, 30, true)]
    [InlineData(23, 0, 0, 0, true)]
    [InlineData(0, 0, 8, 0, false)]
    [InlineData(14, 0, 22, 0, false)]
    public void A_shift_that_ends_before_it_starts_crosses_midnight(int startHour, int startMinute, int endHour, int endMinute, bool crosses)
    {
        var shift = Shift.Create(Jurisdiction, Agency, "Watch", new TimeOnly(startHour, startMinute), new TimeOnly(endHour, endMinute));
        Assert.Equal(crosses, shift.CrossesMidnight);
    }

    [Fact]
    public void A_shift_ends_at_a_different_time_than_it_starts()
    {
        Assert.Equal("shift.times", Assert.Throws<DomainException>(() =>
            Shift.Create(Jurisdiction, Agency, "Nights", new TimeOnly(22, 0), new TimeOnly(22, 0))).Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void A_shift_needs_a_name(string name)
        => Assert.Equal("shift.name", Assert.Throws<DomainException>(() =>
            Shift.Create(Jurisdiction, Agency, name, new TimeOnly(6, 0), new TimeOnly(14, 0))).Code);

    [Fact]
    public void A_shift_name_has_a_length_limit_and_a_shift_belongs_to_an_agency()
    {
        Assert.Equal("shift.name", Assert.Throws<DomainException>(() =>
            Shift.Create(Jurisdiction, Agency, new string('s', Shift.NameMaxLength + 1), new TimeOnly(6, 0), new TimeOnly(14, 0))).Code);
        Assert.Equal("shift.agency", Assert.Throws<DomainException>(() =>
            Shift.Create(Jurisdiction, Guid.Empty, "Days", new TimeOnly(6, 0), new TimeOnly(14, 0))).Code);
        Assert.Equal("shift.agency", Assert.Throws<DomainException>(() =>
            Shift.Create(Guid.Empty, Agency, "Days", new TimeOnly(6, 0), new TimeOnly(14, 0))).Code);
    }

    [Fact]
    public void Retiming_a_shift_is_recorded_and_a_change_that_changes_nothing_is_not()
    {
        var shift = Shift.Create(Jurisdiction, Agency, "Evenings", new TimeOnly(14, 0), new TimeOnly(22, 0));
        shift.ClearDomainEvents();

        shift.Update("Evenings ", new TimeOnly(14, 0), new TimeOnly(22, 0));
        Assert.Empty(shift.DomainEvents);

        shift.Update("Nights", new TimeOnly(22, 0), new TimeOnly(6, 0));
        Assert.True(shift.CrossesMidnight);
        var updated = Assert.IsType<ShiftChangedDomainEvent>(Assert.Single(shift.DomainEvents));
        Assert.Equal((OrgUnitChanges.Updated, "Nights (22:00 to 06:00)"), (updated.Change, updated.Description));
    }

    [Fact]
    public void A_refused_update_changes_nothing()
    {
        var shift = Shift.Create(Jurisdiction, Agency, "Days", new TimeOnly(6, 0), new TimeOnly(14, 0));
        Assert.Throws<DomainException>(() => shift.Update("Days", new TimeOnly(9, 0), new TimeOnly(9, 0)));
        Assert.Equal((new TimeOnly(6, 0), new TimeOnly(14, 0)), (shift.StartsAt, shift.EndsAt));
    }

    [Fact]
    public void Deactivation_is_refused_while_someone_is_assigned_and_each_change_is_recorded()
    {
        var shift = Shift.Create(Jurisdiction, Agency, "Days", new TimeOnly(6, 0), new TimeOnly(14, 0));
        shift.ClearDomainEvents();

        Assert.Equal("shift.assigned", Assert.Throws<DomainException>(() => shift.Deactivate(hasCurrentOrFutureAssignments: true)).Code);
        Assert.True(shift.IsActive);

        shift.Deactivate(false);
        shift.Deactivate(false);
        Assert.False(shift.IsActive);
        shift.Reactivate();
        shift.Reactivate();
        Assert.True(shift.IsActive);

        Assert.Equal([OrgUnitChanges.Deactivated, OrgUnitChanges.Reactivated],
            shift.DomainEvents.Cast<ShiftChangedDomainEvent>().Select(e => e.Change));
    }
}
