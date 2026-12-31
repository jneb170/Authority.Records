using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Lookups;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>A lookup's row and an operator's record (roadmap 1G.1 PR 18a, D7, D11, D17, D25), and the files whose answers are not protected (D13).</summary>
public sealed class LookupTests
{
    private static readonly DateTime At = new(2026, 12, 21, 18, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 12, 21);

    private static LookupAsking Asking(string? recordType = null, Guid? recordId = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), LookupKind.Vehicle, 1, recordType, recordId, null, null, At);

    private static Lookup Asked() => Lookup.Ask(Asking(), new LookupSending(Guid.NewGuid(), "switch", "TX0430100", "TX-1", "AR.1"), [1, 2], ["t:1", "t:1", "t:2"],
        [("national", "NCIC"), ("state", "TCIC")]);

    private static LookupOperatorDetails Details(string id = "tx-1 ", LookupAccessLevel level = LookupAccessLevel.InquiryOnly, bool history = false, DateOnly? trained = null) =>
        new(id, level, history, new DateOnly(2027, 6, 30), trained ?? new DateOnly(2026, 6, 1));

    [Fact]
    public void An_ask_says_its_kind_in_its_event_and_nothing_of_what_was_asked()
    {
        var lookup = Asked();

        var said = Assert.IsType<LookupAskedDomainEvent>(Assert.Single(lookup.DomainEvents));
        Assert.Equal((lookup.Id, lookup.AgencyId, LookupKind.Vehicle), (said.AggregateId, said.AgencyId, said.Kind));
        Assert.Equal(["t:1", "t:2"], lookup.Tokens.Select(t => t.Token));
        Assert.Equal([0, 1], lookup.Sources.Select(s => s.Position));
        Assert.Equal((LookupOutcome.Asked, (DateTime?)null), (lookup.Outcome, lookup.HandedOverAtUtc));
        Assert.Throws<DomainException>(() => lookup.SoftDelete(Guid.NewGuid()));
    }

    [Fact]
    public void A_refused_one_keeps_who_what_kind_and_why()
    {
        var refused = Lookup.Refused(Asking("Incident", Guid.NewGuid()), LookupRefusal.NotAnOperator);
        Assert.Equal((LookupOutcome.RefusedByUs, LookupRefusal.NotAnOperator, At), (refused.Outcome, refused.Refusal, refused.EndedAtUtc!.Value));
        Assert.True(refused is { Asked: null, RecordId: null, RecordType: null, RunForUserId: null, Sources.Count: 0, Tokens.Count: 0 });
        Assert.Empty(refused.DomainEvents);
        Assert.Equal(LookupOutcome.NotConnected, Lookup.Refused(Asking(), LookupRefusal.NotConnected).Outcome);
        Assert.Throws<ArgumentException>(() => Lookup.Refused(Asking(), LookupRefusal.None));
    }

    [Fact]
    public void It_is_handed_over_once_and_never_after_it_ended()
    {
        var lookup = Asked();
        lookup.HandOver(At);
        Assert.Throws<InvalidOperationException>(() => lookup.HandOver(At));
        Assert.Throws<InvalidOperationException>(() => lookup.StoppedBeforeHandOver(At));

        var stopped = Asked();
        stopped.StoppedBeforeHandOver(At);
        Assert.Throws<InvalidOperationException>(() => stopped.HandOver(At));
        Assert.Equal((LookupOutcome.NotConnected, LookupRefusal.NotConnected), (stopped.Outcome, stopped.Refusal));
        Assert.All(stopped.Sources, s => Assert.Equal(LookupSourceState.NotAsked, s.State));
    }

    [Fact]
    public void The_first_ending_stands_but_for_not_knowing()
    {
        var lookup = Asked();
        lookup.End(LookupOutcome.NotKnownTaken, At);
        lookup.End(LookupOutcome.RestartedNotShown, At.AddMinutes(1));
        Assert.Equal((LookupOutcome.NotKnownTaken, At), (lookup.Outcome, lookup.EndedAtUtc!.Value));
        lookup.End(LookupOutcome.Ended, At.AddMinutes(2));
        lookup.End(LookupOutcome.StateRefusedRequest, At.AddMinutes(3));
        Assert.Equal((LookupOutcome.Ended, At.AddMinutes(2)), (lookup.Outcome, lookup.EndedAtUtc!.Value));
        Assert.All(lookup.Sources, s => Assert.Equal(LookupSourceState.Waiting, s.State));
        Assert.Throws<ArgumentOutOfRangeException>(() => lookup.End(LookupOutcome.Asked, At));
    }

    [Fact]
    public void A_source_that_answers_late_answered_and_one_nobody_named_is_added()
    {
        var lookup = Asked();
        var national = lookup.Source("national", "NCIC");
        national.SilentAt(At);
        national.Answered(At.AddMinutes(1));
        national.Answered(At.AddMinutes(2));
        national.FailedAt(At.AddMinutes(3));
        Assert.Equal((LookupSourceState.Answered, At.AddMinutes(1)), (national.State, national.EndedAtUtc!.Value));
        national.ShownAt(At.AddMinutes(4));
        national.ShownAt(At.AddMinutes(5));
        Assert.Equal(At.AddMinutes(4), national.ShownAtUtc);

        var added = lookup.Source("another", "Another source");
        Assert.Equal((2, 3), (added.Position, lookup.Sources.Count));
        Assert.Same(added, lookup.Source("another", "Anything"));
    }

    [Fact]
    public void An_operator_is_recorded_changed_and_ended_by_somebody_else()
    {
        var (person, keeper) = (Guid.NewGuid(), Guid.NewGuid());
        var record = LookupOperator.Record(Guid.NewGuid(), Guid.NewGuid(), person, Details(), Today, keeper, At);
        Assert.Equal(("TX-1", LookupRefusal.None), (record.StateUserId, record.RefusalOn(Today)));

        record.Change(Details("TX-1"), Today, keeper, At);
        Assert.Single(record.Changes);
        record.Change(Details("TX-2"), Today, keeper, At);
        Assert.Equal(2, record.Changes.Count);
        Assert.Throws<DomainException>(() => record.Change(Details("TX-3"), Today, person, At));
        Assert.Throws<DomainException>(() => LookupOperator.Record(Guid.NewGuid(), Guid.NewGuid(), person, Details(), Today, person, At));

        // Ending it only takes away.
        record.End(person, At);
        Assert.Equal(LookupRefusal.NotAnOperator, record.RefusalOn(Today));
        Assert.Throws<DomainException>(() => record.Change(Details("TX-4"), Today, keeper, At));
        Assert.Throws<DomainException>(() => record.SoftDelete(keeper));
    }

    [Theory]
    [InlineData("2027-06-01", LookupRefusal.None)]
    [InlineData("2027-06-02", LookupRefusal.TrainingExpired)]
    [InlineData("2027-07-01", LookupRefusal.CertificationExpired)]
    public void The_day_a_date_names_still_counts(string today, LookupRefusal refusal)
    {
        var record = LookupOperator.Record(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Details(), Today, Guid.NewGuid(), At);
        Assert.Equal(refusal, record.RefusalOn(DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("TX 1")]
    [InlineData("-TX1")]
    [InlineData("TX<1>")]
    [InlineData("1234567890123456789012345678901")]
    public void What_is_no_state_issued_ID_is_refused(string id) =>
        Assert.Throws<DomainException>(() => LookupOperator.Record(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Details(id), Today, Guid.NewGuid(), At));

    [Fact]
    public void Full_access_includes_criminal_history_and_training_is_never_to_come()
    {
        var record = LookupOperator.Record(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Details(level: LookupAccessLevel.Full), Today, Guid.NewGuid(), At);
        Assert.True(record.CriminalHistory);
        Assert.Throws<DomainException>(() =>
            LookupOperator.Record(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Details(trained: Today.AddDays(1)), Today, Guid.NewGuid(), At));
    }

    [Theory]
    [InlineData("ncic.wanted-person", LookupAnswerClass.NonRestricted)]
    [InlineData("tcic.stolen-vehicle", LookupAnswerClass.NonRestricted)]
    [InlineData("tx.driver-license", LookupAnswerClass.MotorVehicle)]
    [InlineData("ncic.gang", LookupAnswerClass.Protected)]
    [InlineData("ncic.person-with-information", LookupAnswerClass.Protected)]
    [InlineData("NCIC.WANTED-PERSON", LookupAnswerClass.Protected)]
    [InlineData("", LookupAnswerClass.Protected)]
    [InlineData(null, LookupAnswerClass.Protected)]
    public void Only_a_file_on_a_list_is_not_protected(string? file, LookupAnswerClass @class) =>
        Assert.Equal(@class, LookupFiles.ClassOf([file], StateProfile.Texas));

    [Fact]
    public void Two_classes_together_or_no_file_at_all_are_protected_and_another_states_files_are_not_known()
    {
        var texas = StateProfile.Texas;
        Assert.Equal(LookupAnswerClass.Protected, LookupFiles.ClassOf([], texas));
        Assert.Equal(LookupAnswerClass.Protected, LookupFiles.ClassOf(["ncic.vehicle", "tx.vehicle-registration"], texas));
        Assert.Equal(LookupAnswerClass.NonRestricted, LookupFiles.ClassOf(["ncic.vehicle", "tcic.stolen-vehicle"], texas));
        Assert.Equal(LookupAnswerClass.Protected, LookupFiles.ClassOf(["tcic.stolen-vehicle"], StateProfile.FromConfigValue("OK")));
        Assert.Equal(LookupAnswerClass.NonRestricted, LookupFiles.ClassOf(["ncic.vehicle"], StateProfile.FromConfigValue("OK")));
    }
}
