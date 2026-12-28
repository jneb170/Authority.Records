using Modules.Records.Application.InstallationNotices;
using Modules.Records.Application.InstallationNotices.Commands;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.InstallationNotices;

/// <summary>The notice for every agency (roadmap 1.6, D32): what may be set, and what a release may rely on.</summary>
public sealed class InstallationNoticeTests
{
    private static readonly DateTime Window = new(2027, 1, 10, 4, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Day = TimeSpan.FromHours(24);

    private static InstallationNoticeDto Notice(DateTime atUtc, DateTime setAtUtc) =>
        new("Restart for an update.", atUtc, setAtUtc, "Sam Super", Guid.NewGuid());

    [Fact]
    public void A_notice_covers_its_own_time_when_it_was_set_early_enough()
    {
        // The lead itself is enough; one second less is not.
        Assert.Equal(InstallationNoticeCheckOutcome.Covered, InstallationNoticeCheck.Evaluate(Notice(Window, Window - Day), Window, Day));
        Assert.Equal(InstallationNoticeCheckOutcome.SetTooLate,
            InstallationNoticeCheck.Evaluate(Notice(Window, (Window - Day).AddSeconds(1)), Window, Day));
        Assert.Equal(InstallationNoticeCheckOutcome.Covered,
            InstallationNoticeCheck.Evaluate(Notice(Window, Window.AddHours(-2)), Window, TimeSpan.FromHours(2)));
    }

    [Theory]
    [InlineData(60)]   // a minute later than users were told
    [InlineData(-60)]  // and a minute earlier
    [InlineData(86_400)]
    public void A_notice_covers_no_other_time(int seconds) =>
        Assert.Equal(InstallationNoticeCheckOutcome.OtherTime,
            InstallationNoticeCheck.Evaluate(Notice(Window.AddSeconds(seconds), Window.AddDays(-7)), Window, Day));

    [Fact]
    public void The_seconds_no_user_is_shown_do_not_matter() =>
        Assert.Equal(InstallationNoticeCheckOutcome.Covered,
            InstallationNoticeCheck.Evaluate(Notice(Window.AddSeconds(59), Window.AddDays(-7)), Window, Day));

    [Fact]
    public void Without_a_notice_nothing_is_covered() =>
        Assert.Equal(InstallationNoticeCheckOutcome.NoNotice, InstallationNoticeCheck.Evaluate(null, Window, TimeSpan.Zero));

    private static string[] Refused(string message, DateTimeOffset at) =>
        new SetInstallationNoticeValidator(new FixedTime(new DateTimeOffset(Window)))
            .Validate(new SetInstallationNoticeCommand(message, at, null)).Errors.Select(e => e.PropertyName).ToArray();

    [Fact]
    public void A_notice_needs_a_message_and_a_time_still_to_come()
    {
        var later = new DateTimeOffset(Window.AddMinutes(1));
        Assert.Empty(Refused("Restart for an update.", later));
        Assert.Empty(Refused(new string('x', ConfigurationKeys.MaxMaintenanceNoticeLength), later));
        // An offset is an instant like any other: 23:01 at UTC-5 is 04:01 UTC.
        Assert.Empty(Refused("Restart for an update.", new DateTimeOffset(2027, 1, 9, 23, 1, 0, TimeSpan.FromHours(-5))));

        Assert.Equal([nameof(SetInstallationNoticeCommand.Message)], Refused("  ", later));
        Assert.Equal([nameof(SetInstallationNoticeCommand.Message)], Refused(new string('x', ConfigurationKeys.MaxMaintenanceNoticeLength + 1), later));
        Assert.Equal([nameof(SetInstallationNoticeCommand.AtUtc)], Refused("Restart for an update.", new DateTimeOffset(Window)));
        Assert.Equal([nameof(SetInstallationNoticeCommand.AtUtc)], Refused("Restart for an update.", new DateTimeOffset(2027, 1, 9, 22, 59, 0, TimeSpan.FromHours(-5))));
    }

    [Fact]
    public void A_time_is_judged_as_it_will_be_kept_to_the_minute()
    {
        // 04:00:30 is kept as 04:00:00, which has come.
        Assert.Equal([nameof(SetInstallationNoticeCommand.AtUtc)], Refused("Restart for an update.", new DateTimeOffset(Window.AddSeconds(30))));
        Assert.Empty(Refused("Restart for an update.", new DateTimeOffset(Window.AddSeconds(90))));
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
