using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.Tests.Nibrs;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// The type a report began from and its list of filled-in answers (roadmap 4.13, entry by type, E5, E10 and E13): an answer the
/// officer chose or changed is theirs, and a change of type never removes it.
/// </summary>
public sealed class IncidentEntryTypeTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly IModificationContext Context = NibrsTestIncident.Context;

    private static ReportEntryType Type(string pattern, string? kind = null, bool active = true, Guid? agency = null) =>
        ReportEntryType.Create(Jurisdiction, agency ?? Agency, $"own-{Guid.NewGuid():N}"[..12],
            EntryTypeContent.Of($"A {pattern} type", null, null, pattern, kind, null, true), 0, [], active);

    private static Incident Draft(ReportEntryType? from = null) =>
        new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Jurisdiction,
            AgencyId = Agency,
            Details = new IncidentDetails { IncidentNum = "26-000900", LocalNum = "", Description = "Test", CFSNum = "" },
            EntryType = from,
        });

    [Fact]
    public void A_report_keeps_the_type_it_began_from_and_its_pattern()
    {
        var type = Type(EntryPatterns.Vandalism);

        var incident = Draft(type);

        Assert.Equal((type.Id, EntryPatterns.Vandalism), (incident.EntryTypeId, incident.EntryPattern));
        Assert.Empty(incident.FilledAnswers);
        // The four columns the save of a whole report and the check write are empty until they do.
        Assert.Null(incident.StartKey);
        Assert.Null(incident.StartDigest);
        Assert.Null(incident.StateAnswersCheckedOnUtc);
        Assert.Null(incident.StateAnswersCheckedByUserId);
        Assert.Null(Draft().EntryTypeId);
    }

    [Fact]
    public void A_report_saved_by_one_request_keeps_its_key_and_digest_and_neither_is_ever_replaced()
    {
        var incident = Draft();
        var key = Guid.NewGuid();
        var digest = new string('A', Incident.MaxStartDigestLength);

        incident.StartedBy(key, digest);

        Assert.Equal((key, digest), (incident.StartKey, incident.StartDigest));
        Assert.Throws<InvalidOperationException>(() => incident.StartedBy(Guid.NewGuid(), "B"));
        Assert.Throws<InvalidOperationException>(() => incident.StartedBy(key, digest));
        Assert.Equal((key, digest), (incident.StartKey, incident.StartDigest));
    }

    [Theory]
    [InlineData(false, "A")]
    [InlineData(true, "")]
    [InlineData(true, " ")]
    [InlineData(true, null)]
    [InlineData(true, "too long")]
    public void A_start_key_that_is_empty_or_a_digest_that_does_not_fit_is_refused_and_nothing_is_kept(bool hasKey, string? digest)
    {
        var incident = Draft();
        if (digest == "too long")
            digest = new string('A', Incident.MaxStartDigestLength + 1);

        Assert.Throws<ArgumentException>(() => incident.StartedBy(hasKey ? Guid.NewGuid() : Guid.Empty, digest!));

        Assert.Null(incident.StartKey);
        Assert.Null(incident.StartDigest);
    }

    [Fact]
    public void A_report_begins_from_no_type_that_is_off_or_another_agencys()
    {
        Assert.Equal(Incident.EntryTypeOffCode, Assert.Throws<DomainException>(() => Draft(Type(EntryPatterns.Theft, active: false))).Code);
        Assert.Equal("incident.entry-type.other-agency",
            Assert.Throws<DomainException>(() => Draft(Type(EntryPatterns.Theft, agency: Guid.NewGuid()))).Code);
    }

    [Fact]
    public void Changing_the_type_removes_only_what_the_old_type_put_on_and_nobody_changed()
    {
        var incident = Draft(Type(EntryPatterns.Theft));
        // Put on by the type and untouched; put on by the type and changed since; the officer's own.
        var untouched = incident.AddOffense("23C", new IncidentOffenseDetails(), Context);
        incident.NoteFilledAnswer(IncidentFilledAnswer.Offense, untouched.Id, "23C", FilledAnswerKind.FromType, Context);
        var changed = incident.AddOffense("23D", new IncidentOffenseDetails(), Context);
        incident.NoteFilledAnswer(IncidentFilledAnswer.Offense, changed.Id, "23D", FilledAnswerKind.FromType, Context);
        incident.UpdateOffense(changed.Id, "23H", new IncidentOffenseDetails(), Context);
        var own = incident.AddOffense("290", new IncidentOffenseDetails(), Context);
        var version = incident.ContentVersion;
        var vandalism = Type(EntryPatterns.Vandalism);

        var change = incident.ChangeEntryType(vandalism, [untouched.Id, changed.Id, own.Id, Guid.NewGuid()], ["290"], version, Context);

        Assert.Equal([untouched.Id], change.RemovedOffenseIds);
        Assert.Equal([changed.Id, own.Id], change.KeptOffenseIds);
        // The report already has a 290, the officer's own: it is not added a second time, and it is not listed as filled in.
        Assert.Empty(change.AddedOffenses);
        Assert.Equal(["290"], change.AlreadyReportedCodes);
        Assert.Equal(["23H", "290"], incident.Offenses.Select(o => o.OffenseCode).Order());
        Assert.Empty(incident.FilledAnswers);
        Assert.Equal((vandalism.Id, EntryPatterns.Vandalism), (incident.EntryTypeId, incident.EntryPattern));
        Assert.NotEqual(version, incident.ContentVersion);
    }

    [Fact]
    public void The_officers_answers_on_a_replaced_offense_go_to_the_new_one_and_a_filled_in_answer_does_not()
    {
        var incident = Draft(Type(EntryPatterns.VehicleBurglary));
        var old = incident.AddOffense("23F", new IncidentOffenseDetails(), Context);
        incident.NoteFilledAnswer(IncidentFilledAnswer.Offense, old.Id, "23F", FilledAnswerKind.FromType, Context);
        // The entry page filled in where it happened and that it was completed; the officer then said it was an attempt,
        // and answered the two questions that are always asked.
        incident.NoteFilledAnswer("9", old.Id, "20", FilledAnswerKind.FromEntries, Context);
        incident.NoteFilledAnswer("7", old.Id, "C", FilledAnswerKind.FromEntries, Context);
        incident.UpdateOffense(old.Id, "23F", new IncidentOffenseDetails
        {
            AttemptedCompleted = "A", LocationType = "20", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"],
        }, Context);

        var change = incident.ChangeEntryType(Type(EntryPatterns.Burglary), [old.Id], ["220"], incident.ContentVersion, Context);

        var added = Assert.Single(change.AddedOffenses);
        Assert.Equal([old.Id], change.RemovedOffenseIds);
        Assert.Equal(("A", "N", "88"), (added.AttemptedCompleted, added.OffenderSuspectedOfUsing, added.BiasMotivations));
        // Where it happened was the entry page's answer, still as filled in: it is not the officer's, and it is not carried as theirs.
        Assert.Null(added.LocationType);
        // The carried answers are the officer's own: only the new offense itself is listed, as put on by the type.
        var listed = Assert.Single(incident.FilledAnswers);
        Assert.Equal((IncidentFilledAnswer.Offense, added.Id, "220"), (listed.Answer, listed.EntryId, listed.Value));
        // Listing it leaves the report unchecked.
        Assert.Null(incident.StateAnswersCheckedOnUtc);
    }

    [Fact]
    public void An_answer_the_new_offense_does_not_ask_is_left_behind()
    {
        var incident = Draft(Type(EntryPatterns.Burglary));
        var burglary = incident.AddOffense("220", new IncidentOffenseDetails
        {
            AttemptedCompleted = "A", LocationType = "14", PremisesEntered = 3, MethodOfEntry = "F", BiasMotivations = ["88"],
        }, Context);
        incident.NoteFilledAnswer(IncidentFilledAnswer.Offense, burglary.Id, "220", FilledAnswerKind.FromType, Context);
        incident.SetOffensePropertyLoss(burglary.Id, NibrsCodes.LossNone, null, Context);

        var vandalism = Assert.Single(
            incident.ChangeEntryType(Type(EntryPatterns.Vandalism), [burglary.Id], ["290"], incident.ContentVersion, Context).AddedOffenses);

        // Vandalism asks whether it was completed, where, the bias and the property; it has no way in and no rooms entered.
        Assert.Equal(("A", "14", "88", NibrsCodes.LossNone), (vandalism.AttemptedCompleted, vandalism.LocationType, vandalism.BiasMotivations, vandalism.PropertyLoss));
        Assert.Null(vandalism.MethodOfEntry);
        Assert.Null(vandalism.PremisesEntered);

        // An assault is always completed and reports no property: neither answer is carried to it.
        var assault = Assert.Single(
            incident.ChangeEntryType(Type(EntryPatterns.Assault), [vandalism.Id], ["13B"], incident.ContentVersion, Context).AddedOffenses);
        Assert.Null(assault.AttemptedCompleted);
        Assert.Null(assault.PropertyLoss);
        Assert.Equal(("14", "88"), (assault.LocationType, assault.BiasMotivations));
    }

    [Fact]
    public void What_of_the_officers_no_offense_took_over_is_named_by_its_data_element()
    {
        var incident = Draft(Type(EntryPatterns.Burglary));
        var burglary = incident.AddOffense("220", new IncidentOffenseDetails
        {
            AttemptedCompleted = "C", LocationType = "14", PremisesEntered = 3, MethodOfEntry = "F", BiasMotivations = ["88"],
        }, Context);
        incident.NoteFilledAnswer(IncidentFilledAnswer.Offense, burglary.Id, "220", FilledAnswerKind.FromType, Context);
        // Where it happened is still the entry page's own answer: it is not the officer's, so it is not told as lost.
        incident.NoteFilledAnswer("9", burglary.Id, "14", FilledAnswerKind.FromEntries, Context);
        incident.AddVictim(NibrsTestIncident.NonPerson("B", "220"), Context);

        var change = incident.ChangeEntryType(Type(EntryPatterns.Vandalism), [burglary.Id], ["290"], incident.ContentVersion, Context);

        // Vandalism asks neither how many rooms (10) nor the way in (11).
        var left = Assert.Single(change.AnswersLeftBehind);
        Assert.Equal((burglary.Id, "220"), (left.OffenseId, left.OffenseCode));
        Assert.Equal(["10", "11"], left.Elements);

        // With no offense in its place, every one of the officer's answers goes, and so does the victim's connection (24).
        var vandalism = Assert.Single(change.AddedOffenses);
        change = incident.ChangeEntryType(Type(EntryPatterns.WelfareCheck), [vandalism.Id], [], incident.ContentVersion, Context);
        left = Assert.Single(change.AnswersLeftBehind);
        Assert.Equal((vandalism.Id, "290"), (left.OffenseId, left.OffenseCode));
        Assert.Equal(["7", "8A", "24"], left.Elements);
        Assert.Empty(Assert.Single(incident.Victims).OffenseCodeList);

        // And a change that takes nothing off leaves nothing behind.
        Assert.Empty(incident.ChangeEntryType(Type(EntryPatterns.Burglary), [], ["220"], incident.ContentVersion, Context).AnswersLeftBehind);
    }

    [Fact]
    public void A_victim_of_a_replaced_offense_is_connected_to_the_one_in_its_place()
    {
        var incident = Draft(Type(EntryPatterns.Theft));
        var theft = incident.AddOffense("23D", new IncidentOffenseDetails(), Context);
        incident.NoteFilledAnswer(IncidentFilledAnswer.Offense, theft.Id, "23D", FilledAnswerKind.FromType, Context);
        incident.AddOffense("290", new IncidentOffenseDetails(), Context);
        var both = incident.AddVictim(NibrsTestIncident.Person(["23D", "290"]), Context);
        var other = incident.AddVictim(NibrsTestIncident.Person(["290"]), Context);

        var change = incident.ChangeEntryType(Type(EntryPatterns.Burglary), [theft.Id], ["220"], incident.ContentVersion, Context);

        Assert.Equal(["220", "290"], both.OffenseCodeList.Order());
        // Somebody who was no victim of the offense that went is no victim of the one that came.
        Assert.Equal(["290"], other.OffenseCodeList);
        Assert.Empty(change.AnswersLeftBehind);
    }

    [Theory]
    [InlineData("I", "23D", EntryPatterns.DrugsOrWeapon, "35A")]
    [InlineData("S", "35A", EntryPatterns.Theft, "23D")]
    public void A_person_is_made_no_victim_of_a_crime_against_society_nor_society_of_another(string victimType, string was, string to, string code)
    {
        var incident = Draft(Type(to));
        var old = incident.AddOffense(was, new IncidentOffenseDetails(), Context);
        incident.NoteFilledAnswer(IncidentFilledAnswer.Offense, old.Id, was, FilledAnswerKind.FromType, Context);
        var victim = incident.AddVictim(
            victimType == "I" ? NibrsTestIncident.Person([was]) : NibrsTestIncident.NonPerson(victimType, was), Context);

        var change = incident.ChangeEntryType(Type(to), [old.Id], [code], incident.ContentVersion, Context);

        Assert.Empty(victim.OffenseCodeList);
        // And the lost connection is named.
        Assert.Equal(["24"], Assert.Single(change.AnswersLeftBehind).Elements);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_offense_the_new_type_puts_on_again_keeps_its_own_answers_and_victims_whatever_the_order(bool reversed)
    {
        var incident = Draft(Type(EntryPatterns.VehicleBurglary));
        var fromVehicle = incident.AddOffense("23F", new IncidentOffenseDetails(), Context);
        incident.NoteFilledAnswer(IncidentFilledAnswer.Offense, fromVehicle.Id, "23F", FilledAnswerKind.FromType, Context);
        incident.UpdateOffense(fromVehicle.Id, "23F", new IncidentOffenseDetails { AttemptedCompleted = "C", LocationType = "18", BiasMotivations = ["88"] }, Context);
        var parts = incident.AddOffense("23G", new IncidentOffenseDetails(), Context);
        incident.NoteFilledAnswer(IncidentFilledAnswer.Offense, parts.Id, "23G", FilledAnswerKind.FromType, Context);
        incident.UpdateOffense(parts.Id, "23G", new IncidentOffenseDetails { AttemptedCompleted = "A", LocationType = "20", BiasMotivations = ["99"] }, Context);
        var ofParts = incident.AddVictim(NibrsTestIncident.NonPerson("B", "23G"), Context);
        var ofVehicle = incident.AddVictim(NibrsTestIncident.NonPerson("B", "23F"), Context);
        Guid[] both = reversed ? [parts.Id, fromVehicle.Id] : [fromVehicle.Id, parts.Id];

        // From a vehicle burglary to a stolen catalytic converter: the same 23G, put on again.
        var change = incident.ChangeEntryType(Type(EntryPatterns.Theft, "VehiclePart"), both, ["23G"], incident.ContentVersion, Context);

        var again = Assert.Single(change.AddedOffenses);
        Assert.Equal(("23G", "A", "20", "99"), (again.OffenseCode, again.AttemptedCompleted, again.LocationType, again.BiasMotivations));
        Assert.Equal(["23G"], ofParts.OffenseCodeList);
        // The other one is what went, with its answers and its victim's connection.
        Assert.Empty(ofVehicle.OffenseCodeList);
        var left = Assert.Single(change.AnswersLeftBehind);
        Assert.Equal((fromVehicle.Id, "23F"), (left.OffenseId, left.OffenseCode));
        Assert.Equal(["7", "8A", "9", "24"], left.Elements);
    }

    [Fact]
    public void Beside_an_offense_put_on_again_the_others_are_replaced_in_order()
    {
        var incident = Draft(Type(EntryPatterns.Theft));
        foreach (var (code, bias) in new[] { ("23C", "88"), ("23D", "99") })
        {
            var offense = incident.AddOffense(code, new IncidentOffenseDetails { BiasMotivations = [bias] }, Context);
            incident.NoteFilledAnswer(IncidentFilledAnswer.Offense, offense.Id, code, FilledAnswerKind.FromType, Context);
        }

        // The first put on is new and takes over from the first that does not come back.
        var change = incident.ChangeEntryType(
            Type(EntryPatterns.Theft), [.. incident.Offenses.OrderBy(o => o.OffenseCode).Select(o => o.Id)], ["23H", "23C"], incident.ContentVersion, Context);

        Assert.Equal([("23H", "99"), ("23C", "88")], change.AddedOffenses.Select(o => (o.OffenseCode, o.BiasMotivations)));
        Assert.Empty(change.AnswersLeftBehind);
    }

    [Fact]
    public void The_drug_types_not_seized_go_to_the_drug_offense_in_its_place_and_to_no_other()
    {
        var incident = Draft(Type(EntryPatterns.DrugsOrWeapon));
        var drugs = incident.AddOffense("35A", new IncidentOffenseDetails(), Context);
        incident.NoteFilledAnswer(IncidentFilledAnswer.Offense, drugs.Id, "35A", FilledAnswerKind.FromType, Context);
        incident.SetOffensePropertyLoss(drugs.Id, NibrsCodes.LossNone, ["E"], Context);

        // The agency has two types on the pattern: from one to the other the same offense is put on again.
        var change = incident.ChangeEntryType(Type(EntryPatterns.DrugsOrWeapon), [drugs.Id], ["35A"], incident.ContentVersion, Context);
        var again = Assert.Single(change.AddedOffenses);
        Assert.NotEqual(drugs.Id, again.Id);
        Assert.Equal((NibrsCodes.LossNone, "E"), (again.PropertyLoss, again.DrugTypesNotSeized));
        Assert.Empty(change.AnswersLeftBehind);

        change = incident.ChangeEntryType(Type(EntryPatterns.DrugsOrWeapon), [again.Id], ["35B"], incident.ContentVersion, Context);
        Assert.Null(Assert.Single(change.AddedOffenses).DrugTypesNotSeized);
        Assert.Equal(["20"], Assert.Single(change.AnswersLeftBehind).Elements);
    }

    [Fact]
    public void A_change_of_type_says_that_the_type_did_it()
    {
        var theft = Type(EntryPatterns.Theft);
        var incident = Draft(theft);
        var offense = incident.AddOffense("23C", new IncidentOffenseDetails(), Context);
        incident.NoteFilledAnswer(IncidentFilledAnswer.Offense, offense.Id, "23C", FilledAnswerKind.FromType, Context);
        incident.ClearDomainEvents();
        var burglary = Type(EntryPatterns.Burglary);

        incident.ChangeEntryType(burglary, [offense.Id], ["220"], incident.ContentVersion, Context);

        var changed = Assert.Single(incident.DomainEvents.OfType<IncidentEntryTypeChangedDomainEvent>());
        Assert.Equal((incident.Id, burglary.Id, EntryPatterns.Burglary, theft.Id, EntryPatterns.Theft, Context.UserId),
            (changed.IncidentId, changed.EntryTypeId, changed.Pattern, changed.PreviousEntryTypeId, changed.PreviousPattern, changed.UserId));
        Assert.Equal(["220"], changed.OffensesPutOn);
        Assert.Equal(["23C"], changed.OffensesTakenOff);

        // A refused change says nothing.
        incident.ClearDomainEvents();
        Assert.Throws<RecordVersionConflictException>(() => incident.ChangeEntryType(theft, [], [], Guid.NewGuid(), Context));
        Assert.Empty(incident.DomainEvents);
    }

    [Fact]
    public void Answers_are_carried_in_order_and_an_offense_that_replaces_none_starts_empty()
    {
        var incident = Draft(Type(EntryPatterns.Theft));
        var first = incident.AddOffense("23C", new IncidentOffenseDetails { BiasMotivations = ["88"] }, Context);
        incident.NoteFilledAnswer(IncidentFilledAnswer.Offense, first.Id, "23C", FilledAnswerKind.FromType, Context);
        var second = incident.AddOffense("23D", new IncidentOffenseDetails { BiasMotivations = ["99"] }, Context);
        incident.NoteFilledAnswer(IncidentFilledAnswer.Offense, second.Id, "23D", FilledAnswerKind.FromType, Context);

        var burglary = Assert.Single(
            incident.ChangeEntryType(Type(EntryPatterns.Burglary), [first.Id, second.Id], ["220"], incident.ContentVersion, Context).AddedOffenses);
        Assert.Equal("88", burglary.BiasMotivations);

        // Nothing is removed here, so nothing is carried: the officer's 220 keeps its answers and the new offense has none.
        incident.UpdateOffense(burglary.Id, "220", new IncidentOffenseDetails { BiasMotivations = ["88"], MethodOfEntry = "N" }, Context);
        var vandalism = Assert.Single(
            incident.ChangeEntryType(Type(EntryPatterns.Vandalism), [], ["290"], incident.ContentVersion, Context).AddedOffenses);
        Assert.Equal("", vandalism.BiasMotivations);
        Assert.Equal("88", incident.Offenses.Single(o => o.OffenseCode == "220").BiasMotivations);
    }

    [Fact]
    public void What_the_new_type_puts_on_is_listed_as_filled_in_from_the_type()
    {
        var incident = Draft();

        var change = incident.ChangeEntryType(Type(EntryPatterns.Burglary), [], [" 220 "], incident.ContentVersion, Context);

        var added = Assert.Single(change.AddedOffenses);
        var listed = Assert.Single(incident.FilledAnswers);
        Assert.Equal((IncidentFilledAnswer.Offense, added.Id, "220", FilledAnswerKind.FromType), (listed.Answer, listed.EntryId, listed.Value, listed.Kind));
        Assert.True(incident.IsUntouchedOffenseOfType(added.Id));
    }

    [Fact]
    public void A_type_puts_on_only_its_patterns_codes_and_its_kinds_code_where_one_is_chosen_ahead()
    {
        var incident = Draft();
        var version = incident.ContentVersion;

        Assert.Equal(Incident.EntryTypeOffenseCode,
            Assert.Throws<DomainException>(() => incident.ChangeEntryType(Type(EntryPatterns.Vandalism), [], ["220"], version, Context)).Code);
        Assert.Equal(Incident.EntryTypeOffenseCode,
            Assert.Throws<DomainException>(() => incident.ChangeEntryType(Type(EntryPatterns.Theft, "Shoplifting"), [], ["23D"], version, Context)).Code);
        Assert.Equal(Incident.EntryTypeOffenseCode,
            Assert.Throws<DomainException>(() => incident.ChangeEntryType(Type(EntryPatterns.WelfareCheck), [], ["90Z"], version, Context)).Code);
        // Nothing of a refused change is kept.
        Assert.Empty(incident.Offenses);
        Assert.Null(incident.EntryTypeId);

        Assert.Equal("23C", Assert.Single(incident.ChangeEntryType(Type(EntryPatterns.Theft, "Shoplifting"), [], ["23c"], version, Context).AddedOffenses).OffenseCode);
    }

    [Fact]
    public void A_change_made_from_an_older_version_or_to_a_type_that_is_off_is_refused()
    {
        var incident = Draft();

        Assert.IsType<RecordVersionConflictException>(
            Assert.Throws<RecordVersionConflictException>(() => incident.ChangeEntryType(Type(EntryPatterns.Burglary), [], ["220"], Guid.NewGuid(), Context)));
        Assert.Equal(Incident.EntryTypeOffCode, Assert.Throws<DomainException>(
            () => incident.ChangeEntryType(Type(EntryPatterns.Burglary, active: false), [], ["220"], incident.ContentVersion, Context)).Code);
        Assert.Empty(incident.Offenses);
    }

    [Fact]
    public void Past_draft_the_type_is_not_changed_and_no_answer_is_listed()
    {
        var incident = Draft(Type(EntryPatterns.Theft));
        var offense = incident.AddOffense("23C", new IncidentOffenseDetails(), Context);
        incident.NoteFilledAnswer(IncidentFilledAnswer.Offense, offense.Id, "23C", FilledAnswerKind.FromType, Context);
        incident.Open(Context, new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));

        Assert.Equal(Incident.EntryTypeNotDraftCode, Assert.Throws<DomainException>(
            () => incident.ChangeEntryType(Type(EntryPatterns.Burglary), [offense.Id], ["220"], incident.ContentVersion, Context)).Code);
        Assert.Equal(Incident.EntryTypeNotDraftCode, Assert.Throws<DomainException>(
            () => incident.NoteFilledAnswer("8", offense.Id, "N", FilledAnswerKind.Usual, Context)).Code);
        // The list is kept as it was for whoever reviews the report.
        Assert.Single(incident.FilledAnswers);
        Assert.Equal("23C", Assert.Single(incident.Offenses).OffenseCode);
    }

    [Fact]
    public void An_answer_is_listed_once_per_entry_and_goes_with_its_entry_or_when_the_officer_changes_it()
    {
        var incident = Draft(Type(EntryPatterns.Theft));
        var offense = incident.AddOffense("23C", new IncidentOffenseDetails(), Context);
        incident.NoteFilledAnswer(IncidentFilledAnswer.Offense, offense.Id, "23C", FilledAnswerKind.FromType, Context);
        incident.NoteFilledAnswer("8", offense.Id, "N", FilledAnswerKind.Usual, Context);
        incident.NoteFilledAnswer("8", offense.Id, "N", FilledAnswerKind.Usual, Context);
        Assert.Equal(2, incident.FilledAnswers.Count);

        // The officer changes the offense's code: that answer is theirs now, the other is still listed.
        incident.UpdateOffense(offense.Id, "23D", new IncidentOffenseDetails(), Context);
        Assert.Equal("8", Assert.Single(incident.FilledAnswers).Answer);
        Assert.False(incident.IsUntouchedOffenseOfType(offense.Id));

        incident.RemoveOffense(offense.Id, Context);
        Assert.Empty(incident.FilledAnswers);
    }

    [Theory]
    [InlineData("offense", "23C", true)]
    [InlineData("charge", "0f8fad5bd9cb469fa16570867728950e", true)]
    [InlineData("8", "N", true)]
    [InlineData("25A", "88", true)]
    [InlineData("2A", "N", true)]
    [InlineData("narrative", "N", false)]
    [InlineData("123", "N", false)]
    [InlineData("8", "taken from the porch", false)]
    [InlineData("8", "Smith, John", false)]
    [InlineData("8", "", false)]
    public void The_list_holds_codes_and_ids_and_no_text_anyone_typed(string answer, string value, bool taken)
    {
        var incident = Draft();
        var entry = Guid.NewGuid();

        if (taken)
            Assert.Equal(value, incident.NoteFilledAnswer(answer, entry, value, FilledAnswerKind.FromEntries, Context).Value);
        else
            Assert.Throws<DomainException>(() => incident.NoteFilledAnswer(answer, entry, value, FilledAnswerKind.FromEntries, Context));
    }

    [Fact]
    public void Listing_an_answer_means_the_filled_in_answers_are_not_checked_yet_and_changes_no_answer()
    {
        var incident = Draft();
        var offense = incident.AddOffense("290", new IncidentOffenseDetails { AttemptedCompleted = "C" }, Context);
        // As the check at submit leaves them (E14). Nothing sets them before that is built.
        typeof(Incident).GetProperty(nameof(Incident.StateAnswersCheckedOnUtc))!.SetValue(incident, new DateTime(2026, 7, 14, 22, 40, 0, DateTimeKind.Utc));
        typeof(Incident).GetProperty(nameof(Incident.StateAnswersCheckedByUserId))!.SetValue(incident, Guid.NewGuid());

        incident.NoteFilledAnswer("7", offense.Id, "C", FilledAnswerKind.FromType, Context);

        Assert.Null(incident.StateAnswersCheckedOnUtc);
        Assert.Null(incident.StateAnswersCheckedByUserId);
        Assert.Equal("C", Assert.Single(incident.Offenses).AttemptedCompleted);
    }

    [Fact]
    public void A_charge_is_untouched_only_while_it_is_the_link_the_type_made()
    {
        var incident = Draft();
        var (link, charge) = (Guid.NewGuid(), Guid.NewGuid());
        incident.NoteFilledAnswer(IncidentFilledAnswer.Charge, link, charge.ToString("N"), FilledAnswerKind.FromType, Context);

        Assert.True(incident.IsUntouchedChargeOfType(link, charge));
        // Taken off and put back by the officer, it is a new link, and theirs.
        Assert.False(incident.IsUntouchedChargeOfType(Guid.NewGuid(), charge));
        Assert.False(incident.IsUntouchedChargeOfType(link, Guid.NewGuid()));
        incident.ForgetFilledAnswers(link);
        Assert.False(incident.IsUntouchedChargeOfType(link, charge));
    }
}
