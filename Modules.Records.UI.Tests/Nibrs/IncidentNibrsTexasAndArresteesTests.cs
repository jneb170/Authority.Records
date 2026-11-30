using System.Reflection;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.UI.Components;
using Modules.Records.UI.Services;

namespace Modules.Records.UI.Tests.Nibrs;

/// <summary>
/// The incident NIBRS section's Arrestees, Texas family violence and Texas Segment 9 panels (roadmap 1.2, PR 7b).
/// Arrestee rows link to their records and list their own findings, and a row the reader may not open shows neither.
/// The family violence panel says what is reported and why, and offers the override to an editor. The Segment 9 editor
/// sends the line as the commands take it, shows the extended block only for 03, 06 or 08, and keeps a refused line.
/// </summary>
public sealed class IncidentNibrsTexasAndArresteesTests : IDisposable
{
    private static readonly Guid IncidentId = Guid.NewGuid();
    private static readonly Guid ArrestId = Guid.NewGuid();

    private readonly BunitContext _context = new();
    private readonly RecordingNibrs _nibrs = new();

    public IncidentNibrsTexasAndArresteesTests()
    {
        _context.Services.AddSingleton<IIncidentNibrsService>(_nibrs.Proxy);
    }

    // ----- Arrestees -----

    private static IncidentArresteeDto Openable() => new(1, "01", "N", true, NibrsArrestSourceKind.Arrest, ArrestId, "26-000123",
        new DateOnly(2026, 11, 2), "T", new NibrsArresteeDetails { TypeOfArrest = "T", ArrestOffenseCode = "13A" },
        [new NibrsArrestRecordDto(NibrsArrestSourceKind.Arrest, ArrestId, "A-123", true, true, 10003)]);

    private static IncidentArresteeDto Withheld() => new(2, "02", "M", false, null, null, null, null, null, null, null);

    [Fact]
    public void An_arrestee_row_links_to_its_record_and_lists_its_own_findings()
    {
        var mine = new NibrsFinding("665", NibrsFindingSeverity.Error, "Arrestee", ArrestId, "Arrestee 01: A-123",
            "The arrest date (DE 42) is earlier than the incident date (DE 3).");
        var other = new NibrsFinding("201", NibrsFindingSeverity.Error, "Offense", Guid.NewGuid(), "13A", "Something else.");

        var panel = _context.Render<IncidentArresteesPanel>(p => p
            .Add(c => c.Arrestees, [Openable()])
            .Add(c => c.Findings, [mine, other]));

        var row = panel.Find("[data-testid=nibrs-arrestee]");
        Assert.Equal("arrests/10003#nibrs-section", row.QuerySelector("a")!.GetAttribute("href"));
        Assert.Contains("Arrest A-123", row.TextContent);
        Assert.Contains("13A", row.TextContent);
        Assert.Contains("arrested 2026-11-02", row.TextContent);
        var finding = Assert.Single(panel.FindAll("[data-testid=nibrs-arrestee-finding]"));
        Assert.Contains("earlier than the incident date", finding.TextContent);
        // It names no record, so it links none: the row's own link is above it.
        Assert.Empty(finding.QuerySelectorAll("a"));
        Assert.Contains("correct their arrestee fields in each record's NIBRS reporting section, and an arrest date or number on the record itself",
            panel.Find("[data-testid=nibrs-arrestees-where]").TextContent);
    }

    [Fact]
    public void A_finding_that_names_the_record_to_correct_links_it_to_that_records_NIBRS_section()
    {
        // FBI error 601 as the check words it for the robbery's arrest (audit item 9).
        var missing = new NibrsFinding("601", NibrsFindingSeverity.Error, "Arrestee", ArrestId, "Arrestee 01: Arrest A-123",
            "Enter the arrest offense (DE 45) on Arrest A-123.");

        var panel = _context.Render<IncidentArresteesPanel>(p => p
            .Add(c => c.Arrestees, [Openable()])
            .Add(c => c.Findings, [missing]));

        var finding = panel.Find("[data-testid=nibrs-arrestee-finding]");
        var link = Assert.Single(finding.QuerySelectorAll("a"));
        Assert.Equal("arrests/10003#nibrs-section", link.GetAttribute("href"));
        Assert.Equal("Arrest A-123", link.TextContent);
        Assert.Equal("Error: Enter the arrest offense (DE 45) on Arrest A-123. (FBI error 601)",
            System.Text.RegularExpressions.Regex.Replace(finding.TextContent, @"\s+", " ").Trim());
    }

