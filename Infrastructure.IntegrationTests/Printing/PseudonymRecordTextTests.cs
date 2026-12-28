using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Cases.Queries.GetCaseByIncident;
using Modules.Records.Application.Cases.Queries.GetCases;
using Modules.Records.Application.Common.Queries.GetMyLocks;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Common.Queries.GetMyRecentWork;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Commands.UpdateIncidentDetails;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Incidents.RecordsChecks;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Incidents.Review.Queries;
using Modules.Records.Application.Incidents.Review.Supplements;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;
using Modules.Records.Application.Incidents.Queries.GetIncidentsByJurisdiction;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Incidents.Queries.SearchIncidents;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateVehicleInvolvement;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Involvements.Queries.GetReportVehicles;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Commands.ReleaseNarrativeLock;
using Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;
using Modules.Records.Application.Narratives.Queries.GetNarrativeById;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Relationships.Queries.GetRecordRelationships;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Application.Vehicles;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Application.Vehicles.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// Victim pseudonyms on the rest of the internal records (roadmap 1.27 PR 2; Texas: Code Crim. Proc. arts. 58.103(d)(1),
/// 58.153(c)(1), 58.253(c)(1)): the incident's own description wherever an incident is listed, the vehicles on a report,
/// and the release workbench, shown to a user without <c>records.pseudonym</c> with the victim's details replaced; a
/// search or sort never reads the text it hides; and a holder is given the text corrected to save in its place.
/// </summary>
public sealed class PseudonymRecordTextTests : MasterIndexHarness
{
    private static readonly DateTime Adult = new(1980, 6, 1);
    private const string Described = "Zeta: Alma Pseudovictim reported that Dale Suspectson followed her; call 512-555-0147.";
    private static readonly string Shown = $"Zeta: [A.B.] reported that Dale Suspectson followed her; call {PseudonymText.Withheld}.";

    private readonly CapturingAuditWriter _audit = new();

    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();

    public PseudonymRecordTextTests() => ActWith(Holder);

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<IAuditWriter>(_audit);

    private sealed record Report(Guid IncidentId, long RecordNumber, Guid VictimInvolvement, Guid VictimNameId, Guid SuspectNameId, Guid PseudonymId);

    /// <summary>
    /// An incident described as <see cref="Described"/>, with a victim (Alma Pseudovictim) with the pseudonym "A.B." in
    /// force and a suspect (Dale Suspectson), recorded by a holder of <c>records.pseudonym</c>.
    /// </summary>
    private async Task<Report> ReportAsync(string description = Described, bool open = true)
    {
        var incidentId = await CreateIncidentAsync(open, number: NextIncidentNumber("26-PST"));
        var victim = await CreateNameAsync("Pseudovictim", "Alma", Adult, phone: "512-555-0147");
        var suspect = await CreateNameAsync("Suspectson", "Dale", Adult);
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, suspect,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        var pseudonymId = await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await DescribeAsync(incidentId, description);
        await using var db = CreateDb();
        var recordNumber = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        return new Report(incidentId, recordNumber, involvement, victim, suspect, pseudonymId);
    }

