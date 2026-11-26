using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Organization.Commands;
using Modules.Records.Application.Organization.Queries;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Organization;

namespace Infrastructure.IntegrationTests.Organization;

/// <summary>Roadmap 1.3: the agency's shifts through the real pipeline and database.</summary>
public sealed class ShiftCommandsTests : OrganizationHarness
{
    private static readonly TimeOnly Six = new(6, 0);
    private static readonly TimeOnly Two = new(14, 0);
    private static readonly TimeOnly Ten = new(22, 0);

    [Fact]
    public async Task Shifts_are_listed_by_start_time_and_one_ending_before_it_starts_crosses_midnight()
    {
        var nights = await Send(new CreateShiftCommand("Nights", Ten, Six));
        var days = await Send(new CreateShiftCommand("Days", Six, Two));
        var evenings = await Send(new CreateShiftCommand("Evenings", Two, Ten));

        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var shifts = await Send(new GetShiftsQuery());

        Assert.Equal([days, evenings, nights], shifts.Select(s => s.Id));
        Assert.Equal([false, false, true], shifts.Select(s => s.CrossesMidnight));
        Assert.Equal((Ten, Six), (shifts[2].StartsAt, shifts[2].EndsAt));

        // The times are stored as they were entered: agency-local, no date.
        await using var db = CreateDb();
        var stored = await db.Shifts.AsNoTracking().SingleAsync(s => s.Id == nights);
        Assert.Equal((Ten, Six, true), (stored.StartsAt, stored.EndsAt, stored.CrossesMidnight));
    }

    [Fact]
    public async Task A_name_is_unique_among_the_active_shifts_only()
    {
        var days = await Send(new CreateShiftCommand("Days", Six, Two));

        Assert.Equal("shift.name-taken", (await Assert.ThrowsAsync<DomainException>(() => Send(new CreateShiftCommand(" DAYS ", Two, Ten)))).Code);

        // Another agency has its own shifts.
        ActAs(AdminB, AgencyB, RoleNames.Admin);
        await Send(new CreateShiftCommand("Days", Six, Two));
        AsAdminA();

        await Send(new DeactivateShiftCommand(days));
        var replacement = await Send(new CreateShiftCommand("Days", new TimeOnly(7, 0), new TimeOnly(15, 0)));
        Assert.Equal("shift.name-taken", (await Assert.ThrowsAsync<DomainException>(() => Send(new ReactivateShiftCommand(days)))).Code);

        Assert.Equal([replacement], (await Send(new GetShiftsQuery())).Select(s => s.Id));
        Assert.Equal(2, (await Send(new GetShiftsQuery(IncludeInactive: true))).Count);
    }

    [Fact]
    public async Task Retiming_a_shift_returns_the_new_version_and_a_stale_one_is_refused()
    {
        var shift = await Send(new CreateShiftCommand("Evenings", Two, Ten));
        await Send(new CreateShiftCommand("Nights", Ten, Six));
        var version = (await Send(new GetShiftsQuery())).Single(s => s.Id == shift).Version;

        Assert.Equal("shift.name-taken", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new UpdateShiftCommand(shift, "Nights", Two, Ten, version)))).Code);

        var next = await Send(new UpdateShiftCommand(shift, "Late evenings", new TimeOnly(16, 0), new TimeOnly(0, 30), version));
        Assert.True(next > version);
        var updated = (await Send(new GetShiftsQuery())).Single(s => s.Id == shift);
        Assert.Equal(("Late evenings", true, next), (updated.Name, updated.CrossesMidnight, updated.Version));

        var stale = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new UpdateShiftCommand(shift, "Evenings", Two, Ten, version)));
        Assert.Contains("Someone else changed this shift", stale.Message);
    }

    [Fact]
    public async Task A_shift_cannot_start_and_end_at_the_same_time()
    {
        await Assert.ThrowsAsync<ValidationException>(() => Send(new CreateShiftCommand("Odd", Six, Six)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new CreateShiftCommand("", Six, Two)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new CreateShiftCommand(new string('s', Shift.NameMaxLength + 1), Six, Two)));

        var shift = await Send(new CreateShiftCommand("Days", Six, Two));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new UpdateShiftCommand(shift, "Days", Two, Two, 1)));
    }

    [Fact]
    public async Task Deactivation_waits_for_current_and_future_assignments_on_the_shift()
    {
        var unit = await CreateUnitAsync("Patrol");
        var days = await Send(new CreateShiftCommand("Days", Six, Two));
        var nights = await Send(new CreateShiftCommand("Nights", Ten, Six));
        var current = await AssignAsync(OfficerA, unit, Today.AddDays(-10), shiftId: days);
        await AssignAsync(OfficerA2, unit, Today.AddDays(5), shiftId: nights);
        await AssignAsync(OfficerA3, unit, Today.AddDays(-40), Today.AddDays(-20), kind: AssignmentKind.Temporary, shiftId: nights);

        Assert.Equal("shift.assigned", (await Assert.ThrowsAsync<DomainException>(() => Send(new DeactivateShiftCommand(days)))).Code);
        Assert.Equal("shift.assigned", (await Assert.ThrowsAsync<DomainException>(() => Send(new DeactivateShiftCommand(nights)))).Code);

        await Send(new EndAssignmentCommand(current, Today.AddDays(-1)));
        await Send(new DeactivateShiftCommand(days));

        // An inactive shift cannot be assigned.
        Assert.Equal("assignment.shift", (await Assert.ThrowsAsync<DomainException>(() =>
            AssignAsync(OfficerA, unit, Today.AddDays(30), kind: AssignmentKind.Temporary, shiftId: days))).Code);

        await Send(new ReactivateShiftCommand(days));
        await AssignAsync(OfficerA, unit, Today.AddDays(30), kind: AssignmentKind.Temporary, shiftId: days);
    }

    [Fact]
    public async Task Each_change_is_audited_and_another_agencys_shift_is_not_found()
    {
        var shift = await Send(new CreateShiftCommand("Days", Six, Two));
        var version = (await Send(new GetShiftsQuery())).Single().Version;
        await Send(new UpdateShiftCommand(shift, "Days", new TimeOnly(7, 0), new TimeOnly(15, 0), version));
        await Send(new DeactivateShiftCommand(shift));
        await Send(new ReactivateShiftCommand(shift));

        await using (var db = CreateDb())
        {
            var rows = await db.AuditLogReadModels.AsNoTracking().Where(a => a.RecordType == "Shift").OrderBy(a => a.OccurredOnUtc).ToListAsync();
            Assert.Equal([OrgUnitChanges.Created, OrgUnitChanges.Updated, OrgUnitChanges.Deactivated, OrgUnitChanges.Reactivated],
                rows.Select(r => r.ActionType));
            Assert.Equal("Shift updated: Days (07:00 to 15:00).", rows[1].Message);
        }

        ActAs(AdminB, AgencyB, RoleNames.Admin);
        Assert.Empty(await Send(new GetShiftsQuery(IncludeInactive: true)));
        Assert.Equal("Shift record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new DeactivateShiftCommand(shift)))).Message);
    }

    [Fact]
    public async Task Only_admin_org_holders_change_shifts()
    {
        var shift = await Send(new CreateShiftCommand("Days", Six, Two));

        ActAs(SupervisorA, AgencyA, RoleNames.Supervisor);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new CreateShiftCommand("Nights", Ten, Six)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new UpdateShiftCommand(shift, "Nights", Ten, Six, 1)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new DeactivateShiftCommand(shift)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ReactivateShiftCommand(shift)));
        Assert.Single(await Send(new GetShiftsQuery()));
    }
}