    [Fact]
    public void Each_record_a_finding_names_links_to_its_own_page_and_only_a_whole_name_counts()
    {
        var citationId = Guid.NewGuid();
        var arrestee = Openable() with
        {
            Records =
            [
                new NibrsArrestRecordDto(NibrsArrestSourceKind.Arrest, ArrestId, "A-12", true, true, 10003),
                new NibrsArrestRecordDto(NibrsArrestSourceKind.Citation, citationId, "C-7", true, false, 20005),
            ],
        };
        var together = new NibrsFinding("RMS-006", NibrsFindingSeverity.Warning, "Arrestee", ArrestId, "Arrestee 01",
            "Arrest A-12 (with Citation C-7) are reported as one apprehension.");
        // "Arrest A-12" begins "Arrest A-123", another record's name, which is not this row's.
        var other = new NibrsFinding("601", NibrsFindingSeverity.Error, "Arrestee", ArrestId, "Arrestee 01", "Enter the age on Arrest A-123.");

        var panel = _context.Render<IncidentArresteesPanel>(p => p
            .Add(c => c.Arrestees, [arrestee])
            .Add(c => c.Findings, [together, other]));

        var findings = panel.FindAll("[data-testid=nibrs-arrestee-finding]");
        Assert.Equal(
            [("arrests/10003#nibrs-section", "Arrest A-12"), ("citations/20005#nibrs-section", "Citation C-7")],
            findings[0].QuerySelectorAll("a").Select(a => (a.GetAttribute("href"), a.TextContent)).ToList());
        Assert.Contains("Arrest A-12 (with Citation C-7) are reported as one apprehension.", findings[0].TextContent);
        Assert.Empty(findings[1].QuerySelectorAll("a"));
        Assert.Contains("Enter the age on Arrest A-123.", findings[1].TextContent);
    }

    [Fact]
    public void A_row_the_reader_may_not_open_shows_no_link_and_no_findings()
    {
        var finding = new NibrsFinding("665", NibrsFindingSeverity.Error, "Arrestee", null, "Arrestee 02", "Withheld.");
        var panel = _context.Render<IncidentArresteesPanel>(p => p
            .Add(c => c.Arrestees, [Withheld()])
            .Add(c => c.Findings, [finding]));

        var row = panel.Find("[data-testid=nibrs-arrestee]");
        Assert.Contains("a record you cannot open", row.TextContent);
        Assert.DoesNotContain("Withheld", row.TextContent);
        Assert.Empty(row.QuerySelectorAll("a"));
        Assert.Empty(panel.FindAll("[data-testid=nibrs-arrestee-finding]"));
        // Nothing is linked, so the line under the rows does not point to links.
        var where = panel.Find("[data-testid=nibrs-arrestees-where]").TextContent;
        Assert.Contains("are corrected on those records", where);
        Assert.DoesNotContain("linked above", where);
    }

    [Fact]
    public void No_arrestees_render_nothing()
    {
        Assert.Equal(string.Empty, _context.Render<IncidentArresteesPanel>().Markup.Trim());
    }

    // ----- Family violence -----

    private IRenderedComponent<TexasFamilyViolencePanel> FamilyViolence(TexasFamilyViolenceIndicator indicator, bool canModify, Action<bool?>? chosen = null) =>
        _context.Render<TexasFamilyViolencePanel>(p => p
            .Add(c => c.Indicator, indicator)
            .Add(c => c.CanModify, canModify)
            .Add(c => c.OnOverride, (bool? v) => chosen?.Invoke(v)));

