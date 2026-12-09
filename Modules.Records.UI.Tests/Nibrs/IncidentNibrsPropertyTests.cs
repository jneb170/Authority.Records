using System.Reflection;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.UI.Components;
using Modules.Records.UI.Services;
using static Modules.Records.UI.Tests.Nibrs.IncidentNibrsClearanceTests;

namespace Modules.Records.UI.Tests.Nibrs;

/// <summary>
/// The classic incident page's NIBRS property (roadmap 1.10N PR 6, D20): the Property (Segment 3) panel, withheld without
/// property.read (D15), each description with its report items, value and recovery date; past three drug entries the two
/// reported first and the clerk's choice (D7); each property offense's answer, offered only as the code lists allow for
/// its DE 7, the derived None shown as such (D9), and a 35A answered None's drug types not seized (D10). Every change is
/// the existing command, saved at once while modifying; a refusal shows the stored answer again.
/// </summary>
public sealed class IncidentNibrsPropertyTests : IDisposable
{
    private static readonly Guid IncidentId = Guid.NewGuid();
    private static readonly Guid OffenseId = Guid.NewGuid();

    private readonly BunitContext _context = new();
    private readonly FakeNibrs _nibrs = new();

    public IncidentNibrsPropertyTests()
    {
        _context.Services.AddSingleton<IIncidentNibrsService>(_nibrs);
        _context.Services.AddSingleton<ICurrentUserContext>(new FakeUser { Permissions = [Permissions.IncidentRead, Permissions.IncidentWrite] });
        _context.Services.AddSingleton<IAgencyClock>(new FakeClock());
        _context.Services.AddSingleton<INibrsReportService>(new NoReports());
        _context.Services.AddSingleton(DispatchProxy.Create<INameService, Unused>());
    }

    private static IncidentOffenseDto Offense(string code = "220", string attempted = "C", string? loss = null, string? derived = null,
        IReadOnlyList<string>? notSeized = null) =>
        new(OffenseId, code, "Offense " + code, "Property", new IncidentOffenseDetails { AttemptedCompleted = attempted })
        {
            PropertyLoss = loss,
            PropertyLossDerived = derived,
            DrugTypesNotSeized = notSeized ?? [],
        };

    private static IncidentNibrsDto Data(IncidentNibrsPropertyDto? property, params IncidentOffenseDto[] offenses) =>
        new(IncidentId, offenses, [], [], [], [],
            new IncidentNibrsAdministrativeDto("TX0000000", "TX", false, false, null, null, null),
            [], null, null, property);

    private IRenderedComponent<IncidentNibrsSection> Render(IncidentNibrsDto data, bool canModify = false)
    {
        _nibrs.Data = data;
        return _context.Render<IncidentNibrsSection>(p => p
            .Add(c => c.IncidentId, IncidentId)
            .Add(c => c.CanModify, canModify));
    }

    private static IncidentNibrsDrugEntryDto Drug(string type, decimal quantity, string measurement) =>
        new(type, NibrsCodes.DrugType.Describe(type), quantity, measurement, NibrsCodes.DrugMeasurement.Describe(measurement));

    private static IncidentNibrsPropertyDto FourDrugs(IReadOnlyList<string>? choice = null)
    {
        IncidentNibrsDrugEntryDto[] seized = [Drug("E", 10, "GM"), Drug("A", 2, "GM"), Drug("H", 5, "DU"), Drug("C", 1, "KG")];
        var reported = new IncidentNibrsPropertySegmentDto("6", NibrsCodes.PropertyLossType.Describe("6"),
            [new IncidentNibrsPropertyDescriptionDto("10", NibrsCodes.PropertyDescription.Describe("10"), null, null, [1, 2, 3, 4])],
            null, null, [seized[1], seized[0], new IncidentNibrsDrugEntryDto("X", NibrsCodes.DrugType.Describe("X"), null, null, null)], false);
        return new(false, [reported],
            new IncidentNibrsDrugPriorityDto(choice ?? [], ["A", "E", "C", "H"], true, seized, [seized[0], seized[1]], []));
    }

    private static string Text(IRenderedComponent<IncidentNibrsSection> section, string testId) =>
        System.Text.RegularExpressions.Regex.Replace(section.Find($"[data-testid={testId}]").TextContent, @"\s+", " ").Trim();

