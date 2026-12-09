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
/// The Texas drug seizure panel on the classic incident page (roadmap 1.10N PR 6, D17 and D20): shown only where the NIBRS
/// view has its Texas part, it sends the fields and gardens, labs and precursors as <c>SetTexasDrugSeizureCommand</c> takes
/// them, clears them, keeps the form and says why when the save is refused, and offers nothing to a reader who may not
/// modify.
/// </summary>
public sealed class TexasDrugSeizurePanelTests : IDisposable
{
    private static readonly Guid IncidentId = Guid.NewGuid();

    private readonly BunitContext _context = new();
    private readonly RecordingSeizures _nibrs = new();

    public TexasDrugSeizurePanelTests()
    {
        _context.Services.AddSingleton<IIncidentNibrsService>(_nibrs.Proxy);
    }

    private IRenderedComponent<TexasDrugSeizurePanel> Panel(TexasDrugSeizure? seizure, bool canModify,
        IReadOnlyList<IncidentNibrsDrugEntryDto>? overflow = null) =>
        _context.Render<TexasDrugSeizurePanel>(p => p
            .Add(c => c.IncidentId, IncidentId)
            .Add(c => c.Seizure, seizure)
            .Add(c => c.Overflow, overflow ?? [])
            .Add(c => c.CanModify, canModify));

    private static TexasDrugSeizure Stored() => new()
    {
        MarijuanaFieldType = 3,
        MarijuanaFieldCount = 2,
        MethamphetamineLabs = 1,
        Precursors = [new TexasPrecursorChemical(500, "GM")],
    };

    [Fact]
    public void The_panel_is_shown_only_with_the_texas_part_of_the_view()
    {
        var section = new BunitContext();
        try
        {
            var fake = new FakeNibrs();
            section.Services.AddSingleton<IIncidentNibrsService>(fake);
            section.Services.AddSingleton<ICurrentUserContext>(new FakeUser { Permissions = [Permissions.IncidentRead, Permissions.IncidentWrite] });
            section.Services.AddSingleton<IAgencyClock>(new FakeClock());
            section.Services.AddSingleton<INibrsReportService>(new NoReports());
            section.Services.AddSingleton(DispatchProxy.Create<INameService, Unused>());

            IncidentNibrsDto Data(IncidentNibrsTexasDto? texas) => new(IncidentId, [], [], [], [], [],
                new IncidentNibrsAdministrativeDto("TX0000000", "TX", false, false, null, null, null), [], texas);

            fake.Data = Data(null);
            var outside = section.Render<IncidentNibrsSection>(p => p.Add(c => c.IncidentId, IncidentId).Add(c => c.CanModify, true));
            Assert.Empty(outside.FindAll("[data-testid=nibrs-texas-drug-seizure]"));

            fake.Data = Data(new IncidentNibrsTexasDto(new TexasFamilyViolenceIndicator(false, null, null, "No crime against a person."), [], false, Stored()));
            var texas = section.Render<IncidentNibrsSection>(p => p.Add(c => c.IncidentId, IncidentId).Add(c => c.CanModify, false));
            Assert.Contains("Marijuana fields and gardens: 2 Cultivated Fields", texas.Find("[data-testid=nibrs-texas-drug-seizure]").TextContent);
        }
        finally
        {
            section.Dispose();
        }
    }

    [Fact]
    public void The_stored_seizure_and_the_overflow_are_listed()
    {
        var overflow = new IncidentNibrsDrugEntryDto("H", NibrsCodes.DrugType.Describe("H"), 5, "DU", NibrsCodes.DrugMeasurement.Describe("DU"));
        var panel = Panel(Stored(), canModify: false, [overflow]);

        var text = panel.Find("[data-testid=nibrs-texas-drug-seizure]").TextContent;
        Assert.Contains("Clandestine labs: Methamphetamine 1", text);
        Assert.Contains("Precursor chemicals: 500 Gram", text);
        Assert.Contains("H = ", panel.Find("[data-testid=nibrs-texas-drug-overflow]").TextContent);
        Assert.Empty(panel.FindAll("button"));
    }

    [Fact]
    public void A_seizure_is_sent_as_the_command_takes_it()
    {
        var panel = Panel(null, canModify: true);

        panel.FindAll("button").Single(b => b.TextContent.Contains("Enter a drug seizure")).Click();
        panel.Find("#nibrs-seg8-field-type").Change("1");
        panel.Find("#nibrs-seg8-field-count").Change("4");
        panel.Find("#nibrs-seg8-labs-6").Change("2");
        panel.FindAll("button").Single(b => b.TextContent.Contains("Add a precursor chemical")).Click();
        panel.Find("#nibrs-seg8-precursor-0-quantity").Change("12");
        panel.Find("#nibrs-seg8-precursor-0-measurement").Change("LT");
        panel.FindAll("button").Single(b => b.TextContent.Contains("Save the drug seizure")).Click();

        var (incidentId, seizure) = Assert.Single(_nibrs.Saved);
        Assert.Equal(IncidentId, incidentId);
        Assert.NotNull(seizure);
        Assert.Equal(1, seizure.MarijuanaFieldType);
        Assert.Equal(4, seizure.MarijuanaFieldCount);
        Assert.Equal([null, null, null, null, null, 2], seizure.Labs);
        Assert.Equal([new TexasPrecursorChemical(12, "LT")], seizure.Precursors);
        Assert.Empty(panel.FindAll("[data-testid=nibrs-texas-drug-seizure-form]"));
    }