    [Fact]
    public void Family_violence_says_what_is_reported_and_why()
    {
        var derived = FamilyViolence(new(true, true, null, "A victim's relationship to an offender is SE = Victim Was Spouse."), canModify: false);
        Assert.Contains("Y = Yes", derived.Find("[data-testid=nibrs-family-violence]").TextContent);
        Assert.Contains("as the relationships say", derived.Find("[data-testid=nibrs-family-violence]").TextContent);
        Assert.Contains("Victim Was Spouse", derived.Markup);
        Assert.Empty(derived.FindAll("select"));

        var choice = FamilyViolence(new(true, null, null, "A relationship is OK."), canModify: false);
        Assert.Contains("a choice is needed", choice.Find("[data-testid=nibrs-family-violence]").TextContent);

        var setByHand = FamilyViolence(new(true, true, false, "A victim's relationship is a family relationship."), canModify: false);
        Assert.Contains("N = No", setByHand.Find("[data-testid=nibrs-family-violence]").TextContent);
        Assert.Contains("set by hand", setByHand.Find("[data-testid=nibrs-family-violence]").TextContent);

        // No Segment 8 (no crime against a person or robbery): nothing is shown, not even to an editor.
        Assert.Equal(string.Empty, FamilyViolence(new(false, false, null, ""), canModify: true).Markup.Trim());
    }

    [Fact]
    public void An_editor_sets_or_clears_the_override()
    {
        var chosen = new List<bool?>();
        var panel = FamilyViolence(new(true, null, null, "A relationship is OK."), canModify: true, chosen.Add);

        var select = panel.Find("#nibrs-family-violence-override");
        Assert.Equal("Family violence", panel.Find("label[for=nibrs-family-violence-override]").TextContent);
        select.Change("Y");
        select.Change("N");
        select.Change("");

        Assert.Equal(new bool?[] { true, false, null }, chosen);
    }

    // ----- Segment 9 -----

    private IRenderedComponent<TexasSexualAssaultPanel> SexualAssault(
        IReadOnlyList<IncidentTexasSexOffenseDto>? lines = null, bool offers = false, bool canModify = true, Action? changed = null) =>
        _context.Render<TexasSexualAssaultPanel>(p => p
            .Add(c => c.IncidentId, IncidentId)
            .Add(c => c.Lines, lines ?? [])
            .Add(c => c.Offers, offers)
            .Add(c => c.Victims, [(1, "Victim 001")])
            .Add(c => c.Offenders, [(1, "Offender 01")])
            .Add(c => c.CanModify, canModify)
            .Add(c => c.OnChanged, () => changed?.Invoke()));

    [Fact]
    public void A_reader_who_may_not_edit_sees_the_lines_and_nothing_to_change()
    {
        var line = new IncidentTexasSexOffenseDto(Guid.NewGuid(), "Victim 001 / Offender 01", new TexasSexOffenseLine(1, 1, ["02", "07"], null));

        var panel = SexualAssault([line], offers: true, canModify: false);

        Assert.Contains("02 = Indecency with a Child by Contact", panel.Find("[data-testid=nibrs-texas-sexual-assault]").TextContent);
        Assert.Empty(panel.FindAll("button"));
        Assert.Equal(string.Empty, SexualAssault(canModify: false).Markup.Trim());
    }

