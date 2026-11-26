using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Organization;

namespace Modules.Records.Domain.Tests.Entities.Organization;

/// <summary>
/// Roadmap 1.3, decision D7: dated assignments (agency-local dates, end inclusive), never overwritten, at most one
/// primary per person per day, any number of temporary ones. An assignment that has started can only be ended, on or
/// after its start; one that has not started can be cancelled, and stays in the history as cancelled.
/// </summary>
public sealed class PersonnelTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 3, 1, 15, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 3, 1);

    private readonly OrgUnit _patrol = OrgUnit.Create(Jurisdiction, Agency, "Patrol", null, OrgUnitKind.Division, null, null);
    private readonly OrgUnit _traffic = OrgUnit.Create(Jurisdiction, Agency, "Traffic", null, OrgUnitKind.Unit, null, null);
    private readonly Shift _days = Shift.Create(Jurisdiction, Agency, "Days", new TimeOnly(6, 0), new TimeOnly(14, 0));

    private static Personnel NewPersonnel() => Personnel.Create(Jurisdiction, Agency, User);

    private static DateOnly D(int month, int day) => new(2026, month, day);

    private UnitAssignment Primary(Personnel p, DateOnly starts, DateOnly? ends = null, OrgUnit? unit = null)
        => p.Assign(unit ?? _patrol, AssignmentPosition.Member, AssignmentKind.Primary, null, starts, ends, Admin, Now);

    private UnitAssignment Temporary(Personnel p, DateOnly starts, DateOnly? ends = null, OrgUnit? unit = null,
        AssignmentPosition position = AssignmentPosition.Member)
        => p.Assign(unit ?? _traffic, position, AssignmentKind.Temporary, null, starts, ends, Admin, Now);

    [Fact]
    public void Personnel_belongs_to_one_user_in_one_agency()
    {
        var personnel = NewPersonnel();
        Assert.Equal((Jurisdiction, Agency, User), (personnel.JurisdictionId, personnel.AgencyId, personnel.UserId));
        Assert.Empty(personnel.Assignments);
        Assert.Empty(personnel.DomainEvents);

        Assert.Equal("assignment.agency", Assert.Throws<DomainException>(() => Personnel.Create(Jurisdiction, Guid.Empty, User)).Code);
        Assert.Equal("assignment.agency", Assert.Throws<DomainException>(() => Personnel.Create(Guid.Empty, Agency, User)).Code);
        Assert.Equal("assignment.user", Assert.Throws<DomainException>(() => Personnel.Create(Jurisdiction, Agency, Guid.Empty)).Code);
    }

    [Fact]
    public void An_assignment_records_who_made_it_and_raises_an_event_naming_the_person_assigned()
    {
        var personnel = NewPersonnel();

        var assignment = personnel.Assign(_patrol, AssignmentPosition.Supervisor, AssignmentKind.Primary, _days, D(3, 1), D(6, 30), Admin, Now);

        Assert.Equal((personnel.Id, _patrol.Id, AssignmentPosition.Supervisor, AssignmentKind.Primary, (Guid?)_days.Id, D(3, 1), (DateOnly?)D(6, 30)),
            (assignment.PersonnelId, assignment.UnitId, assignment.Position, assignment.Kind, assignment.ShiftId, assignment.StartsOn, assignment.EndsOn));
        Assert.Equal((Admin, Now, false), (assignment.AssignedByUserId, assignment.AssignedAtUtc, assignment.IsCancelled));

        var assigned = Assert.IsType<PersonnelAssignmentChangedDomainEvent>(Assert.Single(personnel.DomainEvents));
        Assert.Equal((personnel.Id, Agency, User, assignment.Id, _patrol.Id, PersonnelAssignmentChanges.Assigned),
            (assigned.PersonnelId, assigned.AgencyId, assigned.AssignedUserId, assigned.AssignmentId, assigned.UnitId, assigned.Change));
        Assert.Equal("Primary supervisor of Patrol from 2026-03-01 to 2026-06-30", assigned.Description);
    }

    [Fact]
    public void Only_an_active_unit_of_the_agency_can_be_assigned()
    {
        var personnel = NewPersonnel();
        var foreign = OrgUnit.Create(Jurisdiction, Guid.NewGuid(), "Their patrol", null, OrgUnitKind.Unit, null, null);
        var retired = OrgUnit.Create(Jurisdiction, Agency, "Retired", null, OrgUnitKind.Unit, null, null);
        retired.Deactivate(false, false);

        Assert.Equal("assignment.unit-agency", Assert.Throws<DomainException>(() => Primary(personnel, D(3, 1), unit: foreign)).Code);
        Assert.Equal("assignment.unit-inactive", Assert.Throws<DomainException>(() => Primary(personnel, D(3, 1), unit: retired)).Code);
        Assert.Empty(personnel.Assignments);
        Assert.Empty(personnel.DomainEvents);
    }

    [Fact]
    public void Only_an_active_shift_of_the_agency_can_be_assigned()
    {
        var personnel = NewPersonnel();
        var foreign = Shift.Create(Jurisdiction, Guid.NewGuid(), "Days", new TimeOnly(6, 0), new TimeOnly(14, 0));
        var retired = Shift.Create(Jurisdiction, Agency, "Old nights", new TimeOnly(22, 0), new TimeOnly(6, 0));
        retired.Deactivate(false);

        Assert.Equal("assignment.shift", Assert.Throws<DomainException>(() =>
            personnel.Assign(_patrol, AssignmentPosition.Member, AssignmentKind.Primary, foreign, D(3, 1), null, Admin, Now)).Code);
        Assert.Equal("assignment.shift", Assert.Throws<DomainException>(() =>
            personnel.Assign(_patrol, AssignmentPosition.Member, AssignmentKind.Primary, retired, D(3, 1), null, Admin, Now)).Code);
        Assert.Empty(personnel.Assignments);
    }

    [Fact]
    public void An_assignment_ends_on_or_after_the_day_it_starts()
    {
        var personnel = NewPersonnel();

        Assert.Equal("assignment.dates", Assert.Throws<DomainException>(() => Primary(personnel, D(3, 2), D(3, 1))).Code);

        // A one-day assignment is fine.
        var oneDay = Temporary(personnel, D(3, 2), D(3, 2));
        Assert.True(oneDay.IsCurrentOn(D(3, 2)));
        Assert.False(oneDay.IsCurrentOn(D(3, 1)));
        Assert.False(oneDay.IsCurrentOn(D(3, 3)));
    }

    [Fact]
    public void Undefined_positions_and_kinds_are_refused()
    {
        var personnel = NewPersonnel();
        Assert.Equal("assignment.kind", Assert.Throws<DomainException>(() =>
            personnel.Assign(_patrol, (AssignmentPosition)9, AssignmentKind.Primary, null, D(3, 1), null, Admin, Now)).Code);
        Assert.Equal("assignment.kind", Assert.Throws<DomainException>(() =>
            personnel.Assign(_patrol, AssignmentPosition.Member, (AssignmentKind)9, null, D(3, 1), null, Admin, Now)).Code);
    }

    // The existing primary runs from 1 March to 30 June. A month of 0 means open-ended.
    [Theory]
    [InlineData(3, 10, 0, 0)]   // starts inside it and never ends
    [InlineData(2, 1, 3, 1)]    // ends on the day it starts
    [InlineData(6, 30, 7, 31)]  // starts on its last day
    [InlineData(4, 1, 4, 2)]    // inside it
    [InlineData(1, 1, 0, 0)]    // starts before it and never ends
    [InlineData(1, 1, 12, 31)]  // covers it entirely
    public void Two_primary_assignments_never_cover_the_same_day(int startMonth, int startDay, int endMonth, int endDay)
    {
        var personnel = NewPersonnel();
        Primary(personnel, D(3, 1), D(6, 30));

        var ends = endMonth == 0 ? (DateOnly?)null : D(endMonth, endDay);
        var refused = Assert.Throws<DomainException>(() => Primary(personnel, D(startMonth, startDay), ends, _traffic));

        Assert.Equal("assignment.primary-overlap", refused.Code);
        Assert.Single(personnel.Assignments);
    }

    [Fact]
    public void An_open_ended_primary_blocks_any_later_primary_until_it_is_ended()
    {
        var personnel = NewPersonnel();
        var current = Primary(personnel, D(1, 1));

        Assert.Equal("assignment.primary-overlap", Assert.Throws<DomainException>(() => Primary(personnel, D(9, 1), D(9, 30), _traffic)).Code);

        personnel.End(current.Id, D(8, 31), Today, Admin, Now);
        Primary(personnel, D(9, 1), D(9, 30), _traffic);
        Assert.Equal(_traffic.Id, personnel.PrimaryOn(D(9, 1))!.UnitId);
    }

    [Fact]
    public void A_primary_assignment_may_follow_another_from_the_next_day()
    {
        var personnel = NewPersonnel();
        var first = Primary(personnel, D(1, 1), D(2, 28));
        var second = Primary(personnel, D(3, 1), null, _traffic);

        Assert.Equal(first, personnel.PrimaryOn(D(2, 28)));
        Assert.Equal(second, personnel.PrimaryOn(D(3, 1)));
        Assert.Null(personnel.PrimaryOn(D(12, 31).AddYears(-1)));
        Assert.Equal(2, personnel.Assignments.Count);
    }

    [Fact]
    public void Temporary_assignments_overlap_freely_with_the_primary_and_each_other()
    {
        var personnel = NewPersonnel();
        var primary = Primary(personnel, D(1, 1));
        var acting = Temporary(personnel, D(3, 1), D(3, 31), position: AssignmentPosition.Supervisor);
        var taskForce = Temporary(personnel, D(3, 15), null, _patrol);

        var current = personnel.CurrentOn(D(3, 20));
        Assert.Equal(3, current.Count);
        Assert.Contains(primary, current);
        Assert.Contains(acting, current);
        Assert.Contains(taskForce, current);
        Assert.Equal(primary, personnel.PrimaryOn(D(3, 20)));

        // Temporaries expire on their own: the end date is the last day.
        Assert.Contains(acting, personnel.CurrentOn(D(3, 31)));
        Assert.DoesNotContain(acting, personnel.CurrentOn(D(4, 1)));
    }

    [Fact]
    public void Ending_an_assignment_keeps_it_with_its_new_last_day()
    {
        var personnel = NewPersonnel();
        var assignment = Primary(personnel, D(1, 1));
        personnel.ClearDomainEvents();

        personnel.End(assignment.Id, D(3, 15), Today, Admin, Now.AddMinutes(5));

        Assert.Equal((DateOnly?)D(3, 15), assignment.EndsOn);
        Assert.Equal((Admin, (DateTime?)Now.AddMinutes(5)), (assignment.EndedByUserId, assignment.EndedAtUtc));
        Assert.Single(personnel.Assignments);
        Assert.True(assignment.IsCurrentOn(D(3, 15)));
        Assert.False(assignment.IsCurrentOn(D(3, 16)));

        var ended = Assert.IsType<PersonnelAssignmentChangedDomainEvent>(Assert.Single(personnel.DomainEvents));
        Assert.Equal((PersonnelAssignmentChanges.Ended, "Assignment ends 2026-03-15"), (ended.Change, ended.Description));
    }

    [Fact]
    public void An_assignment_cannot_end_before_it_starts()
    {
        var personnel = NewPersonnel();
        var assignment = Primary(personnel, D(3, 1));

        Assert.Equal("assignment.dates", Assert.Throws<DomainException>(() => personnel.End(assignment.Id, D(2, 28), Today, Admin, Now)).Code);
        Assert.Null(assignment.EndsOn);

        // On its first day is the earliest end.
        personnel.End(assignment.Id, D(3, 1), Today, Admin, Now);
        Assert.Equal((DateOnly?)D(3, 1), assignment.EndsOn);
    }

    [Fact]
    public void An_assignment_that_already_ended_is_not_changed()
    {
        var personnel = NewPersonnel();
        var past = Primary(personnel, D(1, 1), D(1, 31));
        personnel.ClearDomainEvents();

        var refused = Assert.Throws<DomainException>(() => personnel.End(past.Id, D(2, 15), Today, Admin, Now));

        Assert.Equal("assignment.ended", refused.Code);
        Assert.Equal((DateOnly?)D(1, 31), past.EndsOn);
        Assert.Empty(personnel.DomainEvents);
    }

    [Fact]
    public void Ending_on_the_day_it_already_ends_records_nothing()
    {
        var personnel = NewPersonnel();
        var assignment = Primary(personnel, D(3, 1), D(3, 31));
        personnel.ClearDomainEvents();

        personnel.End(assignment.Id, D(3, 31), Today, Admin, Now);

        Assert.Empty(personnel.DomainEvents);
        Assert.Null(assignment.EndedByUserId);
    }

    [Fact]
    public void Moving_a_primary_assignments_end_onto_the_next_primary_is_refused()
    {
        var personnel = NewPersonnel();
        var first = Primary(personnel, D(3, 1), D(3, 31));
        Primary(personnel, D(4, 1), null, _traffic);

        Assert.Equal("assignment.primary-overlap", Assert.Throws<DomainException>(() =>
            personnel.End(first.Id, D(4, 15), Today, Admin, Now)).Code);
        Assert.Equal((DateOnly?)D(3, 31), first.EndsOn);
    }

    [Fact]
    public void A_cancelled_assignment_cannot_be_ended_and_an_unknown_one_is_not_found()
    {
        var personnel = NewPersonnel();
        var future = Primary(personnel, D(4, 1));
        personnel.Cancel(future.Id, Today, Admin, Now);

        Assert.Equal("assignment.cancelled", Assert.Throws<DomainException>(() => personnel.End(future.Id, D(4, 30), Today, Admin, Now)).Code);
        Assert.Equal("assignment.not-found", Assert.Throws<DomainException>(() => personnel.End(Guid.NewGuid(), D(4, 30), Today, Admin, Now)).Code);
        Assert.Equal("assignment.not-found", Assert.Throws<DomainException>(() => personnel.Cancel(Guid.NewGuid(), Today, Admin, Now)).Code);
    }

    [Fact]
    public void Only_an_assignment_starting_today_or_later_can_be_cancelled()
    {
        var personnel = NewPersonnel();
        var started = Primary(personnel, D(2, 1), D(2, 28));
        var startsToday = Temporary(personnel, Today);

        Assert.Equal("assignment.started", Assert.Throws<DomainException>(() => personnel.Cancel(started.Id, Today, Admin, Now)).Code);
        Assert.False(started.IsCancelled);

        // A mistaken assignment that starts today is withdrawn the same day, so it does not give access until midnight.
        personnel.Cancel(startsToday.Id, Today, Admin, Now);
        Assert.True(startsToday.IsCancelled);
        Assert.Empty(personnel.CurrentOn(Today).Where(a => a.Id == startsToday.Id));
    }

    [Fact]
    public void A_cancelled_assignment_stays_in_the_history_and_no_longer_counts()
    {
        var personnel = NewPersonnel();
        var future = Primary(personnel, D(4, 1));
        personnel.ClearDomainEvents();

        personnel.Cancel(future.Id, Today, Admin, Now.AddHours(1));
        personnel.Cancel(future.Id, Today, Admin, Now.AddHours(2)); // again: nothing changes

        Assert.Same(future, Assert.Single(personnel.Assignments));
        Assert.True(future.IsCancelled);
        Assert.Equal((Admin, (DateTime?)Now.AddHours(1)), (future.CancelledByUserId, future.CancelledAtUtc));
        Assert.False(future.IsCurrentOn(D(4, 2)));
        Assert.Null(personnel.PrimaryOn(D(4, 2)));
        Assert.False(future.Overlaps(D(4, 1), null));

        var cancelled = Assert.IsType<PersonnelAssignmentChangedDomainEvent>(Assert.Single(personnel.DomainEvents));
        Assert.Equal((PersonnelAssignmentChanges.Cancelled, "Assignment from 2026-04-01 cancelled"), (cancelled.Change, cancelled.Description));

        // A cancelled primary does not block another primary on the same dates.
        var replacement = Primary(personnel, D(4, 1), null, _traffic);
        Assert.Equal(replacement, personnel.PrimaryOn(D(4, 2)));
        Assert.Equal(2, personnel.Assignments.Count);
    }

    [Fact]
    public void History_is_kept_across_a_transfer()
    {
        var personnel = NewPersonnel();
        var patrol = Primary(personnel, D(1, 1));
        personnel.End(patrol.Id, D(2, 28), Today.AddMonths(-1), Admin, Now);
        var traffic = Primary(personnel, D(3, 1), null, _traffic);

        Assert.Equal([patrol, traffic], personnel.Assignments);
        Assert.Equal((_patrol.Id, D(1, 1), (DateOnly?)D(2, 28)), (patrol.UnitId, patrol.StartsOn, patrol.EndsOn));
        Assert.Equal(_patrol.Id, personnel.PrimaryOn(D(2, 1))!.UnitId);
        Assert.Equal(_traffic.Id, personnel.PrimaryOn(D(3, 2))!.UnitId);
        Assert.Equal(3, personnel.DomainEvents.Count);
    }
}