    [Fact]
    public void Without_property_read_the_panel_says_withheld_never_none()
    {
        var section = Render(Data(IncidentNibrsPropertyDto.WithheldPart, Offense()));

        Assert.Contains("Withheld", Text(section, "nibrs-property-withheld"));
        Assert.Empty(section.FindAll("[data-testid=nibrs-property-none]"));
        Assert.Empty(section.FindAll("[data-testid=nibrs-property-segment]"));
    }

    [Fact]
    public void With_no_property_the_panel_says_so_and_without_a_property_offense_it_is_not_shown()
    {
        var empty = new IncidentNibrsPropertyDto(false, [], new IncidentNibrsDrugPriorityDto([], [], true, [], [], []));

        Assert.Contains("No property is reported", Text(Render(Data(empty, Offense())), "nibrs-property-none"));
        Assert.Empty(Render(Data(empty, Offense("13A"))).FindAll("[data-testid=nibrs-property]"));
    }

    [Fact]
    public void Each_description_lists_its_value_its_recovery_date_and_the_report_items_behind_it()
    {
        var stolen = new IncidentNibrsPropertySegmentDto("7", NibrsCodes.PropertyLossType.Describe("7"),
        [
            new IncidentNibrsPropertyDescriptionDto("13", NibrsCodes.PropertyDescription.Describe("13"), 1250, null, [1, 3]),
            new IncidentNibrsPropertyDescriptionDto("09", NibrsCodes.PropertyDescription.Describe("09"), 0, null, [2]),
        ], 1, null, [], false);
        var recovered = new IncidentNibrsPropertySegmentDto("5", NibrsCodes.PropertyLossType.Describe("5"),
            [new IncidentNibrsPropertyDescriptionDto("13", NibrsCodes.PropertyDescription.Describe("13"), 1250, new DateOnly(2026, 11, 20), [1])],
            null, null, [], false);

        var section = Render(Data(new IncidentNibrsPropertyDto(false, [stolen, recovered], null), Offense()));

        var descriptions = section.FindAll("[data-testid=nibrs-property-description]")
            .Select(d => System.Text.RegularExpressions.Regex.Replace(d.TextContent, @"\s+", " ").Trim()).ToList();
        Assert.Equal(3, descriptions.Count);
        Assert.Contains("$1,250", descriptions[0]);
        Assert.Contains("items 1, 3", descriptions[0]);
        Assert.Contains("$0 (fixed by the FBI)", descriptions[1]);
        Assert.Contains("item 2", descriptions[1]);
        Assert.Contains("recovered 2026-11-20", descriptions[2]);
        Assert.Contains("Stolen vehicles (DE 18): 1", Text(section, "nibrs-property"));
    }

    [Fact]
    public void Past_three_drug_entries_the_two_reported_first_are_named_and_the_choice_is_sent()
    {
        var section = Render(Data(FourDrugs(), Offense("35A")), canModify: true);

        var priority = Text(section, "nibrs-drug-priority");
        Assert.Contains("4 drug entries were seized", priority);
        Assert.Contains("by the agency's drug order", priority);
        // The choice offers the drug types seized.
        Assert.Equal(["", "E", "A", "H", "C"],
            section.FindAll("#nibrs-drug-priority-first option").Select(o => o.GetAttribute("value")).ToArray());

        section.Find("#nibrs-drug-priority-first").Change("C");
        section.Find("#nibrs-drug-priority-second").Change("H");
        section.Find("[data-testid=nibrs-drug-priority-save]").Click();

        Assert.Equal(["C", "H"], Assert.Single(_nibrs.DrugPriorities));
    }

    [Fact]
    public void A_second_choice_without_a_first_is_never_sent_as_the_first()
    {
        var section = Render(Data(FourDrugs(), Offense("35A")), canModify: true);

        Assert.True(section.Find("#nibrs-drug-priority-second").HasAttribute("disabled"));
        section.Find("#nibrs-drug-priority-first").Change("C");
        section.Find("#nibrs-drug-priority-second").Change("H");
        section.Find("#nibrs-drug-priority-first").Change("");
        section.Find("[data-testid=nibrs-drug-priority-save]").Click();

        Assert.Empty(Assert.Single(_nibrs.DrugPriorities));
    }

