using System.Reflection;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.UI.Components;
using Modules.Records.UI.Services;

namespace Modules.Records.UI.Tests.Nibrs;

/// <summary>
/// The NIBRS section of the classic arrest page (roadmap 1.2, PR 8; the classic citation page that showed it too went in
/// classic retirement B6). It says how the apprehension is reported,
/// shows DE 43 to 52 with the record's suggestions for blank fields, and, while the record is edited, saves the fields
/// (a citation never sends DE 43, which is always S) and switches whether each linked incident reports it as its
/// arrestee. A refusal is shown on the section and the report is read again.
/// </summary>
public sealed class ArrestNibrsSectionTests : IDisposable
{
    private static readonly Guid RecordId = Guid.NewGuid();
    private static readonly Guid IncidentId = Guid.NewGuid();

    private readonly BunitContext _context = new();
    private readonly Recording _nibrs = new();

    public ArrestNibrsSectionTests()
    {
        _context.Services.AddSingleton<IArrestNibrsService>(_nibrs.Proxy);
        _context.Services.AddScoped<FragmentLanding>();
        _context.Services.AddSingleton<INibrsReportService>(DispatchProxy.Create<INibrsReportService, Unused>());
        _context.Services.AddSingleton<ICurrentUserContext>(DispatchProxy.Create<ICurrentUserContext, NoPermissions>());
    }

    private static NibrsArrestReportDto Report(NibrsArrestReportKind kind = NibrsArrestReportKind.Arrestee, string? reason = null,
        NibrsArresteeDetails? details = null, IReadOnlyList<NibrsFinding>? findings = null) =>
        new(NibrsArrestSourceKind.Arrest, RecordId,
            details ?? new NibrsArresteeDetails { TypeOfArrest = "O", ArrestOffenseCode = "13A", Age = "34" },
            new NibrsArresteeSource("O", "13A", ["13A", "13B"], "34", "M", "W", "N"),
            kind, null, reason, "AR2026000001", new DateOnly(2026, 11, 20), true,
            [new NibrsArrestRecordDto(NibrsArrestSourceKind.Arrest, RecordId, "AR-2026-000001", true, true, 10000)],
            [new NibrsLinkedIncidentDto(true, IncidentId, "26-004512", true, true, "01", "N", 10004)],
            findings ?? []);

    private IRenderedComponent<ArrestNibrsSection> Render(NibrsArrestReportDto report, bool canModify,
        NibrsArrestSourceKind kind = NibrsArrestSourceKind.Arrest)
    {
        _nibrs.Report = report;
        return _context.Render<ArrestNibrsSection>(p => p
            .Add(c => c.Kind, kind)
            .Add(c => c.RecordId, RecordId)
            .Add(c => c.CanModify, canModify));
    }

    [Fact]
    public void A_reader_sees_how_it_is_reported_its_fields_and_its_incidents_and_nothing_to_change()
    {
        var section = Render(Report(), canModify: false);

        Assert.Contains("Reported as the arrestee of the linked incidents", section.Find("[data-testid=arrest-nibrs-report-kind]").TextContent);
        Assert.Contains("AR2026000001", section.Find("[data-testid=arrest-nibrs-transaction]").TextContent);
        var fields = section.Find("[data-testid=arrest-nibrs-fields]").TextContent;
        Assert.Contains("13A Aggravated Assault", fields);
        Assert.Contains("age 34", fields);
        var incident = section.Find("[data-testid=arrest-nibrs-incidents] li");
        Assert.Equal("app/incidents/by-number/10004", incident.QuerySelector("a")!.GetAttribute("href"));
        Assert.Contains("Reported as its arrestee", incident.TextContent);
        Assert.Empty(section.FindAll("button"));
        Assert.Empty(section.FindAll("input[role=switch]"));
    }

