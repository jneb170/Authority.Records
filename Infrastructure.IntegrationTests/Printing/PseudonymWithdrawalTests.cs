using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdatePropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateReportPerson;
using Modules.Records.Application.Involvements.Commands.UpdateVehicleInvolvement;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Involvements.Queries.GetReportProperty;
using Modules.Records.Application.Involvements.Queries.GetReportVehicles;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;
using Modules.Records.Application.Narratives.Queries.GetNarrativeById;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Vehicles;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// A pseudonym's withdrawal moves the versions of the report and its narratives (roadmap 1.27 PR 3; the owner's ruling of
/// 7 December 2026 on #569, question 3): a form a user without <c>records.pseudonym</c> loaded while it was in force holds
/// text screened by it, and once withdrawn, a save of that copy is refused as stale rather than replacing the record's text.
/// The saves that carry no version of their own (a NIBRS victim or offender segment, a person's, vehicle's or property
/// item's entry on the report) carry the incident's (roadmap 1.27 follow-up; the owner's ruling of 7 December 2026 on #579,
/// question 1), so they are refused alike.
/// </summary>
public sealed class PseudonymWithdrawalTests : MasterIndexHarness
{
    private static readonly DateTime Adult = new(1980, 6, 1);
    private const string Described = "Zeta: Alma Pseudovictim reported that Dale Suspectson followed her; call 512-555-0147.";
    private const string Written = "Alma Pseudovictim said Dale Suspectson followed her.";

    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();

    public PseudonymWithdrawalTests() => ActWith(Holder);

    private sealed record Report(
        Guid IncidentId, Guid PseudonymId, Guid NarrativeId, Guid ArrestNarrativeId,
        Guid VictimNameId, Guid SuspectNameId, Guid VictimInvolvement, Guid ArrestId);

