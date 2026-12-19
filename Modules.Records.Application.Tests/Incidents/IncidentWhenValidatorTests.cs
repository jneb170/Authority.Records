using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Validators;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Tests.Incidents;

/// <summary>
/// Post-MVP item 2: the incident's save and create validators refuse an end without a start or before it, a report before
/// the start, and an end or a report in the future, each on its own field, so the screen can show it there.
/// </summary>
public sealed class IncidentWhenValidatorTests
{
    private static readonly DateTime Now = new(2025, 1, 20, 18, 0, 0, DateTimeKind.Utc);
    private static DateTime Utc(int day, int hour, int minute = 0) => new(2025, 1, day, hour, minute, 0, DateTimeKind.Utc);

    private static readonly IncidentDetails Details = new() { Description = "Burglary", IncidentNum = "INC-1", LocalNum = "" };

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    private static readonly SaveIncidentPageCommandValidator Save = new(new FixedClock());
    private static readonly CreateIncidentCommandValidator Create = new(new FixedClock());

    private static SaveIncidentPageCommand Command(DateTime? occurredOn, IncidentWhen? when) =>
        new(Guid.NewGuid(), Details, OccurredOn: occurredOn, ExpectedVersion: Guid.NewGuid(), When: when);

    private static IReadOnlyList<(string Property, string Message)> Errors(SaveIncidentPageCommand command) =>
        Save.Validate(command).Errors.Select(e => (e.PropertyName, e.ErrorMessage)).ToList();

    [Fact]
    public void A_span_reported_after_it_began_is_valid()
    {
        Assert.Empty(Errors(Command(Utc(15, 8, 47), new IncidentWhen(Utc(15, 8, 58), Utc(15, 12, 40)))));
        // Reported while it went on, and up to now.
        Assert.Empty(Errors(Command(Utc(15, 8, 47), new IncidentWhen(Utc(19, 8, 0), Now))));
    }

    [Fact]
    public void The_order_is_checked_to_the_minute()
    {
        // A report taken as the minute it was started, and a start with seconds in that minute: in order.
        Assert.Empty(Errors(Command(Utc(15, 12, 40).AddSeconds(30), new IncidentWhen(Utc(15, 12, 40).AddSeconds(10), Utc(15, 12, 40)))));
        Assert.Equal([("When.ReportedOn", "Reported on can't be before occurred from.")],
            Errors(Command(Utc(15, 12, 41), new IncidentWhen(null, Utc(15, 12, 40).AddSeconds(59)))));
    }

    [Fact]
    public void A_save_without_when_checks_nothing_new()
    {
        Assert.Empty(Errors(Command(Utc(25, 8, 47), when: null)));
    }

    [Fact]
    public void An_end_without_a_start_is_refused_on_its_field()
    {
        var errors = Errors(Command(null, new IncidentWhen(Utc(15, 8, 58), null)));

        Assert.Equal([("When.OccurredTo", "Enter when it occurred from before when it occurred to.")], errors);
    }

    [Fact]
    public void An_end_before_the_start_is_refused_and_one_at_it_is_not()
    {
        Assert.Equal([("When.OccurredTo", "Occurred to can't be before occurred from.")],
            Errors(Command(Utc(15, 8, 58), new IncidentWhen(Utc(15, 8, 57), null))));
        Assert.Empty(Errors(Command(Utc(15, 8, 58), new IncidentWhen(Utc(15, 8, 58), null))));
    }

    [Fact]
    public void A_report_before_the_start_is_refused_and_one_at_it_is_not()
    {
        Assert.Equal([("When.ReportedOn", "Reported on can't be before occurred from.")],
            Errors(Command(Utc(15, 8, 47), new IncidentWhen(null, Utc(15, 8, 46)))));
        Assert.Empty(Errors(Command(Utc(15, 8, 47), new IncidentWhen(null, Utc(15, 8, 47)))));
    }

    [Fact]
    public void A_report_with_no_start_needs_none()
    {
        Assert.Empty(Errors(Command(null, new IncidentWhen(null, Utc(15, 12, 40)))));
    }

    [Fact]
    public void An_end_or_a_report_in_the_future_is_refused()
    {
        var errors = Errors(Command(Utc(15, 8, 47), new IncidentWhen(Now.AddMinutes(1), Now.AddMinutes(1))));

        Assert.Equal(
            [("When.OccurredTo", "Occurred to can't be in the future."), ("When.ReportedOn", "Reported on can't be in the future.")],
            errors);
    }

    [Fact]
    public void Instants_are_compared_whatever_their_kind()
    {
        // The same instant written as UTC and as unspecified (both read as UTC): not before.
        var start = Utc(15, 8, 47);
        var sameUnspecified = DateTime.SpecifyKind(start, DateTimeKind.Unspecified);
        Assert.Empty(Errors(Command(start, new IncidentWhen(sameUnspecified, sameUnspecified))));
    }

    [Fact]
    public void Create_refuses_a_report_in_the_future_and_takes_one_now_or_left_out()
    {
        var future = Create.Validate(new CreateIncidentCommand(Details, Now.AddMinutes(1)));
        Assert.Equal([("ReportedOn", "Reported on can't be in the future.")], future.Errors.Select(e => (e.PropertyName, e.ErrorMessage)).ToList());

        Assert.True(Create.Validate(new CreateIncidentCommand(Details, Now)).IsValid);
        Assert.True(Create.Validate(new CreateIncidentCommand(Details)).IsValid);
    }
}