    [Fact]
    public void A_chosen_order_says_so_and_can_go_back_to_the_agencys()
    {
        var section = Render(Data(FourDrugs(["E", "A"]), Offense("35A")), canModify: true);

        Assert.Contains("as chosen for this incident", Text(section, "nibrs-drug-priority"));
        Assert.Equal("E", section.Find("#nibrs-drug-priority-first").GetAttribute("value"));
        section.FindAll("[data-testid=nibrs-drug-priority] button").Single(b => b.TextContent.Contains("agency's order")).Click();

        Assert.Empty(Assert.Single(_nibrs.DrugPriorities));
    }

    [Fact]
    public void The_derived_none_is_shown_as_derived_and_can_still_be_answered()
    {
        var none = new IncidentNibrsPropertySegmentDto("1", NibrsCodes.PropertyLossType.Describe("1"), [], null, null, [], Derived: true);
        var section = Render(Data(new IncidentNibrsPropertyDto(false, [none], null), Offense(attempted: "A", derived: "1")), canModify: true);

        Assert.Contains("derived", Text(section, "nibrs-offense-property-derived"));
        Assert.Contains("without being asked", Text(section, "nibrs-property-derived"));
        // An attempt allows both answers; Unknown overrides the derived None (D9).
        var select = section.Find($"#nibrs-offense-property-{OffenseId:N}");
        Assert.Equal(["", "1", "8"], select.QuerySelectorAll("option").Select(o => o.GetAttribute("value")).ToArray());

        select.Change("8");

        Assert.Equal((OffenseId, "8", (IReadOnlyList<string>?)null), Assert.Single(_nibrs.PropertyLosses));
    }

    [Fact]
    public void Only_the_answers_the_code_lists_allow_for_the_saved_status_are_offered()
    {
        // A completed 280 takes None only (error 081), an attempted one None or Unknown (the derived-None test).
        var section = Render(Data(new IncidentNibrsPropertyDto(false, [], null), Offense("280", "C")), canModify: true);

        var offered = section.FindAll($"#nibrs-offense-property-{OffenseId:N} option").Select(o => o.GetAttribute("value")).Skip(1).ToList();
        Assert.Equal(["1"], offered);
    }

    [Fact]
    public void A_stored_answer_the_status_no_longer_allows_stays_selectable_so_it_can_be_cleared()
    {
        // Unknown was answered while the 23H was attempted; completed, it allows neither answer (error 081).
        var section = Render(Data(new IncidentNibrsPropertyDto(false, [], null), Offense("23H", "C", loss: "8")), canModify: true);

        var select = section.Find($"#nibrs-offense-property-{OffenseId:N}");
        Assert.Equal(["", "8"], select.QuerySelectorAll("option").Select(o => o.GetAttribute("value")).ToArray());
        select.Change("");

        Assert.Equal((OffenseId, (string?)null, (IReadOnlyList<string>?)null), Assert.Single(_nibrs.PropertyLosses));
    }

    [Fact]
    public void Without_property_read_an_offense_says_its_property_is_withheld_not_that_nothing_is_answered()
    {
        var section = Render(Data(IncidentNibrsPropertyDto.WithheldPart, Offense()));

        Assert.Contains("withheld", Text(section, "nibrs-offense-property-withheld"));
        Assert.DoesNotContain("Not answered", Text(section, "nibrs-offense-property"));
    }

    [Fact]
    public void While_an_offense_form_is_open_the_property_controls_are_not_offered()
    {
        var section = Render(Data(FourDrugs(), Offense("35A", "C", loss: "1", notSeized: ["E"])), canModify: true);
        Assert.NotEmpty(section.FindAll("[data-testid=nibrs-offense-property] select"));

        section.FindAll("button").First(b => b.TextContent.Trim() == "Edit").Click();

        Assert.NotEmpty(section.FindAll("[data-testid=nibrs-offense-form]"));
        Assert.Empty(section.FindAll("[data-testid=nibrs-offense-property] select"));
        Assert.Empty(section.FindAll("[data-testid=nibrs-drug-priority] select"));
    }

    [Fact]
    public void A_stored_drug_choice_with_three_entries_or_fewer_is_shown_and_can_be_dropped()
    {
        var property = new IncidentNibrsPropertyDto(false, [],
            new IncidentNibrsDrugPriorityDto(["E", "A"], ["A", "E"], true, [Drug("E", 10, "GM")], [], []));
        var section = Render(Data(property, Offense("35A")), canModify: true);

        Assert.Contains("applies only when more than three drug entries are seized", Text(section, "nibrs-drug-priority-kept"));
        section.Find("[data-testid=nibrs-drug-priority-kept] button").Click();

        Assert.Empty(Assert.Single(_nibrs.DrugPriorities));
    }