    [Fact]
    public void A_standalone_line_with_an_extended_code_asks_for_its_own_data_and_is_sent_as_the_command_takes_it()
    {
        var changed = 0;
        var panel = SexualAssault(changed: () => changed++);

        var add = panel.Find("button.btn-outline-primary");
        Assert.Contains("Add a Texas sexual assault report", add.TextContent);
        add.Click();
        _context.JSInterop.VerifyFocusAsyncInvoke().Arguments[0].ShouldBeElementReferenceTo(panel.Find("#nibrs-seg9-victim"));

        Assert.Empty(panel.FindAll("#nibrs-seg9-victim-age"));
        panel.Find("#nibrs-seg9-code-08").Change(true);
        panel.Find("#nibrs-seg9-code-03").Change(true);
        panel.Find("#nibrs-seg9-victim-age").Change("14");
        panel.Find("#nibrs-seg9-relationship").Change("AQ");
        panel.Find("#nibrs-seg9-injury-N").Change(true);
        panel.Find("#nibrs-seg9-weapon-0").Change("40");
        panel.Find("[data-testid=nibrs-texas-sexual-assault-form] button.btn-primary").Click();

        var (incidentId, lineId, line) = Assert.Single(_nibrs.Saved);
        Assert.Equal((IncidentId, (Guid?)null), (incidentId, lineId));
        Assert.Equal((1, 1), (line.VictimSequenceNumber, line.OffenderSequenceNumber));
        Assert.Equal(["03", "08"], line.Codes);
        Assert.Equal("14", line.Extended!.VictimAge);
        Assert.Equal("AQ", line.Extended.Relationship);
        Assert.Equal(["N"], line.Extended.Injuries);
        Assert.Equal([new NibrsWeapon("40")], line.Extended.Weapons);
        Assert.Equal(1, changed);
        Assert.Empty(panel.FindAll("[data-testid=nibrs-texas-sexual-assault-form]"));
    }

    [Fact]
    public void A_line_without_an_extended_code_sends_no_extended_block_and_editing_starts_from_the_line()
    {
        var id = Guid.NewGuid();
        var line = new IncidentTexasSexOffenseDto(id, "Victim 001 / Offender 01", new TexasSexOffenseLine(1, 1, ["05"], null));
        var panel = SexualAssault([line], offers: true);

        panel.Find("button[aria-label='Edit Victim 001 / Offender 01']").Click();
        Assert.True(panel.Find("#nibrs-seg9-code-05").HasAttribute("checked"));
        panel.Find("#nibrs-seg9-code-04").Change(true);
        panel.Find("[data-testid=nibrs-texas-sexual-assault-form] button.btn-primary").Click();

        var (_, lineId, sent) = Assert.Single(_nibrs.Saved);
        Assert.Equal(id, lineId);
        Assert.Equal(["04", "05"], sent.Codes);
        Assert.Null(sent.Extended);
    }

    [Fact]
    public void A_refused_line_is_shown_on_the_panel_and_the_form_stays()
    {
        _nibrs.Failure = new InvalidOperationException("Victim 001 and offender 01 already have a line (DPS error T-930).");
        var changed = 0;
        var panel = SexualAssault(offers: true, changed: () => changed++);

        panel.Find("button.btn-outline-primary").Click();
        panel.Find("#nibrs-seg9-code-02").Change(true);
        panel.Find("[data-testid=nibrs-texas-sexual-assault-form] button.btn-primary").Click();

        Assert.Contains("T-930", panel.Find("[data-testid=nibrs-texas-sexual-assault-error]").TextContent);
        Assert.Single(panel.FindAll("[data-testid=nibrs-texas-sexual-assault-form]"));
        Assert.Equal(0, changed);
    }

    [Fact]
    public void A_line_is_removed_and_the_section_reads_the_incident_again()
    {
        var id = Guid.NewGuid();
        var line = new IncidentTexasSexOffenseDto(id, "Victim 001 / Offender 01", new TexasSexOffenseLine(1, 1, ["05"], null));
        var changed = 0;
        var panel = SexualAssault([line], offers: true, changed: () => changed++);

        panel.Find("button[aria-label='Remove Victim 001 / Offender 01']").Click();

        Assert.Equal(id, Assert.Single(_nibrs.Removed));
        Assert.Equal(1, changed);
    }

    private static IncidentTexasSexOffenseDto ExtendedLine(Guid id) => new(id, "Victim 001 / Offender 01", new TexasSexOffenseLine(1, 1, ["03"],
        new TexasSexOffenseDetails
        {
            VictimAge = "14", VictimSex = "F", Relationship = "AQ",
            Weapons = [new NibrsWeapon("13", Automatic: true)], Injuries = ["N"],
        }));

