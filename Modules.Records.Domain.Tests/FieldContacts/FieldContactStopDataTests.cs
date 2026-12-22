using System.Text.Json;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Domain.Tests.FieldContacts;

/// <summary>
/// The stop data of a motor vehicle stop (roadmap 1.17 PR 5, amendments A2, A3, A7 and A8): every question answered before the
/// stop is submitted, an explicit "no" counting and a blank not, only the state's codes, and a result its links agree with.
/// </summary>
public sealed class FieldContactStopDataTests
{
    private const string InvalidCode = "field-contact.invalid";

    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid SearchVehicle = Guid.NewGuid();
    private static readonly Guid Frisk = Guid.NewGuid();
    private static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeZoneInfo Central = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
    private static readonly UserModificationContext ByOfficer = new(Officer);

    private static readonly FieldContactSubmitRules Texas =
        new([FieldContactKind.Detention, FieldContactKind.MotorVehicleStop], new HashSet<Guid> { Frisk, SearchVehicle })
        {
            StopCodes = StateProfile.Texas.StopDataCodes,
            SearchActions = new HashSet<Guid> { SearchVehicle },
        };

    private static readonly FieldContactSubmitRules Elsewhere = Texas with { StopCodes = StateProfile.FromConfigValue("OK").StopDataCodes };

    /// <summary>A stop that ended in a warning, every question answered.</summary>
    private static readonly FieldContactStopData Answered = new()
    {
        PlaceKind = "CityStreet", RaceOrEthnicityKnownBefore = false, RaceOrEthnicity = "White", RaceOrEthnicitySource = "Determined",
        Gender = "Female", Reason = "MovingTrafficViolation", Searched = false, Result = "VerbalWarning", ForceUsed = false,
    };

    private static readonly FieldContactStopData Arrested = Answered with
    {
        Searched = true, SearchReason = "IncidentToArrest", SearchConsented = false,
        ContrabandFound = true, ContrabandKind = "Weapons", ContrabandLedToArrest = false,
        Result = "Arrest", ArrestBasis = "OutstandingWarrant", OffenseText = "Failure to appear",
    };

    private static FieldContactDetails Details(FieldContactKind kind = FieldContactKind.MotorVehicleStop) => new()
    {
        Kind = kind, ReasonId = kind == FieldContactKind.MotorVehicleStop ? null : Guid.NewGuid(),
        ContactedAt = AgencyLocalTime.FromLocal(new DateTime(2026, 7, 14, 22, 30, 0), Central), LocationId = Guid.NewGuid(),
        LegalBasis = "Ran the red light at 5th and Lamar",
        Vehicles = [new() { PlateNumber = "ABC1234", PlateStateCode = "TX" }],
        Persons = [new() { Role = FieldContactPersonRole.Driver, DescriptionAtTime = "Would not say who they were", VehicleNumber = 1 }],
    };

    private static FieldContact Stop(FieldContactStopData? data = null, FieldContactDetails? details = null)
    {
        var stop = new FieldContactFactory().Create(Guid.NewGuid(), Guid.NewGuid(), details ?? Details(), Officer);
        stop.AcquireLock(ByOfficer, LockTimeout);
        if (data is not null)
            stop.RecordStopData(data, Texas, null, ByOfficer);
        stop.ClearDomainEvents();
        return stop;
    }

    private static DomainException Refused(string code, Action act)
    {
        var refused = Assert.Throws<DomainException>(act);
        Assert.Equal(code, refused.Code);
        return refused;
    }

    [Fact]
    public void A_stop_with_every_answer_is_submitted_without_the_contacts_own_reason()
    {
        var stop = Stop(Answered);
        Assert.Empty(stop.MissingForSubmit(Texas));
        stop.Submit(Texas, ByOfficer);
        Assert.Equal((FieldContactStatus.Submitted, false), (stop.ContactStatus, stop.IsNotableStop));
    }

    [Fact]
    public void A_stop_without_stop_data_is_not_submitted_where_the_state_asks_for_it()
    {
        Assert.Equal(["Record the stop data."], Stop().MissingForSubmit(Texas));
        // Elsewhere nothing is asked of it but the contact's own reason, as before.
        Assert.Equal(["Give the reason for the contact."], Stop().MissingForSubmit(Elsewhere));
    }

