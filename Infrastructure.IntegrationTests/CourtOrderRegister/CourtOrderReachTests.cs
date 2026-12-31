namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>The reach suite (roadmap 1.20 PR 10b; specification 3.3, Testing Plan) on SQLite. <see cref="Postgres.PostgresCourtOrderReachTests"/> asks a server the same.</summary>
public sealed class CourtOrderReachTests : CourtOrderReachHarness
{
    [Fact]
    public Task Whole_matter() => A_whole_matter_and_the_person_leave_nothing_behind_once_the_order_has_ended();

    [Fact]
    public Task Sealed_and_then_destroyed() => A_sealed_arrest_that_a_later_order_destroys_is_forgotten_by_both_orders();

    [Fact]
    public Task Taken_out_of_a_report() => A_person_taken_out_of_a_report_that_stays_is_nowhere_once_the_order_has_ended();

    [Fact]
    public Task Taken_out_of_a_report_under_an_earlier_order() => An_earlier_order_on_a_report_that_stays_forgets_the_person_with_the_later_one();
}
