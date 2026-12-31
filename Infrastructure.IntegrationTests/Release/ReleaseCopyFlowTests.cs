using System.Text.Json;
using Authority.Records.Testing;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.ModuleAccess.Commands.SetAgencyModule;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Common.Implementations;

namespace Infrastructure.IntegrationTests.Release;

/// <summary>
/// Release copies (roadmap 1.19, PR 3a) through the real pipeline on SQLite: the element catalog read through the 1.7
/// section queries, the protections read to decide (juveniles, children, pseudonyms, ages and locations), free text and
/// its automatic withholding, the preparer's permissions, and the audit trail.
/// </summary>
public sealed partial class ReleaseCopyFlowTests : MasterIndexHarness
{
    private static readonly IReadOnlySet<string> Clerk = new HashSet<string>(Permissions.Agency);
    private static readonly DateTime Adult = new(1980, 6, 1);
    private static DateTime YearsAgo(int years) => DateTime.UtcNow.Date.AddYears(-years);

    public ReleaseCopyFlowTests() => ActWith(Clerk);

    private sealed record Report(Guid IncidentId, Guid RequestId, IReadOnlyList<Guid> People);

    /// <summary>Sets when the incident occurred (the harness's incidents have none, and ages are judged at that date).</summary>
    private async Task OccurredAsync(Guid incidentId, DateTime? occurredUtc)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
        db.Entry(incident).Property(nameof(Incident.OccurredOn)).CurrentValue = occurredUtc;
        await db.SaveChangesAsync();
    }

    private async Task<Report> ReportAsync(params (string Last, string First, DateTime? Dob, string Role)[] people)
    {
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-REL"));
        await OccurredAsync(incidentId, DateTime.UtcNow.AddDays(-5));
        var involvements = new List<Guid>();
        foreach (var (last, first, dob, role) in people)
        {
            var nameId = await CreateNameAsync(last, first, dob);
            involvements.Add(await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId,
                await RoleAsync(PicklistTypes.NameInvolvementRole, role))));
        }
        var request = await Send(new LogReleaseRequestCommand("Quentin Requesterly", null, null, ReleaseRequests.Media,
            ReleaseRequests.Email, "The offense report.", DateTime.UtcNow.AddMinutes(-5), IncidentIds: [incidentId]));
        return new Report(incidentId, request.Id, involvements);
    }

    /// <summary>Gives the incident a location (the incident query reads its projection, so the read models are rebuilt).</summary>
    private async Task SetIncidentLocationAsync(Guid incidentId, Guid? location = null)
    {
        var locationId = location ?? await CreateLocationAsync("Marigold Ct", "Austin");
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            db.Entry(incident).Property(nameof(Incident.LocationId)).CurrentValue = locationId;
            await db.SaveChangesAsync();
        }
        await Send(new RebuildReadModelsCommand());
    }

    private Task<Guid> CopyAsync(Report report, string kind = ReleaseCopies.Report) =>
        Send(new CreateReleaseCopyCommand(report.RequestId, report.IncidentId, kind));

    private async Task<ReleaseCopyDto> WorkbenchAsync(Guid id) => (await Send(new GetReleaseCopyQuery(id)))!;

    private static ReleaseCopyElementDto Element(ReleaseCopyDto copy, string key) =>
        copy.Sections.SelectMany(s => s.Elements).Single(e => e.Key == key);

    private static ReleaseDecisionEntry Include(string key, bool reviewed = false) => new(key, ReleaseCopies.Included, null, null, reviewed, null);

    private Task<string> DecideAsync(Guid copyId, IReadOnlyList<ReleaseDecisionEntry> decisions, IReadOnlyList<ReleaseConfirmationEntry>? confirmations = null) =>
        Send(new SetReleaseCopyDecisionsCommand(copyId, null, decisions, confirmations));

    /// <summary>A copy is of a report: what was typed on its decisions is shown in the audit log to who may read the report, as on the request.</summary>
    [Fact]
    public async Task A_copys_decision_in_the_audit_logs_values_is_for_who_may_read_the_report()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var copyId = await CopyAsync(report);
        await DecideAsync(copyId, [Include("incident.number") with { Note = "Quillfeather checked" }]);
        var reader = new HashSet<string>(Clerk) { Permissions.AuditRead };
        ActWith(reader);
        Assert.Contains("Quillfeather", await PayloadsAsync());
        ActWith(new HashSet<string>(reader.Except([Permissions.IncidentRead])));
        Assert.DoesNotContain("Quillfeather", await PayloadsAsync());
    }

    /// <summary>
    /// What was decided of an arrest on the copy is for who may open the arrest: a later change of the note alone names it nowhere else, and it can be sealed
    /// since, when the report is not (3.3, D25).
    /// </summary>
    [Fact]
    public async Task A_decision_about_an_arrest_in_the_audit_logs_values_is_for_who_may_open_the_arrest()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var arrestId = await ArrestAsync(report, Adult, "AR-26-LOG1", last: "Sealedson");
        var copyId = await CopyAsync(report);
        foreach (var note in new[] { "Quillfeather checked", "Wexcombe checked" })
            await DecideAsync(copyId, [new($"arrest.{arrestId}.when", ReleaseCopies.Withheld, ReleaseReasons.TexasLawEnforcementInterference, note, false, null)]);
        var reader = new HashSet<string>(Clerk.Except([Permissions.RestrictedSealed])) { Permissions.AuditRead };
        ActWith(reader);
        Assert.Contains("Wexcombe checked", await PayloadsAsync());
        ActWith(new HashSet<string>(reader.Except([Permissions.ArrestRead])));
        Assert.DoesNotContain("checked", await PayloadsAsync());

        await SealAsync(RestrictableRecordTypes.Arrest, arrestId);

        ActWith(reader);
        Assert.DoesNotContain("checked", await PayloadsAsync());
    }

    private async Task<string> PayloadsAsync() =>
        string.Concat((await Send(new GetJurisdictionAuditLogsQuery(new() { PageSize = 200, FromUtc = DateTime.UtcNow.AddDays(-1), ToUtc = DateTime.UtcNow.AddDays(1) })))
            .Items.Select(r => r.Payload));

    [Fact]
    public async Task A_basic_information_copy_starts_with_its_basic_elements_included_but_the_complainants_name_and_the_description()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"), ("Suspectson", "Dale", Adult, "Suspect"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report", "Officers responded."));

        var copy = await WorkbenchAsync(await CopyAsync(report, ReleaseCopies.BasicInformation));

        Assert.Equal(ReleaseCopies.Included, Element(copy, "incident.number").Decision);
        Assert.Equal(ReleaseCopies.Included, Element(copy, "incident.offenses").Decision);
        Assert.Null(Element(copy, "incident.description").Decision);
        var complainant = $"person.{report.People[0]}";
        Assert.Equal("Complainant", Element(copy, $"{complainant}.role").Value);
        Assert.Equal(ReleaseCopies.Included, Element(copy, $"{complainant}.role").Decision);
        Assert.Null(Element(copy, $"{complainant}.name").Decision);
        // Not basic information: the suspect, the narratives, anyone's date of birth or address.
        var keys = copy.Sections.SelectMany(s => s.Elements).Select(e => e.Key).ToList();
        Assert.DoesNotContain(keys, k => k.StartsWith($"person.{report.People[1]}", StringComparison.Ordinal));
        Assert.DoesNotContain(keys, k => k.StartsWith("narrative.", StringComparison.Ordinal));
        Assert.DoesNotContain(keys, k => k.EndsWith(".dob", StringComparison.Ordinal));
        Assert.Equal(ReleaseCopies.Draft, copy.Status);
        Assert.Equal(2, copy.Undecided);
    }

    [Theory]
    [InlineData("Suspect")]
    [InlineData("Involved")]
    public async Task A_report_concerning_a_juvenile_in_an_offender_role_cannot_be_prepared(string role)
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"), ("Younger", "Kit", YearsAgo(15), role));

        var error = await Assert.ThrowsAsync<DomainException>(() => CopyAsync(report));

        Assert.Equal("release.juvenile", error.Code);
        await using var db = CreateDb();
        Assert.False(await db.ReleaseCopies.AnyAsync(c => c.RecordId == report.IncidentId));
    }

    private async Task<Guid> ArrestAsync(Report report, DateTime? dob, string number, string last = "Arrestedson", string first = "Lee")
    {
        long recordNumber;
        await using (var db = CreateDb())
            recordNumber = await db.Incidents.Where(i => i.Id == report.IncidentId).Select(i => i.RecordNumber).SingleAsync();
        var nameId = await CreateNameAsync(last, first, dob);
        await Send(new CreateArrestCommand(nameId, DateTime.UtcNow.Date.AddDays(-2).AddHours(10), [recordNumber], number));
        await using var read = CreateDb();
        return await read.Arrests.Where(a => a.NameId == nameId).Select(a => a.Id).SingleAsync();
    }

    [Fact]
    public async Task A_report_with_a_juvenile_arrested_on_a_linked_arrest_cannot_be_prepared()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        await ArrestAsync(report, YearsAgo(16), "AR-26-REL1");

        Assert.Equal("release.juvenile", (await Assert.ThrowsAsync<DomainException>(() => CopyAsync(report))).Code);
    }

    [Fact]
    public async Task An_arrest_that_another_linked_report_makes_a_juveniles_refuses_the_copy_of_this_one()
    {
        // Eighteen at the arrest and on this report; fifteen on an earlier one that the arrest is linked to as well.
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var arrestId = await ArrestAsync(report, YearsAgo(18), "AR-26-REL10");
        var earlierId = await CreateIncidentAsync(number: "26-RELEARLIER");
        await CopyAsync(report);
        await using (var db = CreateDb())
        {
            await db.Incidents.Where(i => i.Id == earlierId).ExecuteUpdateAsync(s => s.SetProperty(i => i.OccurredOn, DateTime.SpecifyKind(YearsAgo(3), DateTimeKind.Utc)));
            db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, earlierId, arrestId, UserA));
            await db.SaveChangesAsync();
        }

        Assert.Equal("release.juvenile", (await Assert.ThrowsAsync<DomainException>(() => CopyAsync(report))).Code);
    }

    [Fact]
    public async Task A_linked_arrests_charges_are_named_once_with_their_counts_and_refuse_the_copy_when_dated_in_childhood()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var arrestId = await ArrestAsync(report, YearsAgo(19), "AR-26-REL9");
        await using (var db = CreateDb())
        {
            var charge = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "BURGLARY OF BUILDING", "Burglary", "A", "Property", "220",
                OffenseLevel.StateJailFelony, false, "PC", "30.02(c)(1)", "22990004");
            var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-20));
            db.AddRange(charge, new ArrestChargeLink(JurisdictionId, arrestId, charge.Id, UserA, 1, 2, day),
                new ArrestChargeLink(JurisdictionId, arrestId, charge.Id, UserA, 2, 1, day.AddDays(1)));
            await db.SaveChangesAsync();
        }
        var arrests = (await WorkbenchAsync(await CopyAsync(report))).Sections.Single(s => s.Title == IncidentReleaseBuilder.Arrests).Elements;
        Assert.Matches(@"^BURGLARY OF BUILDING \([^;]+\), 3 counts$", arrests.Single(e => e.Label == "Arrest 1, charges").Value!);

        // Nineteen now, and fifteen at the offense: the copy is refused, whoever recorded no other date that says so.
        await using (var db = CreateDb())
        {
            (await db.ArrestChargeLinks.FirstAsync(l => l.ArrestId == arrestId)).Change(2, DateOnly.FromDateTime(YearsAgo(4)), null, UserA);
            await db.SaveChangesAsync();
        }
        Assert.Equal("release.juvenile", (await Assert.ThrowsAsync<DomainException>(() => CopyAsync(report))).Code);
    }

    [Fact]
    public async Task A_linked_arrest_gives_its_elements_unless_the_preparer_cannot_read_arrests_or_the_module_is_off()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        await ArrestAsync(report, Adult, "AR-26-REL2");
        var copyId = await CopyAsync(report);

        var arrests = (await WorkbenchAsync(copyId)).Sections.Single(s => s.Title == IncidentReleaseBuilder.Arrests).Elements;
        Assert.Equal(["Arrest 1, person", "Arrest 1, age, sex and race", "Arrest 1, arrested", "Arrest 1, charges"], arrests.Select(e => e.Label));
        Assert.Equal("Arrestedson, Lee", arrests[0].Value);

        ActWith(new HashSet<string>(Clerk.Except([Permissions.ArrestRead])));
        var unread = Element(await WorkbenchAsync(copyId), "arrests");
        Assert.Equal(nameof(ReleaseProtection.Unreadable), unread.Protection);

        // Switched off, the module's records are not in the catalog at all (D22).
        ActWith(Clerk);
        await Send(new SetAgencyModuleCommand(ModuleCatalog.Arrests, Enabled: false, ExpectedVersion: 0));
        Assert.DoesNotContain((await WorkbenchAsync(copyId)).Sections, s => s.Title == IncidentReleaseBuilder.Arrests);
    }

    /// <summary>Roadmap 1.20, D29 (PR 4c): the clerk here may carry court orders out, and so still sees the arrest itself.</summary>
    [Theory]
    [InlineData(16)]
    [InlineData(40)]
    [InlineData(null)]
    public async Task An_arrest_held_for_a_court_order_is_no_part_of_a_copy_and_who_it_was_about_is_taken_out_of_the_text(int? age)
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Original", "Lee Arrestedson was seen running."));
        var arrestId = await ArrestAsync(report, age is { } years ? YearsAgo(years) : null, "AR-26-REL9");
        await HoldForCourtOrderAsync(RestrictableRecordTypes.Arrest, arrestId);
        Assert.Contains(Permissions.CourtOrderCarryOut, Clerk);

        var copy = await WorkbenchAsync(await CopyAsync(report));

        // Neither the arrest, nor a question about it, nor a refusal that would say that there is one.
        Assert.DoesNotContain(copy.Sections.SelectMany(s => s.Elements), e => e.Key.StartsWith("arrest", StringComparison.Ordinal));
        Assert.Empty(copy.RequiredConfirmations);
        Assert.Null(copy.Refusal);
        var narrative = copy.Sections.Single(s => s.Title == IncidentReleaseBuilder.Narratives).Elements.Single();
        Assert.Contains("Lee Arrestedson", narrative.MandatorySpans.Select(s => narrative.Value!.Substring(s.Start, s.Length)));
    }

    /// <summary>The report and the arrest stay, and what they say of the person goes to nobody outside.</summary>
    [Theory]
    [InlineData(ReleaseCopies.Report)]
    [InlineData(ReleaseCopies.BasicInformation)]
    public async Task A_person_whose_name_is_held_for_a_court_order_is_named_in_no_copy(string kind)
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"), ("Suspectson", "Dale", Adult, "Suspect"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Original", "Dale Suspectson ran, then Lee Arrestedson hid."));
        await ArrestAsync(report, Adult, "AR-26-REL8");
        await using (var db = CreateDb())
            foreach (var nameId in await db.Names.Where(n => n.LastOrBusinessName == "Suspectson" || n.LastOrBusinessName == "Arrestedson").Select(n => n.Id).ToListAsync())
                await HoldForCourtOrderAsync(CourtOrders.NameRecord, nameId);
        Assert.Contains(Permissions.CourtOrderCarryOut, Clerk);

        var copy = await WorkbenchAsync(await CopyAsync(report, kind));

        var elements = copy.Sections.SelectMany(s => s.Elements).ToList();
        var arrested = elements.Where(e => e.Key.StartsWith("arrest.", StringComparison.Ordinal) && (e.Key.EndsWith(".person", StringComparison.Ordinal) || e.Key.EndsWith(".details", StringComparison.Ordinal))).ToList();
        Assert.Equal(2, arrested.Count);
        var suspect = elements.Where(e => e.Key.StartsWith($"person.{report.People[1]}", StringComparison.Ordinal) && !e.Key.EndsWith(".role", StringComparison.Ordinal)).ToList();
        Assert.Equal(kind == ReleaseCopies.Report ? 4 : 0, suspect.Count);
        Assert.All([.. arrested, .. suspect], e => Assert.Equal((nameof(ReleaseProtection.Withheld), (string?)null), (e.Protection, e.Value)));
        Assert.NotEqual(nameof(ReleaseProtection.Withheld), Element(copy, $"person.{report.People[0]}.name").Protection);
        foreach (var narrative in elements.Where(e => e.Key.StartsWith("narrative.", StringComparison.Ordinal)))
        {
            var withheld = narrative.MandatorySpans.Select(s => narrative.Value!.Substring(s.Start, s.Length)).ToList();
            Assert.Contains("Dale Suspectson", withheld);
            Assert.Contains("Lee Arrestedson", withheld);
        }
    }

    [Fact]
    public async Task A_report_held_for_a_court_order_is_released_to_nobody()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var draft = await CopyAsync(report);
        await HoldForCourtOrderAsync(RestrictableRecordTypes.Incident, report.IncidentId);

        Assert.Equal("release.held", (await Assert.ThrowsAsync<DomainException>(() => CopyAsync(report))).Code);
        Assert.Equal("release.held", (await Assert.ThrowsAsync<DomainException>(() => WorkbenchAsync(draft))).Code);
    }

    [Fact]
    public async Task An_arrested_person_of_unknown_age_while_arrests_are_switched_off_blocks_the_copy_and_says_why()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        await ArrestAsync(report, null, "AR-26-REL4"); // no date of birth
        var copyId = await CopyAsync(report);
        var arrestKey = Assert.Single((await WorkbenchAsync(copyId)).RequiredConfirmations).Key;
        Assert.StartsWith("arrest.", arrestKey);

        await Send(new SetAgencyModuleCommand(ModuleCatalog.Arrests, Enabled: false, ExpectedVersion: 0));

        // Nobody can read the arrest, so nobody can confirm the age: the copy says the module is off, and fails closed.
        var needed = Assert.Single((await WorkbenchAsync(copyId)).RequiredConfirmations);
        Assert.Equal(($"module.{ModuleCatalog.Arrests}", false), (needed.Key, needed.Confirmed));
        Assert.Contains("switched off", needed.Label);
        Assert.Equal("release.confirmation", (await Assert.ThrowsAsync<DomainException>(() =>
            DecideAsync(copyId, [], [new(ReleaseCopies.AgeConfirmation, arrestKey)]))).Code);
    }

    [Fact]
    public async Task A_closed_requests_copies_are_not_decided_or_discarded_and_decisions_must_be_given()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var copyId = await CopyAsync(report);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new SetReleaseCopyDecisionsCommand(copyId, null, null!)));

        await Send(new CloseReleaseRequestCommand(report.RequestId, null, ReleaseRequests.Withdrawn, "Withdrawn by phone."));

        Assert.Equal("release.closed", (await Assert.ThrowsAsync<DomainException>(() =>
            DecideAsync(copyId, [Include("incident.number")]))).Code);
        Assert.Equal("release.closed", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new DiscardReleaseCopyCommand(copyId, null, "Started in error.")))).Code);
    }

    [Fact]
    public async Task A_cited_person_of_unknown_age_needs_the_clerks_confirmation_which_only_a_citation_reader_sees()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var cited = await CreateNameAsync("Citedson", "Ray"); // no date of birth
        Guid citationId;
        await using (var db = CreateDb())
        {
            var citation = new Citation(JurisdictionId, AgencyA, "Speeding", DateTime.UtcNow.Date.AddDays(-3), "CT-26-REL1");
            citation.UpdateDetails("Speeding", DateTime.UtcNow.Date.AddDays(-3), null, "CT-26-REL1", cited, new UserModificationContext(UserA));
            db.Citations.Add(citation);
            db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, report.IncidentId, citation.Id, UserA));
            await db.SaveChangesAsync();
            citationId = citation.Id;
        }
        var copyId = await CopyAsync(report);

        var needed = Assert.Single((await WorkbenchAsync(copyId)).RequiredConfirmations);
        // Tied to the person the citation names: pointed at someone else, it asks again.
        Assert.Equal(($"citation.{citationId}.name.{cited:N}", false), (needed.Key, needed.Confirmed));
        await DecideAsync(copyId, [], [new(ReleaseCopies.AgeConfirmation, needed.Key)]);
        Assert.True(Assert.Single((await WorkbenchAsync(copyId)).RequiredConfirmations).Confirmed);

        // Without citation.read the clerk learns only that a linked record they cannot read needs one.
        ActWith(new HashSet<string>(Clerk.Except([Permissions.CitationRead])));
        var hidden = Assert.Single((await WorkbenchAsync(copyId)).RequiredConfirmations);
        Assert.Equal("unreadable", hidden.Key);
        Assert.DoesNotContain(citationId.ToString(), JsonSerializer.Serialize(await WorkbenchAsync(copyId)));
    }

    [Fact]
    public async Task A_child_victim_stays_protected_as_an_arrestee_and_in_another_role_on_the_same_report()
    {
        // 17 in Texas: an adult for criminal purposes (not refused), but under the child-victim age of 18.
        var dob = YearsAgo(17).AddDays(-30);
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-REL"));
        await OccurredAsync(incidentId, DateTime.UtcNow.AddDays(-5));
        var teen = await CreateNameAsync("Teenvictim", "Robin", dob);
        var victim = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, teen,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        var suspect = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, teen,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        long recordNumber;
        await using (var db = CreateDb())
            recordNumber = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        await Send(new CreateArrestCommand(teen, DateTime.UtcNow.Date.AddDays(-2).AddHours(10), [recordNumber], "AR-26-REL3"));
        var request = await Send(new LogReleaseRequestCommand("Quentin Requesterly", null, null, ReleaseRequests.Media,
            ReleaseRequests.Email, "The offense report.", DateTime.UtcNow.AddMinutes(-5), IncidentIds: [incidentId]));

        var copy = await WorkbenchAsync(await Send(new CreateReleaseCopyCommand(request.Id, incidentId, ReleaseCopies.BasicInformation)));

        var arrest = copy.Sections.Single(s => s.Title == IncidentReleaseBuilder.Arrests).Elements;
        Assert.All(arrest.Where(e => e.Label.EndsWith("person") || e.Label.Contains("age")), e =>
        {
            Assert.Equal(nameof(ReleaseProtection.Withheld), e.Protection);
            Assert.Null(e.Value);
            Assert.NotEqual(ReleaseCopies.Included, e.Decision);
        });
        Assert.Null(Element(copy, $"person.{victim}.name").Value);
        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(copy), ["Teenvictim", "Robin"]);

        var full = await WorkbenchAsync(await Send(new CreateReleaseCopyCommand(request.Id, incidentId, ReleaseCopies.Report)));
        Assert.Equal(nameof(ReleaseProtection.Withheld), Element(full, $"person.{suspect}.name").Protection);
        Assert.Null(Element(full, $"person.{suspect}.dob").Value);
    }

    [Fact]
    public async Task The_people_listed_on_a_linked_arrest_are_protected_too()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var arrestId = await ArrestAsync(report, Adult, "AR-26-REL5");
        var child = await CreateNameAsync("Arrestchild", "Wren", YearsAgo(9));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Arrest, arrestId, child,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Original", "Wren Arrestchild was found at the scene."));

        // A child victim on the arrest: their name is withheld from the incident's free text.
        var copy = await WorkbenchAsync(await CopyAsync(report));
        var narrative = copy.Sections.Single(s => s.Title == IncidentReleaseBuilder.Narratives).Elements.Single();
        Assert.Contains(narrative.MandatorySpans, s => narrative.Value!.Substring(s.Start, s.Length).Contains("Arrestchild"));

        // A juvenile in an offender role on the arrest refuses the copy (D12(a)).
        var teen = await CreateNameAsync("Arrestsuspect", "Kit", YearsAgo(15));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Arrest, arrestId, teen,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        Assert.Equal("release.juvenile", (await Assert.ThrowsAsync<DomainException>(() => CopyAsync(report))).Code);
    }

    [Fact]
    public async Task A_victim_arrested_on_the_report_is_judged_as_a_child_from_every_recorded_birth_date()
    {
        // The name record has no date of birth; the arrest's copy says 17: a child victim (under 18), not refused (17+).
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var arrestId = await ArrestAsync(report, YearsAgo(17).AddDays(-30), "AR-26-REL6", "Teenvictim", "Robin");
        await using (var db = CreateDb())
        {
            var arrested = await db.Arrests.Where(a => a.Id == arrestId).Select(a => a.NameId).SingleAsync();
            var name = await db.Names.SingleAsync(n => n.Id == arrested);
            db.Entry(name).Property(nameof(Name.DateOfBirth)).CurrentValue = null;
            await db.SaveChangesAsync();
            var victimRole = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
            await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, arrested!.Value, victimRole));
        }

        var copy = await WorkbenchAsync(await CopyAsync(report, ReleaseCopies.BasicInformation));
        var arrest = copy.Sections.Single(s => s.Title == IncidentReleaseBuilder.Arrests).Elements;
        Assert.All(arrest.Where(e => e.Label.EndsWith("person") || e.Label.Contains("age")), e =>
        {
            Assert.Equal(nameof(ReleaseProtection.Withheld), e.Protection);
            Assert.NotEqual(ReleaseCopies.Included, e.Decision);
        });
        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(copy), ["Teenvictim"]);
    }

    [Fact]
    public async Task A_victim_of_unknown_age_arrested_on_the_report_needs_the_child_confirmation_on_the_arrest()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var arrestId = await ArrestAsync(report, null, "AR-26-REL7", "Ageless", "Sky");
        await using (var db = CreateDb())
        {
            var arrested = await db.Arrests.Where(a => a.Id == arrestId).Select(a => a.NameId).SingleAsync();
            await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, arrested!.Value,
                await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        }
        var copyId = await CopyAsync(report);
        var copy = await WorkbenchAsync(copyId);
        var person = Element(copy, $"arrest.{arrestId}.person");
        Assert.Equal(nameof(ReleaseProtection.NeedsAgeConfirmation), person.Protection);
        Assert.EndsWith(".child", person.ConfirmationKey);

        // Confirming "not a juvenile" for the arrest is not "not a child": the name still cannot be included.
        var juvenile = Assert.Single(copy.RequiredConfirmations).Key;
        await DecideAsync(copyId, [], [new(ReleaseCopies.AgeConfirmation, juvenile)]);
        Assert.Equal("release.confirmation-needed", (await Assert.ThrowsAsync<DomainException>(() =>
            DecideAsync(copyId, [Include($"arrest.{arrestId}.person")]))).Code);
        await DecideAsync(copyId, [Include($"arrest.{arrestId}.person")], [new(ReleaseCopies.AgeConfirmation, person.ConfirmationKey!)]);
    }

    [Fact]
    public async Task A_preparer_who_cannot_read_the_people_cannot_judge_the_location_while_anyone_is_protected()
    {
        var report = await ReportAsync(("Childvictim", "Ada", YearsAgo(9), "Victim"));
        await SetIncidentLocationAsync(report.IncidentId);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RecordsRead])));

        var location = Element(await WorkbenchAsync(await CopyAsync(report)), "incident.location");
        Assert.Equal(nameof(ReleaseProtection.Unreadable), location.Protection);
        Assert.Null(location.Value);
        Assert.DoesNotContain("protected", location.ProtectionNote ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_inclusion_the_element_no_longer_allows_shows_as_changed_and_undecided_before_the_next_save()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        await SetIncidentLocationAsync(report.IncidentId);
        var copyId = await CopyAsync(report);
        await DecideAsync(copyId, [Include("incident.location")]);
        var before = await WorkbenchAsync(copyId);
        Assert.False(Element(before, "incident.location").ChangedSinceDecided);

        // A child victim is added: the location now waits for the clerk's confirmation.
        var child = await CreateNameAsync("Childvictim", "Ada", YearsAgo(9));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, child,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        var after = await WorkbenchAsync(copyId);
        Assert.True(Element(after, "incident.location").ChangedSinceDecided);
        Assert.Equal(before.Undecided + 1 + 5, after.Undecided); // the location, and the child's five elements
    }

    [Fact]
    public async Task Without_an_occurred_date_an_age_is_unknown_and_needs_the_clerks_confirmation()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"), ("Suspectson", "Dale", YearsAgo(17).AddDays(2), "Suspect"));
        await OccurredAsync(report.IncidentId, null);

        var copy = await WorkbenchAsync(await CopyAsync(report));

        Assert.Contains(copy.RequiredConfirmations, c => c.Key == $"person.{report.People[1]}" && !c.Confirmed);
        Assert.Equal(nameof(ReleaseProtection.NeedsAgeConfirmation), Element(copy, $"person.{report.People[1]}.name").Protection);
        Assert.Equal(nameof(ReleaseProtection.NeedsAgeConfirmation), Element(copy, $"person.{report.People[0]}.name").Protection);
    }

    [Fact]
    public async Task Only_a_reader_of_the_people_on_a_report_sees_or_makes_their_age_confirmation()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"), ("Suspectson", "Dale", null, "Suspect"));
        var copyId = await CopyAsync(report);
        var key = $"person.{report.People[1]}";

        ActWith(new HashSet<string>(Clerk.Except([Permissions.RecordsRead])));
        var copy = await WorkbenchAsync(copyId);
        Assert.Equal("unreadable", Assert.Single(copy.RequiredConfirmations).Key);
        Assert.DoesNotContain(report.People[1].ToString(), JsonSerializer.Serialize(copy));
        Assert.Equal("release.confirmation", (await Assert.ThrowsAsync<DomainException>(() =>
            DecideAsync(copyId, [], [new(ReleaseCopies.AgeConfirmation, key)]))).Code);

        ActWith(Clerk);
        await DecideAsync(copyId, [], [new(ReleaseCopies.AgeConfirmation, key)]);
        Assert.True(Assert.Single((await WorkbenchAsync(copyId)).RequiredConfirmations).Confirmed);
    }

    [Fact]
    public async Task A_protected_persons_other_recorded_address_and_a_cited_plate_are_withheld_from_free_text()
    {
        var report = await ReportAsync(("Littlewren", "Juniper", YearsAgo(10), "Victim"));
        var home = await CreateLocationAsync("Quillon Way", "Austin");
        await using (var db = CreateDb())
        {
            var name = await db.Names.SingleAsync(n => n.LastOrBusinessName == "Littlewren" && n.FirstName == "Juniper");
            db.Entry(name).Property(nameof(Name.SecondaryLocationId)).CurrentValue = home;
            var citation = new Citation(JurisdictionId, AgencyA, "Speeding", DateTime.UtcNow.Date.AddDays(-3), "CT-26-REL2");
            citation.UpdateDetails("Speeding", DateTime.UtcNow.Date.AddDays(-3), null, "CT-26-REL2",
                await CreateNameAsync("Driverson", "Pat", Adult), new UserModificationContext(UserA));
            db.Citations.Add(citation);
            db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, report.IncidentId, citation.Id, UserA));
            await db.SaveChangesAsync();
            db.CitationVehicles.Add(new CitationVehicle(JurisdictionId, AgencyA, citation.Id, "QXZ4821", null, null, null, null, null, null, false, false));
            await db.SaveChangesAsync();
        }
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report",
            "The child lives at 100 Quillon Way. The car, plate QXZ-4821, left north."));

        var narrative = (await WorkbenchAsync(await CopyAsync(report))).Sections.Single(s => s.Title == IncidentReleaseBuilder.Narratives).Elements.Single();

        var withheld = narrative.MandatorySpans.Select(s => narrative.Value!.Substring(s.Start, s.Length)).ToList();
        Assert.Contains(withheld, w => w.StartsWith("100 Quillon Way", StringComparison.Ordinal));
        Assert.Contains("QXZ-4821", withheld);
    }

    [Fact]
    public async Task A_child_victims_identifying_details_are_withheld_from_the_start_and_never_returned()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"), ("Littlewren", "Juniper", YearsAgo(10), "Victim"));
        var copyId = await CopyAsync(report);
        var copy = await WorkbenchAsync(copyId);
        var child = $"person.{report.People[1]}";

        foreach (var part in new[] { "name", "details", "dob", "contact" })
        {
            var element = Element(copy, $"{child}.{part}");
            Assert.Equal(nameof(ReleaseProtection.Withheld), element.Protection);
            Assert.Null(element.Value);
            Assert.Equal(ReleaseCopies.Withheld, element.Decision);
            Assert.Equal(ReleaseReasons.TexasProtected, element.ReasonCode);
        }
        Assert.Equal("Victim", Element(copy, $"{child}.role").Value);
        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(copy), ["Littlewren", "Juniper"]);

        var error = await Assert.ThrowsAsync<DomainException>(() => DecideAsync(copyId, [Include($"{child}.name")]));
        Assert.Equal("release.protected", error.Code);
    }

    [Fact]
    public async Task A_pseudonym_replaces_the_victims_name_on_the_copy_and_in_its_free_text()
    {
        var report = await ReportAsync(("Pseudovictim", "Alma", Adult, "Victim"));
        await Send(new RecordVictimPseudonymCommand(report.People[0], "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report",
            "Officers spoke to Alma Pseudovictim at the scene. Pseudovictim said the man left on foot."));

        var copyId = await CopyAsync(report);
        var copy = await WorkbenchAsync(copyId);
        var victim = $"person.{report.People[0]}";

        var name = Element(copy, $"{victim}.name");
        Assert.Equal(nameof(ReleaseProtection.Pseudonym), name.Protection);
        Assert.Equal("A.B.", name.Value);
        Assert.Null(Element(copy, $"{victim}.dob").Value);

        var narrative = copy.Sections.Single(s => s.Title == IncidentReleaseBuilder.Narratives).Elements.Single();
        Assert.Equal("Narrative 1", narrative.Label);
        Assert.True(narrative.IsFreeText);
        var withheld = narrative.MandatorySpans.Select(s => narrative.Value!.Substring(s.Start, s.Length)).ToList();
        Assert.Contains("Alma Pseudovictim", withheld);
        Assert.Contains("Pseudovictim", withheld);
        Assert.All(narrative.MandatorySpans, s => Assert.Equal("A.B.", s.Replacement));

        // The pseudonym itself may be included.
        await DecideAsync(copyId, [Include($"{victim}.name")]);
        Assert.Equal(ReleaseCopies.Included, Element(await WorkbenchAsync(copyId), $"{victim}.name").Decision);
    }

    [Fact]
    public async Task A_protected_victims_dates_of_birth_are_withheld_from_free_text_in_every_form_and_no_one_elses()
    {
        // The victim (pseudonym) born 1 June 1980; a witness born 2 March 1975, who is not protected.
        var report = await ReportAsync(("Pseudovictim", "Alma", Adult, "Victim"), ("Bystander", "Ray", new DateTime(1975, 3, 2), "Witness"));
        await Send(new RecordVictimPseudonymCommand(report.People[0], "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report",
            "The victim gave her date of birth as 6/1/1980 (June 1st, 1980). Ray Bystander, born 3/2/1975, saw it."));

        var copyId = await CopyAsync(report);
        var copy = await WorkbenchAsync(copyId);
        var narrative = copy.Sections.Single(s => s.Title == IncidentReleaseBuilder.Narratives).Elements.Single();
        var withheld = narrative.MandatorySpans.Select(s => narrative.Value!.Substring(s.Start, s.Length)).ToList();

        // Roadmap 1.27 PR 3 (the owner's ruling of 7 December 2026 on #569): a protected person's recorded date of birth is a
        // mandatory span, in figures and in words; the witness's is the clerk's to decide.
        Assert.Contains("6/1/1980", withheld);
        Assert.Contains("June 1st, 1980", withheld);
        Assert.DoesNotContain(withheld, w => w.Contains("1975"));
        Assert.All(narrative.MandatorySpans.Where(s => narrative.Value!.Substring(s.Start, s.Length).Contains("1980")),
            s => Assert.Null(s.Replacement));

        // A preparer without records.pseudonym is shown the date masked, and since the copy withholds it they may include
        // the text without withholding it themselves.
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RecordsPseudonym])));
        var masked = Element(await WorkbenchAsync(copyId), narrative.Key);
        Assert.DoesNotContain("1980", masked.Value);
        await DecideAsync(copyId, [Include(narrative.Key, reviewed: true)]);
        Assert.Equal(ReleaseCopies.Included, Element(await WorkbenchAsync(copyId), narrative.Key).Decision);
    }

    [Fact]
    public async Task A_pseudonym_follows_the_victim_through_a_merge_of_their_two_names()
    {
        // The same victim entered twice on the report, the pseudonym recorded on one, then the names merged.
        var report = await ReportAsync(("Pseudovictim", "Alma", Adult, "Victim"), ("Pseudovictim", "Alma M.", Adult, "Victim"));
        await Send(new RecordVictimPseudonymCommand(report.People[1], "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        Guid survivor, retired;
        await using (var db = CreateDb())
        {
            survivor = await db.NameInvolvements.Where(x => x.Id == report.People[0]).Select(x => x.NameId).SingleAsync();
            retired = await db.NameInvolvements.Where(x => x.Id == report.People[1]).Select(x => x.NameId).SingleAsync();
        }
        await Send(new MergeNamesCommand(survivor, retired, [], "Same person"));

        var copy = await WorkbenchAsync(await CopyAsync(report));

        foreach (var person in copy.Sections.Single(s => s.Title == IncidentReleaseBuilder.Persons).Elements.Where(e => e.Key.EndsWith(".name")))
        {
            Assert.Equal(nameof(ReleaseProtection.Pseudonym), person.Protection);
            Assert.Equal("A.B.", person.Value);
        }
        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(copy), ["Pseudovictim"]);
    }

    [Fact]
    public async Task Free_text_needs_the_review_and_a_location_on_a_report_with_a_protected_person_needs_the_confirmation()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"), ("Littlewren", "Juniper", YearsAgo(10), "Victim"));
        var locationId = await CreateLocationAsync("Larkspur Ln", "Austin");
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == report.IncidentId);
            db.Entry(incident).Property(nameof(Incident.LocationId)).CurrentValue = locationId;
            await db.SaveChangesAsync();
        }
        await Send(new RebuildReadModelsCommand()); // the incident query reads its projection
        var copyId = await CopyAsync(report);

        Assert.Equal("release.review", (await Assert.ThrowsAsync<DomainException>(() =>
            DecideAsync(copyId, [Include("incident.description")]))).Code);
        await DecideAsync(copyId, [Include("incident.description", reviewed: true)]);

        var location = Element(await WorkbenchAsync(copyId), "incident.location");
        Assert.Equal(nameof(ReleaseProtection.NeedsLocationConfirmation), location.Protection);
        Assert.Equal("release.confirmation-needed", (await Assert.ThrowsAsync<DomainException>(() =>
            DecideAsync(copyId, [Include("incident.location")]))).Code);
        Assert.StartsWith("incident.location.", location.ConfirmationKey);

        await DecideAsync(copyId, [Include("incident.location")], [new(ReleaseCopies.LocationConfirmation, location.ConfirmationKey!)]);
        var confirmed = Element(await WorkbenchAsync(copyId), "incident.location");
        Assert.True(confirmed.Confirmed);
        Assert.Equal(ReleaseCopies.Included, confirmed.Decision);
        Assert.StartsWith("100 Larkspur Ln", confirmed.Value);

        // Another protected person added to the report: the clerk confirmed about a different set, so is asked again.
        var nameId = await CreateNameAsync("Secondchild", "Ivy", YearsAgo(8));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, nameId,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        var again = Element(await WorkbenchAsync(copyId), "incident.location");
        Assert.NotEqual(location.ConfirmationKey, again.ConfirmationKey);
        Assert.False(again.Confirmed);
        await DecideAsync(copyId, []);
        Assert.Null(Element(await WorkbenchAsync(copyId), "incident.location").Decision);
    }

    private async Task<Guid> PlaceAsync(LocationContent content)
    {
        var location = new Modules.Records.Domain.Factories.LocationFactory().Create(JurisdictionId, content);
        await using var db = CreateDb();
        db.Locations.Add(location);
        await db.SaveChangesAsync();
        return location.Id;
    }

    /// <summary>
    /// Roadmap 1.12, D24: a place's name or description is text somebody typed, so where it is all that says where the incident was,
    /// the clerk reads and decides it, on a basic copy too; where there is a street, only the street and city are offered.
    /// </summary>
    [Fact]
    public async Task A_place_with_no_street_is_decided_as_typed_text_and_a_name_beside_a_street_is_left_out()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        await SetIncidentLocationAsync(report.IncidentId, await PlaceAsync(new LocationContent
        {
            Kind = LocationKinds.NamedPlace, PlaceNames = ["Haggard Park"], City = "Austin",
        }));
        var basic = await CopyAsync(report, ReleaseCopies.BasicInformation);
        var place = Element(await WorkbenchAsync(basic), "incident.location");
        Assert.Equal(("Haggard Park, Austin", null, true), (place.Value, place.Decision, place.IsFreeText));
        Assert.Equal("release.review", (await Assert.ThrowsAsync<DomainException>(() => DecideAsync(basic, [Include("incident.location")]))).Code);

        await SetIncidentLocationAsync(report.IncidentId, await PlaceAsync(new LocationContent
        {
            Kind = LocationKinds.NamedPlace, PlaceNames = ["Harbor House"], StreetNumber = "901", StreetAddress = "Larkspur Ln", City = "Austin",
        }));
        var copy = await WorkbenchAsync(await CopyAsync(report));
        Assert.Equal("901 Larkspur Ln, Austin", Element(copy, "incident.location").Value);
        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(copy), ["Harbor House"]);

        // With coordinates, a place needs no city.
        await SetIncidentLocationAsync(report.IncidentId, await PlaceAsync(new LocationContent
        {
            Kind = LocationKinds.NamedPlace, PlaceNames = ["Harbor House"], StreetNumber = "901", StreetAddress = "Larkspur Ln", Latitude = 30.2672, Longitude = -97.7431,
        }));
        Assert.Equal("901 Larkspur Ln", Element(await WorkbenchAsync(await CopyAsync(report)), "incident.location").Value);
    }

    /// <summary>A protected person may be recorded as living at a place known only by a name; it is withheld as their address would be.</summary>
    [Fact]
    public async Task An_incident_at_the_place_a_protected_person_lives_is_withheld()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"), ("Littlewren", "Juniper", YearsAgo(10), "Victim"));
        var content = new LocationContent { Kind = LocationKinds.NamedPlace, PlaceNames = ["Shady Pines trailer park", "Lot by the creek"], City = "Austin" };
        var home = await PlaceAsync(content);
        await using (var db = CreateDb())
        {
            var child = await db.Names.SingleAsync(n => n.LastOrBusinessName == "Littlewren");
            db.Entry(child).Property(nameof(Name.PrimaryLocationId)).CurrentValue = home;
            await db.SaveChangesAsync();
        }

        // The same place, recorded a second time.
        await SetIncidentLocationAsync(report.IncidentId, await PlaceAsync(content));

        var location = Element(await WorkbenchAsync(await CopyAsync(report)), "incident.location");
        Assert.Equal((nameof(ReleaseProtection.Withheld), null), (location.Protection, location.Value));
    }

    /// <summary>
    /// Roadmap 1.12: a protected person's home known by words no text is searched for ("Trailer", "Home") is still their home when the
    /// incident is at that same record.
    /// </summary>
    [Theory]
    [InlineData(LocationKinds.DescribedPlace, "Trailer behind the barn")]
    [InlineData(LocationKinds.NamedPlace, "Home")]
    public async Task An_incident_at_a_protected_persons_home_known_only_by_common_words_is_withheld(string kind, string words)
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"), ("Littlewren", "Juniper", YearsAgo(10), "Victim"));
        var home = await PlaceAsync(new LocationContent
        {
            Kind = kind, Latitude = 30.2672, Longitude = -97.7431,
            PlaceNames = kind == LocationKinds.NamedPlace ? [words] : [], PlaceDescription = kind == LocationKinds.DescribedPlace ? words : null,
        });
        await using (var db = CreateDb())
        {
            db.Entry(await db.Names.SingleAsync(n => n.LastOrBusinessName == "Littlewren")).Property(nameof(Name.PrimaryLocationId)).CurrentValue = home;
            await db.SaveChangesAsync();
        }
        await SetIncidentLocationAsync(report.IncidentId, home);

        var location = Element(await WorkbenchAsync(await CopyAsync(report)), "incident.location");

        Assert.Equal((nameof(ReleaseProtection.Withheld), null), (location.Protection, location.Value));
    }

    /// <summary>
    /// Roadmap 1.12 PR 3: a home known only by its point is found however the point is written, in the form copied from its record
    /// before the numbers too.
    /// </summary>
    [Fact]
    public async Task A_protected_persons_home_known_by_its_point_is_withheld_however_the_point_is_written()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "Witness"), ("Littlewren", "Juniper", YearsAgo(10), "Victim"));
        var content = new LocationContent { Kind = LocationKinds.CoordinatesOnly, Latitude = 30.2671531, Longitude = -97.7430608 };
        var home = await PlaceAsync(content);
        await using (var db = CreateDb())
        {
            // Recorded before the numbers, and the fill has not reached it.
            await db.Locations.Where(l => l.Id == home).ExecuteUpdateAsync(s => s.SetProperty(l => l.LegacyCoordinatesText, "30.26715300, -97.74306100")
                .SetProperty(l => l.Latitude, (double?)null).SetProperty(l => l.Longitude, (double?)null));
            db.Entry(await db.Names.SingleAsync(n => n.LastOrBusinessName == "Littlewren")).Property(nameof(Name.PrimaryLocationId)).CurrentValue = home;
            db.Entry((await db.NameInvolvements.SingleAsync(x => x.Id == report.People[0])).Snapshot!)
                .Property(nameof(ReportPersonSnapshot.Address)).CurrentValue = "Tent by the creek at 30.2671531, -97.7430608 with the family, Austin";
            await db.SaveChangesAsync();
        }
        // The same place, recorded a second time.
        await SetIncidentLocationAsync(report.IncidentId, await PlaceAsync(content));

        var copy = await WorkbenchAsync(await CopyAsync(report));

        var location = Element(copy, "incident.location");
        Assert.Equal((nameof(ReleaseProtection.Withheld), null), (location.Protection, location.Value));
        var words = Element(copy, $"person.{report.People[0]}.contact");
        var span = Assert.Single(words.MandatorySpans);
        Assert.Equal("30.2671531, -97.7430608", words.Value!.Substring(span.Start, span.Length));
    }

    /// <summary>
    /// Roadmap 1.12 PR 3: a home with no street is found by its point whatever else says where it is, by the text recorded before the numbers
    /// too, while the fill has not read it.
    /// </summary>
    [Theory]
    [InlineData(LocationKinds.CoordinatesOnly, false)]
    [InlineData(LocationKinds.CoordinatesOnly, true)]
    [InlineData(LocationKinds.DescribedPlace, false)]
    [InlineData(LocationKinds.DescribedPlace, true)]
    [InlineData(LocationKinds.NamedPlace, false)]
    [InlineData(LocationKinds.NamedPlace, true)]
    public async Task A_protected_persons_home_with_no_street_is_found_by_its_point_and_by_text_not_read_yet(string kind, bool isUnread)
    {
        const string written = "30.5012, -97.8123";
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "Witness"), ("Littlewren", "Juniper", YearsAgo(10), "Victim"));
        var home = await PlaceAsync(new LocationContent
        {
            Kind = kind, Latitude = 30.5012, Longitude = -97.8123,
            PlaceNames = kind == LocationKinds.NamedPlace ? ["Home"] : [], PlaceDescription = kind == LocationKinds.DescribedPlace ? "Trailer behind the barn" : null,
        });
        await using (var db = CreateDb())
        {
            if (isUnread)
                await db.Locations.Where(l => l.Id == home).ExecuteUpdateAsync(s => s.SetProperty(l => l.LegacyCoordinatesText, written)
                    .SetProperty(l => l.Latitude, (double?)null).SetProperty(l => l.Longitude, (double?)null));
            db.Entry(await db.Names.SingleAsync(n => n.LastOrBusinessName == "Littlewren")).Property(nameof(Name.PrimaryLocationId)).CurrentValue = home;
            db.Entry((await db.NameInvolvements.SingleAsync(x => x.Id == report.People[0])).Snapshot!)
                .Property(nameof(ReportPersonSnapshot.Address)).CurrentValue = $"Tent by the creek at {written} with the family, Austin";
            await db.SaveChangesAsync();
        }

        var words = Element(await WorkbenchAsync(await CopyAsync(report)), $"person.{report.People[0]}.contact");

        var span = Assert.Single(words.MandatorySpans);
        Assert.Equal(written, words.Value!.Substring(span.Start, span.Length));
    }

    /// <summary>
    /// A home with a street, or where two streets cross, is found by its point too, in a text and as the incident's location. Text in its
    /// place that nobody could read as a point is not looked for.
    /// </summary>
    [Theory]
    [InlineData(LocationKinds.Address, "30.2672, -97.7431", "30.2672, -97.7431", true)]
    [InlineData(LocationKinds.Address, "30.2672, -97.7431", "30.26720 -97.74310", true)]
    [InlineData(LocationKinds.Intersection, "30.2672, -97.7431", "30.2672, -97.7431", true)]
    [InlineData(LocationKinds.Address, "Old mill past the bend", "the old mill past the bend", false)]
    [InlineData(LocationKinds.Intersection, "Old mill past the bend", "the old mill past the bend", false)]
    public async Task A_protected_persons_home_with_a_street_is_found_by_its_point(string kind, string recorded, string written, bool found)
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"), ("Littlewren", "Juniper", YearsAgo(10), "Victim"));
        var home = await PlaceAsync(kind == LocationKinds.Address
            ? new LocationContent { StreetNumber = "901", StreetAddress = "Larkspur Ln", City = "Austin", Latitude = 30.2672, Longitude = -97.7431 }
            : new LocationContent { Kind = kind, StreetAddress = "Larkspur", CrossStreetName = "Marigold", City = "Austin", Latitude = 30.2672, Longitude = -97.7431 });
        await using (var db = CreateDb())
        {
            if (!found)
                await db.Locations.Where(l => l.Id == home).ExecuteUpdateAsync(s => s.SetProperty(l => l.LegacyCoordinatesText, recorded)
                    .SetProperty(l => l.Latitude, (double?)null).SetProperty(l => l.Longitude, (double?)null));
            db.Entry(await db.Names.SingleAsync(n => n.LastOrBusinessName == "Littlewren")).Property(nameof(Name.PrimaryLocationId)).CurrentValue = home;
            await db.SaveChangesAsync();
        }
        await SetIncidentLocationAsync(report.IncidentId,
            await PlaceAsync(new LocationContent { Kind = LocationKinds.CoordinatesOnly, Latitude = 30.2672, Longitude = -97.7431 }));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report", $"The drone hovered at {written} for an hour."));

        var copy = await WorkbenchAsync(await CopyAsync(report));

        Assert.Equal(found ? [written] : [], WithheldIn(Assert.Single(Of(copy, "narrative."))));
        Assert.Equal((found ? ReleaseProtection.Withheld : ReleaseProtection.NeedsLocationConfirmation).ToString(), Element(copy, "incident.location").Protection);
    }

    private static IReadOnlyList<string> WithheldIn(ReleaseCopyElementDto element) =>
        element.MandatorySpans.Select(s => element.Value!.Substring(s.Start, s.Length)).ToList();

    /// <summary>
    /// A word of a protected person's compound name says who they are by itself ("Ms. Garcia" of Garcia Lopez), so it is withheld as the
    /// internal prints replace it: in any case, also where it is an ordinary word, as a name of one word is. A particle ("de la", "Santa"),
    /// a word of three letters and what stands in the place of a name ("Baby Girl") are not.
    /// </summary>
    [Theory]
    [InlineData("Garcia Lopez", "Juniper", "Ms. Garcia called. LOPEZ's bike, or lopez-garcia's, was gone.", "Garcia|LOPEZ|lopez|garcia")]
    [InlineData("Garcia Lopez-Quill", "Juniper", "Quill left with the Lopez family for Garciaville.", "Quill|Lopez")]
    [InlineData("De La Cruz", "Juniper", "Cruz met him at the Plaza de la Raza.", "Cruz")]
    [InlineData("Santa Cruz", "Juniper", "He drove her to Santa Fe.", "")]
    [InlineData("Littlewren", "Mary Ann", "Mary said that Ann saw it.", "Mary")]
    [InlineData("White Eagle", "Juniper", "A white Ford left.", "white")]
    [InlineData("Littlewren", "Baby Girl", "The baby slept beside a girl of six. Baby Girl Littlewren was well.", "Baby Girl Littlewren")]
    [InlineData("Littlewren", "Unknown Black Woman", "A black truck passed a woman and a man unknown to her.", "")]
    [InlineData("Person-Williams", "Juniper", "Ms. Person called from the Williams store.", "Person|Williams")]
    [InlineData("Garcia Lopez", "Unknown Person", "A person nobody knew stood by.", "")]
    [InlineData("Garcia - Missing Person", "Juniper", "Garcia is the missing person.", "Garcia")]
    [InlineData("Garcia Lopez", "Unknown White Female", "A white male told a female clerk about Garcia today. Nobody unknown to her came.", "Garcia")]
    public async Task A_word_of_a_protected_persons_compound_name_is_withheld_from_free_text(string last, string first, string text, string withheld)
    {
        var report = await ReportAsync((last, first, YearsAgo(10), "Victim"), ("Complainanta", "Rhea", Adult, "Witness"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report", text));

        var narrative = Assert.Single(Of(await WorkbenchAsync(await CopyAsync(report)), "narrative."));

        Assert.Equal(withheld.Split('|', StringSplitOptions.RemoveEmptyEntries), WithheldIn(narrative));
        Assert.All(narrative.MandatorySpans, s => Assert.Equal((ReleaseReasons.TexasProtected, null), (s.ReasonCode, s.Replacement)));
    }

    /// <summary>
    /// A word of the name that somebody else on the report has too is the clerk's to mark: "John [A.B.]" beside John Garcia's arrest would tell
    /// that A.B. is a Garcia. The same victim listed again, with no pseudonym on that entry, is not somebody else. An address with the word in
    /// it is still text the clerk reads.
    /// </summary>
    [Theory]
    [InlineData("Garcia", "John", "Maria Garcia Lopez|Lopez")]
    [InlineData("Garcia Lopez", "Maria", "Garcia|Maria Garcia Lopez|Garcia|Lopez")]
    public async Task A_word_of_a_compound_name_that_somebody_else_on_the_report_has_is_left_to_the_clerk(string last, string first, string withheld)
    {
        var report = await ReportAsync(("Garcia Lopez", "Maria", Adult, "Victim"), (last, first, Adult, "Witness"),
            ("Complainanta", "Rhea", Adult, "Witness"));
        await Send(new RecordVictimPseudonymCommand(report.People[0], "A.B.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report",
            "John Garcia struck Maria Garcia Lopez twice. Ms. Garcia left, and Ms. Lopez called."));
        await using (var db = CreateDb())
        {
            db.Entry((await db.NameInvolvements.SingleAsync(x => x.Id == report.People[2])).Snapshot!)
                .Property(nameof(ReportPersonSnapshot.Address)).CurrentValue = "4521 Garcia St, Dallas, TX 75201";
            await db.SaveChangesAsync();
        }

        var copy = await WorkbenchAsync(await CopyAsync(report));

        Assert.Equal(withheld.Split('|'), WithheldIn(Assert.Single(Of(copy, "narrative."))));
        Assert.True(Element(copy, $"person.{report.People[2]}.contact").IsFreeText);
    }

    /// <summary>
    /// Whoever wrote the report, and its officers, are somebody else too: the copy names them, so "Officer [A.B.]" for John Garcia would tell
    /// who A.B. is. The officers of an arrest count while it is on the report.
    /// </summary>
    [Theory]
    [InlineData("writer", "Maria Garcia Lopez|Lopez")]
    [InlineData("assisting officer", "Maria Garcia Lopez|Lopez")]
    [InlineData("arresting officer", "Maria Garcia Lopez|Lopez")]
    [InlineData("arresting officer, arrest deleted", "Garcia|Maria Garcia Lopez|Lopez")]
    [InlineData("nobody", "Garcia|Maria Garcia Lopez|Lopez")]
    public async Task A_word_of_a_compound_name_that_an_officer_on_the_report_has_is_left_to_the_clerk(string who, string withheld)
    {
        UserNames[UserA] = who == "writer" ? "John Garcia" : "Preparer Pat";
        var report = await ReportAsync(("Garcia Lopez", "Maria", Adult, "Victim"), ("Complainanta", "Rhea", Adult, "Witness"));
        await Send(new RecordVictimPseudonymCommand(report.People[0], "A.B.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report",
            "Officer Garcia met Maria Garcia Lopez there. Ms. Lopez was calm."));
        var arrestId = await ArrestAsync(report, Adult, "AR-26-REL20");
        await using (var db = CreateDb())
        {
            if (who == "assisting officer")
                db.OfficersOfRecord.Add(OfficerOfRecord.FromOtherAgency(await db.Incidents.SingleAsync(i => i.Id == report.IncidentId),
                    "John Garcia", "Travis County Sheriff", null, 0, UserA, DateTime.UtcNow));
            if (who.StartsWith("arresting officer", StringComparison.Ordinal))
            {
                db.OfficersOfRecord.RemoveRange(await db.OfficersOfRecord.Where(o => o.OwnerId == arrestId).ToListAsync());
                db.OfficersOfRecord.Add(OfficerOfRecord.ForUser(OfficerOwner.Of(await db.Arrests.SingleAsync(a => a.Id == arrestId)),
                    OfficerOfRecordRoles.Arresting, UserB, "John Garcia", null, 0, UserA, DateTime.UtcNow));
            }
            await db.SaveChangesAsync();
            if (who.EndsWith("deleted", StringComparison.Ordinal))
                await db.Arrests.Where(a => a.Id == arrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.IsDeleted, true));
        }

        var narrative = Assert.Single(Of(await WorkbenchAsync(await CopyAsync(report)), "narrative."));

        Assert.Equal(withheld.Split('|'), WithheldIn(narrative));
        // The officer of a deleted arrest is not on the copy, but the text can name him: his word is not put down as the victim's.
        Assert.Equal(who == "nobody" ? "A.B." : null, narrative.MandatorySpans.FirstOrDefault(s => s.Length == "Garcia".Length)?.Replacement);
        Assert.Equal("A.B.", narrative.MandatorySpans[^1].Replacement);
        Assert.StartsWith($"Report\n{UserNames[UserA]}, ", narrative.Value, StringComparison.Ordinal);
    }

    /// <summary>
    /// Somebody who is on the report only by a record that was deleted, is held for a court order or was made on it and taken off has no part on
    /// the copy: a word of a protected person's name that they have too is withheld. The text can still name them, so it is not replaced by
    /// the pseudonym.
    /// </summary>
    [Theory]
    [InlineData("arrest", "", "Maria Garcia Lopez|Lopez")]
    [InlineData("arrest", "with no name record", "Maria Garcia Lopez|Lopez")]
    [InlineData("arrest", "deleted", "Garcia|Maria Garcia Lopez|Garcia|Lopez")]
    [InlineData("arrest", "taken off", "Garcia|Maria Garcia Lopez|Garcia|Lopez")]
    [InlineData("citation", "", "Maria Garcia Lopez|Lopez")]
    [InlineData("citation", "with no name record", "Maria Garcia Lopez|Lopez")]
    [InlineData("citation", "deleted", "Garcia|Maria Garcia Lopez|Garcia|Lopez")]
    [InlineData("witness on an arrest", "", "Maria Garcia Lopez|Lopez")]
    [InlineData("witness on an arrest", "deleted", "Garcia|Maria Garcia Lopez|Garcia|Lopez")]
    [InlineData("witness on an arrest", "held", "Garcia|Maria Garcia Lopez|Garcia|Lopez")]
    public async Task Somebody_whose_record_is_not_on_the_report_any_more_shares_no_word_of_a_compound_name(string on, string since, string withheld)
    {
        var report = await ReportAsync(("Garcia Lopez", "Maria", Adult, "Victim"), ("Complainanta", "Rhea", Adult, "Witness"));
        await Send(new RecordVictimPseudonymCommand(report.People[0], "A.B.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report",
            "John Garcia struck Maria Garcia Lopez twice. Ms. Garcia left, and Ms. Lopez called."));
        Guid recordId;
        if (on == "citation")
        {
            await using var db = CreateDb();
            var number = await Send(new CreateCitationCommand("Speeding", DateTime.UtcNow.Date.AddDays(-3),
                [await db.Incidents.Where(i => i.Id == report.IncidentId).Select(i => i.RecordNumber).SingleAsync()], "CT-26-REL20",
                DefendantNameId: await CreateNameAsync("Garcia", "John", Adult)));
            recordId = await db.Citations.Where(c => c.RecordNumber == number).Select(c => c.Id).SingleAsync();
        }
        else if (on == "arrest")
            recordId = await ArrestAsync(report, Adult, "AR-26-REL21", "Garcia", "John");
        else
        {
            recordId = await ArrestAsync(report, Adult, "AR-26-REL22");
            await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Arrest, recordId, await CreateNameAsync("Garcia", "John", Adult),
                await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        }
        if (since == "held")
            await HoldForCourtOrderAsync(AuditSubjects.Arrest, recordId);
        await using (var db = CreateDb())
        {
            if (since == "taken off")
            {
                await db.Arrests.Where(a => a.Id == recordId).ExecuteUpdateAsync(s => s.SetProperty(a => a.PrimaryIncidentId, report.IncidentId));
                await db.IncidentArrestLinks.Where(l => l.ArrestId == recordId).ExecuteDeleteAsync();
            }
            if (since == "with no name record")
            {
                await db.Arrests.Where(a => a.Id == recordId).ExecuteUpdateAsync(s => s.SetProperty(a => a.NameId, (Guid?)null));
                await db.Citations.Where(c => c.Id == recordId).ExecuteUpdateAsync(s => s.SetProperty(c => c.DefendantNameId, (Guid?)null));
            }
            if (since == "deleted" && on == "citation")
                await db.Citations.Where(c => c.Id == recordId).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsDeleted, true));
            else if (since == "deleted")
                await db.Arrests.Where(a => a.Id == recordId).ExecuteUpdateAsync(s => s.SetProperty(a => a.IsDeleted, true));
        }

        var narrative = Assert.Single(Of(await WorkbenchAsync(await CopyAsync(report)), "narrative."));

        Assert.Equal(withheld.Split('|'), WithheldIn(narrative));
        Assert.All(narrative.MandatorySpans, s => Assert.Equal(s.Length == "Garcia".Length ? null : "A.B.", s.Replacement));
    }

    /// <summary>
    /// Beside the rest of the name a word is the protected person's own, whoever else has it: "[A.B.] Garcia" would print the surname beside
    /// the pseudonym. The word by itself, and John Garcia's name, stay.
    /// </summary>
    [Theory]
    [InlineData("Maria Garcia ran.", "Maria Garcia")]
    [InlineData("Garcia, Maria ran.", "Garcia, Maria")]
    [InlineData("Maria Elena Garcia ran, and Maria E. Garcia fell.", "Maria Elena Garcia|Maria E. Garcia")]
    [InlineData("Elena Garcia ran, and Garcia, Elena fell.", "Elena Garcia|Garcia, Elena")]
    [InlineData("Maria Garcia-Lopez ran from the Garcia-Lopez home.", "Maria Garcia-Lopez|Garcia-Lopez")]
    [InlineData("John Garcia ran. Ms. Garcia fell.", "")]
    public async Task A_word_that_somebody_else_has_is_withheld_beside_the_rest_of_the_protected_persons_name(string text, string withheld)
    {
        var report = await ReportAsync(("Garcia Lopez", "Maria", Adult, "Victim"), ("Garcia", "John", Adult, "Suspect"));
        await Send(new RecordVictimPseudonymCommand(report.People[0], "A.B.", VictimPseudonyms.FamilyViolence, null, new DateOnly(2026, 11, 20)));
        await using (var db = CreateDb())
            await db.Names.Where(n => n.LastOrBusinessName == "Garcia Lopez").ExecuteUpdateAsync(s => s.SetProperty(n => n.MiddleName, "Elena"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report", text));

        var narrative = Assert.Single(Of(await WorkbenchAsync(await CopyAsync(report)), "narrative."));

        Assert.Equal(withheld.Split('|', StringSplitOptions.RemoveEmptyEntries), WithheldIn(narrative));
        Assert.All(narrative.MandatorySpans, s => Assert.Equal("A.B.", s.Replacement));
    }

    /// <summary>The words of whoever is named on a held record are withheld, though they are on the report as well and nothing protects them there.</summary>
    [Fact]
    public async Task The_words_of_the_name_on_a_held_arrest_are_withheld_though_the_person_is_on_the_report_too()
    {
        var report = await ReportAsync(("Garcia Lopez", "Maria", Adult, "Witness"));
        var held = await ArrestAsync(report, Adult, "AR-26-REL23", "Garcia Lopez", "Maria");
        await using (var db = CreateDb())
        {
            var witness = await db.NameInvolvements.Where(x => x.Id == report.People[0]).Select(x => x.NameId).SingleAsync();
            await db.Arrests.Where(a => a.Id == held).ExecuteUpdateAsync(s => s.SetProperty(a => a.NameId, witness));
        }
        await HoldForCourtOrderAsync(AuditSubjects.Arrest, held);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report", "Ms. Garcia left."));

        Assert.Equal(["Garcia"], WithheldIn(Assert.Single(Of(await WorkbenchAsync(await CopyAsync(report)), "narrative."))));
    }

    /// <summary>
    /// The screens mask a victim's name for a preparer without <c>records.pseudonym</c>, and refuse them a text with a masked word that the copy
    /// would print: a word of a compound name is one the copy withholds by itself.
    /// </summary>
    [Fact]
    public async Task What_the_workbench_masks_of_a_compound_name_the_copy_withholds()
    {
        var report = await ReportAsync(("Pseudovictim Garcia", "Alma", Adult, "Victim"));
        await Send(new RecordVictimPseudonymCommand(report.People[0], "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report",
            "Alma Pseudovictim Garcia called. Ms. Garcia said the man left on foot."));
        var copyId = await CopyAsync(report);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RecordsPseudonym])));

        var narrative = Assert.Single(Of(await WorkbenchAsync(copyId), "narrative."));

        var masked = Enumerable.Range(0, narrative.Value!.Length).Where(i => narrative.Value[i] == PseudonymText.MaskCharacter).ToList();
        Assert.Equal("Alma Pseudovictim Garcia".Length + "Garcia".Length, masked.Count);
        Assert.All(masked, i => Assert.Contains(narrative.MandatorySpans, s => s.Start <= i && i < s.Start + s.Length));
        Assert.All(narrative.MandatorySpans, s => Assert.Equal("A.B.", s.Replacement));
    }

    /// <summary>
    /// Roadmap 1.12: another person's address can be words somebody typed that name the child. It is then text on the copy: the name is
    /// withheld in it, and the clerk reads the rest. A street address stays a value to include or not.
    /// </summary>
    [Fact]
    public async Task An_address_in_words_is_text_whose_names_the_copy_withholds()
    {
        var report = await ReportAsync(("Littlewren", "Juniper", YearsAgo(10), "Victim"), ("Complainanta", "Rhea", Adult, "Witness"), ("Bystandersen", "Odd", Adult, "Witness"));
        await using (var db = CreateDb())
        {
            async Task AddressAsync(int person, string address) =>
                db.Entry((await db.NameInvolvements.SingleAsync(x => x.Id == report.People[person])).Snapshot!)
                    .Property(nameof(ReportPersonSnapshot.Address)).CurrentValue = address;
            await AddressAsync(0, "Shed by the creek, Austin");
            await AddressAsync(1, "2 miles south, behind Juniper Littlewren's house, Austin");
            await AddressAsync(2, "4521 Marigold Ct #4, Austin, TX 78701, USA");
            await db.SaveChangesAsync();
        }
        var copyId = await CopyAsync(report);
        var copy = await WorkbenchAsync(copyId);

        var words = Element(copy, $"person.{report.People[1]}.contact");
        Assert.True(words.IsFreeText);
        var span = Assert.Single(words.MandatorySpans);
        Assert.StartsWith("Juniper Littlewren", words.Value![span.Start..]);
        Assert.InRange(span.Length, "Juniper Littlewren".Length, "Juniper Littlewren's".Length);
        Assert.Equal("release.review", (await Assert.ThrowsAsync<DomainException>(() => DecideAsync(copyId, [Include(words.Key)]))).Code);
        Assert.False(Element(copy, $"person.{report.People[2]}.contact").IsFreeText);
        var theirs = Element(copy, $"person.{report.People[0]}.contact");
        Assert.Equal((nameof(ReleaseProtection.Withheld), null, false), (theirs.Protection, theirs.Value, theirs.IsFreeText));
    }

    /// <summary>
    /// Roadmap 1.12: a street or a city in another person's address, or behind a place's name, that only shares a word with a protected
    /// person's name stays: withheld, or a pseudonym in its place, it would tell the requester the word. Their whole name, their name in
    /// the words around it and their own street are withheld all the same.
    /// </summary>
    [Fact]
    public async Task A_street_or_city_in_an_address_in_words_keeps_a_word_that_is_also_a_protected_persons_name()
    {
        var report = await ReportAsync(("Littlewren", "Austin", YearsAgo(10), "Victim"), ("Complainanta", "Rhea", Adult, "Witness"),
            ("Bystandersen", "Odd", Adult, "Witness"), ("Neighborsen", "Bea", Adult, "Witness"));
        await using (var db = CreateDb())
        {
            async Task AddressAsync(int person, string address) =>
                db.Entry((await db.NameInvolvements.SingleAsync(x => x.Id == report.People[person])).Snapshot!)
                    .Property(nameof(ReportPersonSnapshot.Address)).CurrentValue = address;
            await AddressAsync(0, "901 Larkspur Ln, Austin, TX 78701");
            await AddressAsync(1, "Behind Austin's shop, 12 Littlewren Ln, Austin, TX 78701");
            await AddressAsync(2, "4521 Ranch Road 620 N, Austin, TX 78732");
            await AddressAsync(3, "Barn behind 901 Larkspur Ln, 14 Austin Littlewren Ln, Austin, TX 78701");
            await db.SaveChangesAsync();
        }
        await SetIncidentLocationAsync(report.IncidentId, await PlaceAsync(new LocationContent
        {
            Kind = LocationKinds.NamedPlace, PlaceNames = ["Littlewren Park"], City = "Austin",
        }));
        var copy = await WorkbenchAsync(await CopyAsync(report));

        string[] WithheldIn(string key)
        {
            var element = Element(copy, key);
            Assert.True(element.IsFreeText);
            return element.MandatorySpans.Select(s => element.Value!.Substring(s.Start, s.Length)).ToArray();
        }
        Assert.StartsWith("Austin", Assert.Single(WithheldIn($"person.{report.People[1]}.contact")));
        // Text only because its city is a word of the name: the clerk reads it, and nothing in it is withheld.
        Assert.Empty(WithheldIn($"person.{report.People[2]}.contact"));
        Assert.Equal(["901 Larkspur Ln", "Austin Littlewren"], WithheldIn($"person.{report.People[3]}.contact"));
        Assert.Equal(["Littlewren"], WithheldIn("incident.location"));
    }

    /// <summary>
    /// Roadmap 1.12: words that read as a street or a city can name a protected person all the same, so any address with a word of the name
    /// in it is text the clerk reads. A whole name is withheld wherever it is; a street and a city that together make one are not.
    /// </summary>
    [Theory]
    [InlineData("Littlewren", "Austin", "4521 Larkspur Austin Littlewren, Austin, TX 78701", "Austin Littlewren")]
    [InlineData("Littlewren", "Austin", "4521 Larkspur Littlewren Austin, Austin, TX 78701", "Littlewren Austin")]
    [InlineData("Littlewren", "Austin", "Larkspur Ln and Austin Littlewren, Austin, TX 78701", "Austin Littlewren")]
    [InlineData("Littlewren", "Austin", "901 Larkspur Ln and Austin Littlewren, Austin, TX 78701", "Austin Littlewren")]
    [InlineData("Littlewren", "Austin", "4521 Larkspur (c/o Littlewren), Austin, TX 78701", "Littlewren")]
    [InlineData("Littlewren", "Austin", "901 Larkspur Ln, Austin Littlewren", "Austin Littlewren")]
    [InlineData("Littlewren", "Austin", "4521 Larkspur Austin. Littlewren, Dallas, TX 75201", "Austin. Littlewren")]
    [InlineData("Littlewren", "Austin J.", "4521 Austin J Littlewren, Dallas, TX 75201", "Austin J Littlewren")]
    [InlineData("Littlewren Jr.", "Austin", "4521 Austin Littlewren Jr, Dallas, TX 75201", "Austin Littlewren Jr")]
    [InlineData("Littlewren", "Austin", "4521 Larkspur Austin E Littlewren, Dallas, TX 75201", null)]
    [InlineData("Littlewren", "Austin", "4521 Austin, Littlewren, TX 78701", null)]
    [InlineData("Littlewren", "Austin", "12 Littlewren Ln, Dallas, TX 75201", null)]
    [InlineData("Littlewren", "Austin", "901 Larkspur Ln, S. Littlewren, TX 75201", null)]
    [InlineData("Littlewren", "Sam", "901 S Littlewren, Austin, TX 78701", null)]
    [InlineData("Garcia Littlewren", "Austin", "4521 Larkspur Littlewren, Dallas, TX 75201", null)]
    [InlineData("Garcia Littlewren", "Austin", "4521 Larkspur (c/o Littlewren), Dallas, TX 75201", "Littlewren")]
    public async Task An_address_that_reads_as_a_street_is_text_when_it_has_a_protected_persons_name_in_it(string last, string first, string address, string? withheld)
    {
        var report = await ReportAsync((last, first, YearsAgo(10), "Victim"), ("Complainanta", "Rhea", Adult, "Witness"));
        await using (var db = CreateDb())
        {
            db.Entry((await db.NameInvolvements.SingleAsync(x => x.Id == report.People[1])).Snapshot!)
                .Property(nameof(ReportPersonSnapshot.Address)).CurrentValue = address;
            await db.SaveChangesAsync();
        }

        var element = Element(await WorkbenchAsync(await CopyAsync(report)), $"person.{report.People[1]}.contact");

        Assert.True(element.IsFreeText);
        Assert.Equal(withheld is null ? [] : [(withheld, address.IndexOf(withheld, StringComparison.Ordinal))],
            element.MandatorySpans.Select(s => (element.Value!.Substring(s.Start, s.Length), s.Start)));
    }

    /// <summary>
    /// Roadmap 1.12: the street of a child's home is withheld from the text of a copy though their address leads with the place's
    /// name, in the copy the report took (they have moved since) and where the record gives the street in its one-line address alone.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_street_behind_a_childs_named_home_is_withheld_from_free_text(bool moved)
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"), ("Littlewren", "Juniper", YearsAgo(10), "Victim"));
        var home = await PlaceAsync(new LocationContent
        {
            Kind = LocationKinds.NamedPlace, PlaceNames = ["Harbor House"], City = "Austin", Address = "901 Larkspur Ln, Austin, TX 78701",
        });
        await using (var db = CreateDb())
        {
            var child = await db.Names.SingleAsync(n => n.LastOrBusinessName == "Littlewren");
            if (moved)
            {
                var involvement = await db.NameInvolvements.SingleAsync(x => x.NameId == child.Id);
                db.Entry(involvement.Snapshot!).Property(nameof(ReportPersonSnapshot.Address)).CurrentValue = "Harbor House, 901 Larkspur Ln, Austin, TX 78701";
            }
            else
            {
                db.Entry(child).Property(nameof(Name.PrimaryLocationId)).CurrentValue = home;
            }
            await db.SaveChangesAsync();
        }
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Second", "Officers went to 901 Larkspur Ln in Austin."));

        var workbench = await WorkbenchAsync(await CopyAsync(report));

        var narrative = workbench.Sections.Single(s => s.Title == IncidentReleaseBuilder.Narratives).Elements
            .Single(e => e.Value?.Contains("Officers went", StringComparison.Ordinal) == true);
        var span = Assert.Single(narrative.MandatorySpans);
        Assert.Equal("901 Larkspur Ln", narrative.Value!.Substring(span.Start, span.Length));
    }

    [Fact]
    public async Task A_recorded_social_security_number_is_withheld_from_free_text_under_its_own_section()
    {
        var incidentId = await CreateIncidentAsync();
        await OccurredAsync(incidentId, DateTime.UtcNow.AddDays(-5));
        var nameId = await CreateNameAsync("Complainanta", "Rhea", Adult, ssn: "123-45-6789");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "ReportingParty")));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Report", "She gave her number as 123 45 6789."));
        var request = await Send(new LogReleaseRequestCommand("Quentin Requesterly", null, null, ReleaseRequests.Media,
            ReleaseRequests.Email, "The offense report.", DateTime.UtcNow.AddMinutes(-5), IncidentIds: [incidentId]));

        var copy = await WorkbenchAsync(await Send(new CreateReleaseCopyCommand(request.Id, incidentId, ReleaseCopies.Report)));

        var narrative = copy.Sections.Single(s => s.Title == IncidentReleaseBuilder.Narratives).Elements.Single();
        var span = Assert.Single(narrative.MandatorySpans);
        Assert.Equal("123 45 6789", narrative.Value!.Substring(span.Start, span.Length));
        Assert.Equal(ReleaseReasons.TexasSocialSecurity, span.ReasonCode);
    }

    [Theory]
    [InlineData("SID 05123456")]
    [InlineData("SID 5123456")]
    [InlineData("SID TX05123456")]
    [InlineData("SID TX-5123456")]
    public async Task A_state_ID_number_recorded_only_on_a_linked_arrest_is_withheld_from_free_text(string written)
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var arrestId = await ArrestAsync(report, Adult, "AR-26-REL9");
        await using (var db = CreateDb())
        {
            var numbers = new ArrestTracking(JurisdictionId, AgencyA, arrestId);
            numbers.Set(null, null, "5123456", [], null, StateProfile.FromConfigValue("TX").ArrestTracking, UserA);
            db.Add(numbers);
            await db.SaveChangesAsync();
        }
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report", $"The return showed {written} for him."));

        var narrative = (await WorkbenchAsync(await CopyAsync(report))).Sections.Single(s => s.Title == IncidentReleaseBuilder.Narratives).Elements.Single();

        var span = Assert.Single(narrative.MandatorySpans);
        Assert.Equal(written[4..], narrative.Value!.Substring(span.Start, span.Length));
    }

    [Fact]
    public async Task What_became_of_an_arrested_person_and_their_nationality_are_no_part_of_a_copy()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var arrestId = await ArrestAsync(report, Adult, "AR-26-REL10");
        var before = JsonSerializer.Serialize((await WorkbenchAsync(await CopyAsync(report))).Sections.Select(s => (s.Title, s.Elements.Count)).ToList());
        await using (var db = CreateDb())
        {
            var country = new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.Country, "MX", "Countrylabel", 0, isSystemDefault: false);
            var custody = new ArrestCustody(JurisdictionId, AgencyA, arrestId);
            var arrestedAt = DateTime.UtcNow.AddDays(-3);
            custody.Set(new ArrestCustodyEntry(ArrestCustodyAnswers.Hospital, PlaceName: "Hospitalname", MagistrateAtUtc: arrestedAt.AddHours(1),
                MagistrateName: "Magistratename", ForeignNational: true, CountryId: country.Id), arrestedAt, DateTime.UtcNow, UserA);
            // And what a juvenile's record alone has (post-MVP item 6).
            custody.Set(custody.Entry with { Juvenile = new(ParentName: "Parentname", ParentNote: "Parentnote") }, arrestedAt, DateTime.UtcNow, UserA, juvenile: true);
            db.AddRange(country, custody);
            await db.SaveChangesAsync();
        }

        var copy = await WorkbenchAsync(await CopyAsync(report));

        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(copy), ["Countrylabel", "Hospitalname", "Magistratename", "oreign national", "onsulate", "Parentname", "Parentnote"]);
        Assert.Equal(before, JsonSerializer.Serialize(copy.Sections.Select(s => (s.Title, s.Elements.Count)).ToList()));
    }

    [Fact]
    public async Task A_preparer_who_cannot_read_the_people_on_a_report_gets_one_part_they_cannot_decide()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Report", "Officers responded."));
        var copyId = await CopyAsync(report);

        ActWith(new HashSet<string>(Clerk.Except([Permissions.RecordsRead])));
        var copy = await WorkbenchAsync(copyId);

        var persons = Element(copy, "persons");
        Assert.Equal(nameof(ReleaseProtection.Unreadable), persons.Protection);
        Assert.Null(persons.Value);
        Assert.Equal(nameof(ReleaseProtection.Unreadable), Element(copy, "narratives").Protection);
        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(copy), ["Complainanta", "Officers responded"]);
        Assert.Equal("release.unreadable", (await Assert.ThrowsAsync<DomainException>(() =>
            DecideAsync(copyId, [new("persons", ReleaseCopies.Withheld, ReleaseReasons.Privacy, null, false, null)]))).Code);
    }

    [Fact]
    public async Task Preparing_needs_its_permission_and_incident_read_and_another_agencys_copy_is_not_found()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var copyId = await CopyAsync(report);

        ActWith(new HashSet<string>(Clerk.Except([Permissions.ReleasePrepare])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => CopyAsync(report));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => DecideAsync(copyId, [Include("incident.number")]));

        ActWith(new HashSet<string>(Clerk.Except([Permissions.IncidentRead])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetReleaseCopyQuery(copyId)));

        ActWith(Clerk);
        ActAs(Guid.NewGuid(), AgencyB);
        Assert.Null(await Send(new GetReleaseCopyQuery(copyId)));
        Assert.Equal("Copy record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DecideAsync(copyId, [Include("incident.number")]))).Message);
    }

    [Fact]
    public async Task A_copy_is_listed_on_its_request_audited_at_each_step_and_takes_nothing_once_discarded()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var copyId = await CopyAsync(report);
        var version = (await WorkbenchAsync(copyId)).Version;

        var listed = Assert.Single((await Send(new GetReleaseRequestQuery(report.RequestId)))!.Copies!);
        Assert.Equal((copyId, 1, ReleaseCopies.Report, ReleaseCopies.Draft), (listed.Id, listed.Sequence, listed.Kind, listed.Status));

        var decided = await DecideAsync(copyId, [Include("incident.number")]);
        await Assert.ThrowsAsync<RecordVersionConflictException>(() =>
            Send(new SetReleaseCopyDecisionsCommand(copyId, Guid.Parse(version), [Include("incident.status")])));
        await Send(new DiscardReleaseCopyCommand(copyId, Guid.Parse(decided), "Started under the wrong request."));
        await Assert.ThrowsAsync<DomainException>(() => DecideAsync(copyId, [Include("incident.status")]));

        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.AggregateId == copyId).OrderBy(a => a.OccurredOnUtc).ToListAsync();
        Assert.Contains(audit, a => a.ActionType == "View"); // the workbench read above
        Assert.Equal(["Prepared", "Decided", "Discarded"], audit.Where(a => a.Category == AuditCategories.Change).Select(a => a.ActionType));
        // Each refused decision names the copy too (roadmap 1.4, #500): the stale one, and the one after the discard.
        Assert.Equal([(AuditOutcomes.Rejected, "concurrency"), (AuditOutcomes.Rejected, "release.copy.not-draft")],
            audit.Where(a => a.Category == AuditCategories.Command)
                .Select(a => (a.Outcome, JsonDocument.Parse(a.Payload).RootElement.GetProperty("Code").GetString())));
        Assert.All(audit, a => Assert.Equal(AuditSubjects.ReleaseCopy, a.RecordType));
        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(audit), ["Complainanta", "Rhea", "Quentin"]);
    }

    [Fact]
    public async Task Outside_texas_a_copy_offers_no_texas_reason_and_cites_no_texas_statute()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        var report = await ReportAsync(("Littlewren", "Juniper", YearsAgo(10), "Victim"));

        var copy = await WorkbenchAsync(await CopyAsync(report));

        Assert.DoesNotContain(copy.Reasons, r => r.Code.StartsWith("TX-", StringComparison.Ordinal) || r.PrintedCitation.Contains("552"));
        Assert.Equal(ReleaseReasons.Protected, Element(copy, $"person.{report.People[0]}.name").ReasonCode);
        Assert.DoesNotContain(JsonSerializer.Serialize(copy), "Gov't Code");
    }

    [Fact]
    public async Task A_refused_change_to_a_copy_or_a_pseudonym_names_it_and_is_withheld_with_its_restricted_report()
    {
        // The owner's ruling on #500: a refused change names its record, from the request alone, and says no more than a
        // refused view of that record: an audit reader who may not see the report sees who tried what and when, not the text.
        var report = await ReportAsync(("Pseudovictim", "Alma", Adult, "Victim"));
        var pseudonymId = await Send(new RecordVictimPseudonymCommand(report.People[0], "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        var copyId = await CopyAsync(report);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, report.IncidentId, RestrictionCategories.Sensitive, "Informant."));

        // A clerk of the agency who took no part in the report and does not qualify for it: each is not found.
        var withoutSensitive = Clerk.Where(p => p != Permissions.RestrictedSensitive).ToHashSet();
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(withoutSensitive);
        await Assert.ThrowsAsync<InvalidOperationException>(() => DecideAsync(copyId, [Include("incident.number")]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new WithdrawVictimPseudonymCommand(pseudonymId, null, "In error")));

        await using (var db = CreateDb())
        {
            var refused = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
                .Where(a => a.Category == AuditCategories.Command && (a.AggregateId == copyId || a.AggregateId == pseudonymId))
                .ToListAsync();
            Assert.Equal(
                [(AuditSubjects.ReleaseCopy, copyId), (AuditSubjects.VictimPseudonym, pseudonymId)],
                refused.OrderBy(a => a.RequestName == nameof(WithdrawVictimPseudonymCommand)).Select(a => (a.RecordType, a.AggregateId)));
            Assert.All(refused, a =>
            {
                Assert.Equal(AuditOutcomes.NotFound, a.Outcome);
                Assert.Equal(report.IncidentId, a.RestrictedRecordId);
            });
            IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(refused), ["Pseudovictim", "Alma", "A.B.", "Quentin", "In error"]);
        }

        var rows = (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items
            .Where(r => r.ActionType == nameof(AuditKind.Change) && (r.AggregateId == copyId || r.AggregateId == pseudonymId)).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.True(r.RecordRestricted && r.Payload.Length == 0, r.Message));
    }

    [Fact]
    public async Task A_refused_change_to_a_pseudonym_or_a_copy_of_an_unrestricted_report_is_withheld_from_a_reader_without_records_pseudonym()
    {
        // No restriction here: the rows are tied to an incident with a pseudonym in force (1.27 PR 3), which keeps their text
        // from an audit reader without records.pseudonym, a refused change's row as much as a change row (#500).
        var report = await ReportAsync(("Pseudovictim", "Alma", Adult, "Victim"));
        var pseudonymId = await Send(new RecordVictimPseudonymCommand(report.People[0], "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        var copyId = await CopyAsync(report);

        var withoutPseudonyms = Clerk.Where(p => p != Permissions.RecordsPseudonym && p != Permissions.ReleasePrepare).ToHashSet();
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(withoutPseudonyms);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new WithdrawVictimPseudonymCommand(pseudonymId, null, "In error")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => DecideAsync(copyId, [Include("incident.number")]));

        await using (var db = CreateDb())
            Assert.All(await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
                    .Where(a => a.Category == AuditCategories.Command && (a.AggregateId == copyId || a.AggregateId == pseudonymId)).ToListAsync(),
                a => Assert.Equal(report.IncidentId, a.RestrictedRecordId));

        IReadOnlyList<AuditLogEntryDto> Refused(IEnumerable<AuditLogEntryDto> rows) => rows
            .Where(r => r.ActionType == nameof(AuditKind.Change) && (r.AggregateId == copyId || r.AggregateId == pseudonymId)).ToList();
        var withheld = Refused((await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items);
        Assert.Equal(2, withheld.Count);
        Assert.All(withheld, r =>
        {
            Assert.False(r.RecordRestricted);
            Assert.True(r.VictimPseudonymWithheld, r.EventType);
            Assert.Equal(AuditLogPseudonyms.WithheldMessage, r.Message);
        });

        ActWith(Clerk);
        Assert.All(Refused((await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items),
            r => Assert.False(r.VictimPseudonymWithheld, r.EventType));
    }
}