    public static TheoryData<string, string> Unanswered => new()
    {
        { nameof(FieldContactStopData.PlaceKind), "Say what kind of road or place the stop was on." },
        { nameof(FieldContactStopData.RaceOrEthnicityKnownBefore), "Say whether the driver's race or ethnicity was known before the stop." },
        { nameof(FieldContactStopData.RaceOrEthnicity), "Give the driver's race or ethnicity." },
        { nameof(FieldContactStopData.RaceOrEthnicitySource), "Say whether the driver stated their race or ethnicity or the officer determined it." },
        { nameof(FieldContactStopData.Gender), "Give the driver's gender." },
        { nameof(FieldContactStopData.Reason), "Give the reason for the stop." },
        { nameof(FieldContactStopData.SearchReason), "Give the reason for the search." },
        { nameof(FieldContactStopData.SearchConsented), "Say whether the driver consented to the search." },
        { nameof(FieldContactStopData.ContrabandKind), "Say what kind of contraband or evidence was found." },
        { nameof(FieldContactStopData.ContrabandLedToArrest), "Say whether what was found led to an arrest." },
        { nameof(FieldContactStopData.ArrestBasis), "Say what the arrest was based on." },
        { nameof(FieldContactStopData.OffenseText), "Give the offense charged, or link the arrest with its charges." },
        { nameof(FieldContactStopData.ForceUsed), "Say whether physical force that resulted in bodily injury was used." },
    };

    [Theory]
    [MemberData(nameof(Unanswered))]
    public void Each_question_left_blank_is_asked_for(string answer, string asked)
    {
        var data = Arrested with { };
        typeof(FieldContactStopData).GetProperty(answer)!.SetValue(data, null);
        var stop = Stop(data);

        Assert.Equal([asked], stop.MissingForSubmit(Texas));
        Assert.Equal(asked, Refused(FieldContact.IncompleteCode, () => stop.Submit(Texas, ByOfficer)).Message);
    }

    [Fact]
    public void The_questions_that_hang_on_another_are_asked_only_after_it()
    {
        Assert.Equal(["Say whether a search was made.", "Give the result of the stop."],
            Stop(Answered with { Searched = null, Result = null }).MissingForSubmit(Texas));
        Assert.Equal(["Give the reason for the search.", "Say whether the driver consented to the search.", "Say whether contraband or other evidence was found."],
            Stop(Answered with { Searched = true }).MissingForSubmit(Texas));
        Assert.Equal(["Say who was injured."], Stop(Answered with { ForceUsed = true }).MissingForSubmit(Texas));
    }

    [Theory]
    [InlineData(nameof(FieldContactStopData.PlaceKind))]
    [InlineData(nameof(FieldContactStopData.RaceOrEthnicity))]
    [InlineData(nameof(FieldContactStopData.RaceOrEthnicitySource))]
    [InlineData(nameof(FieldContactStopData.Gender))]
    [InlineData(nameof(FieldContactStopData.Reason))]
    [InlineData(nameof(FieldContactStopData.SearchReason))]
    [InlineData(nameof(FieldContactStopData.ContrabandKind))]
    [InlineData(nameof(FieldContactStopData.Result))]
    [InlineData(nameof(FieldContactStopData.ArrestBasis))]
    [InlineData(nameof(FieldContactStopData.InjuryTo))]
    public void A_code_that_is_not_the_states_is_refused(string answer)
    {
        var data = Arrested with { ForceUsed = true, InjuryTo = "Suspect" };
        typeof(FieldContactStopData).GetProperty(answer)!.SetValue(data, "Unknown");
        var stop = Stop();

        Refused(InvalidCode, () => stop.RecordStopData(data, Texas, null, ByOfficer));
        Assert.Null(stop.StopData);
        Assert.Empty(stop.DomainEvents);
    }

