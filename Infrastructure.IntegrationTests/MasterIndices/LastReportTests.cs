using System.Text.Json;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.LinkArrestToIncident;
using Modules.Records.Application.Citations.Commands.LinkCitationToIncident;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Names.Queries.GetNameLastReport;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyItemReports;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Vehicles.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// When a person, a vehicle or an item was last on a report (roadmap 4.13): the newest report by its own date, among those the reader
/// may open. A report they may not open, or one that hides the person's name from them, changes nothing in the answer: it is the one
/// they would have without it.
/// </summary>
public sealed class LastReportTests : FieldContactHarness
{
    private static readonly TimeZoneInfo Central = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
    private static readonly DateTime Adult = new(1980, 6, 1);

    private readonly CapturingAuditWriter _audit = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IAuditWriter>(_audit);
    }

    /// <summary>Noon in Texas on a day of March 2025, as the UTC instant an incident holds.</summary>
    private static DateTime Noon(int day) => new(2025, 3, day, 18, 0, 0, DateTimeKind.Utc);
    private static DateOnly March(int day) => new(2025, 3, day);

    /// <summary>An open incident that happened then, of <paramref name="author"/>'s (the actor's when not said); the actor is as before.</summary>
    private async Task<Guid> IncidentAsync(DateTime? occurredUtc, Guid? author = null, IncidentWhen? when = null, Guid? agency = null)
    {
        var acting = Acting;
        ActAs(author ?? acting.UserId, acting.AgencyId);
        var user = new UserModificationContext(author ?? acting.UserId);
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = JurisdictionId, AgencyId = agency ?? AgencyA,
            Details = new IncidentDetails { IncidentNum = NextIncidentNumber("26-LR"), Description = "Last report test", LocalNum = string.Empty },
        });
        incident.UpdateDetails(incident.Details, occurredUtc, user, Central, when);
        incident.Open(user, new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        await using var db = CreateDb();
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        ActAs(acting.UserId, acting.AgencyId);
        return incident.Id;
    }

    private async Task<Guid> ArrestAsync(Guid name, int day)
    {
        await using var db = CreateDb();
        var arrest = new Arrest(JurisdictionId, AgencyA, name, new DateTime(2025, 3, day, 9, 30, 0), NextIncidentNumber("AR-"), null);
        db.Arrests.Add(arrest);
        await db.SaveChangesAsync();
        return arrest.Id;
    }

    private async Task<Guid> CitationAsync(Guid? defendant, int day)
    {
        await using var db = CreateDb();
        var issued = new DateTime(2025, 3, day, 23, 45, 0);
        var citation = new Citation(JurisdictionId, AgencyA, "Speeding", issued, NextIncidentNumber("CT-"));
        citation.UpdateDetails("Speeding", issued, null, citation.CitationNum, defendant, new UserModificationContext(UserA));
        db.Citations.Add(citation);
        await db.SaveChangesAsync();
        return citation.Id;
    }

    private async Task<Guid> ListAsync(Guid report, Guid name, string role = "Witness", string type = InvolvementOwnerTypes.Incident) =>
        await Send(new LinkNameInvolvementCommand(type, report, name, await RoleAsync(PicklistTypes.NameInvolvementRole, role)));

    private async Task<Guid> OnIncidentAsync(Guid name, int day, Guid? author = null)
    {
        var incident = await IncidentAsync(Noon(day), author);
        await ListAsync(incident, name);
        return incident;
    }

    /// <summary>A supervisor who may do everything the setting-up needs, and see every name.</summary>
    private void AsEditor()
    {
        ActAs(Supervisor, AgencyA);
        ActWith(null);
    }

    /// <summary>An officer who took no part in anything here.</summary>
    private void AsReader(params string[] without)
    {
        ActAs(Colleague, AgencyA);
        ActWith(OfficerWithout([Permissions.RecordsPseudonym, .. without]));
    }

    private async Task<NameLastReportDto> OfNameAsync(Guid name) =>
        await Send(new GetNameLastReportQuery(name)) ?? throw new InvalidOperationException("The name is not shown.");

    private async Task<(string, Guid, DateOnly)?> NewestAsync(Guid name) =>
        (await OfNameAsync(name)).LastReport is { } last ? (last.ReportType, last.ReportId, last.Date) : null;

    /// <summary>The answer for somebody who is on no report at all, which is what a reader is told when every report is hidden.</summary>
    private async Task<string> SaidOfNobodyAsync()
    {
        var acting = Acting;
        AsEditor();
        var stranger = await CreateNameAsync("Onnoreport", "Nora", new DateTime(1971, 1, 1));
        ActAs(acting.UserId, acting.AgencyId);
        ActWith(acting.Permissions);
        return JsonSerializer.Serialize(await OfNameAsync(stranger));
    }

    private async Task MarkAsync(string type, Guid record, RecordRestrictions flags)
    {
        await using var db = CreateDb();
        db.Set<RestrictedRecord>().Add(new RestrictedRecord(record, JurisdictionId, AgencyA, type, flags, DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    // ---- Which report, and which day ----

    [Fact]
    public async Task It_is_the_newest_report_of_the_three_types_by_the_reports_own_date_not_the_day_somebody_was_added()
    {
        AsEditor();
        var name = await CreateNameAsync("Onmany", "Mary", Adult);
        var arrest = await ArrestAsync(name, 9);
        var citation = await CitationAsync(name, 7);
        // Added last, and the oldest.
        await OnIncidentAsync(name, 3);
        var incident = await OnIncidentAsync(name, 5);
        await OnIncidentAsync(name, 4);

        AsReader();
        Assert.Equal((InvolvementOwnerTypes.Arrest, arrest, March(9)), await NewestAsync(name));
        AsReader(Permissions.ArrestRead);
        Assert.Equal((InvolvementOwnerTypes.Citation, citation, March(7)), await NewestAsync(name));
        AsReader(Permissions.ArrestRead, Permissions.CitationRead);
        var last = await OfNameAsync(name);
        Assert.Equal((InvolvementOwnerTypes.Incident, incident, March(5), false), (last.LastReport!.ReportType, last.LastReport.ReportId, last.LastReport.Date, last.LastReport.IsVoided));
        Assert.StartsWith("26-LR", last.LastReport.ReportNumber);
        // Which types are left out is said, as on the vehicle and property pages; never that one of them names the person.
        Assert.Equal([InvolvementOwnerTypes.Arrest, InvolvementOwnerTypes.Citation], last.WithheldReportTypes);
    }

    public enum Part { Entry, StateReportVictim, StateReportOffender, PropertyOwner, Driver, VehicleOwner, ArrestEntry, Arrestee, CitationEntry, Defendant }

    [Theory]
    [InlineData(Part.Entry, null)]
    [InlineData(Part.StateReportVictim, null)]
    [InlineData(Part.StateReportOffender, null)]
    [InlineData(Part.PropertyOwner, Permissions.PropertyRead)]
    [InlineData(Part.Driver, Permissions.VehicleRead)]
    [InlineData(Part.VehicleOwner, Permissions.VehicleRead)]
    [InlineData(Part.ArrestEntry, null)]
    [InlineData(Part.Arrestee, null)]
    [InlineData(Part.CitationEntry, null)]
    [InlineData(Part.Defendant, null)]
    public async Task Each_part_of_a_report_that_names_the_person_puts_them_on_it(Part part, string? needs)
    {
        AsEditor();
        var name = await CreateNameAsync("Inpart", "Paula", Adult);
        var other = await CreateNameAsync("Another", "Olive", new DateTime(1971, 1, 1));
        var incident = await IncidentAsync(Noon(5));
        var (type, report) = (InvolvementOwnerTypes.Incident, incident);
        switch (part)
        {
            case Part.Entry:
                await ListAsync(incident, name);
                break;
            case Part.StateReportVictim:
                await Send(new AcquireIncidentLockCommand(incident));
                await Send(new SaveIncidentOffenseCommand(incident, null, "240", new IncidentOffenseDetails { AttemptedCompleted = "C", LocationType = "18", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"] }));
                await Send(new SaveIncidentVictimCommand(incident, null, new IncidentVictimDetails { VictimType = "I", NameId = name, OffenseCodes = ["240"], Age = "44", Sex = "F", Race = "W" }));
                break;
            case Part.StateReportOffender:
                await Send(new AcquireIncidentLockCommand(incident));
                await Send(new SaveIncidentOffenderCommand(incident, null, new IncidentOffenderDetails { NameId = name, Age = "44", Sex = "F", Race = "W" }));
                break;
            case Part.PropertyOwner:
                await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, await ItemAsync(),
                    await RoleAsync(PicklistTypes.PropertyInvolvementRole, "7"), null, new ReportPropertyFactsInput { Value = 900, OwnerNameId = name }));
                break;
            case Part.Driver or Part.VehicleOwner:
                await OnReportAsync(incident, await VehicleAsync(),
                    part == Part.Driver ? new() { DriverNameId = name } : new() { OwnerNameId = name });
                break;
            case Part.ArrestEntry or Part.Arrestee:
                (type, report) = (InvolvementOwnerTypes.Arrest, await ArrestAsync(part == Part.Arrestee ? name : other, 5));
                if (part == Part.ArrestEntry)
                    await ListAsync(report, name, type: type);
                break;
            default:
                (type, report) = (InvolvementOwnerTypes.Citation, await CitationAsync(part == Part.Defendant ? name : other, 5));
                if (part == Part.CitationEntry)
                    await ListAsync(report, name, type: type);
                break;
        }

        AsReader();
        Assert.Equal((type, report, March(5)), await NewestAsync(name));
        if (needs is not null)
        {
            // Those parts have a read permission of their own: without it, the report does not show the person at all.
            AsReader(needs);
            Assert.Null(await NewestAsync(name));
        }
    }

    [Fact]
    public async Task The_date_is_the_one_the_report_shows_when_it_happened_else_was_reported_else_was_entered()
    {
        AsEditor();
        var name = await CreateNameAsync("Atnight", "Nia", Adult);
        // 21:30 on 1 March in Texas is already 2 March in UTC.
        var evening = await IncidentAsync(new DateTime(2025, 3, 2, 3, 30, 0, DateTimeKind.Utc));
        await ListAsync(evening, name);
        Assert.Equal((InvolvementOwnerTypes.Incident, evening, March(1)), await NewestAsync(name));

        var reported = await IncidentAsync(null, when: new IncidentWhen(null, new DateTime(2025, 3, 4, 3, 30, 0, DateTimeKind.Utc)));
        await ListAsync(reported, name);
        Assert.Equal((InvolvementOwnerTypes.Incident, reported, March(3)), await NewestAsync(name));

        // Neither is known: the day it was entered.
        var entered = await IncidentAsync(null);
        await using (var db = CreateDb())
            await db.IncidentReadModels.Where(i => i.Id == entered)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.CreatedAtUtc, new DateTime(2025, 3, 7, 3, 30, 0, DateTimeKind.Utc)));
        await ListAsync(entered, name);
        Assert.Equal((InvolvementOwnerTypes.Incident, entered, March(6)), await NewestAsync(name));
    }

    [Fact]
    public async Task A_voided_incident_counts_only_when_nothing_else_does_and_is_said_to_be_voided()
    {
        AsEditor();
        var name = await CreateNameAsync("Voidson", "Vic", Adult);
        var voided = await OnIncidentAsync(name, 9);
        await using (var db = CreateDb())
            await db.IncidentReadModels.Where(i => i.Id == voided).ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, nameof(RecordStatus.Voided)));

        AsReader();
        var only = (await OfNameAsync(name)).LastReport!;
        Assert.Equal((voided, true), (only.ReportId, only.IsVoided));

        AsEditor();
        var citation = await CitationAsync(name, 2);
        AsReader();
        Assert.Equal((InvolvementOwnerTypes.Citation, citation, March(2)), await NewestAsync(name));
        AsEditor();
        var standing = await OnIncidentAsync(name, 3);
        AsReader();
        Assert.Equal((InvolvementOwnerTypes.Incident, standing, March(3)), await NewestAsync(name));
    }

    // ---- What may not be told ----

    public enum Hidden { Juvenile, Sealed, Sensitive, Internal, HeldForCourtOrder, OutsideTheReadScope, OtherAgency, Deleted }

    [Theory]
    [InlineData(Hidden.Juvenile)]
    [InlineData(Hidden.Sealed)]
    [InlineData(Hidden.Sensitive)]
    [InlineData(Hidden.Internal)]
    [InlineData(Hidden.HeldForCourtOrder)]
    [InlineData(Hidden.OutsideTheReadScope)]
    [InlineData(Hidden.OtherAgency)]
    [InlineData(Hidden.Deleted)]
    public async Task A_report_the_reader_may_not_open_is_answered_as_if_it_were_not_there(Hidden why)
    {
        AsEditor();
        var name = await CreateNameAsync("Hiddenson", "Hana", Adult);
        // On a field contact too, which is no report: a name that is only on records closed to the reader is not found at all (D15).
        await CreateAsync(Named(name));
        var agency = why == Hidden.OtherAgency ? AgencyB : AgencyA;
        ActAs(Supervisor, agency);
        var incident = await IncidentAsync(Noon(20), agency: agency);
        await ListAsync(incident, name);
        var hidden = new List<(string Type, Guid Id)> { (InvolvementOwnerTypes.Incident, incident) };
        if (agency == AgencyA)
        {
            hidden.Add((InvolvementOwnerTypes.Arrest, await ArrestAsync(name, 21)));
            hidden.Add((InvolvementOwnerTypes.Citation, await CitationAsync(name, 22)));
        }
        foreach (var (type, id) in hidden)
            await HideAsync(why, type, id);

        async Task<string> SaidAsync() => JsonSerializer.Serialize(await OfNameAsync(name));
        void AsThem()
        {
            ActAs(Colleague, AgencyA);
            var held = OfficerWithout(Permissions.RecordsPseudonym);
            if (why == Hidden.OutsideTheReadScope)
                ActWith(held, new Dictionary<string, PermissionScope>
                {
                    [Permissions.IncidentRead] = PermissionScope.Own, [Permissions.ArrestRead] = PermissionScope.Own, [Permissions.CitationRead] = PermissionScope.Own,
                });
            else
                ActWith(held);
        }

        AsThem();
        Assert.Null((await OfNameAsync(name)).LastReport);
        var said = await SaidAsync();
        AsReader();
        Assert.Equal(await SaidOfNobodyAsync(), said);

        // With an older one of the reader's own to tell, that is the answer, and nothing says that it is not the newest.
        AsEditor();
        var older = await OnIncidentAsync(name, 1, author: Colleague);
        AsThem();
        Assert.Equal((InvolvementOwnerTypes.Incident, older, March(1)), await NewestAsync(name));
        Assert.Empty((await OfNameAsync(name)).WithheldReportTypes);
    }

    private async Task HideAsync(Hidden why, string type, Guid id)
    {
        if (why is Hidden.OtherAgency or Hidden.OutsideTheReadScope)
            return;
        if (why != Hidden.Deleted)
        {
            await MarkAsync(type, id, Enum.Parse<RecordRestrictions>(why.ToString()));
            return;
        }
        await using var db = CreateDb();
        if (type == InvolvementOwnerTypes.Incident)
            (await db.Incidents.SingleAsync(i => i.Id == id)).SoftDelete(UserA);
        else if (type == InvolvementOwnerTypes.Arrest)
            (await db.Arrests.SingleAsync(a => a.Id == id)).SoftDelete(UserA);
        else
            (await db.Citations.SingleAsync(c => c.Id == id)).SoftDelete(UserA);
        await db.SaveChangesAsync();
    }

    /// <summary>Whoever may see deleted incidents is not told of one either: it is on no list of reports.</summary>
    [Fact]
    public async Task A_deleted_incident_is_not_told_to_an_administrator()
    {
        AsEditor();
        var name = await CreateNameAsync("Deletedson", "Dana", Adult);
        await HideAsync(Hidden.Deleted, InvolvementOwnerTypes.Incident, await OnIncidentAsync(name, 9));
        Assert.Null(await NewestAsync(name));
    }

    [Fact]
    public async Task Without_the_reports_permission_it_is_refused_alike_for_a_name_that_exists_and_one_that_does_not()
    {
        AsEditor();
        var name = await CreateNameAsync("Refused", "Rae", Adult);
        await OnIncidentAsync(name, 9);

        AsReader(Permissions.RecordsRead);
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetNameLastReportQuery(name)));
        var unknown = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetNameLastReportQuery(Guid.NewGuid())));
        Assert.Equal(unknown.Message, refused.Message);

        AsReader();
        Assert.Null(await Send(new GetNameLastReportQuery(Guid.NewGuid())));
    }

    [Fact]
    public async Task A_role_that_reads_no_report_type_is_told_so_and_nothing_else()
    {
        AsEditor();
        var name = await CreateNameAsync("Unread", "Uma", Adult);
        await OnIncidentAsync(name, 9);

        AsReader(Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead);
        var last = await OfNameAsync(name);
        Assert.Null(last.LastReport);
        Assert.Equal([InvolvementOwnerTypes.Incident, InvolvementOwnerTypes.Arrest, InvolvementOwnerTypes.Citation], last.WithheldReportTypes);
    }

    // ---- A victim with a pseudonym (roadmap 1.27) ----

    /// <summary>A victim with the pseudonym A.B. on a report of 20 March, their record, and the actor as the editor again.</summary>
    private async Task<(Guid Victim, Guid Incident, Guid Pseudonym)> ProtectedAsync()
    {
        AsEditor();
        var victim = await CreateNameAsync("Pseudovictim", "Alma", dob: new DateTime(1990, 5, 20));
        var (incident, pseudonym) = await ProtectAsync(victim, 20);
        return (victim, incident, pseudonym);
    }

    private async Task<(Guid Incident, Guid Pseudonym)> ProtectAsync(Guid victim, int day)
    {
        var incident = await IncidentAsync(Noon(day));
        var onReport = await ListAsync(incident, victim, "Victim");
        return (incident, await Send(new RecordVictimPseudonymCommand(onReport, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2025, 4, 1))));
    }

    private bool Recorded(Guid pseudonym) =>
        _audit.Entries.Last(e => e.RequestName == nameof(GetNameLastReportQuery)).Subjects
            .Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, pseudonym));

    [Fact]
    public async Task A_report_that_shows_the_person_by_a_pseudonym_is_told_only_to_whoever_sees_the_name_and_that_is_recorded()
    {
        var (victim, incident, pseudonym) = await ProtectedAsync();

        Assert.Equal((InvolvementOwnerTypes.Incident, incident, March(20)), await NewestAsync(victim));
        Assert.True(Recorded(pseudonym));

        AsReader();
        Assert.Equal(await SaidOfNobodyAsync(), JsonSerializer.Serialize(await OfNameAsync(victim)));
        Assert.False(Recorded(pseudonym));

        AsEditor();
        var older = await OnIncidentAsync(victim, 2);
        AsReader();
        Assert.Equal((InvolvementOwnerTypes.Incident, older, March(2)), await NewestAsync(victim));
    }

    [Theory]
    [InlineData("a duplicate of the victim's record, on the report's property")]
    [InlineData("a duplicate that was renamed since, whom the report still has under the victim's name")]
    public async Task A_second_record_of_the_victim_does_not_tell_of_the_report_either(string how)
    {
        var (_, incident, pseudonym) = await ProtectedAsync();
        var second = await CreateNameAsync("Pseudovictim", "Alma", dob: new DateTime(1990, 5, 20));
        if (how.StartsWith("a duplicate of"))
        {
            await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, await ItemAsync(),
                await RoleAsync(PicklistTypes.PropertyInvolvementRole, "7"), null, new ReportPropertyFactsInput { Value = 900, OwnerNameId = second }));
        }
        else
        {
            await ListAsync(incident, second);
            await using var db = CreateDb();
            await db.Names.Where(n => n.Id == second).ExecuteUpdateAsync(s => s
                .SetProperty(n => n.LastOrBusinessName, "Newname").SetProperty(n => n.FirstName, "Zoe").SetProperty(n => n.DateOfBirth, new DateTime(1985, 1, 1)));
        }

        Assert.Equal((InvolvementOwnerTypes.Incident, incident, March(20)), await NewestAsync(second));
        Assert.True(Recorded(pseudonym));
        AsReader();
        Assert.Equal(await SaidOfNobodyAsync(), JsonSerializer.Serialize(await OfNameAsync(second)));
    }

    [Fact]
    public async Task Somebody_else_on_the_victims_report_is_told_of_as_on_any_other()
    {
        var (_, incident, pseudonym) = await ProtectedAsync();
        var suspect = await CreateNameAsync("Suspectson", "Dale", Adult);
        await ListAsync(incident, suspect, "Suspect");

        Assert.Equal((InvolvementOwnerTypes.Incident, incident, March(20)), await NewestAsync(suspect));
        Assert.False(Recorded(pseudonym));
        AsReader();
        Assert.Equal((InvolvementOwnerTypes.Incident, incident, March(20)), await NewestAsync(suspect));
    }

    [Fact]
    public async Task An_arrest_that_lists_the_victim_by_the_pseudonym_is_not_told_but_the_victims_own_arrest_and_citation_are()
    {
        var (victim, incident, _) = await ProtectedAsync();
        var suspect = await CreateNameAsync("Suspectson", "Dale", Adult);
        var arrest = await ArrestAsync(suspect, 21);
        await Send(new LinkArrestToIncidentCommand(arrest, incident));
        await ListAsync(arrest, victim, "Victim", InvolvementOwnerTypes.Arrest);
        Assert.Equal((InvolvementOwnerTypes.Arrest, arrest, March(21)), await NewestAsync(victim));
        AsReader();
        Assert.Equal(await SaidOfNobodyAsync(), JsonSerializer.Serialize(await OfNameAsync(victim)));

        // Their own arrest and citation show their name to everybody (the owner's rulings of 6 and 7 December 2026), and Related
        // records lists them: left out here, they would tell that they are tied to a protected victim.
        AsEditor();
        var own = await ArrestAsync(victim, 10);
        await Send(new LinkArrestToIncidentCommand(own, incident));
        AsReader();
        Assert.Equal((InvolvementOwnerTypes.Arrest, own, March(10)), await NewestAsync(victim));
        AsEditor();
        var citation = await CitationAsync(victim, 11);
        AsReader();
        Assert.Equal((InvolvementOwnerTypes.Citation, citation, March(11)), await NewestAsync(victim));
    }

    /// <summary>
    /// A citation's own screens keep the true name of everybody on it (the owner's ruling of 6 December 2026): left out here once it is
    /// linked to the protected incident, it would tell of that incident, also to a reader the incident is closed to.
    /// </summary>
    [Theory]
    [InlineData(RecordRestrictions.None)]
    [InlineData(RecordRestrictions.Sealed)]
    [InlineData(RecordRestrictions.Sensitive)]
    public async Task A_citation_that_lists_the_victim_is_told_of_alike_before_and_after_it_leads_to_the_protected_incident(RecordRestrictions incidentIs)
    {
        var (victim, incident, _) = await ProtectedAsync();
        var citation = await CitationAsync(await CreateNameAsync("Driverson", "Dale", Adult), 22);
        await ListAsync(citation, victim, type: InvolvementOwnerTypes.Citation);
        AsReader();
        var before = JsonSerializer.Serialize(await OfNameAsync(victim));
        Assert.Equal((InvolvementOwnerTypes.Citation, citation, March(22)), await NewestAsync(victim));

        AsEditor();
        await Send(new LinkCitationToIncidentCommand(citation, incident));
        if (incidentIs != RecordRestrictions.None)
            await MarkAsync(InvolvementOwnerTypes.Incident, incident, incidentIs);
        AsReader();
        Assert.Equal(before, JsonSerializer.Serialize(await OfNameAsync(victim)));
        Assert.Contains((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Citation, citation))).People, p => p.NameId == victim);
    }

    [Fact]
    public async Task More_hidden_reports_than_are_read_at_a_time_do_not_stand_in_the_way_of_an_older_one()
    {
        AsEditor();
        var victim = await CreateNameAsync("Pseudovictim", "Alma", dob: new DateTime(1990, 5, 20));
        var older = await OnIncidentAsync(victim, 1);
        for (var i = 0; i < 21; i++) // more than LastReports.PageSize
            await ProtectAsync(victim, 5 + i);

        AsReader();
        Assert.Equal((InvolvementOwnerTypes.Incident, older, March(1)), await NewestAsync(victim));
    }

    // ---- A vehicle and an item: among the reports their pages list ----

    private async Task<Guid> ItemAsync(Guid? vehicle = null) => (await Send(new CreatePropertyItemCommand(vehicle is null
        ? new PropertyItemDetailsInput { PropertyDescriptionCode = "10", IsIdentifiable = false, SerialNumberState = PropertySerialStates.None }
        : new PropertyItemDetailsInput { PropertyDescriptionCode = "03", IsIdentifiable = true, SerialNumberState = PropertySerialStates.Unknown, VehicleId = vehicle }))).Id;

    private async Task OnReportAsync(Guid report, Guid vehicle, ReportVehicleFactsInput? facts = null, string type = InvolvementOwnerTypes.Incident) =>
        await Send(new LinkVehicleInvolvementCommand(type, report, vehicle,
            await RoleAsync(PicklistTypes.VehicleInvolvementRole, "SuspectVehicle"), null, facts));

    private async Task StolenAsync(Guid incident, Guid item) =>
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, item,
            await RoleAsync(PicklistTypes.PropertyInvolvementRole, "7"), null, new ReportPropertyFactsInput { Value = 900 }));

    private async Task<(string, Guid, DateOnly)?> NewestOfVehicleAsync(Guid vehicle) =>
        (await Send(new GetVehicleReportsQuery(vehicle)))!.LastReport is { } last ? (last.ReportType, last.ReportId, last.Date) : null;

    private async Task<(string, Guid, DateOnly)?> NewestOfItemAsync(Guid item) =>
        (await Send(new GetPropertyItemReportsQuery(item)))!.LastReport is { } last ? (last.ReportType, last.ReportId, last.Date) : null;

    [Fact]
    public async Task A_vehicles_last_report_is_the_newest_in_its_lists_as_a_vehicle_as_stolen_property_or_on_a_citation()
    {
        AsEditor();
        var vehicle = await VehicleAsync();
        Assert.Null(await NewestOfVehicleAsync(vehicle));
        var asVehicle = await IncidentAsync(Noon(8));
        await OnReportAsync(asVehicle, vehicle);
        var citation = await CitationAsync(null, 9);
        await using (var db = CreateDb())
        {
            db.CitationVehicleLinks.Add(CitationVehicleLink.ByUser(
                JurisdictionId, AgencyA, citation, new CitationVehicleValues(null, null, "HOND", 2003), vehicle, UserA));
            await db.SaveChangesAsync();
        }
        var stolen = await IncidentAsync(Noon(10));
        await StolenAsync(stolen, await ItemAsync(vehicle));
        // Added last, and older.
        await OnReportAsync(await IncidentAsync(Noon(2)), vehicle);

        AsReader();
        Assert.Equal((InvolvementOwnerTypes.Incident, stolen, March(10)), await NewestOfVehicleAsync(vehicle));
        AsReader(Permissions.PropertyRead);
        Assert.Equal((InvolvementOwnerTypes.Citation, citation, March(9)), await NewestOfVehicleAsync(vehicle));
        AsReader(Permissions.PropertyRead, Permissions.CitationRead);
        Assert.Equal((InvolvementOwnerTypes.Incident, asVehicle, March(8)), await NewestOfVehicleAsync(vehicle));
        await SealAsync(RestrictableRecordTypes.Incident, asVehicle);
        Assert.Equal((InvolvementOwnerTypes.Incident, March(2)), await NewestOfVehicleAsync(vehicle) is var (type, _, date) ? (type, date) : default);
        AsReader(Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead);
        Assert.Null(await NewestOfVehicleAsync(vehicle));
    }

    [Fact]
    public async Task An_items_last_report_is_the_newest_in_its_list_by_the_reports_date()
    {
        AsEditor();
        // One that can be told apart, which more than one report can list.
        var item = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "07", IsIdentifiable = true, Make = "Dell", SerialNumberState = PropertySerialStates.Known, SerialNumber = "5CG1234",
        }))).Id;
        Assert.Null(await NewestOfItemAsync(item));
        var newest = await IncidentAsync(Noon(10));
        await StolenAsync(newest, item);
        var older = await IncidentAsync(Noon(2));
        await StolenAsync(older, item);

        AsReader();
        Assert.Equal((InvolvementOwnerTypes.Incident, newest, March(10)), await NewestOfItemAsync(item));
        await SealAsync(RestrictableRecordTypes.Incident, newest);
        Assert.Equal((InvolvementOwnerTypes.Incident, older, March(2)), await NewestOfItemAsync(item));
        await SealAsync(RestrictableRecordTypes.Incident, older);
        Assert.Null(await NewestOfItemAsync(item));
    }

    [Fact]
    public async Task A_vehicle_and_an_item_on_an_arrest_are_told_of_the_arrest()
    {
        AsEditor();
        var vehicle = await VehicleAsync();
        var item = await ItemAsync(await VehicleAsync());
        var incident = await IncidentAsync(Noon(2));
        await OnReportAsync(incident, vehicle);
        await StolenAsync(incident, item);
        var arrest = await ArrestAsync(await CreateNameAsync("Arrestedson", "Dale", Adult), 9);
        await OnReportAsync(arrest, vehicle, type: InvolvementOwnerTypes.Arrest);
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Arrest, arrest, item, await RoleAsync(PicklistTypes.PropertyInvolvementRole, "EVIDENCE"), null));

        AsReader();
        Assert.Equal((InvolvementOwnerTypes.Arrest, arrest, March(9)), await NewestOfVehicleAsync(vehicle));
        Assert.Equal((InvolvementOwnerTypes.Arrest, arrest, March(9)), await NewestOfItemAsync(item));
        AsReader(Permissions.ArrestRead);
        Assert.Equal((InvolvementOwnerTypes.Incident, incident, March(2)), await NewestOfVehicleAsync(vehicle));
        Assert.Equal((InvolvementOwnerTypes.Incident, incident, March(2)), await NewestOfItemAsync(item));
    }

    /// <summary>The vehicle of a protected victim is not listed on their report for whoever may not see the name (#911), nor is the item naming it.</summary>
    [Fact]
    public async Task A_protected_victims_vehicle_does_not_tell_of_their_report()
    {
        var (victim, incident, _) = await ProtectedAsync();
        var vehicle = await VehicleAsync();
        await OnReportAsync(incident, vehicle, new() { OwnerNameId = victim });
        var item = await ItemAsync(vehicle);
        await StolenAsync(incident, item);
        Assert.Equal((InvolvementOwnerTypes.Incident, incident, March(20)), await NewestOfVehicleAsync(vehicle));
        Assert.Equal((InvolvementOwnerTypes.Incident, incident, March(20)), await NewestOfItemAsync(item));

        AsReader();
        Assert.Null(await NewestOfVehicleAsync(vehicle));
        Assert.Null(await NewestOfItemAsync(item));

        AsEditor();
        var older = await IncidentAsync(Noon(2));
        await OnReportAsync(older, vehicle);
        AsReader();
        Assert.Equal((InvolvementOwnerTypes.Incident, older, March(2)), await NewestOfVehicleAsync(vehicle));
    }
}
