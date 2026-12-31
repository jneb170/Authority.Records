using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.Tests.Nibrs;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// The list of filled-in answers past the type's own rows (roadmap 4.13, entry by type, E13 and E14; PR 9b). The rule the tests
/// hold: a listed answer is one nobody chose. It leaves the list only by the officer's own change; a change the report makes
/// by itself takes the listed value with it, so no answer is ever read as the officer's own because the server changed it.
/// </summary>
public sealed class IncidentFilledAnswerTests
{
    private static readonly IModificationContext Context = NibrsTestIncident.Context;
    private const FilledAnswerKind FromEntries = FilledAnswerKind.FromEntries;

    private static ILifecyclePolicy<Incident> Policy() =>
        new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>());

    /// <summary>A burglary and a theft, one victim of both, two offenders the victim is related to.</summary>
    private static (Incident Incident, IncidentOffense Burglary, IncidentOffense Theft, IncidentVictim Victim, IncidentOffender First, IncidentOffender Second) Report()
    {
        var incident = NibrsTestIncident.Create();
        var burglary = incident.AddOffense("220", NibrsTestIncident.Offense(methodOfEntry: "F"), Context);
        var theft = incident.AddOffense("23H", NibrsTestIncident.Offense(), Context);
        var first = incident.AddOffender(NibrsTestIncident.Offender(), Context);
        var second = incident.AddOffender(NibrsTestIncident.Offender(age: "40"), Context);
        var victim = incident.AddVictim(NibrsTestIncident.Person(["220", "23H"], relationships: [(1, "ST"), (2, "AQ")]), Context);
        return (incident, burglary, theft, victim, first, second);
    }

    private sealed class Reviewer : IModificationContext
    {
        public Guid UserId { get; } = Guid.NewGuid();
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }

    private static string? Listed(Incident incident, string answer, Guid entryId) => incident.FindFilledAnswer(answer, entryId)?.Value;

    // ---- What may be listed ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("7", "C")]
    [InlineData("9", "20")]
    [InlineData("11", "F")]
    [InlineData("offense", "220")]
    public void An_answer_on_an_offense_is_listed_where_the_report_holds_that_value(string answer, string value)
    {
        var r = Report();

        r.Incident.ListFilledAnswer(answer, r.Burglary.Id, value, FromEntries, Context);

        Assert.Equal(value, Listed(r.Incident, answer, r.Burglary.Id));
    }

    [Theory]
    [InlineData("24", "220,23H")]
    [InlineData("25", "I")]
    [InlineData("35", "01ST,02AQ")]
    public void An_answer_on_a_victim_is_listed_as_the_report_stores_it(string answer, string value)
    {
        var r = Report();

        r.Incident.ListFilledAnswer(answer, r.Victim.Id, value, FromEntries, Context);

        Assert.Equal(value, Listed(r.Incident, answer, r.Victim.Id));
    }

    [Fact]
    public void An_injury_and_a_weapon_are_listed_as_stored()
    {
        var incident = NibrsTestIncident.Create();
        var assault = incident.AddOffense("13A", NibrsTestIncident.Offense(weapons: ["11A", "40"]), Context);
        var victim = incident.AddVictim(NibrsTestIncident.Person(["13A"], injuries: ["M"]), Context);

        incident.ListFilledAnswer("13", assault.Id, "11A,40", FromEntries, Context);
        incident.ListFilledAnswer("33", victim.Id, "M", FromEntries, Context);
        incident.ListFilledAnswer("7", assault.Id, "C", FilledAnswerKind.FromType, Context);

        Assert.Equal(3, incident.FilledAnswers.Count);
    }

    [Fact]
    public void The_pages_word_alone_lists_nothing_a_value_the_report_does_not_hold_is_refused()
    {
        var r = Report();

        var refused = Assert.Throws<DomainException>(() => r.Incident.ListFilledAnswer("7", r.Burglary.Id, "A", FromEntries, Context));

        Assert.Equal(Incident.FilledAnswerDiffersCode, refused.Code);
        Assert.Empty(r.Incident.FilledAnswers);
    }

    [Theory]
    [InlineData("8A", "88")] // bias is always asked (E15)
    [InlineData("26", "30")] // a person's age, sex and race are copied from the name by the save, and nobody lists them
    [InlineData("27", "F")]
    [InlineData("28", "W")]
    [InlineData("31", "01")] // the circumstances are asked
    [InlineData("10", "1")]
    public void An_answer_that_is_always_asked_or_copied_from_the_name_is_never_listed(string answer, string value)
    {
        var r = Report();

        foreach (var entry in new[] { r.Burglary.Id, r.Victim.Id, r.Incident.Id })
            Assert.Equal(Incident.FilledAnswerNotFillableCode,
                Assert.Throws<DomainException>(() => r.Incident.ListFilledAnswer(answer, entry, value, FromEntries, Context)).Code);
    }

    [Fact]
    public void An_answer_is_listed_only_on_the_kind_of_entry_it_is_on()
    {
        var r = Report();

        // An offense's answer on a victim, a victim's on an offense, and one of either on the report: the report holds no such value.
        Assert.Throws<DomainException>(() => r.Incident.ListFilledAnswer("7", r.Victim.Id, "C", FromEntries, Context));
        Assert.Throws<DomainException>(() => r.Incident.ListFilledAnswer("25", r.Burglary.Id, "I", FromEntries, Context));
        Assert.Throws<DomainException>(() => r.Incident.ListFilledAnswer("7", r.Incident.Id, "C", FromEntries, Context));
        // And a numbered offender has nothing to list.
        Assert.Throws<DomainException>(() => r.Incident.ListFilledAnswer("36", r.First.Id, "01", FromEntries, Context));
        Assert.Empty(r.Incident.FilledAnswers);
    }

    [Fact]
    public void The_two_usual_answers_are_listed_only_as_usual_and_only_with_their_one_value()
    {
        var incident = NibrsTestIncident.Create();
        var theft = incident.AddOffense("23H", NibrsTestIncident.Offense(), Context);
        var unknown = incident.AddUnknownOffender(Context);
        incident.SetCargoTheft(false, Context);

        incident.ListFilledAnswer("2A", incident.Id, "N", FilledAnswerKind.Usual, Context);
        incident.ListFilledAnswer("8", theft.Id, "N", FilledAnswerKind.Usual, Context);
        incident.ListFilledAnswer("36", unknown.Id, "00", FromEntries, Context);

        Assert.Equal(3, incident.FilledAnswers.Count);
        Assert.Throws<DomainException>(() => incident.ListFilledAnswer("2A", incident.Id, "N", FromEntries, Context));
        Assert.Throws<DomainException>(() => incident.ListFilledAnswer("8", theft.Id, "N", FilledAnswerKind.FromType, Context));
        // No other answer is ever a usual one (E16).
        Assert.Throws<DomainException>(() => incident.ListFilledAnswer("9", theft.Id, "20", FilledAnswerKind.Usual, Context));
    }

    [Fact]
    public void A_cargo_theft_is_never_a_filled_in_answer()
    {
        var incident = NibrsTestIncident.Create();
        incident.SetCargoTheft(true, Context);

        Assert.Equal(Incident.FilledAnswerNotFillableCode,
            Assert.Throws<DomainException>(() => incident.ListFilledAnswer("2A", incident.Id, "Y", FilledAnswerKind.Usual, Context)).Code);
    }

    [Fact]
    public void Not_suspected_of_using_is_a_usual_answer_only_where_nobody_saw_anyone()
    {
        var r = Report(); // two numbered offenders: someone was seen, so the question is asked

        Assert.Equal(Incident.FilledAnswerNotFillableCode,
            Assert.Throws<DomainException>(() => r.Incident.ListFilledAnswer("8", r.Theft.Id, "N", FilledAnswerKind.Usual, Context)).Code);
    }

    [Fact]
    public void Not_a_cargo_theft_is_a_usual_answer_only_beside_an_offense_that_asks_it()
    {
        var incident = NibrsTestIncident.Create();
        incident.AddOffense("13B", NibrsTestIncident.Offense(), Context);
        incident.SetCargoTheft(false, Context);

        Assert.Equal(Incident.FilledAnswerNotFillableCode,
            Assert.Throws<DomainException>(() => incident.ListFilledAnswer("2A", incident.Id, "N", FilledAnswerKind.Usual, Context)).Code);

        incident.AddOffense("23H", NibrsTestIncident.Offense(), Context);
        incident.ListFilledAnswer("2A", incident.Id, "N", FilledAnswerKind.Usual, Context);
        Assert.Single(incident.FilledAnswers);
    }

    [Fact]
    public void A_charge_is_not_listed_through_the_reports_own_check()
    {
        var r = Report();

        Assert.Throws<DomainException>(() =>
            r.Incident.ListFilledAnswer(IncidentFilledAnswer.Charge, Guid.NewGuid(), Guid.NewGuid().ToString("N"), FilledAnswerKind.FromType, Context));
    }

    [Fact]
    public void Every_row_of_the_table_names_an_answer_the_list_accepts()
    {
        foreach (var rule in FilledAnswerRules.All)
        {
            Assert.NotEmpty(rule.Kinds);
            Assert.Same(rule, FilledAnswerRules.Find(rule.Answer));
        }
        Assert.Null(FilledAnswerRules.Find("8A"));
        Assert.Equal(FilledAnswerRules.All.Count, FilledAnswerRules.All.Select(r => r.Answer).Distinct().Count());
    }

    // ---- The officer's own change -----------------------------------------------------------------------------------------------

    [Fact]
    public void An_answer_the_officer_changes_leaves_the_list_and_one_the_save_left_alone_stays()
    {
        var r = Report();
        r.Incident.ListFilledAnswer("7", r.Burglary.Id, "C", FromEntries, Context);
        r.Incident.ListFilledAnswer("9", r.Burglary.Id, "20", FromEntries, Context);

        r.Incident.UpdateOffense(r.Burglary.Id, "220", NibrsTestIncident.Offense(attemptedCompleted: "A", methodOfEntry: "F"), Context);

        Assert.Null(Listed(r.Incident, "7", r.Burglary.Id));
        Assert.Equal("20", Listed(r.Incident, "9", r.Burglary.Id));
    }

    [Fact]
    public void The_officers_change_of_a_victim_takes_only_the_changed_answers_off_the_list()
    {
        var r = Report();
        r.Incident.ListFilledAnswer("24", r.Victim.Id, "220,23H", FromEntries, Context);
        r.Incident.ListFilledAnswer("25", r.Victim.Id, "I", FromEntries, Context);

        r.Incident.UpdateVictim(r.Victim.Id, NibrsTestIncident.Person(["220"], relationships: [(1, "ST"), (2, "AQ")]), Context);

        Assert.Null(Listed(r.Incident, "24", r.Victim.Id));
        Assert.Equal("I", Listed(r.Incident, "25", r.Victim.Id));
    }

    /// <summary>A code unticked and ticked again comes back last. The officer's save changed no answer, so none became theirs.</summary>
    [Fact]
    public void The_same_codes_in_another_order_are_the_same_answer()
    {
        var r = Report();
        r.Incident.ListFilledAnswer("24", r.Victim.Id, "23H,220", FromEntries, Context);
        Assert.Equal("220,23H", Listed(r.Incident, "24", r.Victim.Id)); // listed as the report stores it

        r.Incident.UpdateVictim(r.Victim.Id, r.Victim.Details with { OffenseCodes = ["23H", "220"] }, Context);

        Assert.Equal("23H,220", r.Victim.OffenseCodes);
        Assert.Equal("23H,220", Listed(r.Incident, "24", r.Victim.Id));
        Assert.Equal(FilledAnswerFollowOutcome.Followed, r.Incident.FollowFilledAnswer("24", r.Victim.Id, "220", Context).Outcome);
    }

    [Fact]
    public void The_officers_own_property_answer_and_cargo_answer_leave_the_list()
    {
        var incident = NibrsTestIncident.Create();
        var theft = incident.AddOffense("23H", NibrsTestIncident.Offense(attemptedCompleted: "A"), Context);
        incident.SetOffensePropertyLoss(theft.Id, "1", null, Context);
        incident.SetCargoTheft(false, Context);
        incident.ListFilledAnswer("14", theft.Id, "1", FromEntries, Context);
        incident.ListFilledAnswer("2A", incident.Id, "N", FilledAnswerKind.Usual, Context);

        // Saved again as it is: nothing changed, so both stay listed.
        incident.SetOffensePropertyLoss(theft.Id, "1", null, Context);
        incident.SetCargoTheft(false, Context);
        Assert.Equal(2, incident.FilledAnswers.Count);

        incident.SetOffensePropertyLoss(theft.Id, "8", null, Context);
        incident.SetCargoTheft(true, Context);

        Assert.Empty(incident.FilledAnswers);
    }

    [Fact]
    public void A_property_answer_the_officers_drug_types_stand_beside_is_kept_and_stays_listed()
    {
        var incident = NibrsTestIncident.Create();
        var drugs = incident.AddOffense("35A", NibrsTestIncident.Offense(), Context);
        incident.SetOffensePropertyLoss(drugs.Id, "1", null, Context);
        incident.ListFilledAnswer("14", drugs.Id, "1", FromEntries, Context);
        // The officer says which drugs were not seized: the answer of None is still the one filled in.
        incident.SetOffensePropertyLoss(drugs.Id, "1", ["E"], Context);
        var version = incident.ContentVersion;

        // A drug seized after all, and one whose loss is not known: neither erases what the officer entered.
        foreach (var next in new[] { null, "8" })
            Assert.Equal(FilledAnswerFollowOutcome.Kept, incident.FollowFilledAnswer("14", drugs.Id, next, Context).Outcome);

        Assert.Equal(("1", "E"), (drugs.PropertyLoss, drugs.DrugTypesNotSeized));
        Assert.Equal("1", Listed(incident, "14", drugs.Id));
        Assert.Equal(version, incident.ContentVersion);

        incident.SetOffensePropertyLoss(drugs.Id, "1", null, Context);
        Assert.Equal(FilledAnswerFollowOutcome.Followed, incident.FollowFilledAnswer("14", drugs.Id, null, Context).Outcome);
        Assert.Null(drugs.PropertyLoss);
    }

    // ---- The trap: a change the report makes by itself ---------------------------------------------------------------------------

    [Fact]
    public void An_offense_that_is_removed_takes_the_listed_connection_with_it_and_the_answer_stays_listed()
    {
        var r = Report();
        r.Incident.ListFilledAnswer("24", r.Victim.Id, "220,23H", FromEntries, Context);

        r.Incident.RemoveOffense(r.Theft.Id, Context);

        // Nobody chose "220" alone: it is still a filled-in answer, with the value it now has.
        Assert.Equal("220", r.Victim.OffenseCodes);
        Assert.Equal("220", Listed(r.Incident, "24", r.Victim.Id));
    }

    [Fact]
    public void The_last_offense_removed_leaves_no_connection_and_no_row()
    {
        var r = Report();
        r.Incident.ListFilledAnswer("24", r.Victim.Id, "220,23H", FromEntries, Context);

        r.Incident.RemoveOffense(r.Theft.Id, Context);
        r.Incident.RemoveOffense(r.Burglary.Id, Context);

        Assert.Equal(string.Empty, r.Victim.OffenseCodes);
        Assert.Empty(r.Incident.FilledAnswers);
    }

    [Fact]
    public void An_offense_that_is_reclassified_moves_the_listed_connection_to_the_new_code()
    {
        var r = Report();
        r.Incident.ListFilledAnswer("24", r.Victim.Id, "220,23H", FromEntries, Context);

        r.Incident.UpdateOffense(r.Theft.Id, "23D", NibrsTestIncident.Offense(), Context);

        Assert.Equal("220,23D", Listed(r.Incident, "24", r.Victim.Id));
    }

    [Fact]
    public void An_offender_that_is_removed_takes_the_listed_relationship_with_it_and_the_answer_stays_listed()
    {
        var r = Report();
        r.Incident.ListFilledAnswer("35", r.Victim.Id, "01ST,02AQ", FromEntries, Context);

        r.Incident.RemoveOffender(r.First.Id, Context);

        Assert.Equal("02AQ", r.Victim.Relationships);
        Assert.Equal("02AQ", Listed(r.Incident, "35", r.Victim.Id));
    }

    [Fact]
    public void A_change_of_type_moves_the_listed_connection_to_the_offense_put_on_in_its_place()
    {
        var jurisdiction = Guid.NewGuid();
        var agency = Guid.NewGuid();
        ReportEntryType Type(string pattern) => ReportEntryType.Create(jurisdiction, agency, $"own-{Guid.NewGuid():N}"[..12],
            EntryTypeContent.Of($"A {pattern} type", null, null, pattern, null, null, true), 0, [], true);
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = jurisdiction,
            AgencyId = agency,
            Details = new IncidentDetails { IncidentNum = "26-000901", LocalNum = "", Description = "Test", CFSNum = "" },
            EntryType = Type(EntryPatterns.Vandalism),
        });
        var vandalism = incident.AddOffense("290", new IncidentOffenseDetails(), Context);
        incident.NoteFilledAnswer(IncidentFilledAnswer.Offense, vandalism.Id, "290", FilledAnswerKind.FromType, Context);
        var victim = incident.AddVictim(NibrsTestIncident.Person(["290"]), Context);
        incident.ListFilledAnswer("24", victim.Id, "290", FromEntries, Context);

        incident.ChangeEntryType(Type(EntryPatterns.Burglary), [vandalism.Id], ["220"], incident.ContentVersion, Context);

        Assert.Equal("220", victim.OffenseCodes);
        Assert.Equal("220", Listed(incident, "24", victim.Id));
    }

    [Fact]
    public void A_listed_value_the_report_no_longer_holds_is_still_listed_and_never_the_officers_own()
    {
        // Nothing in the application leaves such a row. Were there one, it must not read as the officer's.
        var r = Report();
        r.Incident.NoteFilledAnswer("35", r.Victim.Id, "01ST,02AQ,03AQ", FromEntries, Context);

        r.Incident.RemoveOffender(r.Second.Id, Context);

        // Not moved, since it did not hold the answer's value, and not taken off: it reads as filled in until someone checks it.
        Assert.Equal("01ST,02AQ,03AQ", Listed(r.Incident, "35", r.Victim.Id));
    }

    // ---- An untouched answer follows -------------------------------------------------------------------------------------------

    [Fact]
    public void An_untouched_answer_follows_and_the_listed_value_goes_with_it()
    {
        var incident = NibrsTestIncident.Create();
        var theft = incident.AddOffense("23H", NibrsTestIncident.Offense(attemptedCompleted: "A"), Context);
        incident.SetOffensePropertyLoss(theft.Id, "1", null, Context);
        incident.ListFilledAnswer("7", theft.Id, "A", FromEntries, Context);
        incident.ListFilledAnswer("14", theft.Id, "1", FromEntries, Context);

        // An item was added to a report filled in as "nothing taken": attempted becomes completed, and loss None goes.
        var completed = incident.FollowFilledAnswer("7", theft.Id, "C", Context);
        var loss = incident.FollowFilledAnswer("14", theft.Id, null, Context);

        Assert.Equal((FilledAnswerFollowOutcome.Followed, "A", "C"), (completed.Outcome, completed.Was, completed.Now));
        Assert.Equal((FilledAnswerFollowOutcome.Followed, "1", null), (loss.Outcome, loss.Was, loss.Now));
        Assert.Equal(("C", null), (theft.AttemptedCompleted, theft.PropertyLoss));
        Assert.Equal("C", Listed(incident, "7", theft.Id));
        Assert.Null(incident.FindFilledAnswer("14", theft.Id));
    }

    [Fact]
    public void An_answer_the_officer_changed_is_never_followed()
    {
        var r = Report();
        r.Incident.ListFilledAnswer("7", r.Burglary.Id, "C", FromEntries, Context);
        r.Incident.UpdateOffense(r.Burglary.Id, "220", NibrsTestIncident.Offense(attemptedCompleted: "A", methodOfEntry: "F"), Context);

        var followed = r.Incident.FollowFilledAnswer("7", r.Burglary.Id, "C", Context);

        Assert.Equal(FilledAnswerFollowOutcome.NotListed, followed.Outcome);
        Assert.Equal("A", r.Burglary.AttemptedCompleted);
    }

    [Fact]
    public void A_listed_answer_that_no_longer_holds_the_listed_value_is_not_followed_and_stays_listed()
    {
        var r = Report();
        r.Incident.NoteFilledAnswer("9", r.Burglary.Id, "14", FromEntries, Context);

        var followed = r.Incident.FollowFilledAnswer("9", r.Burglary.Id, "13", Context);

        Assert.Equal(FilledAnswerFollowOutcome.Differs, followed.Outcome);
        Assert.Equal("20", r.Burglary.LocationType);
        Assert.Equal("14", Listed(r.Incident, "9", r.Burglary.Id));
    }

    [Fact]
    public void The_cargo_answer_goes_with_the_last_offense_that_asks_it()
    {
        var incident = NibrsTestIncident.Create();
        incident.AddOffense("23H", NibrsTestIncident.Offense(), Context);
        incident.SetCargoTheft(false, Context);
        incident.ListFilledAnswer("2A", incident.Id, "N", FilledAnswerKind.Usual, Context);

        var followed = incident.FollowFilledAnswer("2A", incident.Id, null, Context);

        Assert.Equal(FilledAnswerFollowOutcome.Followed, followed.Outcome);
        Assert.Null(incident.CargoTheft);
        Assert.Empty(incident.FilledAnswers);
        // And it never follows to "a cargo theft".
        incident.SetCargoTheft(false, Context);
        incident.ListFilledAnswer("2A", incident.Id, "N", FilledAnswerKind.Usual, Context);
        Assert.Throws<DomainException>(() => incident.FollowFilledAnswer("2A", incident.Id, "Y", Context));
    }

    [Fact]
    public void A_victims_untouched_connection_follows_and_is_checked_as_the_editor_checks_it()
    {
        var r = Report();
        r.Incident.ListFilledAnswer("24", r.Victim.Id, "220,23H", FromEntries, Context);

        Assert.Throws<DomainException>(() => r.Incident.FollowFilledAnswer("24", r.Victim.Id, "220,13A", Context)); // 13A is not on the report
        var followed = r.Incident.FollowFilledAnswer("24", r.Victim.Id, "220", Context);

        Assert.Equal(FilledAnswerFollowOutcome.Followed, followed.Outcome);
        Assert.Equal("220", Listed(r.Incident, "24", r.Victim.Id));
    }

    [Fact]
    public void A_victims_untouched_injury_goes_and_one_the_officer_chose_stays()
    {
        var incident = NibrsTestIncident.Create();
        incident.AddOffense("13B", NibrsTestIncident.Offense(), Context);
        var victim = incident.AddVictim(NibrsTestIncident.Person(["13B"]) with { Injuries = ["M"] }, Context);
        incident.ListFilledAnswer("33", victim.Id, "M", FromEntries, Context);

        Assert.Equal(FilledAnswerFollowOutcome.Followed, incident.FollowFilledAnswer("33", victim.Id, null, Context).Outcome);
        Assert.Empty(victim.InjuryCodes);
        Assert.Empty(incident.FilledAnswers);

        incident.UpdateVictim(victim.Id, victim.Details with { Injuries = ["B"] }, Context);
        Assert.Equal(FilledAnswerFollowOutcome.NotListed, incident.FollowFilledAnswer("33", victim.Id, null, Context).Outcome);
        Assert.Equal(["B"], victim.InjuryCodes);
    }

    [Fact]
    public void A_value_no_editor_would_take_is_refused_and_nothing_changes()
    {
        var r = Report();
        r.Incident.ListFilledAnswer("7", r.Burglary.Id, "C", FromEntries, Context);
        r.Incident.ListFilledAnswer("35", r.Victim.Id, "01ST,02AQ", FromEntries, Context);

        Assert.Throws<DomainException>(() => r.Incident.FollowFilledAnswer("7", r.Burglary.Id, "Z", Context));
        Assert.Throws<DomainException>(() => r.Incident.FollowFilledAnswer("35", r.Victim.Id, "X", Context));
        Assert.Throws<DomainException>(() => r.Incident.FollowFilledAnswer("offense", r.Burglary.Id, "23H", Context));
        Assert.Throws<DomainException>(() => r.Incident.FollowFilledAnswer("8A", r.Burglary.Id, "88", Context));

        Assert.Equal("C", r.Burglary.AttemptedCompleted);
        Assert.Equal("01ST,02AQ", r.Victim.Relationships);
    }

    // ---- The check (E14) ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void Submitting_for_review_records_who_checked_the_filled_in_answers_and_when()
    {
        var r = Report();
        r.Incident.ListFilledAnswer("7", r.Burglary.Id, "C", FromEntries, Context);
        Assert.Null(r.Incident.StateAnswersCheckedOnUtc);

        r.Incident.SubmitForReview(Context, 0, 0, TimeSpan.FromMinutes(15));

        Assert.NotNull(r.Incident.StateAnswersCheckedOnUtc);
        Assert.Equal(Context.UserId, r.Incident.StateAnswersCheckedByUserId);
    }

    [Fact]
    public void Opening_a_draft_records_the_check_where_there_is_no_submit()
    {
        var r = Report();
        r.Incident.ListFilledAnswer("7", r.Burglary.Id, "C", FromEntries, Context);

        r.Incident.Open(Context, Policy());

        Assert.NotNull(r.Incident.StateAnswersCheckedOnUtc);
        Assert.Equal(Context.UserId, r.Incident.StateAnswersCheckedByUserId);
    }

    [Fact]
    public void A_report_with_no_filled_in_answer_records_no_check()
    {
        var r = Report();

        r.Incident.SubmitForReview(Context, 0, 0, TimeSpan.FromMinutes(15));

        Assert.Null(r.Incident.StateAnswersCheckedOnUtc);
        Assert.Null(r.Incident.StateAnswersCheckedByUserId);
    }

    /// <summary>A draft that was submitted, so its check is recorded, and returned.</summary>
    private static (Incident Incident, IncidentOffense Burglary, IncidentOffense Theft, IncidentVictim Victim, IncidentOffender First, IncidentOffender Second) Returned(
        params (string Answer, string Value)[] ofVictim)
    {
        var r = Report();
        foreach (var (answer, value) in ofVictim)
            r.Incident.ListFilledAnswer(answer, r.Victim.Id, value, FromEntries, Context);
        var review = r.Incident.SubmitForReview(Context, 0, 0, TimeSpan.FromMinutes(15));
        r.Incident.ReturnReport(review.Id, new Reviewer(), [Context.UserId], "Look at the offenses.");
        Assert.Equal(Context.UserId, r.Incident.StateAnswersCheckedByUserId);
        return r;
    }

    [Theory]
    [InlineData("an offense removed")]
    [InlineData("an offense reclassified")]
    [InlineData("an offender removed")]
    [InlineData("the type changed")]
    public void A_listed_answer_the_report_changes_on_a_draft_is_one_nobody_has_checked(string change)
    {
        var r = Returned(("24", "220,23H"), ("35", "01ST,02AQ"));
        if (change == "the type changed")
            r.Incident.NoteFilledAnswer(IncidentFilledAnswer.Offense, r.Theft.Id, "23H", FilledAnswerKind.FromType, Context);
        var checkedAgain = r.Incident.SubmitForReview(Context, 0, 0, TimeSpan.FromMinutes(15));
        r.Incident.ReturnReport(checkedAgain.Id, new Reviewer(), [Context.UserId], "Look again.");

        switch (change)
        {
            case "an offense removed": r.Incident.RemoveOffense(r.Theft.Id, Context); break;
            case "an offense reclassified": r.Incident.UpdateOffense(r.Theft.Id, "23D", NibrsTestIncident.Offense(), Context); break;
            case "an offender removed": r.Incident.RemoveOffender(r.Second.Id, Context); break;
            // A type that files no offense: the old type's goes and nothing is put on, so nothing is listed anew either.
            default:
                var information = ReportEntryType.Create(r.Incident.JurisdictionId, r.Incident.AgencyId, "own-information",
                    EntryTypeContent.Of("Information only", null, null, EntryPatterns.Information, null, null, true), 0, [], true);
                r.Incident.ChangeEntryType(information, [r.Theft.Id], [], r.Incident.ContentVersion, Context);
                break;
        }

        Assert.Null(r.Incident.StateAnswersCheckedOnUtc);
        Assert.Null(r.Incident.StateAnswersCheckedByUserId);
    }

    [Fact]
    public void A_report_submitted_again_was_checked_by_whoever_submits_it_now()
    {
        var r = Returned(("24", "220,23H"));
        var second = new Reviewer();

        r.Incident.SubmitForReview(second, 0, 0, TimeSpan.FromMinutes(15));

        Assert.Equal(second.UserId, r.Incident.StateAnswersCheckedByUserId);
    }

    [Fact]
    public void A_report_submitted_again_with_no_filled_in_answer_left_carries_no_check()
    {
        var r = Returned(("25", "I"));
        r.Incident.UpdateVictim(r.Victim.Id, r.Victim.Details with { VictimType = "U" }, Context); // the officer's own now
        Assert.Empty(r.Incident.FilledAnswers);

        r.Incident.SubmitForReview(new Reviewer(), 0, 0, TimeSpan.FromMinutes(15));

        Assert.Null(r.Incident.StateAnswersCheckedOnUtc);
        Assert.Null(r.Incident.StateAnswersCheckedByUserId);
    }

    /// <summary>Where no report is reviewed the open is the only check, and nothing after it could record another: it stays, with its time.</summary>
    [Fact]
    public void Past_Draft_a_listed_answer_the_report_changes_leaves_the_record_of_the_check()
    {
        var r = Report();
        r.Incident.ListFilledAnswer("24", r.Victim.Id, "220,23H", FromEntries, Context);
        r.Incident.Open(Context, Policy());
        r.Incident.AcquireLock(Context, TimeSpan.FromMinutes(15));

        r.Incident.RemoveOffense(r.Theft.Id, Context);

        Assert.Equal("220", Listed(r.Incident, "24", r.Victim.Id));
        Assert.Equal(Context.UserId, r.Incident.StateAnswersCheckedByUserId);
    }

    /// <summary>
    /// A follow is a change under an editor that is open: the version it moves is what refuses that editor's save, which would make the
    /// old filled-in value the officer's own. The record of the check moves none, so it refuses nobody's.
    /// </summary>
    [Fact]
    public void A_follow_moves_the_reports_version_and_the_record_of_the_check_does_not()
    {
        var r = Report();
        r.Incident.ListFilledAnswer("7", r.Burglary.Id, "C", FromEntries, Context);
        var read = r.Incident.ContentVersion;

        r.Incident.FollowFilledAnswer("7", r.Burglary.Id, "C", Context); // nothing to change
        Assert.Equal(read, r.Incident.ContentVersion);
        r.Incident.FollowFilledAnswer("7", r.Burglary.Id, "A", Context);

        Assert.Throws<RecordVersionConflictException>(() => r.Incident.EnsureSegmentVersion(read, Context));
        Assert.True(r.Incident.IsSavedSeparately(nameof(Incident.StateAnswersCheckedOnUtc)));
        Assert.True(r.Incident.IsSavedSeparately(nameof(Incident.StateAnswersCheckedByUserId)));
    }

    [Fact]
    public void A_followed_answer_is_one_nobody_has_checked()
    {
        var incident = NibrsTestIncident.Create();
        var theft = incident.AddOffense("23H", NibrsTestIncident.Offense(attemptedCompleted: "A"), Context);
        incident.ListFilledAnswer("7", theft.Id, "A", FromEntries, Context);
        var review = incident.SubmitForReview(Context, 0, 0, TimeSpan.FromMinutes(15));
        incident.ReturnReport(review.Id, new Reviewer(), [Context.UserId], "Check the offense.");
        Assert.NotNull(incident.StateAnswersCheckedOnUtc);

        incident.FollowFilledAnswer("7", theft.Id, "C", Context);

        Assert.Null(incident.StateAnswersCheckedOnUtc);
        Assert.Null(incident.StateAnswersCheckedByUserId);
    }
}