    [Fact]
    public void Only_a_state_with_a_set_of_its_own_takes_stop_data()
    {
        Assert.Equal((true, true, "Code of Criminal Procedure arts. 2B.0053 and 2B.0054"),
            (StateProfile.Texas.StopDataCodes is not null, StateProfile.Texas.RequiresMotorVehicleStopData, StateProfile.Texas.MotorVehicleStopDataAuthority));
        foreach (var state in new[] { StateProfile.FromConfigValue("OK"), StateProfile.FromConfigValue("CA"), StateProfile.Unknown })
            Assert.Equal((null, false, null), (state.StopDataCodes, state.RequiresMotorVehicleStopData, state.MotorVehicleStopDataAuthority));

        Refused(InvalidCode, () => Stop().RecordStopData(Answered, Elsewhere, null, ByOfficer));
    }

    [Fact]
    public void The_texas_answers_are_the_ones_the_statute_and_the_states_form_name()
    {
        var codes = StateProfile.Texas.StopDataCodes!;
        Assert.Equal(["City street", "US highway", "State highway", "County road", "Private property or other"], codes.PlaceKinds.Select(c => c.Label));
        Assert.Equal(["Alaska Native or American Indian", "Asian or Pacific Islander", "Black", "White", "Hispanic or Latino"],
            codes.RacesOrEthnicities.Select(c => c.Label));
        Assert.Equal(["Violation of law", "Pre-existing knowledge", "Moving traffic violation", "Vehicle traffic violation"], codes.Reasons.Select(c => c.Label));
        Assert.Equal(["Consent", "Contraband", "ProbableCause", "Inventory", "IncidentToArrest"], codes.SearchReasons.Select(c => c.Code));
        Assert.Equal(["Drugs", "Weapons", "Currency", "Alcohol", "Stolen property", "Other"], codes.ContrabandKinds.Select(c => c.Label));
        Assert.Equal(["Verbal warning", "Written warning", "Citation", "Written warning and arrest", "Citation and arrest", "Arrest"],
            codes.Results.Select(c => c.Label));
        Assert.Equal(["PenalCode", "TrafficLaw", "CityOrdinance", "OutstandingWarrant"], codes.ArrestBases.Select(c => c.Code));
        Assert.Equal(3, codes.Injuries.Count);
        var lists = new[]
        {
            codes.PlaceKinds, codes.RacesOrEthnicities, codes.RaceOrEthnicitySources, codes.Genders, codes.Reasons, codes.ContrabandKinds, codes.ArrestBases, codes.Injuries,
        };
        Assert.All(lists.SelectMany(l => l.Select(c => c.Code)).Concat(codes.Results.Select(r => r.Code)).Concat(codes.SearchReasons.Select(r => r.Code)),
            code => Assert.InRange(code.Length, 1, FieldContactStopData.CodeMaxLength));
    }

    public static TheoryData<FieldContactStopData> Contradictions => new()
    {
        Answered with { SearchReason = "Consent" },
        Answered with { SearchConsented = false },
        Answered with { ContrabandFound = false },
        Arrested with { SearchReason = "Consent", SearchConsented = false },
        Arrested with { ContrabandFound = false },
        Arrested with { ContrabandFound = null, ContrabandLedToArrest = null },
        Answered with { Searched = true, SearchReason = "Inventory", SearchConsented = false, ContrabandFound = true, ContrabandKind = "Drugs", ContrabandLedToArrest = true },
        Answered with { ArrestBasis = "PenalCode" },
        Answered with { OffenseText = "Theft" },
        Arrested with { OffenseChargeId = Guid.NewGuid() },
        Answered with { InjuryTo = "Suspect" },
    };

    [Theory]
    [MemberData(nameof(Contradictions))]
    public void Answers_that_contradict_each_other_are_refused_and_not_dropped(FieldContactStopData data) =>
        Refused(InvalidCode, () => Stop().RecordStopData(data, Texas, null, ByOfficer));

    [Fact]
    public void A_search_on_consent_was_consented_to()
    {
        var stop = Stop(Answered with { Searched = true, SearchReason = "Consent", ContrabandFound = false });
        Assert.True(stop.StopData!.SearchConsented);
        Assert.Empty(stop.MissingForSubmit(Texas));
    }

