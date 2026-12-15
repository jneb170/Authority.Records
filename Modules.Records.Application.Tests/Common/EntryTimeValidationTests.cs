using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Validators;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Validators;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Common;

/// <summary>
/// #134 step 4: the arrest and citation validators read a typed time in the zone the screen showed, under the agency's
/// policy, and refuse an ambiguous time without the user's choice or a nonexistent one, with error codes a screen can
/// turn into a prompt. Central time fell back on 2 November 2025 and sprang forward on 9 March 2025.
/// </summary>
public class EntryTimeValidationTests
{
    private static readonly DateTime Now = new(2025, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime RepeatedHour = new(2025, 11, 2, 1, 30, 0);
    private static readonly DateTime SkippedHour = new(2025, 3, 9, 2, 30, 0);

    private static CreateArrestCommandValidator ArrestValidator(LocalTimeEntryPolicy policy)
        => new(TestAgencyClocks.InZone("America/Chicago", Now, policy));

    [Fact]
    public async Task AnAmbiguousTime_IsRefused_WithTheAmbiguousCode_WhenTheAgencyAsks()
    {
        var result = await ArrestValidator(LocalTimeEntryPolicy.Default).ValidateAsync(new CreateArrestCommand(Guid.NewGuid(), RepeatedHour, []));

        var error = Assert.Single(result.Errors);
        Assert.Equal(LocalTimeEntry.AmbiguousErrorCode, error.ErrorCode);
        Assert.Equal(nameof(CreateArrestCommand.ArrestedAt), error.PropertyName);
        Assert.IsType<LocalTimeEntryResult>(error.CustomState);
    }

    [Theory]
    [InlineData(AmbiguousTimeChoice.Daylight)]
    [InlineData(AmbiguousTimeChoice.Standard)]
    public async Task AnAmbiguousTime_WithTheUsersChoice_IsValid(AmbiguousTimeChoice choice)
    {
        var result = await ArrestValidator(LocalTimeEntryPolicy.Default)
            .ValidateAsync(new CreateArrestCommand(Guid.NewGuid(), RepeatedHour, [], ArrestedAtChoice: choice));

        Assert.True(result.IsValid);
    }

    [Fact]
    public async Task AnAmbiguousTime_IsValid_WhenTheAgencyAssumesOne()
    {
        var policy = new LocalTimeEntryPolicy(AmbiguousLocalTimeModes.AssumeStandard, NonexistentLocalTimeModes.Reject);

        var result = await ArrestValidator(policy).ValidateAsync(new CreateArrestCommand(Guid.NewGuid(), RepeatedHour, []));

        Assert.True(result.IsValid);
    }

    [Fact]
    public async Task ANonexistentTime_IsRefused_WithTheNonexistentCode_UnlessTheAgencyShiftsIt()
    {
        var citation = new CreateCitationCommand("Speeding", SkippedHour, []);

        var refused = await new CreateCitationCommandValidator(TestAgencyClocks.InZone("America/Chicago", Now, LocalTimeEntryPolicy.Default))
            .ValidateAsync(citation);
        var shifted = await new CreateCitationCommandValidator(TestAgencyClocks.InZone("America/Chicago", Now,
                new LocalTimeEntryPolicy(AmbiguousLocalTimeModes.Ask, NonexistentLocalTimeModes.ShiftForward)))
            .ValidateAsync(citation);

        Assert.Equal(LocalTimeEntry.NonexistentErrorCode, Assert.Single(refused.Errors).ErrorCode);
        Assert.True(shifted.IsValid);
    }

    [Fact]
    public async Task TheTime_IsReadInTheZoneTheScreenShowed_NotTheAgencys()
    {
        // The agency is now in Phoenix, which has no daylight saving; the page still showed Central time.
        var clock = TestAgencyClocks.InZone("America/Phoenix", Now, LocalTimeEntryPolicy.Default);

        var inCentral = await new CreateArrestCommandValidator(clock)
            .ValidateAsync(new CreateArrestCommand(Guid.NewGuid(), RepeatedHour, [], EntryTimeZoneId: "America/Chicago"));
        var inPhoenix = await new CreateArrestCommandValidator(clock)
            .ValidateAsync(new CreateArrestCommand(Guid.NewGuid(), RepeatedHour, []));

        Assert.Equal(LocalTimeEntry.AmbiguousErrorCode, Assert.Single(inCentral.Errors).ErrorCode);
        Assert.True(inPhoenix.IsValid);
    }

    [Fact]
    public async Task TheFutureCheck_ComparesTheInstantTheChoiceNames()
    {
        // At 06:45 UTC the first 01:30 (06:30 UTC) has passed and the second (07:30 UTC) has not.
        var clock = TestAgencyClocks.InZone("America/Chicago", new DateTime(2025, 11, 2, 6, 45, 0, DateTimeKind.Utc), LocalTimeEntryPolicy.Default);
        var validator = new SaveArrestPageCommandValidator(clock);

        var first = await validator.ValidateAsync(new SaveArrestPageCommand(Guid.NewGuid(), Guid.NewGuid(), RepeatedHour, null, "AR-1",
            ArrestedAtChoice: AmbiguousTimeChoice.Daylight, ExpectedVersion: Guid.NewGuid()));
        var second = await validator.ValidateAsync(new SaveArrestPageCommand(Guid.NewGuid(), Guid.NewGuid(), RepeatedHour, null, "AR-1",
            ArrestedAtChoice: AmbiguousTimeChoice.Standard, ExpectedVersion: Guid.NewGuid()));

        Assert.True(first.IsValid);
        Assert.Contains(second.Errors, e => e.ErrorMessage == "Arrest time cannot be in the future.");
    }

    [Fact]
    public async Task WithTimeUnknown_OnlyTheDateIsChecked()
    {
        // The date input keeps whatever time of day was typed before "Time unknown" was ticked; only midnight is stored.
        var validator = new CreateArrestCommandValidator(
            TestAgencyClocks.InZone("America/Chicago", new DateTime(2025, 11, 2, 12, 0, 0, DateTimeKind.Utc), LocalTimeEntryPolicy.Default));

        var ambiguousTimeOfDay = await validator.ValidateAsync(new CreateArrestCommand(Guid.NewGuid(), RepeatedHour, [], ArrestedAtTimeUnknown: true));
        var laterToday = await validator.ValidateAsync(new CreateArrestCommand(Guid.NewGuid(), new DateTime(2025, 11, 2, 23, 0, 0), [], ArrestedAtTimeUnknown: true));

        Assert.True(ambiguousTimeOfDay.IsValid);
        Assert.True(laterToday.IsValid);
    }
}
