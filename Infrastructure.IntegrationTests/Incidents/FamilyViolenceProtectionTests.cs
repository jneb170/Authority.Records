using System.Text.Json;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Incidents.FamilyViolence;
using Modules.Records.Application.Incidents.Queries.GetIncidentReadiness;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Incidents;

/// <summary>
/// Post-MVP item 7, PR 1: a victim of family violence may be protected, so the section names nobody anywhere, is on the agency's own print and
/// on no release copy, and the audit trail says which parts changed and never what they say.
/// </summary>
public sealed class FamilyViolenceProtectionTests : FamilyViolenceHarness
{
    private static readonly IReadOnlySet<string> Everything = new HashSet<string>(Permissions.Agency);

    public FamilyViolenceProtectionTests() => ActWith(Everything);

    private async Task<(Guid IncidentId, Guid Victim)> AnsweredAsync(bool protectedVictim = true)
    {
        var incidentId = await ReportAsync();
        var victim = await OnReportAsync(incidentId, "Pseudovictim", "Alma");
        if (protectedVictim)
            await Send(new RecordVictimPseudonymCommand(victim, "A.B.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 6, 15)));
        await SaveAsync(incidentId, new("Yes", ChildrenPresent: true, EarlierViolence: "Unknown", OrderRequestedBy: "Victim", Victims:
            [new(victim, At(Occurred.AddHours(1)), BreathingImpeded: true, Injury: "Visible", InjuriesPhotographed: true)]));
        return (incidentId, victim);
    }

    private static ReportSection? Section(RecordReport report) => report.Sections.SingleOrDefault(s => s.Code == PrintSections.FamilyViolence);

    private static string Text(ReportSection section) => string.Join("\n", section.Blocks.SelectMany(b => b switch
    {
        ReportFields f => f.Fields.Select(x => $"{x.Label}: {x.Value}"),
        ReportTable t => t.Rows.Select(r => string.Join(" | ", r)).Prepend(string.Join(" | ", t.Headers)).Concat(t.Rows.Count == 0 ? [t.Empty!] : []),
        ReportNote n => [n.Text],
        _ => throw new InvalidOperationException(b.GetType().Name),
    }));

    [Fact]
    public async Task The_section_names_nobody_to_anybody()
    {
        var (incidentId, victim) = await AnsweredAsync();
        var nameId = await NameOfAsync(victim);

        foreach (var reader in new[] { Everything, Everything.Except([Permissions.RecordsPseudonym]).ToHashSet() })
        {
            ActWith(reader);
            var json = JsonSerializer.Serialize(await ReadAsync(incidentId));
            Assert.Contains(victim.ToString(), json, StringComparison.Ordinal);
            foreach (var name in new[] { "Pseudovictim", "Alma", "A.B.", nameId.ToString() })
                Assert.DoesNotContain(name, json, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task The_incidents_print_has_the_section_with_each_victim_by_their_number_on_the_report()
    {
        var (incidentId, _) = await AnsweredAsync();

        var report = await Send(new PrintIncidentReportCommand(incidentId));

        Assert.Equal(
            """
            Is this family violence?: Yes, this is family violence
            Children present: Yes
            Earlier family violence between them: Not known
            Emergency protective order asked for by: The victim
            Victim | Written notice | Injury | Injuries photographed | Breathing or circulation impeded
            Victim 1 | Given 06/15/2026 00:30 CDT | Visible | Yes | Yes
            """.ReplaceLineEndings("\n"), Text(Section(report)!));
        // The persons table says who Victim 1 is, by the pseudonym, and no other part of the print by name.
        var printed = JsonSerializer.Serialize(report.Sections.Select(s => s.Blocks.Cast<object>()));
        Assert.DoesNotContain("Pseudovictim", printed, StringComparison.OrdinalIgnoreCase);
        var person = Assert.IsType<ReportTable>(report.Sections.Single(s => s.Code == PrintSections.Persons).Blocks[0]).Rows.Single();
        Assert.Equal(("Victim 1", "A.B. (pseudonym)"), (person[0], person[1]));

        await using var db = CreateDb();
        Assert.Contains(PrintSections.FamilyViolence, (await db.RecordOutputs.IgnoreQueryFilters().SingleAsync()).Sections, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_print_says_the_section_is_unanswered_only_where_the_report_shows_signs_and_the_agency_can_leave_it_out()
    {
        var plain = await ReportAsync();
        Assert.Null(Section(await Send(new PrintIncidentReportCommand(plain))));
        var signaled = await ReportAsync();
        await AssaultAsync(signaled, "SE");
        Assert.Equal("Nobody has said yet whether this is family violence.", Text(Section(await Send(new PrintIncidentReportCommand(signaled)))!));

        await SaveAsync(plain, new("No"));
        Assert.Equal("Is this family violence?: No", Text(Section(await Send(new PrintIncidentReportCommand(plain)))!));
        var victim = await OnReportAsync(plain, "Harlow", "Wren");
        await SaveAsync(plain, new("No", Victims: [new(victim, NoticeNotGiven: "Refused")]));
        Assert.EndsWith("Victim | Written notice\nVictim 1 | Not given: The victim refused it", Text(Section(await Send(new PrintIncidentReportCommand(plain)))!), StringComparison.Ordinal);
        await SaveAsync(plain, new("Possible"));
        Assert.EndsWith("No victims listed.", Text(Section(await Send(new PrintIncidentReportCommand(plain)))!), StringComparison.Ordinal);

        await SettingAsync(ConfigurationKeys.IncidentPrintSectionsOff, PrintSections.FamilyViolence);
        Assert.Null(Section(await Send(new PrintIncidentReportCommand(plain))));
        Assert.NotNull(Section(await Send(new PrintIncidentReportCommand(plain, Sections: [PrintSections.FamilyViolence]))));
    }

    [Fact]
    public async Task A_release_copy_has_nothing_of_the_section()
    {
        var (incidentId, victim) = await AnsweredAsync();
        var request = await Send(new LogReleaseRequestCommand("Quentin Requesterly", null, null, ReleaseRequests.Media, ReleaseRequests.Email, "The offense report.",
            DateTime.UtcNow.AddMinutes(-5), IncidentIds: [incidentId]));

        foreach (var kind in new[] { ReleaseCopies.Report, ReleaseCopies.BasicInformation })
        {
            var copy = await Send(new GetReleaseCopyQuery(await Send(new CreateReleaseCopyCommand(request.Id, incidentId, kind))));
            var elements = copy!.Sections.SelectMany(s => s.Elements).ToList();
            Assert.Contains(elements, e => e.Key == "incident.number");
            Assert.DoesNotContain(copy.Sections, s => s.Title.Contains("family", StringComparison.OrdinalIgnoreCase));
            foreach (var part in new[] { "family", "breath", "protective order", "written notice", "children" })
                Assert.DoesNotContain(elements, e => $"{e.Key} {e.Label} {e.Value}".Contains(part, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task The_audit_trail_says_which_parts_changed_and_what_they_say_only_in_the_values()
    {
        var (incidentId, victim) = await AnsweredAsync();

        await using var db = CreateDb();
        var row = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.ActionType == "FamilyViolenceUpdated");
        Assert.Equal((incidentId, "Family violence section changed: answers, notice to the victim, victims."),
            (row.AggregateId, row.Message));
        var said = $"{row.Message} {AuditLogValues.WithoutValues(row.Payload)}";
        foreach (var answer in new[] { "Yes", "Visible", "Unknown", "breath", "Officer", victim.ToString() })
            Assert.DoesNotContain(answer, said, StringComparison.OrdinalIgnoreCase);
        // The answers are among the old and new values beside it, for who may read the section (1.4, "Old and new values").
        Assert.Contains("\"Yes\"", row.Payload);

        // A save that recorded nothing has an entry of its own request (D5, D10): it names the incident and leaves the section out.
        await SaveAsync(incidentId, Input(await ReadAsync(incidentId)));
        await Assert.ThrowsAsync<ValidationException>(() => SaveAsync(incidentId, new("No", EarlierViolence: "Unknown", Victims: [new(victim, Injury: "Visible")])));
        var asked = Audit.Entries.Where(e => e.EventType == nameof(SaveFamilyViolenceCommand)).ToList();
        Assert.Equal(2, asked.Count);
        foreach (var entry in asked)
        {
            Assert.Contains(AuditSubject.ById(AuditSubjects.Incident, incidentId), entry.Subjects);
            var kept = $"{entry.Message} {entry.Payload}";
            foreach (var answer in new[] { "Visible", "Unknown", "Refused", "\"Yes\"", "\"No\"", victim.ToString() })
                Assert.DoesNotContain(answer, kept, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Contains(Audit.Entries, e => e.EventType == nameof(GetFamilyViolenceQuery) && e.Subjects.Contains(AuditSubject.ById(AuditSubjects.Incident, incidentId)));

        // Word for word what the same save says of a report that is not family violence.
        var plain = await ReportAsync();
        await SaveAsync(plain, new("No", Victims: [new(await OnReportAsync(plain, "Harlow", "Wren"), NoticeNotGiven: "Refused")]));
        Assert.Equal(row.Message, (await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(r => r.ActionType == "FamilyViolenceUpdated" && r.AggregateId == plain)).Message);
    }

    /// <summary>A person whose name record is kept from the reader is not in the report's people for them, nor in the section, and their save says nothing of it.</summary>
    [Fact]
    public async Task A_victim_who_is_hidden_from_the_user_is_not_shown_and_not_lost_by_their_save()
    {
        var (incidentId, victim) = await AnsweredAsync(protectedVictim: false);
        await AssaultAsync(incidentId, "SE", await NameOfAsync(victim));
        var recorded = Input(await ReadAsync(incidentId));
        Assert.True((await SaveAsync(incidentId, recorded with { Victims = [recorded.Victims![0] with { Injury = "Serious" }] })).OrderMandatory);
        var other = await OnReportAsync(incidentId, "Harlow", "Wren");
        await HoldForCourtOrderAsync(AuditSubjects.Name, await NameOfAsync(victim));
        ActWith(Everything.Except([Permissions.CourtOrderCarryOut]).ToHashSet());

        var shown = await ReadAsync(incidentId);
        Assert.Empty(shown.Victims);
        Assert.Equal([other], shown.People.Select(p => p.InvolvementId));
        Assert.DoesNotContain(shown.Points, p => p.InvolvementId == victim);
        // Nor in the audit log, where the change of their injury names nobody: it is about somebody whose record is closed.
        async Task<string> LoggedAsync() => string.Join('\n', (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(ActionType: "FamilyViolenceUpdated")))).Items.Select(r => r.Payload));
        Assert.DoesNotContain("Serious", await LoggedAsync());
        // Nor told that a victim with a family relationship is missing here, which would say that there is one.
        Assert.DoesNotContain(FamilyViolencePoints.Unlisted, CodesOf(shown));
        var saved = await SaveAsync(incidentId, Input(shown) with { ChildrenPresent = false, Victims = [new(other, NoticeNotGiven: "Other")] });
        Assert.Equal([other], saved.Victims.Select(v => v.InvolvementId));
        // Named by hand, they are nobody on this report.
        Assert.Equal("Choose a person who is on this report.", Assert.Single((await Assert.ThrowsAsync<ValidationException>(() =>
            SaveAsync(incidentId, Input(saved) with { Victims = [new(victim)] }))).Errors).ErrorMessage);
        // An answer that does not go with what is recorded of the hidden one is saved as if there were nobody, and so is no answer.
        foreach (var answer in new[] { "No", null, "Yes" })
        {
            saved = await SaveAsync(incidentId, new(answer));
            Assert.Equal((answer, 0), (saved.Answer, saved.Victims.Count));
        }

        await SaveAsync(incidentId, new("No"));

        // Whoever may see them finds them as they were recorded, beside an answer under which nothing is said of a mandatory order.
        ActWith(Everything);
        var log = await LoggedAsync();
        Assert.Contains("\"New\":\"Serious\"", log);
        Assert.DoesNotContain("\"About\"", log);
        var found = await ReadAsync(incidentId);
        Assert.Equal(("No", false), (found.Answer, found.OrderMandatory));
        var kept = Assert.Single(found.Victims);
        Assert.Equal((victim, "Serious", true), (kept.InvolvementId, kept.Injury, kept.BreathingImpeded));
        Assert.NotNull(kept.NoticeGivenAt);
    }

    [Fact]
    public async Task A_report_is_not_said_to_be_complete_for_a_victim_the_user_is_not_shown()
    {
        await SettingAsync(ConfigurationKeys.IncidentRequiredFields, IncidentReportRequirements.FamilyViolence);
        var (incidentId, victim) = await AnsweredAsync(protectedVictim: false);
        async Task<bool> OwedAsync() => (await Send(new GetIncidentReadinessQuery(incidentId))).Missing.Contains(IncidentReportRequirements.FamilyViolence);
        Assert.False(await OwedAsync());

        await HoldForCourtOrderAsync(AuditSubjects.Name, await NameOfAsync(victim));
        ActWith(Everything.Except([Permissions.CourtOrderCarryOut]).ToHashSet());

        Assert.Contains(FamilyViolencePoints.Victims, CodesOf(await ReadAsync(incidentId)));
        Assert.True(await OwedAsync());
    }

    [Fact]
    public async Task Another_agency_and_a_user_without_the_permission_get_nothing_of_it()
    {
        var (incidentId, _) = await AnsweredAsync();
        var version = (await ReadAsync(incidentId)).Version;

        ActWith(Everything.Except([Permissions.IncidentWrite]).ToHashSet());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SaveFamilyViolenceCommand(incidentId, version, new("No", Victims: []))));
        ActWith(Everything.Except([Permissions.IncidentRead]).ToHashSet());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetFamilyViolenceQuery(incidentId)));

        ActWith(Everything);
        ActAs(UserB, AgencyB);
        Assert.Null(await Send(new GetFamilyViolenceQuery(incidentId)));
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new SaveFamilyViolenceCommand(incidentId, version, new("No", Victims: []))));
        ActAs(UserA, AgencyA);
        Assert.Equal("Yes", (await ReadAsync(incidentId)).Answer);
    }
}