    [Theory]
    [InlineData("Consent", true)]
    [InlineData("Contraband", true)]
    [InlineData("Inventory", true)]
    [InlineData("IncidentToArrest", true)]
    [InlineData("ProbableCause", false)]
    public void Only_a_search_on_probable_cause_needs_words_of_its_own(string reason, bool enough)
    {
        var searched = Answered with { Searched = true, SearchReason = reason, SearchConsented = reason == "Consent", ContrabandFound = false };
        var stop = Stop(searched with { Result = "Citation" }, Details() with { LegalBasis = null, Actions = [new(SearchVehicle)] });
        // The citation says why the vehicle was stopped, not why it was searched.
        stop.AddLink(InvolvementOwnerTypes.Citation, Guid.NewGuid(), null, ByOfficer);

        Assert.Equal(enough ? [] : ["Give the basis for each frisk and search.", "Say in the legal basis what gave probable cause for the search."],
            stop.MissingForSubmit(Texas));
        // A frisk is not a search the stop data asks about, so it needs its own basis whatever the search's reason.
        var frisked = Stop(searched, Details() with { Actions = [new(Frisk)] });
        Assert.Equal([enough ? "Give the basis for each frisk." : "Give the basis for each frisk and search."], frisked.MissingForSubmit(Texas));
    }

    [Fact]
    public void A_search_actions_own_basis_says_what_the_probable_cause_was()
    {
        var searched = Answered with { Searched = true, SearchReason = "ProbableCause", SearchConsented = false, ContrabandFound = false };
        var stop = Stop(searched, Details() with { LegalBasis = null, Actions = [new(SearchVehicle, "Odor of marijuana from the open window")] });
        Assert.Equal(["Give the legal basis for the stop, or link the citation it led to."], stop.MissingForSubmit(Texas));
    }

    [Fact]
    public void Force_needs_words_whatever_is_linked()
    {
        var stop = Stop(Answered with { ForceUsed = true, InjuryTo = "Suspect" }, Details() with { LegalBasis = null });
        Assert.Contains("Say in the legal basis why force was used.", stop.MissingForSubmit(Texas));
        Assert.True(stop.IsNotableStop);
    }

    [Fact]
    public void A_search_among_the_actions_and_no_search_in_the_answers_is_a_contradiction()
    {
        var stop = Stop(Answered, Details() with { Actions = [new(SearchVehicle, "Odor of marijuana")] });
        Assert.Equal(["The actions list a search and the stop data says none was made. Correct one of them."], stop.MissingForSubmit(Texas));
    }

    [Theory]
    [InlineData("VerbalWarning", false, false)]
    [InlineData("WrittenWarning", false, false)]
    [InlineData("Citation", true, false)]
    [InlineData("WrittenWarningAndArrest", false, true)]
    [InlineData("CitationAndArrest", true, true)]
    [InlineData("Arrest", false, true)]
    public void A_stop_is_linked_only_to_what_its_result_includes(string result, bool citation, bool arrest)
    {
        var data = arrest ? Arrested with { Result = result } : Answered with { Result = result };
        foreach (var (type, agrees) in new[] { (InvolvementOwnerTypes.Citation, citation), (InvolvementOwnerTypes.Arrest, arrest), (InvolvementOwnerTypes.Incident, true) })
        {
            // Linked after the answers, and answered after the link: refused alike.
            var (answeredFirst, linkedFirst, id) = (Stop(data), Stop(), Guid.NewGuid());
            linkedFirst.AddLink(type, id, null, ByOfficer);
            if (agrees)
            {
                Assert.True(answeredFirst.AddLink(type, id, null, ByOfficer));
                Assert.True(linkedFirst.RecordStopData(data, Texas, null, ByOfficer));
                continue;
            }
            Refused(FieldContact.StopResultCode, () => answeredFirst.AddLink(type, id, null, ByOfficer));
            Assert.Empty(answeredFirst.Links);
            // A result kept from when the agency's state asked for one refuses nothing where none is asked, shown or changed.
            Assert.True(answeredFirst.AddLink(type, id, null, ByOfficer, stopDataAsked: false));
            Refused(FieldContact.StopResultCode, () => linkedFirst.RecordStopData(data, Texas, null, ByOfficer));
            // Once the linked record is deleted it says nothing against the result.
            Assert.True(linkedFirst.RecordStopData(data, Texas with { DeletedLinks = new HashSet<Guid> { id } }, null, ByOfficer));
        }
    }