    private async Task<Report> ReportAsync()
    {
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-PWD"));
        var victim = await CreateNameAsync("Pseudovictim", "Alma", Adult, phone: "512-555-0147");
        var suspect = await CreateNameAsync("Suspectson", "Dale", Adult);
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, suspect,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        var pseudonymId = await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Statement of Pseudovictim", Written));

        long recordNumber;
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            db.Entry(incident).Property(nameof(Incident.Description)).CurrentValue = Described;
            db.Entry(incident).Property(nameof(Incident.OccurredOn)).CurrentValue = DateTime.UtcNow.AddDays(-5);
            await db.SaveChangesAsync();
            recordNumber = incident.RecordNumber;
        }
        await Send(new RebuildReadModelsCommand());
        // An arrest of the suspect linked to the report: its narrative is shown under the report's pseudonyms.
        await Send(new CreateArrestCommand(suspect, DateTime.UtcNow.Date.AddDays(-1).AddHours(9), [recordNumber], "AR-26-PWD1"));
        Guid arrestId;
        await using (var db = CreateDb())
            arrestId = await db.Arrests.Where(a => a.NameId == suspect).Select(a => a.Id).SingleAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrestId, "Arrest", Written));

        await using (var db = CreateDb())
        {
            var narratives = await db.NarrativeLinks.Where(l => l.OwnerId == incidentId || l.OwnerId == arrestId)
                .Select(l => new { l.OwnerId, l.NarrativeId }).ToListAsync();
            return new Report(incidentId, pseudonymId,
                narratives.Single(n => n.OwnerId == incidentId).NarrativeId, narratives.Single(n => n.OwnerId == arrestId).NarrativeId,
                victim, suspect, involvement, arrestId);
        }
    }

    private async Task<string> StoredDescriptionAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.Description).SingleAsync();
    }

    private async Task<string> StoredNarrativeAsync(Guid narrativeId)
    {
        await using var db = CreateDb();
        return await db.Narratives.Where(n => n.Id == narrativeId).Select(n => n.Content).SingleAsync();
    }

    /// <summary>A holder withdraws the pseudonym; the harness then acts as before.</summary>
    private async Task WithdrawAsync(Report report)
    {
        var (_, _, held) = Acting;
        ActWith(Holder);
        await Send(new WithdrawVictimPseudonymCommand(report.PseudonymId, null, "Recorded in error."));
        ActWith(held);
    }

    [Fact]
    public async Task A_screened_description_loaded_before_the_withdrawal_is_refused_as_stale()
    {
        var report = await ReportAsync();
        ActWith(NonHolder);
        var shown = (await Send(new GetIncidentByIdQuery(report.IncidentId)))!;
        Assert.True(shown.DescriptionWithheld);
        await Send(new AcquireIncidentLockCommand(report.IncidentId));

        await WithdrawAsync(report);

        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(Versioned(new SaveIncidentPageCommand(
            report.IncidentId, shown.Details, shown.LocationId, shown.OccurredOn, ExpectedVersion: shown.Version))));
        await Send(new ReleaseIncidentLockCommand(report.IncidentId));
        Assert.Equal(Described, await StoredDescriptionAsync(report.IncidentId));

        // Read again, the record shows its text in full and saves as usual.
        var reread = (await Send(new GetIncidentByIdQuery(report.IncidentId)))!;
        Assert.Equal(Described, reread.Details.Description);
        Assert.NotEqual(shown.Version, reread.Version);
        await Send(new AcquireIncidentLockCommand(report.IncidentId));
        await Send(Versioned(new SaveIncidentPageCommand(report.IncidentId, reread.Details, reread.LocationId, reread.OccurredOn,
            ExpectedVersion: reread.Version)));
        await Send(new ReleaseIncidentLockCommand(report.IncidentId));
        Assert.Equal(Described, await StoredDescriptionAsync(report.IncidentId));
    }

    [Fact]
    public async Task A_screened_narrative_on_the_report_or_a_linked_arrest_loaded_before_the_withdrawal_is_refused_as_stale()
    {
        var report = await ReportAsync();
        ActWith(NonHolder);
        var onReport = (await Send(new GetNarrativeByIdQuery(report.NarrativeId)))!;
        var onArrest = (await Send(new GetNarrativeByIdQuery(report.ArrestNarrativeId)))!;
        Assert.True(onReport.TextWithheld);
        Assert.True(onArrest.TextWithheld);
        await Send(new AcquireNarrativeLockCommand(report.NarrativeId));
        await Send(new AcquireNarrativeLockCommand(report.ArrestNarrativeId));

        await WithdrawAsync(report);

        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(Versioned(new UpdateNarrativeContentCommand(
            report.NarrativeId, onReport.Title, onReport.Content, onReport.Version))));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(Versioned(new UpdateNarrativeContentCommand(
            report.ArrestNarrativeId, onArrest.Title, onArrest.Content, onArrest.Version))));
        Assert.Equal(Written, await StoredNarrativeAsync(report.NarrativeId));
        Assert.Equal(Written, await StoredNarrativeAsync(report.ArrestNarrativeId));
    }

    [Fact]
    public async Task A_pseudonym_is_withdrawn_from_a_report_waiting_for_review_without_its_user_becoming_an_author()
    {
        var report = await ReportAsync();
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == report.IncidentId)
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.ReviewStatus, ReviewStatuses.Pending));
        ActAs(UserB, AgencyA);

        await WithdrawAsync(report);

        await using var check = CreateDb();
        Assert.NotNull((await check.VictimPseudonyms.SingleAsync(p => p.Id == report.PseudonymId)).WithdrawnAtUtc);
        Assert.False(await check.IncidentContributors.AnyAsync(c => c.IncidentId == report.IncidentId && c.UserId == UserB));
    }

    private const string Worn = "Alma Pseudovictim wore a red coat.";
    private const string Driving = "Alma Pseudovictim was driving.";
    private const string Returned = "Returned to Alma Pseudovictim.";

    private sealed record Entries(Guid VictimSegment, Guid OffenderSegment, Guid VehicleEntry, Guid PropertyEntry, Guid VictimRole);

    /// <summary>
    /// The report's victim and offender segments (the victim linked to the pseudonym victim), her row's description naming
    /// her, a vehicle she drove and owns with remarks naming her, and property returned to her: each shown screened to a user
    /// without <c>records.pseudonym</c>.
    /// </summary>
    private async Task<Entries> EntriesAsync(Report report)
    {
        await Send(new AcquireIncidentLockCommand(report.IncidentId)); // the NIBRS segments save under the incident's lock
        var victimSegment = await Send(new SaveIncidentVictimCommand(report.IncidentId, null,
            new IncidentVictimDetails { VictimType = "I", NameId = report.VictimNameId, Age = "34" }));
        var offenderSegment = await Send(new SaveIncidentOffenderCommand(report.IncidentId, null,
            new IncidentOffenderDetails { NameId = report.SuspectNameId, Age = "40" }));
        var victimRole = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        await Send(new UpdateReportPersonCommand(report.VictimInvolvement, victimRole, null, null, null, Worn));
        var vehicle = (await Send(new CreateVehicleCommand(new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Known, Vin = "1HGCM82633A004352", ModelYear = 2003, MakeCode = "HOND", Model = "Accord",
            StyleCode = "4D", PrimaryColorCode = "SIL", VehicleTypeCode = VehicleTypes.Automobile,
        }, null))).Id;
        var vehicleEntry = await Send(new LinkVehicleInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, vehicle,
            await RoleAsync(PicklistTypes.VehicleInvolvementRole, "VictimVehicle"), null,
            new ReportVehicleFactsInput
            {
                NoPlateSeen = true, DriverNameId = report.VictimNameId, OwnerNameId = report.VictimNameId,
                Damage = "Scratched", Remarks = Driving,
            }));
        var item = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "07", IsIdentifiable = true, Make = "Apple",
            SerialNumberState = PropertySerialStates.Known, SerialNumber = "C02PWD123",
        }))).Id;
        var propertyEntry = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, item,
            await RoleAsync(PicklistTypes.PropertyInvolvementRole, "7"), null,
            new ReportPropertyFactsInput { OwnerNameId = report.VictimNameId, Remarks = Returned }));
        return new Entries(victimSegment, offenderSegment, vehicleEntry, propertyEntry, victimRole);
    }

    private async Task<Guid> IncidentVersionAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.ContentVersion).SingleAsync();
    }

    [Fact]
    public async Task A_screened_nibrs_victim_or_offender_loaded_before_the_withdrawal_is_refused_as_stale_and_keeps_its_link()
    {
        var report = await ReportAsync();
        var entries = await EntriesAsync(report);
        ActWith(NonHolder);
        var shown = await Send(new GetIncidentNibrsQuery(report.IncidentId));
        var victim = shown.Victims.Single(v => v.Id == entries.VictimSegment);
        var offender = shown.Offenders.Single(o => o.Id == entries.OffenderSegment);
        Assert.Null(victim.Details.NameId); // hidden: a save that sends none keeps the link while the pseudonym is in force
        Assert.Equal(await IncidentVersionAsync(report.IncidentId), victim.IncidentVersion);
        Assert.Equal(victim.IncidentVersion, offender.IncidentVersion);

        await WithdrawAsync(report);

        // Without the version the form's missing name id would now unlink her (nothing hides her any more).
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new SaveIncidentVictimCommand(
            report.IncidentId, victim.Id, victim.Details with { Age = "35" }, victim.Details.NameId, victim.IncidentVersion)));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new SaveIncidentOffenderCommand(
            report.IncidentId, offender.Id, offender.Details with { Age = "41" }, offender.Details.NameId, offender.IncidentVersion)));
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.Include(i => i.Victims).Include(i => i.Offenders).SingleAsync(i => i.Id == report.IncidentId);
            Assert.Equal(report.VictimNameId, incident.Victims.Single(v => v.Id == victim.Id).NameId);
            Assert.Equal("34", incident.Victims.Single(v => v.Id == victim.Id).Details.Age);
            Assert.Equal("40", incident.Offenders.Single(o => o.Id == offender.Id).Details.Age);
        }

        // Read again, the victim shows her link and the newer version, and saves as usual.
        var reread = (await Send(new GetIncidentNibrsQuery(report.IncidentId))).Victims.Single(v => v.Id == victim.Id);
        Assert.Equal(report.VictimNameId, reread.Details.NameId);
        Assert.NotEqual(victim.IncidentVersion, reread.IncidentVersion);
        await Send(new SaveIncidentVictimCommand(report.IncidentId, reread.Id, reread.Details with { Age = "35" }, reread.Details.NameId,
            reread.IncidentVersion));
        await using var check = CreateDb();
        var saved = (await check.Incidents.Include(i => i.Victims).SingleAsync(i => i.Id == report.IncidentId)).Victims.Single(v => v.Id == victim.Id);
        Assert.Equal(report.VictimNameId, saved.NameId);
        Assert.Equal("35", saved.Details.Age);
    }

    [Fact]
    public async Task A_screened_person_vehicle_or_property_entry_loaded_before_the_withdrawal_is_refused_as_stale()
    {
        var report = await ReportAsync();
        var entries = await EntriesAsync(report);
        ActWith(NonHolder);
        var person = (await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report.IncidentId))).People
            .Single(p => p.InvolvementId == report.VictimInvolvement);
        var vehicle = Assert.Single((await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))!.Vehicles);
        var property = Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))!);
        Assert.True(person.DescriptionWithheld);
        Assert.True(vehicle.DriverWithheld);
        Assert.True(property.OwnerWithheld);
        var version = await IncidentVersionAsync(report.IncidentId);
        Assert.Equal(version, person.IncidentVersion);
        Assert.Equal(version, vehicle.IncidentVersion);
        Assert.Equal(version, property.IncidentVersion);

        await WithdrawAsync(report);

        // Sent back as shown, each would now save the screened text over the recorded one, and drop the driver and owner.
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new UpdateReportPersonCommand(
            person.InvolvementId, entries.VictimRole, true, null, null, person.DescriptionAtTime, person.IncidentVersion)));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new UpdateVehicleInvolvementCommand(
            vehicle.InvolvementId, new ReportVehicleFactsInput { Damage = vehicle.Damage, Remarks = vehicle.Remarks }, vehicle.IncidentVersion)));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new UpdatePropertyInvolvementCommand(
            property.InvolvementId, new ReportPropertyFactsInput { Value = 900, Remarks = property.Remarks }, property.IncidentVersion)));
        await using (var db = CreateDb())
        {
            var personRow = await db.NameInvolvements.SingleAsync(n => n.Id == report.VictimInvolvement);
            Assert.Equal(Worn, personRow.DescriptionAtTime);
            Assert.Null(personRow.StatementTaken);
            var vehicleRow = await db.VehicleInvolvements.SingleAsync(v => v.Id == entries.VehicleEntry);
            Assert.Equal(report.VictimNameId, vehicleRow.DriverNameId);
            Assert.Equal(report.VictimNameId, vehicleRow.OwnerNameId);
            Assert.Equal(Driving, vehicleRow.Remarks);
            var propertyRow = await db.PropertyInvolvements.SingleAsync(p => p.Id == entries.PropertyEntry);
            Assert.Equal(report.VictimNameId, propertyRow.OwnerNameId);
            Assert.Equal(Returned, propertyRow.Remarks);
            Assert.Null(propertyRow.Value);
        }

        // Read again, each shows its text in full beside the newer version, and saves as usual.
        var rereadPerson = (await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report.IncidentId))).People
            .Single(p => p.InvolvementId == report.VictimInvolvement);
        Assert.Equal(Worn, rereadPerson.DescriptionAtTime);
        Assert.NotEqual(version, rereadPerson.IncidentVersion);
        await Send(new UpdateReportPersonCommand(rereadPerson.InvolvementId, entries.VictimRole, true, null, null,
            rereadPerson.DescriptionAtTime, rereadPerson.IncidentVersion));
        var rereadProperty = Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))!);
        await Send(new UpdatePropertyInvolvementCommand(rereadProperty.InvolvementId,
            new ReportPropertyFactsInput { OwnerNameId = rereadProperty.OwnerNameId, Value = 900, Remarks = rereadProperty.Remarks },
            rereadProperty.IncidentVersion));
        await using var check = CreateDb();
        Assert.True((await check.NameInvolvements.SingleAsync(n => n.Id == report.VictimInvolvement)).StatementTaken);
        var savedProperty = await check.PropertyInvolvements.SingleAsync(p => p.Id == entries.PropertyEntry);
        Assert.Equal((900, report.VictimNameId, Returned), (savedProperty.Value!.Value, savedProperty.OwnerNameId!.Value, savedProperty.Remarks));
    }

    [Fact]
    public async Task The_segments_and_entries_own_saves_leave_the_incident_version_alone_so_a_screen_does_not_refuse_itself()
    {
        var report = await ReportAsync();
        var entries = await EntriesAsync(report);
        var version = await IncidentVersionAsync(report.IncidentId);
        var nibrs = await Send(new GetIncidentNibrsQuery(report.IncidentId));
        var victim = nibrs.Victims.Single(v => v.Id == entries.VictimSegment);
        var offender = nibrs.Offenders.Single(o => o.Id == entries.OffenderSegment);
        var person = (await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report.IncidentId))).People
            .Single(p => p.InvolvementId == report.VictimInvolvement);
        var vehicle = Assert.Single((await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))!.Vehicles);
        var property = Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))!);

        // Each saved in turn with the version all of them were read with: none moves it for the next.
        await Send(new SaveIncidentVictimCommand(report.IncidentId, victim.Id, victim.Details with { Age = "35" }, victim.Details.NameId,
            victim.IncidentVersion));
        await Send(new SaveIncidentOffenderCommand(report.IncidentId, offender.Id, offender.Details with { Age = "41" },
            offender.Details.NameId, offender.IncidentVersion));
        await Send(new UpdateReportPersonCommand(person.InvolvementId, entries.VictimRole, true, null, null, person.DescriptionAtTime,
            person.IncidentVersion));
        await Send(new UpdateVehicleInvolvementCommand(vehicle.InvolvementId, new ReportVehicleFactsInput
        {
            NoPlateSeen = true, DriverNameId = vehicle.DriverNameId, OwnerNameId = vehicle.OwnerNameId, Damage = "Dented",
            Remarks = vehicle.Remarks,
        }, vehicle.IncidentVersion));
        await Send(new UpdatePropertyInvolvementCommand(property.InvolvementId,
            new ReportPropertyFactsInput { OwnerNameId = property.OwnerNameId, Value = 900, Remarks = property.Remarks },
            property.IncidentVersion));

        Assert.Equal(version, await IncidentVersionAsync(report.IncidentId));
    }

    [Fact]
    public async Task An_entry_on_an_arrest_carries_no_incident_version_and_one_sent_for_it_is_refused()
    {
        var report = await ReportAsync();
        var witness = await CreateNameAsync("Witnesson", "Wanda", Adult);
        var role = await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness");
        var entry = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Arrest, report.ArrestId, witness, role));
        var row = (await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Arrest, report.ArrestId))).People
            .Single(p => p.InvolvementId == entry);
        Assert.Null(row.IncidentVersion);

        var incidentVersion = await IncidentVersionAsync(report.IncidentId);
        var refused = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new UpdateReportPersonCommand(
            entry, role, true, null, null, null, incidentVersion)));
        Assert.Equal(nameof(UpdateReportPersonCommand.ExpectedIncidentVersion), Assert.Single(refused.Errors).PropertyName);

        // Sent with none, as every screen sends for an arrest's entries, it saves as before.
        await Send(new UpdateReportPersonCommand(entry, role, true, null, null, null));
    }
}
