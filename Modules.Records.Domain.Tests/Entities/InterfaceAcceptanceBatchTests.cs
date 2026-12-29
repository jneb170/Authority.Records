using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// How large a file may be before a person confirms its count, and a batch's own rules (roadmap 1G.0 PR 23, second part, automatic acceptance A28;
/// <c>Documents/specs/1G.0-automatic-acceptance.md</c>).
/// </summary>
public sealed class InterfaceAcceptanceBatchTests
{
    private const string File = InterfaceAcceptanceBatchOrigins.File;

    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid OtherAdmin = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 29, 15, 0, 0, DateTimeKind.Utc);

    private static InterfaceConnection Live()
    {
        var connection = InterfaceConnection.Create(Guid.NewGuid(), Guid.NewGuid(), "northline-cad", "Dispatch", Admin, Now);
        connection.StartTesting([], Admin, Now);
        connection.Activate(new InterfaceActivation(false, InterfaceDestinationKind.Jail, false, false, false, Admin, new DateOnly(2026, 12, 29), Now));
        connection.ClearDomainEvents();
        return connection;
    }

    private static string Code(Action act) => Assert.Throws<DomainException>(act).Code;

    [Theory]
    [InlineData(false, 30, File, 1, "Small")]
    [InlineData(false, 30, File, 30, "Small")]
    [InlineData(false, 30, File, 31, null)]
    [InlineData(false, 30, File, 5000, null)]
    [InlineData(true, 30, File, 30, "Small")]
    [InlineData(true, 30, File, 31, "NoPersonNeeded")]
    [InlineData(true, 30, File, 2000, "NoPersonNeeded")]
    [InlineData(true, 30, InterfaceAcceptanceBatchOrigins.ProcessedAgain, 31, null)]
    [InlineData(true, 30, InterfaceAcceptanceBatchOrigins.PutLive, 31, null)]
    [InlineData(false, 200, InterfaceAcceptanceBatchOrigins.PutLive, 200, "Small")]
    [InlineData(false, 1000, InterfaceAcceptanceBatchOrigins.ProcessedAgain, 1001, null)]
    // Something was wrong, whatever its size and whatever the connection takes.
    [InlineData(true, 1000, InterfaceAcceptanceBatchOrigins.StartedAgain, 1, null)]
    public void What_goes_through_with_nobody_asked(bool anySize, int number, string origin, int size, string? letThrough)
    {
        var connection = Live();
        connection.SetFileRule(anySize, number, 0, secondPersonRequired: false, Admin, Now);

        var batch = InterfaceAcceptanceBatch.Of(connection, origin, size, OtherAdmin, Now);

        Assert.Equal((letThrough, letThrough is null ? (DateTime?)null : Now, letThrough is not null), (batch.LetThrough, batch.LetThroughUtc, batch.IsLetThroughWhole));
        Assert.Equal((connection.Id, connection.AgencyId, origin, size, OtherAdmin), (batch.ConnectionId, batch.AgencyId, batch.Origin, batch.Size, batch.MadeByUserId));
        Assert.Null(batch.ConfirmedByUserId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void One_that_asks_again_lets_nothing_through_until_it_is_confirmed_again(bool anySize)
    {
        var connection = Live();
        connection.SetFileRule(anySize, 30, 0, secondPersonRequired: false, Admin, Now);
        var batch = InterfaceAcceptanceBatch.Of(connection, File, 40, Admin, Now);
        if (!anySize)
            batch.Confirm(35, 2, OtherAdmin, Now);

        batch.AskAgain();

        Assert.Equal((null, null, null, null, null, false),
            (batch.LetThrough, batch.LetThroughUtc, batch.ConfirmedByUserId, batch.ReportsShown, batch.CorrectionsShown, batch.IsLetThroughWhole));
        var revision = batch.Revision;
        batch.AskAgain(); // It asks already: nothing moves.
        Assert.Equal(revision, batch.Revision);
        batch.Confirm(20, 0, Admin, Now.AddHours(1));
        Assert.Equal((InterfaceAcceptanceLetThrough.Confirmed, 20, Admin), (batch.LetThrough, batch.ReportsShown, batch.ConfirmedByUserId));
    }

    [Fact]
    public void A_count_is_confirmed_once_and_never_an_empty_one()
    {
        var connection = Live();
        var batch = InterfaceAcceptanceBatch.Of(connection, File, 40, Admin, Now);
        Assert.Equal(InterfaceAcceptanceBatch.NothingToConfirmCode, Code(() => batch.Confirm(0, 0, OtherAdmin, Now)));
        Assert.Throws<ArgumentException>(() => batch.Confirm(1, 0, Guid.Empty, Now));

        batch.Confirm(35, 2, OtherAdmin, Now.AddMinutes(1));

        Assert.Equal((InterfaceAcceptanceLetThrough.Confirmed, Now.AddMinutes(1), OtherAdmin, 35, 2, 1),
            (batch.LetThrough, batch.LetThroughUtc, batch.ConfirmedByUserId, batch.ReportsShown, batch.CorrectionsShown, batch.Revision));
        // What was confirmed is on each suggestion: the batch lets nothing else through.
        Assert.False(batch.IsLetThroughWhole);
        Assert.Equal(InterfaceAcceptanceBatch.LetThroughCode, Code(() => batch.Confirm(35, 2, OtherAdmin, Now)));
        Assert.Equal(InterfaceAcceptanceBatch.LetThroughCode, Code(() => InterfaceAcceptanceBatch.Of(connection, File, 3, Admin, Now).Confirm(3, 0, Admin, Now)));

        connection.BatchLetThrough(batch);
        var said = Assert.IsType<InterfaceBatchLetThroughDomainEvent>(Assert.Single(connection.DomainEvents));
        Assert.Equal((batch.Id, 40, 35, 2), (said.BatchId, said.Size, said.Reports, said.Corrections));
        var history = connection.Changes.Last();
        Assert.Equal(("A file of 40 records: automatic acceptance of 35 new reports and 2 corrections confirmed.", OtherAdmin, Now.AddMinutes(1)),
            (history.Summary, history.ChangedByUserId, history.ChangedAtUtc));
        Assert.Throws<ArgumentException>(() => connection.BatchLetThrough(InterfaceAcceptanceBatch.Of(connection, File, 40, Admin, Now)));
        Assert.Throws<ArgumentException>(() => Live().BatchLetThrough(batch));
    }

    [Fact]
    public void A_batch_is_of_a_person_and_of_something()
    {
        var connection = Live();
        Assert.Throws<ArgumentException>(() => InterfaceAcceptanceBatch.Of(connection, File, 1, Guid.Empty, Now));
        Assert.Throws<ArgumentException>(() => InterfaceAcceptanceBatch.Of(connection, File, 1, Admin, Now, Guid.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => InterfaceAcceptanceBatch.Of(connection, File, 0, Admin, Now));
        Assert.Throws<ArgumentOutOfRangeException>(() => InterfaceAcceptanceBatch.Of(connection, "Letter", 1, Admin, Now));
    }

    [Fact]
    public void A_connection_asks_about_files_of_more_than_thirty_until_somebody_says_otherwise()
    {
        var connection = Live();
        Assert.Equal((false, 30, 0, null), (connection.AcceptsFilesOfAnySize, connection.LargestFileUnasked, connection.FileRuleRevision, connection.FileRuleSetByUserId));
        // What it is already records nothing.
        Assert.Equal(InterfaceAcceptanceChange.Set, connection.SetFileRule(false, 30, 0, true, Admin, Now));
        Assert.Empty(connection.DomainEvents);
        foreach (var number in new[] { 0, -1, 1001 })
            Assert.Equal(InterfaceConnection.FileRuleCode, Code(() => connection.SetFileRule(false, number, 0, false, Admin, Now)));
    }

    [Theory]
    // More: any size, or a larger number, which is also that of messages processed again, also while files of any size are taken.
    [InlineData(false, 30, true, 30, true)]
    [InlineData(false, 30, true, 10, true)]
    [InlineData(false, 30, false, 31, true)]
    [InlineData(true, 30, true, 1000, true)]
    [InlineData(true, 30, false, 1000, true)]
    // Less: at once.
    [InlineData(false, 30, false, 29, false)]
    [InlineData(true, 30, false, 30, false)]
    [InlineData(true, 30, true, 10, false)]
    public void Where_a_second_person_is_required_only_what_lets_larger_files_through_waits(bool anyNow, int numberNow, bool any, int number, bool waits)
    {
        var connection = Live();
        connection.SetFileRule(anyNow, numberNow, 0, false, Admin, Now);
        var revision = connection.FileRuleRevision;

        var change = connection.SetFileRule(any, number, revision, secondPersonRequired: true, Admin, Now);

        Assert.Equal(waits ? InterfaceAcceptanceChange.Proposed : InterfaceAcceptanceChange.Set, change);
        // What accepts less holds at once, also beside what accepts more.
        Assert.Equal((any && anyNow, Math.Min(number, numberNow)), (connection.AcceptsFilesOfAnySize, connection.LargestFileUnasked));
        Assert.Equal(waits, connection.FileRuleProposalAt(Now) is not null);
        if (!waits)
            return;
        Assert.Equal(InterfaceConnection.SecondPersonCode, Code(() => connection.ConfirmFileRule(revision + 1, Admin, Now)));
        Assert.Throws<RecordVersionConflictException>(() => connection.ConfirmFileRule(revision, OtherAdmin, Now));
        connection.ConfirmFileRule(revision + 1, OtherAdmin, Now);
        Assert.Equal((any, number, OtherAdmin), (connection.AcceptsFilesOfAnySize, connection.LargestFileUnasked, connection.FileRuleSetByUserId));
        Assert.Null(connection.FileRuleProposalAt(Now));
    }

    [Fact]
    public void A_proposal_lapses_after_a_week_and_a_smaller_number_takes_its_place()
    {
        var connection = Live();
        connection.SetFileRule(true, 30, 0, true, Admin, Now);
        Assert.NotNull(connection.FileRuleProposalAt(Now.AddDays(7).AddTicks(-1)));
        Assert.Equal(InterfaceConnection.NoProposalCode, Code(() => connection.ConfirmFileRule(1, OtherAdmin, Now.AddDays(7))));
        Assert.False(connection.AcceptsFilesOfAnySize);

        connection.SetFileRule(false, 10, 1, true, Admin, Now);
        Assert.Null(connection.FileRuleProposalAt(Now));
        Assert.Equal(10, connection.LargestFileUnasked);
        Assert.Equal(InterfaceConnection.NoProposalCode, Code(() => connection.TakeBackFileRuleProposal(2, Admin, Now)));

        connection.Retire(Admin, Now);
        Assert.Throws<DomainException>(() => connection.SetFileRule(false, 5, 2, false, Admin, Now));
    }
}
