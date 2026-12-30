namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// A backup from before an order, or from the middle of it, is put back and the host starts on it (roadmap 1.20 PR 10b; specification 3.3, D29 and Testing Plan):
/// the removed rows, the deleted files, the texts as they were before their redaction and the order as it was before it ended all come back at once, and the
/// same look as the reach suite's finds none of them once the host has started. What each repair does by itself, and what it leaves for a person, is in
/// <see cref="CourtOrderRestoreCheckTests"/>, <see cref="CourtOrderTextRestoreTests"/>, <see cref="CourtOrderObliterateRestoreTests"/> and
/// <see cref="CourtOrderEndedAgainTests"/>.
/// </summary>
public sealed class CourtOrderRestoreTests : CourtOrderReachHarness
{
    [Theory]
    [InlineData(Unknown)]
    [InlineData(Confirmed)]
    [InlineData(Done)]
    public Task Whole_matter(string backUpAt) => A_whole_matter_and_the_person_are_gone_again_after_a_restore(backUpAt);

    [Theory]
    [InlineData(Unknown)]
    [InlineData(Done)]
    public Task Sealed_and_then_destroyed(string backUpAt) => A_sealed_arrest_that_a_later_order_destroys_is_forgotten_by_both_orders(backUpAt);

    [Theory]
    [InlineData(Unknown)]
    [InlineData(Confirmed)]
    public Task Taken_out_of_a_report(string backUpAt) => A_person_taken_out_of_a_report_that_stays_is_nowhere_once_the_order_has_ended(backUpAt);
}