    [Fact]
    public void A_linked_record_restored_since_the_result_was_changed_is_asked_of_again_at_submission()
    {
        var citation = Guid.NewGuid();
        var stop = Stop(Answered with { Result = "Citation" });
        stop.AddLink(InvolvementOwnerTypes.Citation, citation, null, ByOfficer);
        var deleted = Texas with { DeletedLinks = new HashSet<Guid> { citation } };
        stop.RecordStopData(Answered, deleted, null, ByOfficer);
        Refused(FieldContact.StopResultCode, () => stop.Submit(Texas, ByOfficer));
        Assert.Equal(FieldContactStatus.Draft, stop.ContactStatus);
        stop.Submit(deleted, ByOfficer);
    }

    [Fact]
    public void The_linked_arrests_charges_are_the_offense_charged_for_as_long_as_it_is_linked()
    {
        var arrest = Guid.NewGuid();
        var charged = Texas with { ChargedArrests = new HashSet<Guid> { arrest } };
        var stop = Stop(Arrested with { OffenseText = null });
        stop.AddLink(InvolvementOwnerTypes.Arrest, arrest, null, ByOfficer);
        Assert.Equal(["Give the offense charged, or link the arrest with its charges."], stop.MissingForSubmit(Texas));
        Assert.Equal(["Give the offense charged, or link the arrest with its charges."],
            stop.MissingForSubmit(charged with { DeletedLinks = new HashSet<Guid> { arrest } }));
        stop.Submit(charged, ByOfficer);

        Assert.Equal("Give the offense charged, or link the arrest with its charges.",
            Refused(FieldContact.IncompleteCode, () => stop.RemoveLink(InvolvementOwnerTypes.Arrest, arrest, charged, null, ByOfficer)).Message);
    }

    [Fact]
    public void A_submitted_stop_stays_complete_and_the_same_answers_change_nothing()
    {
        var stop = Stop(Answered);
        stop.Submit(Texas, ByOfficer);
        var version = stop.ContentVersion;

        Assert.False(stop.RecordStopData(Answered, Texas, null, ByOfficer));
        Assert.Equal(version, stop.ContentVersion);
        Refused(FieldContact.IncompleteCode, () => stop.RecordStopData(Answered with { Gender = null }, Texas, null, ByOfficer));
    }

    [Fact]
    public void The_change_names_the_answers_and_says_none_of_them()
    {
        var stop = Stop();
        stop.RecordStopData(Arrested, Texas, "Corrected with the officer", ByOfficer);
        var change = Assert.Single(stop.DomainEvents.OfType<FieldContactChangedDomainEvent>());
        Assert.Contains("StopData.RaceOrEthnicity", change.Changed);
        Assert.DoesNotContain("StopData.InjuryTo", change.Changed);
        var json = JsonSerializer.Serialize(change);
        foreach (var said in new[] { "White", "Failure to appear", "Weapons", "OutstandingWarrant" })
            Assert.DoesNotContain(said, json);
        Assert.Equal(nameof(FieldContactStopData), stop.StopData!.ToString());

        stop.ClearDomainEvents();
        stop.RecordStopData(Arrested with { Gender = "Male" }, Texas, null, ByOfficer);
        Assert.Equal(["StopData.Gender"], Assert.Single(stop.DomainEvents.OfType<FieldContactChangedDomainEvent>()).Changed);
    }

    [Fact]
    public void Only_a_stop_under_the_users_lock_takes_stop_data()
    {
        var detention = Stop(details: Details(FieldContactKind.Detention));
        Assert.Equal("Only a motor vehicle stop has stop data.",
            Refused(InvalidCode, () => detention.RecordStopData(Answered, Texas, null, ByOfficer)).Message);

        var stop = Stop();
        stop.ReleaseLock(ByOfficer);
        Refused("record.lock.required", () => stop.RecordStopData(Answered, Texas, null, ByOfficer));
    }