    [Fact]
    public void An_extended_line_is_shown_in_full_without_opening_the_editor()
    {
        var panel = SexualAssault([ExtendedLine(Guid.NewGuid())], offers: true, canModify: false);

        var extended = panel.Find("[data-testid=nibrs-texas-sexual-assault-extended]").TextContent;
        Assert.Contains("Victim: age 14, female", extended);
        Assert.Contains("Offender: not described", extended);
        Assert.Contains("(automatic)", extended);
        Assert.Contains("relationship:", extended);
    }

    [Fact]
    public void Editing_an_extended_line_starts_from_its_block_and_unticking_the_extended_code_drops_it()
    {
        var id = Guid.NewGuid();
        var panel = SexualAssault([ExtendedLine(id)], offers: true);

        panel.Find("button[aria-label='Edit Victim 001 / Offender 01']").Click();
        Assert.Equal("14", panel.Find("#nibrs-seg9-victim-age").GetAttribute("value"));
        Assert.True(panel.Find("#nibrs-seg9-weapon-0-automatic").HasAttribute("checked"));

        // Saved unchanged, the line comes back as it was.
        panel.Find("[data-testid=nibrs-texas-sexual-assault-form] button.btn-primary").Click();
        var (_, _, same) = Assert.Single(_nibrs.Saved);
        Assert.Equal(("14", "F", "AQ"), (same.Extended!.VictimAge, same.Extended.VictimSex, same.Extended.Relationship));
        Assert.Equal([new NibrsWeapon("13", true)], same.Extended.Weapons);
        Assert.Equal(["N"], same.Extended.Injuries);

        // A non-firearm loses "automatic"; without 03, 06 or 08 the block is not sent.
        panel.Find("button[aria-label='Edit Victim 001 / Offender 01']").Click();
        panel.Find("#nibrs-seg9-weapon-0").Change("40");
        Assert.Empty(panel.FindAll("#nibrs-seg9-weapon-0-automatic"));
        panel.Find("#nibrs-seg9-code-03").Change(false);
        panel.Find("#nibrs-seg9-code-02").Change(true);
        Assert.Empty(panel.FindAll("#nibrs-seg9-victim-age"));
        panel.Find("[data-testid=nibrs-texas-sexual-assault-form] button.btn-primary").Click();

        var sent = _nibrs.Saved[1].Line;
        Assert.Equal(["02"], sent.Codes);
        Assert.Null(sent.Extended);
    }

    [Fact]
    public void A_blank_number_is_refused_on_the_panel_rather_than_sent_as_zero()
    {
        var panel = SexualAssault(offers: true);
        panel.Find("button.btn-outline-primary").Click();
        panel.Find("#nibrs-seg9-code-02").Change(true);
        panel.Find("#nibrs-seg9-offender").Change("");

        panel.Find("[data-testid=nibrs-texas-sexual-assault-form] button.btn-primary").Click();

        Assert.Empty(_nibrs.Saved);
        Assert.Contains("Enter the victim's and the offender's numbers", panel.Find("[data-testid=nibrs-texas-sexual-assault-error]").TextContent);
        Assert.Single(panel.FindAll("[data-testid=nibrs-texas-sexual-assault-form]"));
    }

    [Fact]
    public void A_new_line_starts_from_the_first_victim_and_offender_without_one()
    {
        var panel = _context.Render<TexasSexualAssaultPanel>(p => p
            .Add(c => c.IncidentId, IncidentId)
            .Add(c => c.Lines, [new IncidentTexasSexOffenseDto(Guid.NewGuid(), "Victim 001 / Offender 01", new TexasSexOffenseLine(1, 1, ["05"], null))])
            .Add(c => c.Offers, true)
            .Add(c => c.Victims, [(1, "Victim 001"), (2, "Victim 002")])
            .Add(c => c.Offenders, [(1, "Offender 01")])
            .Add(c => c.CanModify, true));

        panel.FindAll("button").Single(b => b.TextContent.Contains("Add a line")).Click();

        Assert.Equal(("2", "1"), (panel.Find("#nibrs-seg9-victim").GetAttribute("value"), panel.Find("#nibrs-seg9-offender").GetAttribute("value")));
    }

