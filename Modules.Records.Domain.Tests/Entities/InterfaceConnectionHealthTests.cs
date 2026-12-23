using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>Whether a connection's other system takes what it is sent (roadmap 1G.0 PR 12b, D27).</summary>
public class InterfaceConnectionHealthTests
{
    private static readonly DateTime Start = new(2026, 12, 23, 15, 0, 0, DateTimeKind.Utc);

    private readonly InterfaceConnectionHealth _health = InterfaceConnectionHealth.Of(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

    private void Fail(InterfaceFailureCause cause, DateTime at) => _health.Failed(cause, failures => TimeSpan.FromMinutes(failures), at);

    [Fact]
    public void Three_failures_in_a_row_are_a_problem_and_two_are_not()
    {
        Fail(InterfaceFailureCause.NoAnswer, Start);
        Fail(InterfaceFailureCause.TimedOut, Start.AddMinutes(1));
        Assert.False(_health.HasProblem);
        Assert.True(_health.MaySend(Start.AddMinutes(1)));

        Fail(InterfaceFailureCause.ServerError, Start.AddMinutes(2));
        Assert.True(_health.HasProblem);
        Assert.Equal((3, InterfaceFailureCause.ServerError, Start), (_health.FailuresInRow, _health.Cause, _health.FailingSinceUtc));
        // The wait grows with the failures, and one record may go out once it is over.
        Assert.False(_health.MaySend(Start.AddMinutes(4)));
        Assert.True(_health.MaySend(Start.AddMinutes(5)));

        Fail(InterfaceFailureCause.NoAnswer, Start.AddMinutes(5));
        Assert.Equal(Start.AddMinutes(9), _health.NextProbeUtc);
        Assert.Equal(Start, _health.FailingSinceUtc);
    }

    [Theory]
    [InlineData(InterfaceFailureCause.CredentialRefused)]
    [InlineData(InterfaceFailureCause.SlowDown)]
    public void One_refusal_of_us_is_enough(InterfaceFailureCause cause)
    {
        Fail(cause, Start);
        Assert.True(_health.HasProblem);
        Assert.False(_health.MaySend(Start.AddSeconds(59)));
    }

    /// <summary>The other system asked for an hour, and a message that was on its way then fails with the engine's own short wait.</summary>
    [Fact]
    public void A_shorter_wait_does_not_end_a_longer_one()
    {
        _health.Failed(InterfaceFailureCause.SlowDown, _ => TimeSpan.FromHours(1), Start);
        _health.Failed(InterfaceFailureCause.NoAnswer, _ => TimeSpan.FromMinutes(1), Start.AddSeconds(5));
        Assert.Equal(Start.AddHours(1), _health.NextProbeUtc);

        _health.Failed(InterfaceFailureCause.NoAnswer, _ => TimeSpan.FromMinutes(1), Start.AddHours(1));
        Assert.Equal(Start.AddHours(1).AddMinutes(1), _health.NextProbeUtc);
    }

    [Fact]
    public void An_answer_starts_the_count_again_and_ends_a_problem()
    {
        Fail(InterfaceFailureCause.NoAnswer, Start);
        Fail(InterfaceFailureCause.NoAnswer, Start);
        _health.Answered(Start.AddMinutes(1));
        // Nothing was wrong yet, so nothing ended.
        Assert.Null(_health.AnsweredAgainUtc);
        Fail(InterfaceFailureCause.NoAnswer, Start.AddMinutes(2));
        Assert.Equal((1, false, Start.AddMinutes(2)), (_health.FailuresInRow, _health.HasProblem, _health.FailingSinceUtc));

        Fail(InterfaceFailureCause.SlowDown, Start.AddMinutes(3));
        _health.Answered(Start.AddMinutes(9));
        Assert.Equal((0, false, InterfaceFailureCause.None, null, Start.AddMinutes(9)),
            (_health.FailuresInRow, _health.HasProblem, _health.Cause, _health.FailingSinceUtc, _health.AnsweredAgainUtc));

        var revision = _health.Revision;
        _health.Answered(Start.AddMinutes(10));
        Assert.Equal(revision, _health.Revision);
    }

    [Theory]
    [InlineData(InterfaceFailureCause.OurError)]
    [InlineData(InterfaceFailureCause.RecordRefused)]
    [InlineData(InterfaceFailureCause.None)]
    public void What_is_not_the_other_systems_doing_says_nothing_of_it(InterfaceFailureCause cause)
    {
        Assert.False(InterfaceConnectionHealth.IsTheConnections(cause));
        Assert.Throws<ArgumentException>(() => Fail(cause, Start));
        Assert.Equal(0, _health.FailuresInRow);
    }

    [Fact]
    public void Every_cause_and_problem_has_words()
    {
        var labels = Enum.GetValues<InterfaceFailureCause>().Where(c => c != InterfaceFailureCause.None).Select(InterfaceKindLabels.Of).ToList();
        Assert.Equal(labels.Count, labels.Distinct().Count());
        Assert.DoesNotContain("Not known", labels);
        Assert.Equal("The other system is not answering", InterfaceKindLabels.ProblemOf(InterfaceFailureCause.TimedOut));
        Assert.Equal("The other system refused our credential", InterfaceKindLabels.ProblemOf(InterfaceFailureCause.CredentialRefused));
    }
}