    [Fact]
    public void A_stop_that_becomes_another_kind_loses_its_stop_data_and_the_change_says_so()
    {
        var stop = Stop(Answered);
        var changed = stop.Update(Details(FieldContactKind.Detention), Texas, null, ByOfficer);
        Assert.Contains(FieldContactStopData.Part, changed);
        Assert.Null(stop.StopData);
    }

    [Fact]
    public void A_submitted_contact_becomes_a_stop_only_once_it_is_returned()
    {
        var contact = Stop(details: Details(FieldContactKind.Detention));
        contact.Submit(Texas, ByOfficer);
        Refused(FieldContact.StatusCode, () => contact.Update(Details(), Texas, null, ByOfficer));
        // Where the state asks no stop data nothing would be missing.
        Assert.Contains("Kind", contact.Update(Details() with { ReasonId = Guid.NewGuid() }, Elsewhere, null, ByOfficer));
    }

    [Theory]
    [InlineData("VerbalWarning", false, false, false)]
    [InlineData("Citation", false, false, false)]
    [InlineData("Citation", true, false, true)]
    [InlineData("Citation", false, true, true)]
    [InlineData("Arrest", false, false, true)]
    [InlineData("CitationAndArrest", false, false, true)]
    public void A_stop_with_a_search_force_or_an_arrest_is_one_to_review(string result, bool searched, bool force, bool notable)
    {
        var data = new FieldContactStopData { Searched = searched, ForceUsed = force, Result = result };
        Assert.Equal(notable, data.IsNotable());
        Assert.Equal(notable, FieldContactReviewModes.GoesToReview(FieldContactReviewModes.DetentionsAndNotableStops, FieldContactKind.MotorVehicleStop, data.IsNotable()));
        Assert.True(FieldContactReviewModes.GoesToReview(FieldContactReviewModes.DetentionsAndStops, FieldContactKind.MotorVehicleStop, data.IsNotable()));
    }

    [Fact]
    public void A_citation_says_whether_it_came_from_a_stop_and_an_answer_can_be_corrected()
    {
        var context = new UserModificationContext(Officer);
        var citation = new Citation(Guid.NewGuid(), Guid.NewGuid(), "Speeding",
            AgencyLocalTime.FromLocal(new DateTime(2026, 7, 14, 22, 30, 0), Central), timeUnknown: false, "CT-1");
        Assert.Null(citation.FromMotorVehicleStop);
        citation.ClearDomainEvents();

        Assert.True(citation.AnswerFromMotorVehicleStop(false, context));
        Assert.False(citation.AnswerFromMotorVehicleStop(false, context));
        Assert.True(citation.AnswerFromMotorVehicleStop(true, context));
        Assert.Equal([(false, (bool?)null), (true, false)], citation.DomainEvents.OfType<CitationMotorVehicleStopAnsweredDomainEvent>()
            .Select(e => (e.FromMotorVehicleStop, e.Previous)));
    }

    [Fact]
    public void The_stop_is_an_element_of_issuing_only_where_the_agency_chose_it_and_records_stop_data()
    {
        Assert.Contains(CitationIssueRequirements.StopData, CitationIssueRequirements.Optional.Select(o => o.Code));
        Assert.DoesNotContain(CitationIssueRequirements.StopData, CitationIssueRequirements.RecommendedOptional);

        IEnumerable<string> Missing(bool chosen, bool records, bool has) => CitationIssueRequirements.Evaluate(
                Guid.NewGuid(), new DateTime(2026, 7, 14, 22, 30, 0),
                new CitationIssueFacts(true, true, true, true, true, true, null, HasStopData: has),
                new CitationIssuePolicy(new HashSet<string>(chosen ? [CitationIssueRequirements.StopData] : []), 0, RecordsStopData: records))
            .Select(p => p.Code).Where(c => c == CitationIssueRequirements.StopData);
        Assert.Single(Missing(chosen: true, records: true, has: false));
        Assert.Empty(Missing(chosen: true, records: true, has: true));
        Assert.Empty(Missing(chosen: true, records: false, has: false));
        Assert.Empty(Missing(chosen: false, records: true, has: false));
    }
}