    [Fact]
    public void The_apprehensions_other_records_link_the_classic_arrest_and_the_React_citation()
    {
        // The classic citation page went in classic retirement B6: a citation of the same apprehension opens the React
        // citation by its number, an arrest still its classic page.
        var report = Report() with
        {
            Records =
            [
                new NibrsArrestRecordDto(NibrsArrestSourceKind.Arrest, RecordId, "AR-2026-000001", true, true, 10000),
                new NibrsArrestRecordDto(NibrsArrestSourceKind.Arrest, Guid.NewGuid(), "AR-2026-000002", true, true, 10001),
                new NibrsArrestRecordDto(NibrsArrestSourceKind.Citation, Guid.NewGuid(), "CT-2026-000009", true, true, 10009),
            ],
        };

        var links = Render(report, canModify: false).FindAll("[data-testid=arrest-nibrs-apprehension] a");

        Assert.Equal(["arrests/10001", "app/citations/by-number/10009"], links.Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void Each_kind_of_report_says_what_it_means()
    {
        Assert.Contains("Group B Arrest Report of its own", Render(Report(NibrsArrestReportKind.GroupB), false).Markup);
        Assert.Contains("once a linked incident reports a Group A offense", Render(Report(NibrsArrestReportKind.WaitingForIncident), false).Markup);
        Assert.Contains("Not reported to NIBRS: Another agency reports this arrest.",
            Render(Report(NibrsArrestReportKind.NotReportable, "Another agency reports this arrest."), false).Markup);
    }

    [Fact]
    public void A_blank_field_shows_the_records_suggestion()
    {
        var section = Render(Report(details: new NibrsArresteeDetails()), canModify: false);

        var fields = section.Find("[data-testid=arrest-nibrs-fields]").TextContent;
        Assert.Contains("suggested: O = On-View Arrest", fields);
        Assert.Contains("suggested from the charges: 13A", fields);
        Assert.Contains("suggested: age 34 · male · White", fields);
    }

    [Fact]
    public void An_editor_saves_the_fields_and_the_section_reads_the_report_again()
    {
        var section = Render(Report(), canModify: true);
        var loads = _nibrs.Loads;

        section.FindAll("button").Single(b => b.TextContent.Contains("Edit NIBRS fields")).Click();
        _context.JSInterop.VerifyFocusAsyncInvoke().Arguments[0].ShouldBeElementReferenceTo(section.Find("#arrest-nibrs-type"));
        section.Find("#arrest-nibrs-offense").Change("13B");
        section.Find("#arrest-nibrs-armed-0").Change("12");
        section.Find("#arrest-nibrs-armed-0-automatic").Change(true);
        section.Find("#arrest-nibrs-sex").Change("F");
        section.Find("[data-testid=arrest-nibrs-form] button.btn-primary").Click();

        var (kind, id, details) = Assert.Single(_nibrs.Updated);
        Assert.Equal((NibrsArrestSourceKind.Arrest, RecordId), (kind, id));
        Assert.Equal(("O", "13B", "34", "F"), (details.TypeOfArrest, details.ArrestOffenseCode, details.Age, details.Sex));
        Assert.Equal([new NibrsWeapon("12", Automatic: true)], details.ArmedWith);
        Assert.True(_nibrs.Loads > loads);
        Assert.Empty(section.FindAll("[data-testid=arrest-nibrs-form]"));
    }

    [Fact]
    public void A_citation_never_sends_a_type_of_arrest()
    {
        var section = Render(Report(details: new NibrsArresteeDetails { TypeOfArrest = "S" }), canModify: true, NibrsArrestSourceKind.Citation);

        Assert.Contains("S = Summoned/Cited", section.Find("[data-testid=arrest-nibrs-fields]").TextContent);
        section.FindAll("button").Single(b => b.TextContent.Contains("Edit NIBRS fields")).Click();
        Assert.Empty(section.FindAll("#arrest-nibrs-type"));
        section.Find("[data-testid=arrest-nibrs-form] button.btn-primary").Click();

        var (kind, _, details) = Assert.Single(_nibrs.Updated);
        Assert.Equal(NibrsArrestSourceKind.Citation, kind);
        Assert.Null(details.TypeOfArrest);
    }

    [Fact]
    public void An_editor_switches_whether_an_incident_reports_it_and_a_refusal_is_said()
    {
        var section = Render(Report(), canModify: true);

        section.Find("input[role=switch]").Change(false);
        Assert.Equal((IncidentId, false), Assert.Single(_nibrs.Switched));

        _nibrs.Failure = new InvalidOperationException("Incident 26-004512 is voided, so its links do not change.");
        section.Find("input[role=switch]").Change(false);
        Assert.Contains("is voided", section.Find("[data-testid=arrest-nibrs-error]").TextContent);
    }

    [Fact]
    public void A_type_of_arrest_of_another_agency_is_shown_and_offered()
    {
        var section = Render(Report(details: new NibrsArresteeDetails { TypeOfArrest = "X" }), canModify: true);

        Assert.Contains("X = Not reported here", section.Find("[data-testid=arrest-nibrs-fields]").TextContent);
        section.FindAll("button").Single(b => b.TextContent.Contains("Edit NIBRS fields")).Click();
        var types = section.FindAll("#arrest-nibrs-type option").Select(o => o.GetAttribute("value")).ToArray();
        Assert.Equal(["", "O", "S", "T", "X"], types);
        Assert.DoesNotContain("09C", section.FindAll("#arrest-nibrs-offense option").Select(o => o.GetAttribute("value")));
    }

    [Fact]
    public void An_incident_the_reader_may_not_open_has_no_link_and_no_switch()
    {
        // As the server gives it: no id, number or Group A answer for an incident the reader may not open.
        var report = Report() with { Incidents = [new NibrsLinkedIncidentDto(false, null, null, true, false, null, null)] };
        var section = Render(report, canModify: true);

        var row = section.Find("[data-testid=arrest-nibrs-incidents] li");
        Assert.Contains("An incident you cannot open", row.TextContent);
        Assert.DoesNotContain("Group A", row.TextContent);
        Assert.Empty(row.QuerySelectorAll("a"));
        Assert.Empty(row.QuerySelectorAll("input"));
    }

    [Fact]
    public void A_refused_save_keeps_the_form_and_says_why()
    {
        var section = Render(Report(), canModify: true);
        section.FindAll("button").Single(b => b.TextContent.Contains("Edit NIBRS fields")).Click();
        _nibrs.Failure = new InvalidOperationException("Arrest AR-2026-000001 is locked by another user.");

        section.Find("[data-testid=arrest-nibrs-form] button.btn-primary").Click();

        Assert.Contains("locked by another user", section.Find("[data-testid=arrest-nibrs-error]").TextContent);
        Assert.Single(section.FindAll("[data-testid=arrest-nibrs-form]"));
    }

    [Fact]
    public void When_the_page_reads_the_record_again_the_section_does_too_and_drops_a_form_on_the_older_report()
    {
        var section = Render(Report(), canModify: true);
        section.FindAll("button").Single(b => b.TextContent.Contains("Edit NIBRS fields")).Click();
        var loads = _nibrs.Loads;
        // The page saved the arrest with another person, and the server refilled DE 47 to 50.
        _nibrs.Report = Report(details: new NibrsArresteeDetails { TypeOfArrest = "O", ArrestOffenseCode = "13A", Age = "52" });

        section.Render(p => p.Add(c => c.Revision, 1));

        Assert.True(_nibrs.Loads > loads);
        Assert.Empty(section.FindAll("[data-testid=arrest-nibrs-form]"));
        Assert.Contains("age 52", section.Find("[data-testid=arrest-nibrs-fields]").TextContent);
    }

    [Fact]
    public void Leaving_edit_mode_drops_the_form_without_reading_the_report_again()
    {
        var section = Render(Report(), canModify: true);
        section.FindAll("button").Single(b => b.TextContent.Contains("Edit NIBRS fields")).Click();
        var loads = _nibrs.Loads;

        section.Render(p => p.Add(c => c.CanModify, false));

        Assert.Empty(section.FindAll("[data-testid=arrest-nibrs-form]"));
        Assert.Equal(loads, _nibrs.Loads);
    }

    [Fact]
    public void A_link_to_the_section_lands_on_it_once_the_report_has_loaded_and_only_once_per_navigation()
    {
        // As the incident's arrestee findings and the NIBRS work queue link to it.
        var nav = _context.Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("arrests/10000#nibrs-section");

        var section = Render(Report(), canModify: false);

        var heading = section.Find("h5");
        Assert.Equal("-1", heading.GetAttribute("tabindex"));
        Assert.Equal("nibrs-section", section.Find("[data-testid=arrest-nibrs-section]").Id);
        _context.JSInterop.VerifyFocusAsyncInvoke().Arguments[0].ShouldBeElementReferenceTo(heading);

        // Later renders leave the reader where they are; so does a section the page rebuilt on reloading the record
        // (after a lock is freed, say), as the address still names the section.
        section.Render(p => p.Add(c => c.Revision, 1));
        section.Dispose();
        Render(Report(), canModify: false);
        Assert.Equal(1, Focuses());

        // Coming back to it from another page is a new navigation, which lands again.
        nav.NavigateTo("citations/10004");
        nav.NavigateTo("arrests/10000#nibrs-section");
        Render(Report(), canModify: false);
        Assert.Equal(2, Focuses());
    }

    [Fact]
    public void The_section_lands_only_once_its_report_is_shown_not_while_it_loads()
    {
        _context.Services.GetRequiredService<NavigationManager>().NavigateTo("arrests/10000#nibrs-section");
        var pending = new TaskCompletionSource<NibrsArrestReportDto>();
        _nibrs.Pending = pending;

        var section = Render(Report(), canModify: false);

        Assert.Contains("Loading…", section.Markup);
        Assert.Equal(0, Focuses());

        pending.SetResult(Report());
        section.WaitForAssertion(() => Assert.Single(section.FindAll("[data-testid=arrest-nibrs-fields]")));
        Assert.Equal(1, Focuses());
    }

    [Fact]
    public void A_section_whose_report_could_not_be_read_still_lands_to_say_so()
    {
        _context.Services.GetRequiredService<NavigationManager>().NavigateTo("arrests/10000#nibrs-section");
        _nibrs.LoadFailure = new InvalidOperationException("The NIBRS report could not be read.");

        var section = Render(Report(), canModify: false);

        Assert.Contains("could not be read", section.Find("[data-testid=arrest-nibrs-error]").TextContent);
        _context.JSInterop.VerifyFocusAsyncInvoke().Arguments[0].ShouldBeElementReferenceTo(section.Find("h5"));
    }

    [Fact]
    public void Without_a_link_to_the_section_nothing_moves()
    {
        _context.Services.GetRequiredService<NavigationManager>().NavigateTo("arrests/10000#arrest-charges");

        Render(Report(), canModify: false);

        Assert.Equal(0, Focuses());
    }

    private int Focuses() => _context.JSInterop.Invocations.Count(i => i.Identifier == FocusIdentifier);

    /// <summary>What <c>ElementReference.FocusAsync</c> calls.</summary>
    private const string FocusIdentifier = "Blazor._internal.domWrapper.focus";

    public void Dispose() => _context.Dispose();

    private sealed class Recording
    {
        public Recording()
        {
            Proxy = DispatchProxy.Create<IArrestNibrsService, Recorder>();
            ((Recorder)(object)Proxy).Owner = this;
        }

        public IArrestNibrsService Proxy { get; }
        public NibrsArrestReportDto Report { get; set; } = null!;
        public int Loads { get; set; }
        public Exception? Failure { get; set; }

        /// <summary>A report still on its way: <c>GetAsync</c> answers when it is set.</summary>
        public TaskCompletionSource<NibrsArrestReportDto>? Pending { get; set; }

        /// <summary>Why reading the report fails, when it does.</summary>
        public Exception? LoadFailure { get; set; }
        public List<(NibrsArrestSourceKind Kind, Guid Id, NibrsArresteeDetails Details)> Updated { get; } = [];
        public List<(Guid IncidentId, bool Report)> Switched { get; } = [];
    }

    public class Recorder : DispatchProxy
    {
        internal object? Owner { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var owner = (Recording)Owner!;
            switch (targetMethod!.Name)
            {
                case nameof(IArrestNibrsService.GetAsync):
                    owner.Loads++;
                    if (owner.LoadFailure is { } loadFailure)
                        return Task.FromException<NibrsArrestReportDto>(loadFailure);
                    return owner.Pending?.Task ?? Task.FromResult(owner.Report);
                case nameof(IArrestNibrsService.UpdateAsync):
                    if (owner.Failure is { } updateFailure)
                        return Task.FromException(updateFailure);
                    owner.Updated.Add(((NibrsArrestSourceKind)args![0]!, (Guid)args[1]!, (NibrsArresteeDetails)args[2]!));
                    return Task.CompletedTask;
                case nameof(IArrestNibrsService.SetLinkReportingAsync):
                    if (owner.Failure is { } switchFailure)
                        return Task.FromException(switchFailure);
                    owner.Switched.Add(((Guid)args![2]!, (bool)args[3]!));
                    return Task.CompletedTask;
                default:
                    throw new NotSupportedException(targetMethod.Name);
            }
        }
    }

    /// <summary>A service the report status panel injects; these tests never record an answer.</summary>
    public class Unused : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new NotSupportedException($"{targetMethod?.Name} is not used by these tests.");
    }

    /// <summary>A reader with no permissions, for the report status panel.</summary>
    public class NoPermissions : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.ReturnType == typeof(bool) ? false : null;
    }
}
