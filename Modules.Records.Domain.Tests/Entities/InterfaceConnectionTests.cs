using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// A connection of the interface engine (roadmap 1G.0, D2, D3, D5 and D35; <c>Documents/specs/1G.0-interface-engine.md</c>):
/// it is made in set-up, goes to test, goes live only by its own act and keeps its history; it is never deleted.
/// </summary>
public sealed class InterfaceConnectionTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid OtherAdmin = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 12, 21);

    private static InterfaceConnection Create(string name = "Dispatch push") =>
        InterfaceConnection.Create(Jurisdiction, Agency, "loopback", name, Admin, Now);

    private static InterfaceConnection InTest()
    {
        var connection = Create();
        connection.StartTesting([], Admin, Now);
        return connection;
    }

    private static InterfaceAgreement Complete(DateOnly? signed = null, DateOnly? review = null) => new(
        "Example County Sheriff's Office", "tx2270000", InterfaceDestinationKind.Jail, "Pat Records",
        signed ?? new DateOnly(2026, 6, 1), review ?? new DateOnly(2029, 6, 1), VendorCloud: false, false, false);

    private static InterfaceActivation Activation(
        Guid? by = null, bool reachesReal = false, bool needsAgreement = false, bool liveTraffic = false, bool secondPerson = false,
        DateOnly? today = null) =>
        new(reachesReal, InterfaceDestinationKind.Jail, needsAgreement, liveTraffic, secondPerson, by ?? Admin, today ?? Today, Now);

    private static string Code(Action act) => Assert.Throws<DomainException>(act).Code;

    [Fact]
    public void A_new_connection_is_in_set_up_with_its_creation_in_its_history()
    {
        var connection = Create("  Dispatch push  ");

        Assert.Equal(InterfaceConnectionStatus.Setup, connection.Status);
        Assert.Equal("Dispatch push", connection.Name);
        Assert.Equal("loopback", connection.ConnectorKey);
        Assert.Equal(Admin, connection.LastEditedByUserId);
        Assert.Equal(InterfaceAgreement.None, connection.Agreement);
        var change = Assert.Single(connection.Changes);
        Assert.Equal(InterfaceConnectionChangeKinds.Created, change.Kind);
        Assert.Equal(connection.Id, change.ConnectionId);
        Assert.Equal(Agency, change.AgencyId);
        Assert.Equal(Admin, change.ChangedByUserId);
        Assert.Equal(Now, change.ChangedAtUtc);
        var created = Assert.IsType<InterfaceConnectionCreatedDomainEvent>(Assert.Single(connection.DomainEvents));
        Assert.Equal(("loopback", "Dispatch push", Agency), (created.ConnectorKey, created.ConnectionName, created.AgencyId));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_connection_needs_a_name(string name)
    {
        Assert.Equal("interface.connection.name", Code(() => Create(name)));
        Assert.Equal("interface.connection.name", Code(() => Create(new string('n', InterfaceConnection.NameMaxLength + 1))));
    }

    [Theory]
    [InlineData("Bench\" went live \"")]
    [InlineData("Bench\u202Ehcneb")]
    [InlineData("Bench\nLive")]
    public void A_connections_name_holds_nothing_that_could_make_its_audit_row_read_as_other_text(string name)
    {
        // Its rows print it between double quotes, as a role's (1.3R, R4).
        var refusal = Assert.Throws<DomainException>(() => Create(name));
        Assert.Equal("interface.connection.name", refusal.Code);
        Assert.StartsWith("A connection's name cannot hold", refusal.Message);
        Assert.Equal("County jail's push", Create("County jail's push").Name);
    }

    [Fact]
    public void A_connection_needs_a_connector_and_an_agency()
    {
        Assert.Equal("interface.connector", Code(() => InterfaceConnection.Create(Jurisdiction, Agency, " ", "Name", Admin, Now)));
        Assert.Throws<ArgumentException>(() => InterfaceConnection.Create(Jurisdiction, Guid.Empty, "loopback", "Name", Admin, Now));
    }

    [Fact]
    public void Renaming_records_the_change_and_the_editor_but_the_same_name_records_nothing()
    {
        var connection = Create();
        connection.ClearDomainEvents();

        connection.Rename(" Dispatch push ", OtherAdmin, Now);
        Assert.Empty(connection.DomainEvents);
        Assert.Single(connection.Changes);
        Assert.Equal(Admin, connection.LastEditedByUserId);

        connection.Rename("CAD push", OtherAdmin, Now);
        Assert.Equal("CAD push", connection.Name);
        Assert.Equal(OtherAdmin, connection.LastEditedByUserId);
        Assert.IsType<InterfaceConnectionChangedDomainEvent>(Assert.Single(connection.DomainEvents));
        Assert.Equal(InterfaceConnectionChangeKinds.Renamed, connection.Changes.Last().Kind);
    }

    [Fact]
    public void Each_change_raises_the_version()
    {
        var connection = Create();
        var created = connection.Version;

        connection.Rename("CAD push", Admin, Now);
        connection.StartTesting([], Admin, Now);

        Assert.Equal(created + 2, connection.Version);
    }

    [Fact]
    public void Testing_starts_only_from_set_up_and_only_with_every_step_done()
    {
        var connection = Create();

        Assert.Equal("interface.connection.steps", Code(() => connection.StartTesting(["map the fields"], Admin, Now)));
        connection.StartTesting([], Admin, Now);

        Assert.Equal(InterfaceConnectionStatus.Test, connection.Status);
        Assert.Equal("interface.connection.status", Code(() => connection.StartTesting([], Admin, Now)));
        var moved = Assert.IsType<InterfaceConnectionStatusChangedDomainEvent>(connection.DomainEvents.Last());
        Assert.Equal((InterfaceConnectionStatus.Setup, InterfaceConnectionStatus.Test), (moved.From, moved.To));
    }

    [Fact]
    public void It_goes_live_only_from_test_or_paused()
    {
        var connection = Create();
        Assert.Equal("interface.connection.status", Code(() => connection.Activate(Activation())));

        connection.StartTesting([], Admin, Now);
        connection.Activate(Activation());
        Assert.Equal(InterfaceConnectionStatus.Live, connection.Status);
        Assert.Equal("interface.connection.status", Code(() => connection.Activate(Activation())));

        connection.Pause(Admin, Now);
        Assert.Equal(InterfaceConnectionStatus.Paused, connection.Status);
        Assert.Equal("interface.connection.status", Code(() => connection.Pause(Admin, Now)));
        connection.Activate(Activation());
        Assert.Equal(InterfaceConnectionStatus.Live, connection.Status);
    }

    [Fact]
    public void A_connector_to_a_real_system_stays_in_test_while_the_host_allows_no_real_traffic()
    {
        var connection = InTest();

        Assert.Equal("interface.live-traffic-off", Code(() => connection.Activate(Activation(reachesReal: true, liveTraffic: false))));
        Assert.Equal(InterfaceConnectionStatus.Test, connection.Status);

        connection.Activate(Activation(reachesReal: true, liveTraffic: true));
        Assert.Equal(InterfaceConnectionStatus.Live, connection.Status);
    }

    [Fact]
    public void A_connector_that_needs_an_agreement_goes_live_only_with_a_complete_one()
    {
        var connection = InTest();

        var missing = Assert.Throws<DomainException>(() => connection.Activate(Activation(needsAgreement: true)));
        Assert.Equal("interface.agreement-missing", missing.Code);
        Assert.Contains("the other party's ORI", missing.Message);

        connection.RecordAgreement(Complete(), InterfaceDestinationKind.Jail, Today, Admin, Now);
        connection.Activate(Activation(needsAgreement: true));
        Assert.Equal(InterfaceConnectionStatus.Live, connection.Status);
    }

    [Fact]
    public void An_agreement_for_another_kind_of_destination_is_not_complete()
    {
        var agreement = Complete() with { DestinationKind = InterfaceDestinationKind.Prosecutor };

        Assert.Single(agreement.Missing(InterfaceDestinationKind.Jail));
        Assert.Empty(agreement.Missing(InterfaceDestinationKind.Prosecutor));
    }

    [Fact]
    public void A_vendor_cloud_needs_the_security_addendum_and_no_other_use_of_the_data()
    {
        var cloud = Complete() with { VendorCloud = true };

        Assert.Equal(2, cloud.Missing(InterfaceDestinationKind.Jail).Count);
        Assert.Empty((cloud with { SecurityAddendumSigned = true, NoOtherUseOfData = true }).Missing(InterfaceDestinationKind.Jail));
    }

    [Fact]
    public void An_agreement_past_its_review_date_keeps_the_connection_from_going_live()
    {
        var connection = InTest();
        connection.RecordAgreement(Complete(review: new DateOnly(2026, 12, 20)), InterfaceDestinationKind.Jail, Today, Admin, Now);

        Assert.Equal("interface.agreement-review-due", Code(() => connection.Activate(Activation(needsAgreement: true))));
        connection.Activate(Activation(needsAgreement: true, today: new DateOnly(2026, 12, 20)));
        Assert.Equal(InterfaceConnectionStatus.Live, connection.Status);
    }

    [Fact]
    public void A_live_connection_keeps_a_complete_agreement()
    {
        var connection = InTest();
        connection.RecordAgreement(Complete(), InterfaceDestinationKind.Jail, Today, Admin, Now);
        connection.Activate(Activation(needsAgreement: true));

        Assert.Equal("interface.agreement-missing",
            Code(() => connection.RecordAgreement(Complete() with { OtherPartyOri = null }, InterfaceDestinationKind.Jail, Today, Admin, Now)));
        // A connector that needs none takes any agreement.
        connection.RecordAgreement(Complete() with { OtherPartyOri = null }, null, Today, Admin, Now);
        Assert.Null(connection.AgreementOtherPartyOri);
    }

    [Fact]
    public void The_agreement_is_trimmed_its_ori_capitalised_and_the_vendor_promises_dropped_without_a_cloud()
    {
        var connection = Create();

        connection.RecordAgreement(
            Complete() with { OtherParty = "  Example County  ", KindConfirmedBy = " ", SecurityAddendumSigned = true, NoOtherUseOfData = true },
            null, Today, OtherAdmin, Now);

        Assert.Equal("Example County", connection.AgreementOtherParty);
        Assert.Equal("TX2270000", connection.AgreementOtherPartyOri);
        Assert.Null(connection.AgreementKindConfirmedBy);
        Assert.False(connection.AgreementSecurityAddendumSigned);
        Assert.False(connection.AgreementNoOtherUseOfData);
        Assert.Equal(OtherAdmin, connection.LastEditedByUserId);
        var change = connection.Changes.Last();
        Assert.Equal(InterfaceConnectionChangeKinds.AgreementChanged, change.Kind);
        Assert.Contains("ORI", change.Summary);
        Assert.DoesNotContain("TX2270000", change.Summary);
    }

    [Fact]
    public void An_agreement_that_does_not_change_records_nothing()
    {
        var connection = Create();
        connection.RecordAgreement(Complete(), null, Today, Admin, Now);
        var changes = connection.Changes.Count;
        connection.ClearDomainEvents();

        connection.RecordAgreement(Complete() with { OtherPartyOri = "TX2270000" }, null, Today, OtherAdmin, Now);

        Assert.Equal(changes, connection.Changes.Count);
        Assert.Empty(connection.DomainEvents);
        Assert.Equal(Admin, connection.LastEditedByUserId);
    }

    [Fact]
    public void A_bad_agreement_is_refused()
    {
        var connection = Create();

        Assert.Equal("interface.agreement.ori", Code(() => connection.RecordAgreement(Complete() with { OtherPartyOri = "TX22" }, null, Today, Admin, Now)));
        Assert.Equal("interface.agreement.review-due", Code(() => connection.RecordAgreement(
            Complete(signed: new DateOnly(2026, 6, 1), review: new DateOnly(2026, 6, 1)), null, Today, Admin, Now)));
        Assert.Equal("interface.agreement.other-party", Code(() => connection.RecordAgreement(
            Complete() with { OtherParty = new string('p', InterfaceConnection.OtherPartyMaxLength + 1) }, null, Today, Admin, Now)));
        Assert.Equal("interface.agreement.kind", Code(() => connection.RecordAgreement(
            Complete() with { DestinationKind = (InterfaceDestinationKind)999 }, null, Today, Admin, Now)));
    }

    [Fact]
    public void An_agreement_is_dated_no_later_than_today_and_reviewed_within_three_years_of_today()
    {
        // CJIS CA-3 c: reviewed at least every three years, so no review date further off than that; and an agreement is
        // recorded once it is signed. Measured from today, so a review can move the date more than three years past signing.
        var connection = Create();

        Assert.Equal("interface.agreement.signed-on", Code(() => connection.RecordAgreement(
            Complete(signed: Today.AddDays(1), review: Today.AddYears(1)), null, Today, Admin, Now)));
        Assert.Equal("interface.agreement.signed-on", Code(() => connection.RecordAgreement(
            Complete(signed: DateOnly.MaxValue) with { ReviewDue = null }, null, Today, Admin, Now)));
        Assert.Equal("interface.agreement.review-due", Code(() => connection.RecordAgreement(
            Complete(signed: new DateOnly(2015, 1, 1), review: new DateOnly(2099, 12, 31)), null, Today, Admin, Now)));
        Assert.Equal("interface.agreement.review-due", Code(() => connection.RecordAgreement(
            Complete(review: Today.AddYears(3).AddDays(1)), null, Today, Admin, Now)));

        connection.RecordAgreement(Complete(signed: new DateOnly(2020, 3, 1), review: Today.AddYears(3)), null, Today, Admin, Now);
        Assert.Equal(Today.AddYears(3), connection.AgreementReviewDue);
        connection.RecordAgreement(Complete(signed: Today) with { ReviewDue = null }, null, Today, Admin, Now);
        Assert.Equal(Today.AddYears(3), connection.AgreementReviewDue);
    }

    [Fact]
    public void With_a_second_person_required_the_last_editor_cannot_put_it_live()
    {
        var connection = InTest();
        connection.Rename("CAD push", Admin, Now);

        Assert.Equal("interface.second-person", Code(() => connection.Activate(Activation(by: Admin, secondPerson: true))));
        connection.Activate(Activation(by: OtherAdmin, secondPerson: true));

        Assert.Equal(InterfaceConnectionStatus.Live, connection.Status);
        Assert.Equal(OtherAdmin, connection.Changes.Last().ChangedByUserId);
    }

    [Fact]
    public void Without_the_rule_the_last_editor_may_put_it_live()
    {
        var connection = InTest();

        connection.Activate(Activation(by: Admin, secondPerson: false));

        Assert.Equal(InterfaceConnectionStatus.Live, connection.Status);
    }

    [Fact]
    public void It_accepts_by_itself_only_once_somebody_says_so_and_says_so_in_its_history()
    {
        var connection = InTest();
        Assert.False(connection.AcceptsAutomatically);
        connection.ClearDomainEvents();
        var (changes, version) = (connection.Changes.Count, connection.Version);

        // As it was: nothing to record.
        connection.AcceptAutomatically(false, secondPersonRequired: true, OtherAdmin, Now);
        Assert.Equal((changes, version), (connection.Changes.Count, connection.Version));
        Assert.Empty(connection.DomainEvents);

        connection.AcceptAutomatically(true, secondPersonRequired: false, OtherAdmin, Now);
        Assert.True(connection.AcceptsAutomatically);
        var change = connection.Changes.Last();
        Assert.Equal((InterfaceConnectionChangeKinds.AutomaticAcceptance, OtherAdmin, "Set to accept incoming data automatically."),
            (change.Kind, change.ChangedByUserId, change.Summary));
        Assert.IsType<InterfaceConnectionChangedDomainEvent>(Assert.Single(connection.DomainEvents));

        connection.AcceptAutomatically(false, secondPersonRequired: false, Admin, Now);
        Assert.False(connection.AcceptsAutomatically);
        Assert.Equal((changes + 2, "Set to leave incoming data to a person."), (connection.Changes.Count, connection.Changes.Last().Summary));
    }

    [Fact]
    public void With_a_second_person_required_accepting_by_itself_is_an_edit_somebody_else_puts_live()
    {
        var connection = InTest();
        connection.Activate(Activation(by: OtherAdmin, secondPerson: true));

        // Not on a connection that is live; turning it off is always possible at once.
        Assert.Equal("interface.second-person", Code(() => connection.AcceptAutomatically(true, secondPersonRequired: true, Admin, Now)));
        Assert.False(connection.AcceptsAutomatically);
        connection.Pause(Admin, Now);
        connection.AcceptAutomatically(true, secondPersonRequired: true, OtherAdmin, Now);
        Assert.Equal("interface.second-person", Code(() => connection.Activate(Activation(by: OtherAdmin, secondPerson: true))));
        connection.Activate(Activation(by: Admin, secondPerson: true));
        connection.AcceptAutomatically(false, secondPersonRequired: true, Admin, Now);

        Assert.Equal((InterfaceConnectionStatus.Live, false), (connection.Status, connection.AcceptsAutomatically));
        // Turning it off is no edit: who did it can still put the connection live.
        Assert.Equal(OtherAdmin, connection.LastEditedByUserId);
    }

    [Fact]
    public void A_retired_connection_never_changes_again_and_is_never_deleted()
    {
        var connection = InTest();
        connection.Retire(Admin, Now);

        Assert.Equal(InterfaceConnectionStatus.Retired, connection.Status);
        Assert.Equal("interface.connection.retired", Code(() => connection.Rename("Again", Admin, Now)));
        Assert.Equal("interface.connection.retired", Code(() => connection.RecordAgreement(Complete(), null, Today, Admin, Now)));
        Assert.Equal("interface.connection.retired", Code(() => connection.Activate(Activation())));
        Assert.Equal("interface.connection.retired", Code(() => connection.Pause(Admin, Now)));
        Assert.Equal("interface.connection.retired", Code(() => connection.AcceptAutomatically(true, false, Admin, Now)));
        Assert.Equal("interface.connection.retired", Code(() => connection.Retire(Admin, Now)));
        Assert.Equal("interface.connection.never-deleted", Code(() => connection.SoftDelete(Admin)));
        Assert.False(connection.IsDeleted);
    }

    [Fact]
    public void Messages_sent_back_together_are_one_event_and_no_change_of_the_connection()
    {
        var connection = InTest();
        connection.ClearDomainEvents();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            connection.MessagesSentBack(true, InterfaceMessageOutcome.Held, InterfaceHeldCause.UnmatchedCode, 0));
        Assert.Empty(connection.DomainEvents);

        var (changes, version) = (connection.Changes.Count, connection.Version);
        connection.MessagesSentBack(true, InterfaceMessageOutcome.Held, InterfaceHeldCause.UnmatchedCode, 23);
        var sent = Assert.IsType<InterfaceMessagesSentBackDomainEvent>(Assert.Single(connection.DomainEvents));
        Assert.Equal((connection.Id, connection.AgencyId, true, InterfaceHeldCause.UnmatchedCode, 23),
            (sent.ConnectionId, sent.AgencyId, sent.TestMode, sent.HeldCause, sent.Messages));
        Assert.Equal((changes, version), (connection.Changes.Count, connection.Version));
        Assert.Equal((connection.Id, version), (sent.AggregateId, sent.AggregateVersion));
    }

    [Fact]
    public void Records_sent_again_together_are_one_event_and_no_change_of_the_connection()
    {
        var connection = InTest();
        connection.ClearDomainEvents();
        Assert.Throws<ArgumentOutOfRangeException>(() => connection.RecordsSentAgain("they failed", -1));

        var (changes, version) = (connection.Changes.Count, connection.Version);
        connection.RecordsSentAgain("they failed", 0);
        var again = Assert.IsType<InterfaceRecordsSentAgainDomainEvent>(Assert.Single(connection.DomainEvents));
        Assert.Equal((connection.Id, connection.AgencyId, "they failed", 0), (again.ConnectionId, again.AgencyId, again.What, again.Records));
        Assert.Equal((changes, version), (connection.Changes.Count, connection.Version));
    }

    [Theory]
    [InlineData(InterfaceFailureCause.None, true)]
    [InlineData(InterfaceFailureCause.CredentialRefused, false)]
    [InlineData(null, false)] // it ended before that was known
    public void A_check_is_one_event_that_says_what_came_of_it_and_no_change_of_the_connection(InterfaceFailureCause? cause, bool answered)
    {
        var connection = InTest();
        connection.ClearDomainEvents();

        var (changes, version) = (connection.Changes.Count, connection.Version);
        connection.Checked(cause);
        var asked = Assert.IsType<InterfaceConnectionCheckedDomainEvent>(Assert.Single(connection.DomainEvents));
        Assert.Equal((connection.Id, connection.AgencyId, answered, cause ?? InterfaceFailureCause.None), (asked.ConnectionId, asked.AgencyId, asked.Answered, asked.Cause));
        Assert.Equal((changes, version), (connection.Changes.Count, connection.Version));
    }

    [Fact]
    public void Its_history_names_each_move_in_plain_words()
    {
        var connection = InTest();
        connection.Activate(Activation());
        connection.Pause(Admin, Now);
        connection.Retire(Admin, Now);

        Assert.Equal(
            ["Created for the connector loopback, in set-up.", "Set-up to test.", "Test to live.", "Live to paused.", "Paused to retired."],
            connection.Changes.Select(c => c.Summary));
        Assert.All(connection.Changes, c => Assert.True(c.Summary.Length <= InterfaceConnectionChange.SummaryMaxLength));
        // Each change carries the version it made, so the history keeps its order whatever the clock said.
        Assert.Equal(Enumerable.Range(1, 5).Select(v => (long)v), connection.Changes.Select(c => c.ConnectionVersion));
    }
}