    [Fact]
    public void A_refused_removal_is_said_and_the_line_stays()
    {
        _nibrs.Failure = new InvalidOperationException("Incident 2026-0001 is locked by another user.");
        var changed = 0;
        var panel = SexualAssault([ExtendedLine(Guid.NewGuid())], offers: true, changed: () => changed++);

        panel.Find("button[aria-label='Remove Victim 001 / Offender 01']").Click();

        Assert.Contains("locked by another user", panel.Find("[data-testid=nibrs-texas-sexual-assault-error]").TextContent);
        Assert.Equal(0, changed);
    }

    [Fact]
    public void An_open_form_and_its_error_go_when_editing_ends()
    {
        var panel = SexualAssault(offers: true);
        panel.Find("button.btn-outline-primary").Click();
        panel.Find("#nibrs-seg9-offender").Change("");
        panel.Find("[data-testid=nibrs-texas-sexual-assault-form] button.btn-primary").Click();
        Assert.Single(panel.FindAll("[data-testid=nibrs-texas-sexual-assault-error]"));

        panel.Render(p => p.Add(c => c.CanModify, false));

        Assert.Empty(panel.FindAll("[data-testid=nibrs-texas-sexual-assault-form]"));
        Assert.Empty(panel.FindAll("[data-testid=nibrs-texas-sexual-assault-error]"));
    }

    [Fact]
    public void While_another_form_of_the_section_is_open_the_panel_waits_and_keeps_its_own()
    {
        var panel = SexualAssault([ExtendedLine(Guid.NewGuid())], offers: true);
        panel.Find("button[aria-label='Edit Victim 001 / Offender 01']").Click();

        panel.Render(p => p.Add(c => c.Busy, true));

        Assert.Single(panel.FindAll("[data-testid=nibrs-texas-sexual-assault-form]"));
        Assert.True(panel.Find("[data-testid=nibrs-texas-sexual-assault-form] button.btn-primary").HasAttribute("disabled"));
    }

    [Fact]
    public void With_only_the_override_keeping_segment_8_the_blank_choice_says_it_clears_it()
    {
        var panel = FamilyViolence(new(true, null, true, "No crime against a person or robbery: the segment does not apply."), canModify: true);

        Assert.Equal("Clear the override", panel.Find("#nibrs-family-violence-override option[value='']").TextContent);
    }

    public void Dispose() => _context.Dispose();

    /// <summary>Records the Segment 9 calls; any other member is not used by these tests.</summary>
    private sealed class RecordingNibrs
    {
        public RecordingNibrs()
        {
            Proxy = DispatchProxy.Create<IIncidentNibrsService, Recorder>();
            ((Recorder)(object)Proxy).Owner = this;
        }

        public IIncidentNibrsService Proxy { get; }
        public List<(Guid IncidentId, Guid? LineId, TexasSexOffenseLine Line)> Saved { get; } = [];
        public List<Guid> Removed { get; } = [];
        public Exception? Failure { get; set; }
    }

    public class Recorder : DispatchProxy
    {
        internal object? Owner { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var owner = (RecordingNibrs)Owner!;
            if (owner.Failure is { } failure)
                return targetMethod!.ReturnType == typeof(Task<Guid>) ? Task.FromException<Guid>(failure) : Task.FromException(failure);
            switch (targetMethod!.Name)
            {
                case nameof(IIncidentNibrsService.AddTexasSexOffenseAsync):
                    owner.Saved.Add(((Guid)args![0]!, null, (TexasSexOffenseLine)args[1]!));
                    return Task.FromResult(Guid.NewGuid());
                case nameof(IIncidentNibrsService.UpdateTexasSexOffenseAsync):
                    owner.Saved.Add(((Guid)args![0]!, (Guid)args[1]!, (TexasSexOffenseLine)args[2]!));
                    return Task.CompletedTask;
                case nameof(IIncidentNibrsService.RemoveTexasSexOffenseAsync):
                    owner.Removed.Add((Guid)args![1]!);
                    return Task.CompletedTask;
                default:
                    throw new NotSupportedException($"{targetMethod.Name} is not used by these tests.");
            }
        }
    }
}