    /// <summary>Sets the incident's description and when it occurred, and rebuilds the read models it is listed from.</summary>
    private async Task DescribeAsync(Guid incidentId, string description)
    {
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            db.Entry(incident).Property(nameof(Incident.Description)).CurrentValue = description;
            db.Entry(incident).Property(nameof(Incident.OccurredOn)).CurrentValue = DateTime.UtcNow.AddDays(-5);
            await db.SaveChangesAsync();
        }
        await Send(new RebuildReadModelsCommand());
    }

    private async Task<string> StoredDescriptionAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.Description).SingleAsync();
    }

    private Task SaveDescriptionAsync(IncidentDto incident, string description) =>
        Send(Versioned(new SaveIncidentPageCommand(incident.Id, incident.Details with { Description = description },
            incident.LocationId, incident.OccurredOn)));

    private IReadOnlyList<AuditAccessEntry> Rows(string requestName) =>
        _audit.Entries.Where(e => e.RequestName == requestName).ToList();

    private static bool NamesPseudonym(AuditAccessEntry row, Guid pseudonymId) =>
        row.Subjects.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, pseudonymId));

    [Fact]
    public async Task The_incidents_own_description_shows_the_victim_replaced_and_keeps_the_stored_text_on_an_unchanged_save()
    {
        var report = await ReportAsync();
        _audit.Clear();
        ActWith(NonHolder);

        var byId = (await Send(new GetIncidentByIdQuery(report.IncidentId)))!;
        var byNumber = (await Send(new GetIncidentByRecordNumberQuery(report.RecordNumber)))!;

        Assert.Equal(Shown, byId.Details.Description);
        Assert.True(byId.DescriptionWithheld);
        Assert.Null(byId.DescriptionWithPseudonym);
        Assert.Equal(Shown, byNumber.Details.Description);
        Assert.DoesNotContain(Rows(nameof(GetIncidentByIdQuery)), r => NamesPseudonym(r, report.PseudonymId));

        // Saving what the screen showed keeps the stored text; changing it is refused, on the field.
        await Send(new AcquireIncidentLockCommand(report.IncidentId));
        await SaveDescriptionAsync(byId, byId.Details.Description);
        Assert.Equal(Described, await StoredDescriptionAsync(report.IncidentId));
        var refused = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            SaveDescriptionAsync(byId, byId.Details.Description + " More."));
        Assert.Equal("Details.Description", Assert.Single(refused.Errors).PropertyName);
        // The stored text itself, a guess at it, is refused alike.
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => SaveDescriptionAsync(byId, Described));
        await Send(new ReleaseIncidentLockCommand(report.IncidentId));
        Assert.Equal(Described, await StoredDescriptionAsync(report.IncidentId));
    }

    [Fact]
    public async Task A_holder_sees_the_true_description_audited_and_saving_the_correction_lets_anyone_edit_it()
    {
        var report = await ReportAsync();
        _audit.Clear();

        var incident = (await Send(new GetIncidentByIdQuery(report.IncidentId)))!;

        Assert.Equal(Described, incident.Details.Description);
        Assert.False(incident.DescriptionWithheld);
        Assert.Equal(Shown, incident.DescriptionWithPseudonym);
        Assert.Contains(Rows(nameof(GetIncidentByIdQuery)), r => NamesPseudonym(r, report.PseudonymId));

        // The holder saves the correction: the record now holds the pseudonym, which hides nothing from anyone.
        await Send(new AcquireIncidentLockCommand(report.IncidentId));
        await SaveDescriptionAsync(incident, incident.DescriptionWithPseudonym!);
        await Send(new ReleaseIncidentLockCommand(report.IncidentId));
        Assert.Equal(Shown, await StoredDescriptionAsync(report.IncidentId));

        ActWith(NonHolder);
        var corrected = (await Send(new GetIncidentByIdQuery(report.IncidentId)))!;
        Assert.Equal(Shown, corrected.Details.Description);
        Assert.False(corrected.DescriptionWithheld);
        await Send(new AcquireIncidentLockCommand(report.IncidentId));
        await SaveDescriptionAsync(corrected, Shown + " Seen again on Friday.");
        await Send(new ReleaseIncidentLockCommand(report.IncidentId));
        Assert.Equal(Shown + " Seen again on Friday.", await StoredDescriptionAsync(report.IncidentId));
    }

    [Fact]
    public async Task Every_incident_list_and_the_case_lists_show_the_description_with_the_victim_replaced()
    {
        var report = await ReportAsync();
        await Send(new OpenCaseCommand(report.IncidentId));
        await Send(new RebuildReadModelsCommand());
        ActWith(NonHolder);
        await Send(new AcquireIncidentLockCommand(report.IncidentId));

        var page = await Send(new GetIncidentsPageQuery());
        var search = await Send(new SearchIncidentsQuery("26-PST"));
        var all = await Send(new GetIncidentsByJurisdictionQuery(JurisdictionId));
        var locks = await Send(new GetMyLocksQuery());
        var relationships = await Send(new GetRecordRelationshipsQuery(RecordRelationshipRecordTypes.Incident, report.RecordNumber));
        var cases = await Send(new GetCasesQuery(CaseQueue.All));
        var detail = await Send(new GetCaseByIncidentQuery(report.RecordNumber));
        await Send(new ReleaseIncidentLockCommand(report.IncidentId));

        Assert.Equal(Shown, page.Page.Items.Single(i => i.Id == report.IncidentId).Details.Description);
        Assert.True(page.Page.Items.Single(i => i.Id == report.IncidentId).DescriptionWithheld);
        Assert.Equal(Shown, search.Page.Items.Single(i => i.Id == report.IncidentId).Details.Description);
        Assert.Equal(Shown, all.Single(i => i.Id == report.IncidentId).Details.Description);
        Assert.Equal(Shown, locks.Locks.Single(l => l.RecordId == report.IncidentId).Description);
        Assert.Equal(Shown, relationships!.Source.Subtitle);
        Assert.Equal(Shown, cases.Single(c => c.IncidentId == report.IncidentId).IncidentSummary);
        Assert.Equal(Shown, detail!.Summary.IncidentSummary);
        // No true name was shown, so no audit row names the pseudonym.
        Assert.DoesNotContain(_audit.Entries, r => NamesPseudonym(r, report.PseudonymId));
    }

    [Fact]
    public async Task A_case_summary_cut_short_inside_a_victims_details_is_screened_from_the_whole_description()
    {
        // The case keeps the first 500 characters: the cut falls inside the victim's date of birth, whose part alone would
        // no longer be found, and the phone after it is cut off.
        const string tail = " Alma Pseudovictim, born June 1, 1980, phone 512 555 0147.";
        var description = new string('x', 498 - tail.IndexOf("1980", StringComparison.Ordinal)) + tail;
        var report = await ReportAsync(description);
        await Send(new OpenCaseCommand(report.IncidentId));
        await Send(new RebuildReadModelsCommand());
        ActWith(NonHolder);

        var listed = (await Send(new GetCasesQuery(CaseQueue.All))).Single(c => c.IncidentId == report.IncidentId).IncidentSummary;
        var detail = (await Send(new GetCaseByIncidentQuery(report.RecordNumber)))!.Summary.IncidentSummary;

        // The case export and the case print substitute for everyone, holder or not, from the whole description too.
        ActWith(Holder);
        var exported = System.Text.Encoding.UTF8.GetString((await Send(new ExportCaseListCommand(new GetCasesQuery(CaseQueue.Open)))).Content);
        var printed = string.Join("\n", RecordPrintFlowTests.AllText(await Send(new PrintCaseReportCommand(IncidentRecordNumber: report.RecordNumber))));

        foreach (var summary in new[] { listed, detail, exported, printed })
        {
            Assert.DoesNotContain("Pseudovictim", summary);
            Assert.DoesNotContain("June", summary);
            // The phone's digit groups with their spaces: the record's own number is random digits (26-PST45123 holds "512").
            Assert.DoesNotContain("512 555", summary);
            Assert.DoesNotContain("555 0147", summary);
            Assert.Contains("[A.B.], born " + PseudonymText.Withheld, summary);
        }
    }

    [Fact]
    public async Task A_search_or_sort_never_reads_the_description_it_hides_and_a_holder_still_finds_it()
    {
        var report = await ReportAsync();
        await CreateIncidentAsync(number: "26-PSTOTHER");
        await Send(new OpenCaseCommand(report.IncidentId));
        await Send(new RebuildReadModelsCommand());

        ActWith(NonHolder);
        var searched = await Send(new SearchIncidentsQuery("Pseudovictim"));
        var byPhone = await Send(new SearchIncidentsQuery("0147"));
        var cases = await Send(new GetCasesQuery(CaseQueue.All, Search: "Pseudovictim"));
        var sorted = await Send(new GetIncidentsPageQuery(SortField: IncidentListSortFields.Description, SortDescending: false));
        // Its description is not searched at all (the database cannot match what the screen shows), but its number is.
        var suspect = await Send(new SearchIncidentsQuery("Suspectson"));
        var byNumber = await Send(new SearchIncidentsQuery("26-PST"));

        Assert.DoesNotContain(searched.Page.Items, i => i.Id == report.IncidentId);
        Assert.DoesNotContain(byPhone.Page.Items, i => i.Id == report.IncidentId);
        Assert.DoesNotContain(cases, c => c.IncidentId == report.IncidentId);
        // "Zeta: ..." sorts after "Master index test incident" as written; hidden, it sorts as if empty, first.
        Assert.Equal(report.IncidentId, sorted.Page.Items[0].Id);
        Assert.Empty(suspect.Page.Items);
        Assert.Contains(byNumber.Page.Items, i => i.Id == report.IncidentId);

        ActWith(Holder);
        Assert.Contains((await Send(new SearchIncidentsQuery("Pseudovictim"))).Page.Items, i => i.Id == report.IncidentId);
        Assert.Contains(await Send(new GetCasesQuery(CaseQueue.All, Search: "Pseudovictim")), c => c.IncidentId == report.IncidentId);
        var holderSorted = await Send(new GetIncidentsPageQuery(SortField: IncidentListSortFields.Description, SortDescending: false));
        Assert.Equal(report.IncidentId, holderSorted.Page.Items[^1].Id);
    }

    [Fact]
    public async Task A_grant_narrowed_to_a_users_own_records_searches_the_description_only_on_their_own_incidents()
    {
        ActAs(UserA, AgencyA);
        var report = await ReportAsync();
        var ownOnly = new Dictionary<string, PermissionScope> { [Permissions.RecordsPseudonym] = PermissionScope.Own };

        ActAs(UserB, AgencyA);
        ActWith(Holder, ownOnly);
        var notTheirs = await Send(new SearchIncidentsQuery("Pseudovictim"));
        var notTheirsShown = (await Send(new GetIncidentByIdQuery(report.IncidentId)))!;

        ActAs(UserA, AgencyA);
        ActWith(Holder, ownOnly);
        var theirs = await Send(new SearchIncidentsQuery("Pseudovictim"));

        Assert.DoesNotContain(notTheirs.Page.Items, i => i.Id == report.IncidentId);
        Assert.True(notTheirsShown.DescriptionWithheld);
        Assert.Contains(theirs.Page.Items, i => i.Id == report.IncidentId);
    }

    [Fact]
    public async Task A_vehicles_driver_and_owner_who_are_the_victim_are_withheld_and_kept_on_save()
    {
        var report = await ReportAsync();
        var vehicle = (await Send(new CreateVehicleCommand(new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Known, Vin = "1HGCM82633A004352", ModelYear = 2003, MakeCode = "HOND", Model = "Accord",
            StyleCode = "4D", PrimaryColorCode = "SIL", VehicleTypeCode = VehicleTypes.Automobile,
        }, null))).Id;
        var involvement = await Send(new LinkVehicleInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, vehicle,
            await RoleAsync(PicklistTypes.VehicleInvolvementRole, "VictimVehicle"), null,
            new ReportVehicleFactsInput
            {
                NoPlateSeen = true, DriverNameId = report.VictimNameId, OwnerNameId = report.VictimNameId,
                Damage = "Scratched", Remarks = "Alma Pseudovictim was driving.",
            }));
        _audit.Clear();
        ActWith(NonHolder);

        var shown = Assert.Single((await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))!.Vehicles);

        Assert.Null(shown.DriverNameId);
        Assert.True(shown.DriverWithheld);
        Assert.Equal("A.B.", shown.DriverPseudonym);
        Assert.Null(shown.OwnerNameId);
        Assert.True(shown.OwnerWithheld);
        Assert.Equal("[A.B.] was driving.", shown.Remarks);
        Assert.Equal("Scratched", shown.Damage);
        Assert.True(shown.TextWithheld);
        Assert.DoesNotContain(_audit.Entries, r => NamesPseudonym(r, report.PseudonymId));

        // Sent back as shown, the driver, owner and remarks are kept; naming anyone in their place is refused alike.
        var asShown = new ReportVehicleFactsInput { Damage = "Scratched and dented", Remarks = shown.Remarks };
        await Send(new UpdateVehicleInvolvementCommand(involvement, asShown));
        foreach (var guess in new[] { report.VictimNameId, report.SuspectNameId })
        {
            var refused = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
                Send(new UpdateVehicleInvolvementCommand(involvement, asShown with { DriverNameId = guess })));
            Assert.Equal(PseudonymScreens.LinkWithheldMessage, Assert.Single(refused.Errors).ErrorMessage);
        }
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new UpdateVehicleInvolvementCommand(involvement, asShown with { Remarks = "[A.B.] was driving fast." })));
        await using (var db = CreateDb())
        {
            var saved = await db.VehicleInvolvements.SingleAsync(v => v.Id == involvement);
            Assert.Equal(report.VictimNameId, saved.DriverNameId);
            Assert.Equal(report.VictimNameId, saved.OwnerNameId);
            Assert.Equal("Alma Pseudovictim was driving.", saved.Remarks);
            Assert.Equal("Scratched and dented", saved.Damage);
        }

        // A holder sees the driver and owner with the pseudonym beside them, and the view is audited.
        ActWith(Holder);
        _audit.Clear();
        var seen = Assert.Single((await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))!.Vehicles);
        Assert.Equal(report.VictimNameId, seen.DriverNameId);
        Assert.Equal("A.B.", seen.DriverPseudonym);
        Assert.False(seen.DriverWithheld);
        Assert.Equal("Alma Pseudovictim was driving.", seen.Remarks);
        Assert.Contains(Rows(nameof(GetReportVehiclesQuery)), r => NamesPseudonym(r, report.PseudonymId));
    }

    [Fact]
    public async Task A_vehicles_and_a_locations_own_pages_keep_the_victims_true_name_on_their_person_links()
    {
        // The owner's ruling of 7 December 2026 on #569, question 2: index records, like a name's own page.
        var report = await ReportAsync();
        var vehicle = (await Send(new CreateVehicleCommand(new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Known, Vin = "1HGCM82633A004352", ModelYear = 2003, MakeCode = "HOND", Model = "Accord",
            StyleCode = "4D", PrimaryColorCode = "SIL", VehicleTypeCode = VehicleTypes.Automobile,
        }, null))).Id;
        await Send(new LinkVehicleInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, vehicle,
            await RoleAsync(PicklistTypes.VehicleInvolvementRole, "VictimVehicle"), null, new ReportVehicleFactsInput { NoPlateSeen = true }));
        await Send(new LinkVehiclePersonCommand(vehicle, report.VictimNameId, VehiclePersonRoles.RegisteredOwner,
            VehiclePersonBases.Registration, DateTime.UtcNow.Date.AddYears(-1)));
        // The victim lives where the incident happened.
        var locationId = await CreateLocationAsync("Larkspur Ln", "Austin");
        await using (var db = CreateDb())
        {
            var victim = await db.Names.SingleAsync(n => n.Id == report.VictimNameId);
            db.Entry(victim).Property(nameof(Name.PrimaryLocationId)).CurrentValue = locationId;
            var incident = await db.Incidents.SingleAsync(i => i.Id == report.IncidentId);
            db.Entry(incident).Property(nameof(Incident.LocationId)).CurrentValue = locationId;
            await db.SaveChangesAsync();
        }
        await Send(new RebuildReadModelsCommand());
        long locationNumber;
        await using (var db = CreateDb())
            locationNumber = await db.Locations.Where(l => l.Id == locationId).Select(l => l.RecordNumber).SingleAsync();
        ActWith(NonHolder);

        var link = Assert.Single((await Send(new GetVehicleByIdQuery(vehicle)))!.PersonLinks!);
        Assert.Equal(report.VictimNameId, link.NameId);
        Assert.Equal(("Pseudovictim", "Alma"), (link.LastOrBusinessName, link.FirstName));
        // But not that the report shows them by a pseudonym there (the owner's ruling of 23 December 2026, 1.17): only the holder is told of it.
        Assert.Empty((await Send(new GetVehicleReportsQuery(vehicle)))!.Involvements!);
        ActWith(Holder);
        Assert.Contains((await Send(new GetVehicleReportsQuery(vehicle)))!.Involvements!, i => i.OwnerId == report.IncidentId);
        ActWith(NonHolder);

        var groups = (await Send(new GetRecordRelationshipsQuery(RecordRelationshipRecordTypes.Location, locationNumber)))!.Groups;
        Assert.Contains(groups.Single(g => g.Title == "Related Names").Items, i => i.Title == "Pseudovictim, Alma");
        Assert.Contains(groups.Single(g => g.Title == "Related Incidents").Items, i => i.RecordNumber == report.RecordNumber);
    }

    [Fact]
    public async Task The_release_workbench_masks_the_victim_in_free_text_for_a_preparer_without_the_permission()
    {
        var report = await ReportAsync();
        // A household member with the victim's phone: their row's copy of it is the victim's too.
        var kin = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId,
            await CreateNameAsync("Kinsdottir", "Bea", Adult, phone: "512-555-0147"), await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        var request = await Send(new LogReleaseRequestCommand("Quentin Requesterly", null, null, ReleaseRequests.Media,
            ReleaseRequests.Email, "The offense report.", DateTime.UtcNow.AddMinutes(-5), IncidentIds: [report.IncidentId]));
        var copyId = await Send(new CreateReleaseCopyCommand(request.Id, report.IncidentId, ReleaseCopies.Report));
        _audit.Clear();
        ActWith(NonHolder);

        var copy = (await Send(new GetReleaseCopyQuery(copyId)))!;
        var description = copy.Sections.SelectMany(s => s.Elements).Single(e => e.Key == "incident.description");

        // Every character keeps its place, so the copy's spans (offsets into the record) still fit the text shown.
        Assert.Equal(Described.Length, description.Value!.Length);
        Assert.DoesNotContain("Pseudovictim", description.Value);
        Assert.DoesNotContain("0147", description.Value);
        Assert.Contains("Dale Suspectson", description.Value);
        var masked = description.Value.IndexOf(PseudonymText.MaskCharacter);
        Assert.Equal(Described.IndexOf("Alma", StringComparison.Ordinal), masked);
        Assert.Contains(description.MandatorySpans, s => s.Start == masked && s.Replacement == "A.B.");
        var kinContact = copy.Sections.SelectMany(s => s.Elements).Single(e => e.Key == $"person.{kin}.contact");
        Assert.DoesNotContain("0147", kinContact.Value);
        Assert.Contains(PseudonymText.MaskCharacter, kinContact.Value!);
        Assert.DoesNotContain(_audit.Entries, r => NamesPseudonym(r, report.PseudonymId));

        // The copy prints the record: what this preparer was shown masked is not included unless the copy withholds it.
        var refused = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new SetReleaseCopyDecisionsCommand(copyId,
            Guid.Parse(copy.Version), [new ReleaseDecisionEntry(kinContact.Key, ReleaseCopies.Included, null, null, false, null)])));
        Assert.Equal(WorkbenchScreen.IncludesMaskedMessage, Assert.Single(refused.Errors).ErrorMessage);
        // The description's masked stretches are the name, which the copy withholds, and the phone, which it does too.
        await Send(new SetReleaseCopyDecisionsCommand(copyId, Guid.Parse(copy.Version),
            [new ReleaseDecisionEntry(description.Key, ReleaseCopies.Included, null, null, true, null)]));

        ActWith(Holder);
        _audit.Clear();
        var holders = (await Send(new GetReleaseCopyQuery(copyId)))!;
        Assert.Equal(Described, holders.Sections.SelectMany(s => s.Elements).Single(e => e.Key == "incident.description").Value);
        Assert.Contains(Rows(nameof(GetReleaseCopyQuery)), r => NamesPseudonym(r, report.PseudonymId));
    }

    /// <summary>The incident's own street stays as it is on every screen, though a VIN in it makes it text on a release copy.</summary>
    [Fact]
    public async Task The_incidents_street_is_shown_whole_on_the_workbench_though_a_vin_in_it_makes_it_text()
    {
        var report = await ReportAsync();
        var place = new LocationFactory().Create(JurisdictionId, "Pseudovictim St 1HGCM82633A004352", "Austin", streetNumber: "100");
        await using (var db = CreateDb())
        {
            db.Locations.Add(place);
            db.Entry(await db.Incidents.SingleAsync(i => i.Id == report.IncidentId)).Property(nameof(Incident.LocationId)).CurrentValue = place.Id;
            await db.SaveChangesAsync();
        }
        await Send(new RebuildReadModelsCommand());
        var request = await Send(new LogReleaseRequestCommand("Quentin Requesterly", null, null, ReleaseRequests.Media,
            ReleaseRequests.Email, "The offense report.", DateTime.UtcNow.AddMinutes(-5), IncidentIds: [report.IncidentId]));
        var copyId = await Send(new CreateReleaseCopyCommand(request.Id, report.IncidentId, ReleaseCopies.Report));

        ActWith(NonHolder);
        var location = (await Send(new GetReleaseCopyQuery(copyId)))!.Sections.SelectMany(s => s.Elements).Single(e => e.Key == "incident.location");

        Assert.True(location.IsFreeText);
        Assert.Contains("Pseudovictim St", location.Value);
        var span = Assert.Single(location.MandatorySpans);
        Assert.Equal("1HGCM82633A004352", location.Value!.Substring(span.Start, span.Length));
    }

    /// <summary>Roadmap 1.12: a place with no street is words somebody typed, which can name the victim, on the workbench and in another person's address.</summary>
    [Fact]
    public async Task A_place_described_by_the_victims_name_is_masked_for_a_preparer_without_the_permission()
    {
        var report = await ReportAsync();
        var place = new LocationFactory().Create(JurisdictionId, new LocationContent
        {
            Kind = LocationKinds.DescribedPlace, PlaceDescription = "Trailer behind Alma Pseudovictim's shop", City = "Austin",
        });
        var kin = await CreateNameAsync("Kinsdottir", "Bea", Adult);
        await using (var db = CreateDb())
        {
            db.Locations.Add(place);
            db.Entry(await db.Incidents.SingleAsync(i => i.Id == report.IncidentId)).Property(nameof(Incident.LocationId)).CurrentValue = place.Id;
            db.Entry(await db.Names.SingleAsync(n => n.Id == kin)).Property(nameof(Name.PrimaryLocationId)).CurrentValue = place.Id;
            await db.SaveChangesAsync();
        }
        await Send(new RebuildReadModelsCommand());
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, kin,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        var request = await Send(new LogReleaseRequestCommand("Quentin Requesterly", null, null, ReleaseRequests.Media,
            ReleaseRequests.Email, "The offense report.", DateTime.UtcNow.AddMinutes(-5), IncidentIds: [report.IncidentId]));
        var copyId = await Send(new CreateReleaseCopyCommand(request.Id, report.IncidentId, ReleaseCopies.Report));
        const string written = "Trailer behind Alma Pseudovictim's shop, Austin";
        async Task<string?> OnWorkbenchAsync() => (await Send(new GetReleaseCopyQuery(copyId)))!
            .Sections.SelectMany(s => s.Elements).Single(e => e.Key == "incident.location").Value;
        async Task<string?> OnReportAsync() => (await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))
            .People.Single(x => x.InvolvementId == involvement).Snapshot!.Address;

        ActWith(NonHolder);
        var masked = await OnWorkbenchAsync();
        Assert.Equal(written.Length, masked!.Length);
        Assert.DoesNotContain("Pseudovictim", masked);
        Assert.StartsWith("Trailer behind ", masked);
        Assert.Equal("Trailer behind [A.B.]'s shop, Austin", await OnReportAsync());

        ActWith(Holder);
        Assert.Equal(written, await OnWorkbenchAsync());
        Assert.Equal(written, await OnReportAsync());
    }

    [Fact]
    public async Task A_narrative_carries_its_correction_to_a_holder_only_and_once_saved_anyone_may_edit_it()
    {
        var report = await ReportAsync();
        const string content = "Alma Pseudovictim said Dale Suspectson followed her.";
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Statement of Pseudovictim", content));
        Guid narrativeId;
        await using (var db = CreateDb())
            narrativeId = await db.NarrativeLinks.Where(l => l.OwnerId == report.IncidentId).Select(l => l.NarrativeId).SingleAsync();

        ActWith(NonHolder);
        var nonHolders = (await Send(new GetNarrativeByIdQuery(narrativeId)))!;
        Assert.Null(nonHolders.TitleWithPseudonym);
        Assert.Null(nonHolders.ContentWithPseudonym);

        ActWith(Holder);
        var holders = (await Send(new GetNarrativeByIdQuery(narrativeId)))!;
        Assert.Equal("Statement of [A.B.]", holders.TitleWithPseudonym);
        Assert.Equal("[A.B.] said Dale Suspectson followed her.", holders.ContentWithPseudonym);
        await Send(new AcquireNarrativeLockCommand(narrativeId));
        await Send(Versioned(new UpdateNarrativeContentCommand(narrativeId, holders.TitleWithPseudonym!, holders.ContentWithPseudonym!)));
        await Send(new ReleaseNarrativeLockCommand(narrativeId));

        ActWith(NonHolder);
        var corrected = (await Send(new GetNarrativeByIdQuery(narrativeId)))!;
        Assert.False(corrected.TextWithheld);
        await Send(new AcquireNarrativeLockCommand(narrativeId));
        await Send(Versioned(new UpdateNarrativeContentCommand(narrativeId, corrected.Title, corrected.Content + " She left.")));
        await Send(new ReleaseNarrativeLockCommand(narrativeId));
        await using (var db = CreateDb())
            Assert.Equal("[A.B.] said Dale Suspectson followed her. She left.", (await db.Narratives.SingleAsync(n => n.Id == narrativeId)).Content);
    }

    [Fact]
    public async Task The_review_queues_and_panel_show_the_description_and_comments_with_the_victim_replaced()
    {
        ActAs(UserA, AgencyA);
        var report = await ReportAsync(open: false);
        await using (var db = CreateDb())
        {
            // The report has no location or narrative: what review requires of it is tested elsewhere.
            string[] keys = [ConfigurationKeys.IncidentRequiredFields, ConfigurationKeys.ReportApprovalRequired];
            await db.AgencyConfigurations.Where(c => c.AgencyId == AgencyA && keys.Contains(c.Key)).ExecuteDeleteAsync();
            db.AgencyConfigurations.Add(new Modules.Records.Domain.Entities.AgencyConfiguration(
                JurisdictionId, AgencyA, ConfigurationKeys.IncidentRequiredFields, IncidentReportRequirements.None));
            db.AgencyConfigurations.Add(new Modules.Records.Domain.Entities.AgencyConfiguration(
                JurisdictionId, AgencyA, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.Incident));
            await db.SaveChangesAsync();
        }
        var reviewId = await Send(new SubmitIncidentForReviewCommand(report.IncidentId));

        ActAs(UserB, AgencyA);
        ActWith(NonHolder);
        var awaiting = (await Send(new GetReportsAwaitingReviewQuery())).Items.Single(i => i.IncidentId == report.IncidentId);
        Assert.Equal(Shown, awaiting.Description);
        ActWith(Holder);
        await Send(new ReturnIncidentReportCommand(report.IncidentId, reviewId, "Ask Alma Pseudovictim for her statement."));

        ActAs(UserA, AgencyA);
        ActWith(NonHolder);
        _audit.Clear();
        var returned = (await Send(new GetReportsReturnedToMeQuery())).Items.Single(i => i.IncidentId == report.IncidentId);
        var panel = await Send(new GetIncidentReviewQuery(report.IncidentId));

        Assert.Equal(Shown, returned.Description);
        Assert.Equal("Ask [A.B.] for her statement.", returned.ReturnComments);
        Assert.Equal("Ask [A.B.] for her statement.", panel.History.Single(h => h.Comments is not null).Comments);
        Assert.DoesNotContain(_audit.Entries, r => NamesPseudonym(r, report.PseudonymId));

        // A holder sees them as written, and the view is audited.
        ActWith(Holder);
        Assert.Equal("Ask Alma Pseudovictim for her statement.",
            (await Send(new GetIncidentReviewQuery(report.IncidentId))).History.Single(h => h.Comments is not null).Comments);
        Assert.Contains(Rows(nameof(GetIncidentReviewQuery)), r => NamesPseudonym(r, report.PseudonymId));
    }

    [Fact]
    public async Task Records_check_and_its_lists_show_the_description_and_the_notes_with_the_victim_replaced()
    {
        ActAs(UserA, AgencyA);
        var report = await ReportAsync(open: false);
        await using (var db = CreateDb())
        {
            string[] keys = [ConfigurationKeys.IncidentRequiredFields, ConfigurationKeys.ReportApprovalRequired];
            await db.AgencyConfigurations.Where(c => c.AgencyId == AgencyA && keys.Contains(c.Key)).ExecuteDeleteAsync();
            foreach (var (key, value) in new[]
                     {
                         (ConfigurationKeys.IncidentRequiredFields, IncidentReportRequirements.None),
                         (ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.Incident),
                         (ConfigurationKeys.RecordsReviewFrom, "2020-01-01"),
                     })
                db.AgencyConfigurations.Add(new Modules.Records.Domain.Entities.AgencyConfiguration(JurisdictionId, AgencyA, key, value));
            await db.SaveChangesAsync();
        }
        var reviewId = await Send(new SubmitIncidentForReviewCommand(report.IncidentId));
        ActAs(UserB, AgencyA);
        ActWith(Holder);
        await Send(new ApproveIncidentReportCommand(report.IncidentId, reviewId));
        // A third person checks it for Records: neither its writer nor its approver.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(Holder);
        var due = await Send(new GetIncidentRecordsCheckQuery(report.IncidentId));
        await Send(new SendIncidentBackFromRecordsCommand(report.IncidentId, due.BasisUtc!.Value, "Ask Alma Pseudovictim for her statement.", due.Last?.Id));

        // Its officer and a clerk, neither of whom holds the names: the read, both lists and the officer's own.
        _audit.Clear();
        ActWith(NonHolder);
        var read = await Send(new GetIncidentRecordsCheckQuery(report.IncidentId));
        Assert.Equal("Ask [A.B.] for her statement.", read.Last!.Note);
        Assert.Equal("Ask [A.B.] for her statement.", Assert.Single(read.History).Note);
        var listed = Assert.Single((await Send(new GetReportsForRecordsCheckQuery(RecordsCheckLists.WithOfficer))).Items);
        Assert.Equal((Shown, "Ask [A.B.] for her statement."), (listed.Description, listed.LastNote));
        ActAs(UserA, AgencyA);
        ActWith(NonHolder);
        var mine = Assert.Single((await Send(new GetReportsSentBackByRecordsToMeQuery())).Items);
        Assert.Equal((Shown, "Ask [A.B.] for her statement."), (mine.Description, mine.LastNote));

        // Back with Records, the officer's words are screened too.
        await Send(new AnswerRecordsCheckCommand(report.IncidentId, RecordsCheckAnswers.NothingToChange, "Alma Pseudovictim gave none.", read.Last.Id));
        var answered = Assert.Single((await Send(new GetReportsForRecordsCheckQuery())).Items);
        Assert.Equal((Shown, "[A.B.] gave none."), (answered.Description, answered.LastNote));
        Assert.DoesNotContain(_audit.Entries, r => NamesPseudonym(r, report.PseudonymId));

        // A holder sees the words as written, and the view is audited.
        ActWith(Holder);
        Assert.Equal("Ask Alma Pseudovictim for her statement.",
            (await Send(new GetIncidentRecordsCheckQuery(report.IncidentId))).History.Single(h => h.Outcome == RecordsCheckOutcomes.SentBack).Note);
        Assert.Contains(Rows(nameof(GetIncidentRecordsCheckQuery)), r => NamesPseudonym(r, report.PseudonymId));
    }

    [Fact]
    public async Task The_supplements_owed_list_shows_the_title_and_the_reviewers_comments_with_the_victim_replaced()
    {
        ActAs(UserA, AgencyA);
        var report = await ReportAsync();
        await using (var db = CreateDb())
        {
            await db.AgencyConfigurations.Where(c => c.AgencyId == AgencyA && c.Key == ConfigurationKeys.ReportApprovalRequired).ExecuteDeleteAsync();
            db.AgencyConfigurations.Add(new Modules.Records.Domain.Entities.AgencyConfiguration(
                JurisdictionId, AgencyA, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.Supplement));
            await db.SaveChangesAsync();
        }
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Callback to Alma Pseudovictim", "She did not answer.", AsSupplement: true));
        Guid narrativeId;
        await using (var db = CreateDb())
            narrativeId = await db.NarrativeLinks.Where(l => l.OwnerId == report.IncidentId && l.IsSupplement).Select(l => l.NarrativeId).SingleAsync();
        var reviewId = await Send(new SubmitSupplementForReviewCommand(report.IncidentId, narrativeId));
        ActAs(UserB, AgencyA);
        await Send(new ReturnSupplementCommand(report.IncidentId, narrativeId, reviewId, "Try Alma Pseudovictim again tomorrow."));

        ActAs(UserA, AgencyA);
        ActWith(NonHolder);
        _audit.Clear();
        var owed = Assert.Single((await Send(new GetSupplementsToFinishQuery())).Items);
        Assert.Equal(("Callback to [A.B.]", "Try [A.B.] again tomorrow."), (owed.Title, owed.ReturnComments));
        Assert.DoesNotContain(_audit.Entries, r => NamesPseudonym(r, report.PseudonymId));

        ActWith(Holder);
        owed = Assert.Single((await Send(new GetSupplementsToFinishQuery())).Items);
        Assert.Equal(("Callback to Alma Pseudovictim", "Try Alma Pseudovictim again tomorrow."), (owed.Title, owed.ReturnComments));
    }

    [Fact]
    public async Task Recent_work_the_deleted_list_and_a_void_reason_show_the_victim_replaced_and_a_holders_list_view_is_audited()
    {
        ActAs(UserA, AgencyA);
        var report = await ReportAsync();
        var voided = await ReportAsync();
        var draft = await ReportAsync(open: false);
        await Send(new VoidIncidentCommand(voided.IncidentId, "Duplicate of the report Alma Pseudovictim made."));
        _audit.Clear();
        var holdersPage = await Send(new GetIncidentsPageQuery());
        Assert.Equal(Described, holdersPage.Page.Items.Single(i => i.Id == report.IncidentId).Details.Description);
        Assert.Contains(Rows(nameof(GetIncidentsPageQuery)), r => NamesPseudonym(r, report.PseudonymId));

        ActWith(NonHolder);
        var recent = await Send(new GetMyRecentWorkQuery());
        var shownVoided = (await Send(new GetIncidentByIdQuery(voided.IncidentId)))!;
        ActWith(Holder);
        await Send(new SoftDeleteIncidentCommand(draft.IncidentId));
        ActWith(NonHolder);
        var deleted = await Send(new GetDeletedIncidentsPageQuery());

        // Three reports here have namesake victims, so a list of them withholds the name rather than give one pseudonym.
        var recentRow = recent.Drafts.Concat(recent.Recent).First(w => w.RecordId == report.IncidentId).Description!;
        Assert.DoesNotContain("Pseudovictim", recentRow);
        Assert.Contains("Dale Suspectson", recentRow);
        Assert.Equal("Duplicate of the report [A.B.] made.", shownVoided.VoidReason);
        // A deleted report is not one the pseudonym's readers see, so its list names no pseudonym either.
        var deletedRow = deleted.Page.Items.Single(i => i.Id == draft.IncidentId);
        Assert.Equal(Shown.Replace("[A.B.]", $"[{PrintPseudonyms.NameWithheld}]"), deletedRow.Details.Description);
        Assert.True(deletedRow.DescriptionWithheld);
    }

    [Fact]
    public async Task Updating_the_details_keeps_a_withheld_description_and_refuses_a_changed_one()
    {
        var report = await ReportAsync();
        ActWith(NonHolder);
        var shown = (await Send(new GetIncidentByIdQuery(report.IncidentId)))!;
        await Send(new AcquireIncidentLockCommand(report.IncidentId));

        await Send(new UpdateIncidentDetailsCommand(report.IncidentId, shown.Details, shown.LocationId, shown.OccurredOn));
        var refused = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new UpdateIncidentDetailsCommand(
            report.IncidentId, shown.Details with { Description = "Zeta: Alma Pseudovictim moved away." }, shown.LocationId, shown.OccurredOn)));
        await Send(new ReleaseIncidentLockCommand(report.IncidentId));

        Assert.Equal("Details.Description", Assert.Single(refused.Errors).PropertyName);
        Assert.Equal(Described, await StoredDescriptionAsync(report.IncidentId));
    }

    [Fact]
    public async Task The_correction_keeps_a_surname_the_victim_shares_with_someone_else_on_the_report()
    {
        var report = await ReportAsync();
        // A relative on the report shares the victim's surname: "Pseudovictim" alone may be theirs.
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId,
            await CreateNameAsync("Pseudovictim", "Rory", Adult), await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        await DescribeAsync(report.IncidentId, "Alma Pseudovictim called. Pseudovictim then fled.");

        var incident = (await Send(new GetIncidentByIdQuery(report.IncidentId)))!;
        ActWith(NonHolder);
        var shown = (await Send(new GetIncidentByIdQuery(report.IncidentId)))!;

        Assert.Equal("[A.B.] called. Pseudovictim then fled.", incident.DescriptionWithPseudonym);
        // The screens still withhold the shared surname from a user who may not see the victim's name.
        Assert.Equal($"[A.B.] called. {PseudonymText.Withheld} then fled.", shown.Details.Description);
    }
}