    [Fact]
    public void The_seizure_is_cleared_by_sending_none()
    {
        var panel = Panel(Stored(), canModify: true);

        panel.FindAll("button").Single(b => b.TextContent.Contains("Clear the drug seizure")).Click();

        var (_, seizure) = Assert.Single(_nibrs.Saved);
        Assert.Null(seizure);
    }

    [Fact]
    public void Emptying_every_field_sends_a_clear()
    {
        var panel = Panel(new TexasDrugSeizure { PcpLabs = 1 }, canModify: true);

        panel.FindAll("button").Single(b => b.TextContent.Contains("Edit the drug seizure")).Click();
        Assert.Equal("1", panel.Find("#nibrs-seg8-labs-4").GetAttribute("value"));
        panel.Find("#nibrs-seg8-labs-4").Change("");
        panel.FindAll("button").Single(b => b.TextContent.Contains("Save the drug seizure")).Click();

        Assert.Null(Assert.Single(_nibrs.Saved).Seizure);
    }

    [Fact]
    public void A_refused_save_keeps_the_form_and_says_why()
    {
        var panel = Panel(null, canModify: true);
        _nibrs.Failure = new DomainException(TexasDrugSeizure.RefusalCode,
            "Enter the type of marijuana field or garden and how many were seized together, or neither (T-836, T-837).");

        panel.FindAll("button").Single(b => b.TextContent.Contains("Enter a drug seizure")).Click();
        panel.Find("#nibrs-seg8-field-count").Change("4");
        panel.FindAll("button").Single(b => b.TextContent.Contains("Save the drug seizure")).Click();

        Assert.Contains("T-836", panel.Find("[data-testid=nibrs-texas-drug-seizure-error]").TextContent);
        Assert.Equal("4", panel.Find("#nibrs-seg8-field-count").GetAttribute("value"));
    }

    [Fact]
    public void A_half_filled_precursor_is_sent_for_the_server_to_refuse()
    {
        var panel = Panel(null, canModify: true);

        panel.FindAll("button").Single(b => b.TextContent.Contains("Enter a drug seizure")).Click();
        panel.FindAll("button").Single(b => b.TextContent.Contains("Add a precursor chemical")).Click();
        panel.Find("#nibrs-seg8-precursor-0-measurement").Change("KG");
        panel.FindAll("button").Single(b => b.TextContent.Contains("Save the drug seizure")).Click();

        Assert.Equal([new TexasPrecursorChemical(0, "KG")], Assert.Single(_nibrs.Saved).Seizure!.Precursors);
    }

    [Fact]
    public void While_the_section_is_busy_the_panel_waits_and_keeps_an_open_form()
    {
        var panel = Panel(Stored(), canModify: true);
        panel.FindAll("button").Single(b => b.TextContent.Contains("Edit the drug seizure")).Click();
        panel.Find("#nibrs-seg8-field-count").Change("5");

        panel.Render(p => p.Add(c => c.Busy, true));

        Assert.Equal("5", panel.Find("#nibrs-seg8-field-count").GetAttribute("value"));
        Assert.True(panel.Find("[data-testid=nibrs-texas-drug-seizure-form] button.btn-primary").HasAttribute("disabled"));
    }

    public void Dispose() => _context.Dispose();

    /// <summary>Records the drug seizure saves; any other member is not used by these tests.</summary>
    private sealed class RecordingSeizures
    {
        public RecordingSeizures()
        {
            Proxy = DispatchProxy.Create<IIncidentNibrsService, SeizureRecorder>();
            ((SeizureRecorder)(object)Proxy).Owner = this;
        }

        public IIncidentNibrsService Proxy { get; }
        public List<(Guid IncidentId, TexasDrugSeizure? Seizure)> Saved { get; } = [];
        public Exception? Failure { get; set; }
    }

    public class SeizureRecorder : DispatchProxy
    {
        internal object? Owner { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var owner = (RecordingSeizures)Owner!;
            if (targetMethod!.Name != nameof(IIncidentNibrsService.SetTexasDrugSeizureAsync))
                throw new NotSupportedException($"{targetMethod.Name} is not used by these tests.");
            if (owner.Failure is { } failure)
                return Task.FromException(failure);
            owner.Saved.Add(((Guid)args![0]!, (TexasDrugSeizure?)args[1]));
            return Task.CompletedTask;
        }
    }
}