    [Fact]
    public void A_drug_choice_picked_and_not_saved_is_not_carried_to_another_incident()
    {
        var panel = _context.Render<IncidentNibrsPropertyPanel>(p => p
            .Add(c => c.IncidentId, IncidentId)
            .Add(c => c.Property, FourDrugs())
            .Add(c => c.Expected, true)
            .Add(c => c.CanModify, true));
        panel.Find("#nibrs-drug-priority-first").Change("C");

        IReadOnlyList<string>? sent = null;
        panel.Render(p => p
            .Add(c => c.IncidentId, Guid.NewGuid())
            .Add(c => c.OnDrugPriority, (IReadOnlyList<string> drugs) => sent = drugs));
        panel.Find("[data-testid=nibrs-drug-priority-save]").Click();

        Assert.NotNull(sent);
        Assert.Empty(sent);
    }

    [Fact]
    public void An_offense_whose_status_allows_no_answer_shows_no_control()
    {
        // A completed 23H reports its property, never None or Unknown.
        Assert.Empty(NibrsOffenseFields.PropertyLossAnswers("23H", "C"));
        var section = Render(Data(new IncidentNibrsPropertyDto(false, [], null), Offense("23H", "C")), canModify: true);

        Assert.Empty(section.FindAll("[data-testid=nibrs-offense-property] select"));
        Assert.Contains("Not answered", Text(section, "nibrs-offense-property"));
    }

    [Fact]
    public void A_refused_answer_shows_the_stored_answer_again_and_says_why()
    {
        var section = Render(Data(new IncidentNibrsPropertyDto(false, [], null), Offense(attempted: "A")), canModify: true);
        var loads = _nibrs.Loads;
        _nibrs.Failure = new DomainException("incident.locked", "Someone else holds the incident's lock.");

        section.Find($"#nibrs-offense-property-{OffenseId:N}").Change("1");

        Assert.Single(_nibrs.PropertyLosses);
        Assert.True(_nibrs.Loads > loads);
        Assert.Contains("Someone else holds the incident's lock.", section.Find(".alert-danger").TextContent);
        Assert.Equal("", section.Find($"#nibrs-offense-property-{OffenseId:N}").GetAttribute("value"));
    }

    [Fact]
    public void A_35A_answered_none_sends_the_drug_types_not_seized_with_the_answer()
    {
        var section = Render(Data(new IncidentNibrsPropertyDto(false, [], null), Offense("35A", "C", loss: "1", notSeized: ["E"])), canModify: true);

        var selects = section.FindAll("[data-testid=nibrs-offense-not-seized] select");
        Assert.Equal("E", selects[0].GetAttribute("value"));
        selects[1].Change("A");
        section.Find("[data-testid=nibrs-offense-not-seized-save]").Click();

        var sent = Assert.Single(_nibrs.PropertyLosses);
        Assert.Equal("1", sent.Loss);
        Assert.Equal(["E", "A"], sent.NotSeized!);
    }

    [Fact]
    public void Changing_a_35A_answer_away_from_none_clears_its_drug_types()
    {
        var section = Render(Data(new IncidentNibrsPropertyDto(false, [], null), Offense("35A", "A", loss: "1", notSeized: ["E"])), canModify: true);

        section.Find($"#nibrs-offense-property-{OffenseId:N}").Change("8");

        Assert.Equal((OffenseId, "8", (IReadOnlyList<string>?)null), Assert.Single(_nibrs.PropertyLosses));
    }

    [Fact]
    public void A_reader_who_may_not_modify_sees_the_answers_and_no_control()
    {
        var section = Render(Data(FourDrugs(), Offense("35A", "C", loss: "1", notSeized: ["E", "A"])));

        Assert.Empty(section.FindAll("[data-testid=nibrs-offense-property] select"));
        Assert.Empty(section.FindAll("[data-testid=nibrs-drug-priority] select"));
        Assert.Empty(section.FindAll("[data-testid=nibrs-drug-priority] button"));
        var answer = Text(section, "nibrs-offense-property");
        Assert.Contains("1 = None", answer);
        Assert.Contains("Drug types not seized: E = ", answer);
    }

    public void Dispose() => _context.Dispose();
}
