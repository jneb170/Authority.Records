using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Commands.SoftDeleteName;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Authority.Records.Testing;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Cases.Commands.LogCaseActivity;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Queries.GetCitationsByIncident;
using Modules.Records.Application.Common.Queries.GetMyLocks;
using Modules.Records.Application.Arrests.Queries.GetArrestsByIncident;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdatePropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateReportPerson;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Involvements.Queries.GetReportProperty;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Commands.ReleaseNarrativeLock;
using Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;
using Modules.Records.Application.Narratives.Queries.GetNarrativeById;
using Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.Relationships.Queries.GetRecordRelationships;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// Victim pseudonyms on internal screens (roadmap 1.27; Texas: Code Crim. Proc. arts. 58.103(d)(1), 58.153(c)(1),
/// 58.253(c)(1)): where the agency's screens show pseudonyms (on in Texas, and not removable there), a user without
/// <c>records.pseudonym</c> sees the pseudonym in place of the victim's name on every path that ties them to the incident,
/// with their date of birth, address, phone and name record id withheld, and their details replaced in free text; a user
/// with it sees the true name and the view is named on the audit row; a save never writes back what a screen withheld.
/// </summary>
public sealed class PseudonymScreenTests : MasterIndexHarness
{
    private static readonly DateTime Adult = new(1980, 6, 1);

    private readonly CapturingAuditWriter _audit = new();

    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();

    public PseudonymScreenTests() => ActWith(Holder);

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<IAuditWriter>(_audit);

    private sealed record Report(Guid IncidentId, long RecordNumber, Guid VictimInvolvement, Guid VictimNameId, Guid SuspectNameId, Guid PseudonymId);

    /// <summary>
    /// An incident with a victim (Alma Pseudovictim) with the pseudonym "A.B." in force, and a suspect (Dale Suspectson),
    /// recorded by a holder of <c>records.pseudonym</c>.
    /// </summary>
    private async Task<Report> ReportAsync()
    {
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-PSS"));
        var victim = await CreateNameAsync("Pseudovictim", "Alma", Adult, phone: "512-555-0147");
        var suspect = await CreateNameAsync("Suspectson", "Dale", Adult);
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, suspect,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        var pseudonymId = await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await using var db = CreateDb();
        var recordNumber = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        return new Report(incidentId, recordNumber, involvement, victim, suspect, pseudonymId);
    }

    private IReadOnlyList<AuditAccessEntry> Rows(string requestName) =>
        _audit.Entries.Where(e => e.RequestName == requestName).ToList();

    private static bool NamesPseudonym(AuditAccessEntry row, Guid pseudonymId) =>
        row.Subjects.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, pseudonymId));

    [Fact]
    public async Task The_incidents_people_show_the_pseudonym_and_withhold_the_victims_details_from_a_user_without_the_permission()
    {
        var report = await ReportAsync();
        await Send(new UpdateReportPersonCommand(report.VictimInvolvement,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim"), true, null, null, "Alma Pseudovictim wore a red coat; call 512-555-0147."));
        ActWith(NonHolder);

        var persons = await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report.IncidentId));

        var victim = persons.People.Single(p => p.InvolvementId == report.VictimInvolvement);
        Assert.True(victim.NameWithheld);
        Assert.Equal("A.B.", victim.Pseudonym);
        Assert.Equal(Guid.Empty, victim.NameId);
        Assert.Null(victim.NameRecordNumber);
        Assert.Equal("A.B. (pseudonym)", victim.Snapshot!.DisplayName);
        Assert.Equal("A.B.", victim.Snapshot.LastOrBusinessName);
        Assert.Null(victim.Snapshot.FirstName);
        Assert.Null(victim.Snapshot.DateOfBirth);
        Assert.Null(victim.Snapshot.Phone);
        Assert.Null(victim.Snapshot.SourceNameRecordNumber);
        Assert.Equal($"[A.B.] wore a red coat; call {PseudonymText.Withheld}.", victim.DescriptionAtTime);
        Assert.True(victim.DescriptionWithheld);
        // Everyone else as before.
        var suspect = persons.People.Single(p => p.NameId == report.SuspectNameId);
        Assert.False(suspect.NameWithheld);
        Assert.Null(suspect.Pseudonym);
        Assert.StartsWith("Suspectson, Dale", suspect.Snapshot!.DisplayName);
        // Nothing named the pseudonym on the audit row: no true name was shown.
        Assert.DoesNotContain(Rows(nameof(GetReportPersonsQuery)), r => NamesPseudonym(r, report.PseudonymId));
    }

    [Fact]
    public async Task A_holder_of_the_permission_sees_the_true_name_beside_the_pseudonym_and_the_view_is_audited()
    {
        var report = await ReportAsync();
        _audit.Clear();

        var persons = await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report.IncidentId));

        var victim = persons.People.Single(p => p.InvolvementId == report.VictimInvolvement);
        Assert.False(victim.NameWithheld);
        Assert.Equal("A.B.", victim.Pseudonym);
        Assert.Equal(report.VictimNameId, victim.NameId);
        Assert.StartsWith("Pseudovictim, Alma", victim.Snapshot!.DisplayName);
        Assert.Contains(Rows(nameof(GetReportPersonsQuery)), r => NamesPseudonym(r, report.PseudonymId));
    }

    [Fact]
    public async Task Texas_cannot_turn_the_screens_off_and_another_state_shows_the_true_name_until_it_turns_them_on()
    {
        var report = await ReportAsync();

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => Send(new SetAgencyConfigurationCommand(ConfigurationKeys.PseudonymOnScreens, "Off")));
        Assert.Contains("cannot be Off", refused.Message + (refused as FluentValidation.ValidationException)?.Errors.FirstOrDefault()?.ErrorMessage);

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        ActWith(NonHolder);
        var off = (await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report.IncidentId))).People
            .Single(p => p.InvolvementId == report.VictimInvolvement);
        Assert.False(off.NameWithheld);
        Assert.Null(off.Pseudonym);
        Assert.StartsWith("Pseudovictim, Alma", off.Snapshot!.DisplayName);

        ActWith(Holder);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.PseudonymOnScreens, "On"));
        ActWith(NonHolder);
        var on = (await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report.IncidentId))).People
            .Single(p => p.InvolvementId == report.VictimInvolvement);
        Assert.True(on.NameWithheld);
    }

    [Fact]
    public async Task A_withheld_description_saves_unchanged_as_stored_and_a_changed_one_is_refused()
    {
        var report = await ReportAsync();
        var victimRole = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        const string stored = "Alma Pseudovictim wore a red coat.";
        await Send(new UpdateReportPersonCommand(report.VictimInvolvement, victimRole, null, null, null, stored));
        ActWith(NonHolder);
        var shown = (await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report.IncidentId))).People
            .Single(p => p.InvolvementId == report.VictimInvolvement).DescriptionAtTime;

        await Send(new UpdateReportPersonCommand(report.VictimInvolvement, victimRole, true, null, null, shown));
        var refused = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new UpdateReportPersonCommand(report.VictimInvolvement, victimRole, true, null, null, shown + " Changed.")));

        Assert.Equal(nameof(UpdateReportPersonCommand.DescriptionAtTime), Assert.Single(refused.Errors).PropertyName);
        await using var db = CreateDb();
        var saved = await db.NameInvolvements.SingleAsync(i => i.Id == report.VictimInvolvement);
        Assert.Equal(stored, saved.DescriptionAtTime);
        Assert.True(saved.StatementTaken);
    }

    [Fact]
    public async Task A_dual_arrest_shows_the_arrested_victim_by_the_pseudonym_on_the_incident()
    {
        var report = await ReportAsync();
        await Send(new CreateArrestCommand(report.VictimNameId, DateTime.UtcNow.Date.AddDays(-1).AddHours(9), [report.RecordNumber], "AR-26-PSS1"));
        ActWith(NonHolder);

        var arrestee = Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report.IncidentId))).Arrestees);
        var arrest = Assert.Single(await Send(new GetArrestsByIncidentQuery(report.IncidentId)));
        var relationships = await Send(new GetRecordRelationshipsQuery(RecordRelationshipRecordTypes.Incident, report.RecordNumber));

        Assert.Equal("A.B. (pseudonym)", arrestee.DisplayName);
        Assert.True(arrestee.NameWithheld);
        Assert.Null(arrestee.NameId);
        Assert.Null(arrestee.DateOfBirth);
        Assert.False(arrestee.NameNotInIndex);
        Assert.Equal("A.B. (pseudonym)", arrest.SuspectName);
        Assert.True(arrest.NameWithheld);
        Assert.Null(arrest.NameId);
        Assert.Null(arrest.AtTimeOfName);
        var linked = relationships!.Groups.Single(g => g.Title == "Linked Arrests").Items.Single();
        Assert.DoesNotContain("Pseudovictim", linked.Subtitle ?? "");
        Assert.Contains("A.B. (pseudonym)", linked.Subtitle ?? "");
    }

    /// <summary>Only a reader who can open an incident that gives a pseudonym is told it (D26), on a report's people as on a print.</summary>
    [Fact]
    public async Task A_reader_of_the_arrest_who_cannot_open_the_incident_is_told_that_a_name_is_withheld_and_not_the_pseudonym()
    {
        var report = await ReportAsync();
        await Send(new CreateArrestCommand(report.VictimNameId, DateTime.UtcNow.Date.AddDays(-1).AddHours(9), [report.RecordNumber], "AR-26-PSS9"));
        Guid arrestId;
        await using (var db = CreateDb())
            arrestId = await db.Arrests.Where(a => a.NameId == report.VictimNameId).Select(a => a.Id).SingleAsync();
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Arrest, arrestId, report.VictimNameId,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        async Task<ReportPersonDto> PersonAsync() =>
            Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Arrest, arrestId))).People);

        ActWith(NonHolder);
        var person = await PersonAsync();
        Assert.Equal((true, "A.B.", "A.B."), (person.NameWithheld, person.Pseudonym, person.Snapshot!.LastOrBusinessName));

        ActWith(NonHolder.Where(p => p != Permissions.IncidentRead).ToHashSet());
        person = await PersonAsync();
        Assert.Equal((true, null, "Name withheld"), (person.NameWithheld, person.Pseudonym, person.Snapshot!.LastOrBusinessName));
    }

    [Fact]
    public async Task A_dual_arrest_withheld_by_the_pseudonym_says_nothing_of_the_name_record_even_once_deleted()
    {
        var report = await ReportAsync();
        await Send(new CreateArrestCommand(report.VictimNameId, DateTime.UtcNow.Date.AddDays(-1).AddHours(9), [report.RecordNumber], "AR-26-PSS2"));
        await Send(new SoftDeleteNameCommand(report.VictimNameId));
        ActWith(NonHolder);

        // Withheld: no name id, so nothing to link, and no word of whether the record is still in the index.
        var arrestee = Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report.IncidentId))).Arrestees);
        Assert.True(arrestee.NameWithheld);
        Assert.Null(arrestee.NameId);
        Assert.False(arrestee.NameNotInIndex);
    }

    [Fact]
    public async Task Narratives_show_the_victims_details_replaced_and_keep_the_stored_text_on_an_unchanged_save()
    {
        var report = await ReportAsync();
        const string content = "Alma Pseudovictim, born June 1, 1980, said Dale Suspectson followed her. Ms. Pseudovictim lives at her home.";
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Statement of Pseudovictim", content));
        Guid narrativeId;
        await using (var db = CreateDb())
            narrativeId = await db.NarrativeLinks.Where(l => l.OwnerId == report.IncidentId).Select(l => l.NarrativeId).SingleAsync();
        ActWith(NonHolder);

        var listed = Assert.Single(await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, report.IncidentId)));
        var byId = await Send(new GetNarrativeByIdQuery(narrativeId));

        Assert.Equal("Statement of [A.B.]", listed.Title);
        Assert.Equal($"[A.B.], born {PseudonymText.Withheld}, said Dale Suspectson followed her. Ms. [A.B.] lives at her home.", listed.Content);
        Assert.True(listed.TextWithheld);
        Assert.Equal(listed.Content, byId!.Content);
        Assert.True(byId.TextWithheld);

        // Saving what the screen showed keeps the stored text; changing it is refused.
        await Send(new AcquireNarrativeLockCommand(narrativeId));
        await Send(Versioned(new UpdateNarrativeContentCommand(narrativeId, listed.Title, listed.Content)));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(Versioned(new UpdateNarrativeContentCommand(narrativeId, listed.Title, listed.Content + " More."))));
        await Send(new ReleaseNarrativeLockCommand(narrativeId));
        await using (var db = CreateDb())
            Assert.Equal(content, (await db.Narratives.SingleAsync(n => n.Id == narrativeId)).Content);

        // A holder sees and may change the true text.
        ActWith(Holder);
        Assert.Equal(content, (await Send(new GetNarrativeByIdQuery(narrativeId)))!.Content);
        await Send(new AcquireNarrativeLockCommand(narrativeId));
        await Send(Versioned(new UpdateNarrativeContentCommand(narrativeId, "Statement", content + " More.")));
        await Send(new ReleaseNarrativeLockCommand(narrativeId));
    }

    [Fact]
    public async Task A_nibrs_victim_shows_the_pseudonym_with_no_name_id_and_saving_it_keeps_the_link()
    {
        var report = await ReportAsync();
        await Send(new AcquireIncidentLockCommand(report.IncidentId)); // NIBRS segments save under the incident's lock
        var victimId = await Send(new SaveIncidentVictimCommand(report.IncidentId, null,
            new IncidentVictimDetails { VictimType = "I", NameId = report.VictimNameId }));
        ActWith(NonHolder);

        var shown = (await Send(new GetIncidentNibrsQuery(report.IncidentId))).Victims.Single(v => v.Id == victimId);
        Assert.Equal("A.B. (pseudonym)", shown.NameDisplay);
        Assert.Null(shown.NameRecordNumber);
        Assert.Null(shown.Details.NameId);

        await Send(new SaveIncidentVictimCommand(report.IncidentId, victimId, shown.Details));

        await using var db = CreateDb();
        var incident = await db.Incidents.Include(i => i.Victims).SingleAsync(i => i.Id == report.IncidentId);
        Assert.Equal(report.VictimNameId, incident.Victims.Single(v => v.Id == victimId).NameId);
    }

    [Fact]
    public async Task An_organization_victim_on_the_incident_holds_no_pseudonym_and_is_shown_by_its_name()
    {
        // Roadmap 1.13 PR 6: an organization linked to a business victim is no person with a pseudonym, so the screen
        // shows it as linked beside the person whose pseudonym it withholds.
        var report = await ReportAsync();
        var store = await CreateNameAsync("Pseudo Mart", null, nameType: NameTypes.Business);
        await Send(new AcquireIncidentLockCommand(report.IncidentId));
        var person = await Send(new SaveIncidentVictimCommand(report.IncidentId, null,
            new IncidentVictimDetails { VictimType = "I", NameId = report.VictimNameId }));
        var business = await Send(new SaveIncidentVictimCommand(report.IncidentId, null,
            new IncidentVictimDetails { VictimType = "B", NameId = store }));
        ActWith(NonHolder);

        var victims = (await Send(new GetIncidentNibrsQuery(report.IncidentId))).Victims;
        var shown = victims.Single(v => v.Id == business);
        Assert.Equal(("Pseudo Mart", store), (shown.NameDisplay, shown.Details.NameId));
        Assert.Null(shown.Pseudonym);
        Assert.Equal("A.B. (pseudonym)", victims.Single(v => v.Id == person).NameDisplay);

        // Saved as shown, the organization stays linked.
        await Send(new SaveIncidentVictimCommand(report.IncidentId, business, shown.Details, OpenedNameId: store));
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.Include(i => i.Victims).SingleAsync(i => i.Id == report.IncidentId);
            Assert.Equal(store, incident.Victims.Single(v => v.Id == business).NameId);
        }

        // An organization on the report holds no pseudonym: recording one is refused, so no screen withholds it.
        ActWith(Holder);
        var onReport = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, store,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RecordVictimPseudonymCommand(
            onReport, "P.M.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20))));
        Assert.Equal(RecordVictimPseudonymHandler.OrganizationRefused, refused.Message);
        await using var after = CreateDb();
        Assert.False(await after.VictimPseudonyms.AnyAsync(p => p.InvolvementId == onReport));
    }

    [Fact]
    public async Task A_name_type_change_refused_for_a_pseudonym_victims_nibrs_link_names_the_incident_only_to_a_holder()
    {
        // Roadmap 1.13 PR 6, D2: the person linked as an individual victim cannot become an organization. The incident and
        // the name's linked records withhold the link from a user who may not see through the pseudonym, so the refusal
        // does too.
        var report = await ReportAsync();
        await Send(new AcquireIncidentLockCommand(report.IncidentId));
        await Send(new SaveIncidentVictimCommand(report.IncidentId, null,
            new IncidentVictimDetails { VictimType = "I", NameId = report.VictimNameId }));
        string number;
        await using (var db = CreateDb())
            number = await db.Incidents.Where(i => i.Id == report.IncidentId).Select(i => i.IncidentNum).SingleAsync();
        Task MakeOrganization() => Send(Versioned(new UpdateNameDetailsCommand(
            report.VictimNameId, NameTypes.Business, "Pseudovictim LLC", null, null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, null, false, null)));

        ActWith(NonHolder);
        var hidden = await Assert.ThrowsAsync<DomainException>(MakeOrganization);
        Assert.Equal("name.type.linked", hidden.Code);
        Assert.DoesNotContain(number, hidden.Message);
        Assert.DoesNotContain("NIBRS", hidden.Message);

        ActWith(Holder);
        var shown = await Assert.ThrowsAsync<DomainException>(MakeOrganization);
        Assert.Contains(number, shown.Message);
    }

    [Fact]
    public async Task A_property_owner_who_is_the_victim_is_withheld_and_kept_on_save()
    {
        var report = await ReportAsync();
        var item = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "07", IsIdentifiable = true, Make = "Apple",
            SerialNumberState = PropertySerialStates.Known, SerialNumber = "C02PSS123",
        }))).Id;
        var entry = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, item,
            await RoleAsync(PicklistTypes.PropertyInvolvementRole, "7"), null,
            new ReportPropertyFactsInput { OwnerNameId = report.VictimNameId, Remarks = "Returned to Alma Pseudovictim." }));
        ActWith(NonHolder);

        var row = Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))!);
        Assert.Null(row.OwnerNameId);
        Assert.True(row.OwnerWithheld);
        Assert.Equal("A.B.", row.OwnerPseudonym);
        Assert.Equal("Returned to [A.B.].", row.Remarks);
        Assert.True(row.RemarksWithheld);

        await Send(new UpdatePropertyInvolvementCommand(entry, new ReportPropertyFactsInput { Value = 900, Remarks = row.Remarks }));

        await using var db = CreateDb();
        var saved = await db.PropertyInvolvements.SingleAsync(p => p.Id == entry);
        Assert.Equal(report.VictimNameId, saved.OwnerNameId);
        Assert.Equal("Returned to Alma Pseudovictim.", saved.Remarks);
        Assert.Equal(900, saved.Value);
    }

    [Fact]
    public async Task The_names_link_to_the_incident_is_shown_as_withheld_never_left_out()
    {
        var report = await ReportAsync();
        ActWith(NonHolder);

        var links = await Send(new GetNameLinksQuery(report.VictimNameId));

        var withheld = Assert.Single(links, l => l.Description == GetNameLinksHandler.WithheldLink);
        // Neither the record, its type, the role nor the date: only that something is withheld.
        Assert.Equal(GetNameLinksHandler.WithheldType, withheld.RecordType);
        Assert.Equal(Guid.Empty, withheld.RecordId);
        Assert.Equal(string.Empty, withheld.Url);
        Assert.Null(withheld.Date);
        Assert.DoesNotContain(links, l => l.Url.Contains(report.RecordNumber.ToString(), StringComparison.Ordinal));
        // The suspect's own link is untouched.
        Assert.Contains(await Send(new GetNameLinksQuery(report.SuspectNameId)), l => l.Url.EndsWith($"/{report.RecordNumber}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_incident_print_substitutes_alike_for_a_user_without_the_permission()
    {
        // The print reads the screens' queries as recorded and substitutes itself, so a non-holder's print is the same.
        var report = await ReportAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Statement", "Alma Pseudovictim called."));
        ActWith(NonHolder);

        var printed = await Send(new PrintIncidentReportCommand(report.IncidentId));

        var text = string.Join("\n", RecordPrintFlowTests.AllText(printed));
        Assert.DoesNotContain("Pseudovictim", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("A.B. (pseudonym)", text);
        Assert.Contains("[A.B.] called.", text);
    }

    [Fact]
    public async Task A_grant_narrowed_to_a_users_own_records_shows_the_true_name_only_on_their_own_incidents()
    {
        ActAs(UserA, AgencyA);
        var report = await ReportAsync();
        var ownOnly = new Dictionary<string, PermissionScope> { [Permissions.RecordsPseudonym] = PermissionScope.Own };

        ActAs(UserB, AgencyA);
        ActWith(Holder, ownOnly);
        var notTheirs = (await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report.IncidentId))).People
            .Single(p => p.InvolvementId == report.VictimInvolvement);

        ActAs(UserA, AgencyA);
        ActWith(Holder, ownOnly);
        var theirs = (await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report.IncidentId))).People
            .Single(p => p.InvolvementId == report.VictimInvolvement);

        Assert.True(notTheirs.NameWithheld);
        Assert.False(theirs.NameWithheld);
    }

    [Fact]
    public async Task A_guess_at_a_hidden_victim_is_refused_alike_whether_right_or_wrong()
    {
        var report = await ReportAsync();
        await Send(new AcquireIncidentLockCommand(report.IncidentId));
        var victimId = await Send(new SaveIncidentVictimCommand(report.IncidentId, null,
            new IncidentVictimDetails { VictimType = "I", NameId = report.VictimNameId }));
        var victimRole = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        const string stored = "Alma Pseudovictim wore a red coat.";
        await Send(new UpdateReportPersonCommand(report.VictimInvolvement, victimRole, null, null, null, stored));
        ActWith(NonHolder);
        var shown = (await Send(new GetIncidentNibrsQuery(report.IncidentId))).Victims.Single(v => v.Id == victimId);

        // The right person and someone else are refused with the same answer, whatever the opened link says.
        var right = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new SaveIncidentVictimCommand(
            report.IncidentId, victimId, shown.Details with { NameId = report.VictimNameId }, report.VictimNameId)));
        var wrong = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new SaveIncidentVictimCommand(
            report.IncidentId, victimId, shown.Details with { NameId = report.SuspectNameId }, report.SuspectNameId)));
        Assert.Equal(Assert.Single(right.Errors).ErrorMessage, Assert.Single(wrong.Errors).ErrorMessage);
        Assert.Equal(PseudonymScreens.LinkWithheldMessage, Assert.Single(right.Errors).ErrorMessage);

        // Text: the stored description sent back word for word is refused like any other change.
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new UpdateReportPersonCommand(report.VictimInvolvement, victimRole, null, null, null, stored)));
    }

    [Fact]
    public async Task The_name_print_withholds_the_victims_name_from_everyone_and_names_the_pseudonym_only_to_a_holder()
    {
        var report = await ReportAsync();
        long recordNumber;
        await using (var db = CreateDb())
            recordNumber = await db.Names.Where(n => n.Id == report.VictimNameId).Select(n => n.RecordNumber).SingleAsync();

        ActWith(NonHolder);
        var nonHolders = await Send(new PrintNameReportCommand(report.VictimNameId));
        ActWith(Holder);
        _audit.Clear();
        var holders = await Send(new PrintNameReportCommand(RecordNumber: recordNumber));

        // Like every print, no true name on paper for anyone. The pseudonym only for one who may see the name: beside a
        // record opened by the true name, it would tie the two for anyone else. The record number leads back to the
        // person: withheld too, in the label (and so the file name).
        var number = recordNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var print in new[] { nonHolders, holders })
        {
            var words = PrintedWords(print);
            Assert.DoesNotContain(words, w => w.Contains("Pseudovictim", StringComparison.OrdinalIgnoreCase) || w.Contains("Alma", StringComparison.Ordinal));
            // The year of the victim's date of birth (1980-06-01), and the record number, which leads back to them.
            IdentifierLeakAssert.NotInText(string.Join("\n", words), number, "1980");
            Assert.Equal("Name record", print.RecordLabel);
            IdentifierLeakAssert.NotInText(print.FileName, number);
            // Every identifying cell reads as withheld, whether or not the record holds a value for it.
            var cells = print.Sections.SelectMany(s => s.Blocks).OfType<ReportFields>().SelectMany(b => b.Fields)
                .ToDictionary(f => f.Label, f => f.Value);
            foreach (var label in new[] { "First name", "Middle name", "Suffix", "Place of birth", "Deceased", "Date of birth", "Age",
                         "SSN", "FBI number", "Local number", "Number", "State" })
                Assert.Equal("Withheld", cells[label]);
        }
        Assert.DoesNotContain(PrintedWords(nonHolders), w => w.Contains("A.B.", StringComparison.Ordinal));
        Assert.Contains(PrintedWords(holders), w => w.Contains("A.B. (pseudonym)", StringComparison.Ordinal));
        // Nothing was revealed, so the print's row names no pseudonym.
        Assert.DoesNotContain(Rows(nameof(PrintNameReportCommand)), r => NamesPseudonym(r, report.PseudonymId));
        // The suspect's own print withholds nothing.
        var suspect = await Send(new PrintNameReportCommand(report.SuspectNameId));
        Assert.StartsWith("Name ", suspect.RecordLabel, StringComparison.Ordinal);
        Assert.NotEqual("Name record", suspect.RecordLabel);
        Assert.DoesNotContain(PrintedWords(suspect), w => w == "Withheld");
    }

    [Fact]
    public async Task A_duplicate_merged_into_a_protected_victim_prints_as_the_victim_does()
    {
        // The duplicate had no link of its own: only the name it went into ties it to the incident. It is the same person,
        // so its print withholds as the victim's does, for everyone (classic retirement B10, review round 2).
        var report = await ReportAsync();
        var duplicate = await CreateNameAsync("Pseudovictim", "Alma", Adult, ssn: "512-86-4321");
        long duplicateNumber;
        await using (var db = CreateDb())
            duplicateNumber = await db.Names.Where(n => n.Id == duplicate).Select(n => n.RecordNumber).SingleAsync();
        await Send(new MergeNamesCommand(report.VictimNameId, duplicate, [], "Same person: fingerprints match"));

        foreach (var who in new[] { NonHolder, Holder })
        {
            ActWith(who);
            var print = await Send(new PrintNameReportCommand(duplicate));
            var words = PrintedWords(print);
            Assert.DoesNotContain(words, w => w.Contains("Pseudovictim", StringComparison.OrdinalIgnoreCase) || w.Contains("Alma", StringComparison.Ordinal));
            IdentifierLeakAssert.NotInText(string.Join("\n", words) + "\n" + print.FileName,
                duplicateNumber.ToString(System.Globalization.CultureInfo.InvariantCulture), "1980", "4321");
            Assert.Equal("Name record", print.RecordLabel);
        }
    }

    /// <summary>Every word a record print carries in its sections.</summary>
    private static List<string> PrintedWords(RecordReport print) =>
        print.Sections.SelectMany(s => s.Blocks).SelectMany(b => b switch
        {
            ReportFields f => f.Fields.SelectMany(x => new[] { x.Label, x.Value ?? "" }),
            ReportNote n => [n.Text],
            ReportText t => [t.Heading, t.Meta ?? "", t.Body],
            ReportTable t => t.Rows.SelectMany(r => r.Select(c => c ?? "")),
            _ => [],
        }).ToList();

    [Fact]
    public async Task A_holders_view_of_text_names_only_the_victims_whose_details_it_holds()
    {
        var report = await ReportAsync();
        var other = await CreateNameAsync("Secondvictim", "Cora", new DateTime(1990, 2, 3));
        var otherInvolvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, other,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        var otherPseudonym = await Send(new RecordVictimPseudonymCommand(otherInvolvement, "C.D.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Statement", "Alma Pseudovictim called."));
        _audit.Clear();

        await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, report.IncidentId));

        var row = Assert.Single(Rows(nameof(GetNarrativesByOwnerQuery)));
        Assert.True(NamesPseudonym(row, report.PseudonymId));
        Assert.False(NamesPseudonym(row, otherPseudonym));
    }

    [Fact]
    public async Task The_case_screen_shows_its_free_text_and_narrative_titles_with_the_victims_details_replaced()
    {
        var report = await ReportAsync();
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.CaseActivityType));
        var caseId = await Send(new OpenCaseCommand(report.IncidentId));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Statement of Pseudovictim", "Text."));
        Guid narrativeId;
        await using (var db = CreateDb())
            narrativeId = await db.NarrativeLinks.Where(l => l.OwnerId == report.IncidentId).Select(l => l.NarrativeId).SingleAsync();
        await Send(new LogCaseActivityCommand(caseId, "WitnessInterview", TestAgencyTime.Now.AddHours(-1),
            "Interviewed Alma Pseudovictim at 512-555-0147.", narrativeId));
        await Send(new RebuildReadModelsCommand());
        ActWith(NonHolder);

        var detail = await Send(new GetCaseByIncidentQuery(report.RecordNumber));

        var activity = Assert.Single(detail!.Activities);
        Assert.Equal($"Interviewed [A.B.] at {PseudonymText.Withheld}.", activity.Summary);
        Assert.Equal("Statement of [A.B.]", activity.NarrativeTitle);

        // The case print reads the case as recorded and substitutes itself, so a holder's print names no reveal.
        ActWith(Holder);
        _audit.Clear();
        var printed = await Send(new PrintCaseReportCommand(IncidentRecordNumber: report.RecordNumber));
        Assert.DoesNotContain("Pseudovictim", string.Join("\n", RecordPrintFlowTests.AllText(printed)));
        Assert.DoesNotContain(Rows(nameof(PrintCaseReportCommand)), r => NamesPseudonym(r, report.PseudonymId));
    }

    [Fact]
    public async Task The_incidents_citations_and_relationships_show_a_citations_description_with_the_victim_replaced()
    {
        var report = await ReportAsync();
        await Send(new CreateCitationCommand("Disorderly conduct toward Alma Pseudovictim", TestAgencyTime.Now.AddHours(-1), [report.RecordNumber]));
        await Send(new RebuildReadModelsCommand());
        ActWith(NonHolder);

        var citation = Assert.Single(await Send(new GetCitationsByIncidentQuery(report.IncidentId)));
        var relationships = await Send(new GetRecordRelationshipsQuery(RecordRelationshipRecordTypes.Incident, report.RecordNumber));

        Assert.Equal("Disorderly conduct toward [A.B.]", citation.Description);
        var linked = relationships!.Groups.Single(g => g.Title == "Linked Citations").Items.Single();
        Assert.Equal("Disorderly conduct toward [A.B.]", linked.Subtitle);
    }

    [Fact]
    public async Task A_household_members_copy_of_the_victims_address_and_phone_is_withheld()
    {
        var report = await ReportAsync();
        var housemate = await CreateNameAsync("Housemate", "Hal", Adult, phone: "512-555-0147");
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, housemate,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        ActWith(NonHolder);

        var row = (await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report.IncidentId))).People
            .Single(p => p.InvolvementId == involvement);

        Assert.False(row.NameWithheld);
        Assert.StartsWith("Housemate, Hal", row.Snapshot!.DisplayName);
        Assert.Null(row.Snapshot.Phone);
    }

    [Fact]
    public async Task A_lock_on_a_narrative_names_it_by_its_title_with_the_victim_replaced()
    {
        var report = await ReportAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Statement of Pseudovictim", "Text."));
        Guid narrativeId;
        await using (var db = CreateDb())
            narrativeId = await db.NarrativeLinks.Where(l => l.OwnerId == report.IncidentId).Select(l => l.NarrativeId).SingleAsync();
        ActWith(NonHolder);
        await Send(new AcquireNarrativeLockCommand(narrativeId));

        var locks = await Send(new GetMyLocksQuery());

        var narrative = Assert.Single(locks.Locks, l => l.RecordType == "Narrative");
        Assert.DoesNotContain("Pseudovictim", narrative.Identifier + narrative.Description);
    }

    [Fact]
    public async Task The_incident_print_still_substitutes_for_a_holder_who_sees_the_true_name_on_screen()
    {
        var report = await ReportAsync();

        var printed = await Send(new PrintIncidentReportCommand(report.IncidentId));

        var text = string.Join("\n", RecordPrintFlowTests.AllText(printed));
        Assert.DoesNotContain("Pseudovictim", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("A.B. (pseudonym)", text);
    }
}
