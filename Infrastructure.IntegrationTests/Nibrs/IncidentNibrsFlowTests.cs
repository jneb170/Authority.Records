using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Shared.Infrastructure.Audit;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// The incident's NIBRS offense, victim and offender segments end to end: commands through the
/// MediatR pipeline, EF Core owned tables on SQLite, the incident lock, name prefill, the query
/// and the NIBRS check.
/// </summary>
public sealed class IncidentNibrsFlowTests : MasterIndexHarness
{
    private static IncidentOffenseDetails KnifeAssault => new()
    {
        AttemptedCompleted = "C",
        OffenderSuspectedOfUsing = ["A"],
        BiasMotivations = ["88"],
        LocationType = "20",
        Weapons = [new NibrsWeapon("20")],
    };

    private Task<IncidentNibrsDto> NibrsAsync(Guid incidentId) => Send(new GetIncidentNibrsQuery(incidentId));

    /// <summary>Every NIBRS segment carries the agency's ORI (DE 1): without it the check reports error 101.</summary>
    private async Task SetAgencyOriAsync(string ori)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.AgencyOri, ori));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task A_complete_assault_round_trips_and_passes_the_check()
    {
        await SetAgencyOriAsync("TX0000000");
        var incidentId = await CreateIncidentAsync(open: false);
        await SetOccurredOnAsync(incidentId, new DateTime(2026, 6, 15, 22, 30, 0));

        var offenseId = await Send(new SaveIncidentOffenseCommand(incidentId, null, "13A", KnifeAssault));
        var offenderId = await Send(new SaveIncidentOffenderCommand(incidentId, null, new IncidentOffenderDetails { Age = "2530", Sex = "M", Race = "W" }));
        var victimId = await Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails
        {
            VictimType = "I",
            OffenseCodes = ["13A"],
            Age = "34",
            Sex = "F",
            Race = "B",
            Ethnicity = "N",
            ResidentStatus = "R",
            Circumstances = ["06"],
            Injuries = ["L", "B"],
            Relationships = [new NibrsRelationship(1, "BG")],
        }));

        var dto = await NibrsAsync(incidentId);

        var offense = Assert.Single(dto.Offenses);
        Assert.Equal((offenseId, "13A", "Aggravated Assault", "Person"), (offense.Id, offense.OffenseCode, offense.OffenseName, offense.CrimeAgainst));
        Assert.Equal([new NibrsWeapon("20")], offense.Details.Weapons);

        var victim = Assert.Single(dto.Victims);
        Assert.Equal((victimId, "001"), (victim.Id, victim.SequenceLabel));
        Assert.Equal(["L", "B"], victim.Details.Injuries);
        Assert.Equal([new NibrsRelationship(1, "BG")], victim.Details.Relationships);

        var offender = Assert.Single(dto.Offenders);
        Assert.Equal((offenderId, "01", "2530"), (offender.Id, offender.SequenceLabel, offender.Details.Age));

        Assert.Empty(dto.Findings);
    }

    [Fact]
    public async Task Findings_list_what_is_missing_without_blocking_the_save()
    {
        var incidentId = await CreateIncidentAsync(open: false);

        await Send(new SaveIncidentOffenseCommand(incidentId, null, "220", new IncidentOffenseDetails()));

        var dto = await NibrsAsync(incidentId);
        Assert.Single(dto.Offenses);
        Assert.Contains(dto.Findings, f => f.ErrorNumber == "075");
        Assert.Contains(dto.Findings, f => f.ErrorNumber == "253");
        Assert.True(dto.ErrorCount >= 6);
    }

    [Fact]
    public async Task Removing_an_offense_and_an_offender_cascades_to_victims_in_the_database()
    {
        var incidentId = await CreateIncidentAsync(open: false);
        var robberyId = await Send(new SaveIncidentOffenseCommand(incidentId, null, "120", KnifeAssault));
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "13A", KnifeAssault));
        var first = await Send(new SaveIncidentOffenderCommand(incidentId, null, new IncidentOffenderDetails { Age = "20", Sex = "M", Race = "W" }));
        await Send(new SaveIncidentOffenderCommand(incidentId, null, new IncidentOffenderDetails { Age = "22", Sex = "M", Race = "W" }));
        await Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails
        {
            VictimType = "I",
            OffenseCodes = ["120", "13A"],
            Relationships = [new NibrsRelationship(1, "ST"), new NibrsRelationship(2, "ST")],
        }));

        await Send(new RemoveIncidentOffenseCommand(incidentId, robberyId));
        await Send(new RemoveIncidentOffenderCommand(incidentId, first));

        await using var db = CreateDb();
        var victim = await db.Incidents.AsNoTracking().Where(i => i.Id == incidentId).SelectMany(i => i.Victims).SingleAsync();
        Assert.Equal("13A", victim.OffenseCodes);
        Assert.Equal("02ST", victim.Relationships);
        Assert.Equal(1, await db.Incidents.AsNoTracking().Where(i => i.Id == incidentId).SelectMany(i => i.Offenders).CountAsync());
    }

    [Fact]
    public async Task Linking_a_name_copies_its_descriptors_and_the_age_on_the_incident_date()
    {
        var female = await RoleAsync(PicklistTypes.Sex, "F");
        var white = await RoleAsync(PicklistTypes.Race, "W");
        var hispanic = await RoleAsync(PicklistTypes.Ethnicity, "H");
        var nameRecord = await Send(new Modules.Records.Application.Names.Commands.CreateName.CreateNameCommand(
            "Person", "GARZA", "ELENA", null, female, white, new DateTime(1990, 7, 1), null, null, null, null, null, null,
            null, null, null, null, null, true, null, EthnicityId: hispanic));
        Guid nameId;
        await using (var db = CreateDb())
            nameId = await db.Names.Where(n => n.RecordNumber == nameRecord.RecordNumber).Select(n => n.Id).SingleAsync();

        var incidentId = await CreateIncidentAsync(open: false);
        await SetOccurredOnAsync(incidentId, new DateTime(2026, 6, 15, 22, 30, 0));
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "13B", KnifeAssault with { Weapons = [new NibrsWeapon("40")] }));

        // The officer's own entry wins over the name record: race entered as unknown is kept.
        await Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails
        {
            VictimType = "I",
            NameId = nameId,
            OffenseCodes = ["13B"],
            Race = "U",
        }));

        var victim = Assert.Single((await NibrsAsync(incidentId)).Victims);
        Assert.Equal(("35", "F", "U", "H"), (victim.Details.Age, victim.Details.Sex, victim.Details.Race, victim.Details.Ethnicity));
        Assert.Equal("GARZA, ELENA", victim.NameDisplay);
        Assert.Equal(nameRecord.RecordNumber, victim.NameRecordNumber);
    }

    [Fact]
    public async Task The_prefilled_age_is_measured_on_the_agency_local_date()
    {
        // 2026-03-15 01:00 UTC is 14 March, 8 pm in Central time (the default agency zone): the
        // day before the 26th birthday.
        var nameId = await CreatePersonAsync("BELL", "AVA", new DateTime(2000, 3, 15), "F", "W");
        var incidentId = await CreateIncidentAsync(open: false);
        await SetOccurredOnAsync(incidentId, new DateTime(2026, 3, 15, 1, 0, 0, DateTimeKind.Utc));
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "13B", KnifeAssault with { Weapons = [new NibrsWeapon("40")] }));

        await Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails { VictimType = "I", NameId = nameId, OffenseCodes = ["13B"] }));

        Assert.Equal("25", Assert.Single((await NibrsAsync(incidentId)).Victims).Details.Age);
    }

    [Fact]
    public async Task Relinking_to_a_different_name_replaces_the_previous_persons_descriptors()
    {
        var father = await CreatePersonAsync("SMITH", "JOHN", new DateTime(1980, 1, 1), "M", "W");
        var son = await CreatePersonAsync("SMITH", "JOHN JR", new DateTime(2007, 1, 1), "M", "B");
        var incidentId = await CreateIncidentAsync(open: false);
        await SetOccurredOnAsync(incidentId, new DateTime(2026, 6, 15, 17, 0, 0, DateTimeKind.Utc));
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "13B", KnifeAssault with { Weapons = [new NibrsWeapon("40")] }));
        var offenderId = await Send(new SaveIncidentOffenderCommand(incidentId, null, new IncidentOffenderDetails { NameId = father }));

        // The caller sends back what it showed: the father's age and race, now with the son's name.
        var stored = Assert.Single((await NibrsAsync(incidentId)).Offenders).Details;
        Assert.Equal(("46", "W"), (stored.Age, stored.Race));
        await Send(new SaveIncidentOffenderCommand(incidentId, offenderId, stored with { NameId = son }));

        var relinked = Assert.Single((await NibrsAsync(incidentId)).Offenders).Details;
        Assert.Equal(("19", "M", "B"), (relinked.Age, relinked.Sex, relinked.Race));

        // A value the officer changed by hand is still kept.
        await Send(new SaveIncidentOffenderCommand(incidentId, offenderId, relinked with { NameId = father, Race = "U" }));
        var changed = Assert.Single((await NibrsAsync(incidentId)).Offenders).Details;
        Assert.Equal(("46", "U"), (changed.Age, changed.Race));
    }

    [Fact]
    public async Task Only_a_person_victim_can_be_linked_to_a_name()
    {
        var nameId = await CreatePersonAsync("OWENS", "DANA", new DateTime(1985, 5, 5), "F", "W");
        var incidentId = await CreateIncidentAsync(open: false);
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "220", new IncidentOffenseDetails
        {
            AttemptedCompleted = "C", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"], LocationType = "20", MethodOfEntry = "F",
        }));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new SaveIncidentVictimCommand(incidentId, null,
            new IncidentVictimDetails { VictimType = "B", NameId = nameId, OffenseCodes = ["220"] })));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new SaveIncidentVictimCommand(incidentId, null,
            new IncidentVictimDetails { VictimType = "B", NameId = Guid.NewGuid(), OffenseCodes = ["220"] })));
        Assert.Empty((await NibrsAsync(incidentId)).Victims);
    }

    private async Task<Guid> CreatePersonAsync(string last, string first, DateTime dob, string sex, string race)
    {
        var sexId = await RoleAsync(PicklistTypes.Sex, sex);
        var raceId = await RoleAsync(PicklistTypes.Race, race);
        var record = await Send(new Modules.Records.Application.Names.Commands.CreateName.CreateNameCommand(
            "Person", last, first, null, sexId, raceId, dob, null, null, null, null, null, null,
            null, null, null, null, null, true, null));
        await using var db = CreateDb();
        return await db.Names.Where(n => n.RecordNumber == record.RecordNumber).Select(n => n.Id).SingleAsync();
    }

    [Fact]
    public async Task An_opened_incident_needs_the_editors_lock()
    {
        var incidentId = await CreateIncidentAsync(open: true);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new SaveIncidentOffenseCommand(incidentId, null, "13B", KnifeAssault)));
        Assert.Equal("record.lock.required", ex.Code);

        await Send(new AcquireIncidentLockCommand(incidentId));
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "13B", KnifeAssault));
        Assert.Single((await NibrsAsync(incidentId)).Offenses);
    }

    [Fact]
    public async Task An_offenses_property_answer_is_saved_kept_by_the_offense_save_and_cleared_on_reclassification()
    {
        // Roadmap 1.10N, D8 and D16: its own command, so the offense save, which does not carry it, leaves it alone.
        var incidentId = await CreateIncidentAsync(open: false);
        var attempt = KnifeAssault with { AttemptedCompleted = "A", Weapons = [] };
        var offenseId = await Send(new SaveIncidentOffenseCommand(incidentId, null, "120", attempt));

        await Send(new SetOffensePropertyLossCommand(incidentId, offenseId, "8", null));
        Assert.Equal("8", await StoredPropertyLossAsync(incidentId));

        await Send(new SaveIncidentOffenseCommand(incidentId, offenseId, "120", attempt with { LocationType = "13" }));
        Assert.Equal("8", await StoredPropertyLossAsync(incidentId));

        await Send(new SaveIncidentOffenseCommand(incidentId, offenseId, "13A", KnifeAssault));
        Assert.Null(await StoredPropertyLossAsync(incidentId));

        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new SetOffensePropertyLossCommand(incidentId, offenseId, "1", null)));
        Assert.Equal(Incident.PropertyLossNotUsedRefusal, refused.Code);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new SetOffensePropertyLossCommand(incidentId, offenseId, "7", null)));
    }

    [Fact]
    public async Task A_35as_drug_types_not_seized_are_saved_with_its_answer_kept_by_the_offense_save_and_cleared_on_reclassification()
    {
        // Roadmap 1.10N, D10: through the property answer's own command, so the offense save leaves them alone.
        var incidentId = await CreateIncidentAsync(open: false);
        var drugCase = new IncidentOffenseDetails { AttemptedCompleted = "C", OffenderSuspectedOfUsing = ["N"], LocationType = "13", CriminalActivities = ["P"] };
        var offenseId = await Send(new SaveIncidentOffenseCommand(incidentId, null, "35A", drugCase));

        await Send(new SetOffensePropertyLossCommand(incidentId, offenseId, "1", ["e", "A"]));
        Assert.Equal(("1", "A,E"), await StoredAnswerAsync(incidentId));

        await Send(new SaveIncidentOffenseCommand(incidentId, offenseId, "35A", drugCase with { LocationType = "18" }));
        Assert.Equal(("1", "A,E"), await StoredAnswerAsync(incidentId));

        await Send(new SaveIncidentOffenseCommand(incidentId, offenseId, "35B", drugCase));
        Assert.Equal(("1", (string?)null), await StoredAnswerAsync(incidentId));

        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new SetOffensePropertyLossCommand(incidentId, offenseId, "1", ["E"])));
        Assert.Equal(Incident.DrugsNotSeizedNotAllowedRefusal, refused.Code);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new SetOffensePropertyLossCommand(incidentId, offenseId, "8", ["E"])));
    }

    private async Task<(string? Loss, string? DrugTypes)> StoredAnswerAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        var offense = (await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incidentId)).Offenses.Single();
        return (offense.PropertyLoss, offense.DrugTypesNotSeized);
    }

    [Fact]
    public async Task The_drug_types_reported_first_are_saved_needing_the_editors_lock_and_stay_in_their_agency()
    {
        // Roadmap 1.10N, D7 and D16.
        var incidentId = await CreateIncidentAsync(open: true);
        await Send(new AcquireIncidentLockCommand(incidentId));
        await Send(new SetIncidentDrugPriorityCommand(incidentId, ["E", "a"]));
        Assert.Equal("E,A", await StoredDrugPriorityAsync(incidentId));

        await Send(new Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock.ReleaseIncidentLockCommand(incidentId));
        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new SetIncidentDrugPriorityCommand(incidentId, [])));
        Assert.Equal("record.lock.required", ex.Code);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new SetIncidentDrugPriorityCommand(incidentId, ["X"])));

        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new SetIncidentDrugPriorityCommand(incidentId, [])));
        Assert.Equal("E,A", await StoredDrugPriorityAsync(incidentId));
    }

    [Fact]
    public async Task The_nibrs_context_carries_the_agencys_drug_order_and_otherwise_the_states_default()
    {
        // Roadmap 1.10N, D7: the projection ranks drug entries past three by this order, after the incident's choice.
        var incidentId = await CreateIncidentAsync(open: false);
        await using var db = CreateDb();
        var incident = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incidentId);

        Assert.Equal(NibrsDrugPriorities.Texas, (await Modules.Records.Application.Incidents.Nibrs.IncidentNibrsContext.BuildAsync(db, incident, default)).DrugPriority);

        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.NibrsDrugPriority, "E,A,B,C,D,F,G,H,I,J,K,L,M,N,O,P,U"));
        // Another agency's order is never read.
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyB, ConfigurationKeys.NibrsDrugPriority, "U,A,B,C,D,E,F,G,H,I,J,K,L,M,N,O,P"));
        await db.SaveChangesAsync();

        var context = await Modules.Records.Application.Incidents.Nibrs.IncidentNibrsContext.BuildAsync(db, incident, default);
        Assert.Equal(["E", "A", "B"], context.DrugPriorityList.Take(3));
    }

    private async Task<string?> StoredDrugPriorityAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return (await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId)).NibrsDrugPriority;
    }

    private async Task<string?> StoredPropertyLossAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incidentId);
        return incident.Offenses.Single().PropertyLoss;
    }

    [Fact]
    public async Task An_offenses_property_answer_needs_the_editors_lock_and_stays_in_its_agency()
    {
        var incidentId = await CreateIncidentAsync(open: true);
        await Send(new AcquireIncidentLockCommand(incidentId));
        var offenseId = await Send(new SaveIncidentOffenseCommand(incidentId, null, "220", KnifeAssault with { Weapons = [] }));
        await Send(new Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock.ReleaseIncidentLockCommand(incidentId));

        var ex = await Assert.ThrowsAsync<DomainException>(() => Send(new SetOffensePropertyLossCommand(incidentId, offenseId, "1", null)));
        Assert.Equal("record.lock.required", ex.Code);

        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new SetOffensePropertyLossCommand(incidentId, offenseId, "1", null)));
    }

    [Fact]
    public async Task Another_agency_cannot_read_or_change_the_segments()
    {
        var incidentId = await CreateIncidentAsync(open: false);
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "13B", KnifeAssault));

        ActAs(UserB, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => NibrsAsync(incidentId));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new SaveIncidentOffenseCommand(incidentId, null, "290", KnifeAssault)));
    }

    [Fact]
    public async Task Linked_charges_suggest_offenses_and_can_add_the_unambiguous_ones()
    {
        var incidentId = await CreateIncidentAsync(open: false);
        Guid burglary, theft;
        await using (var db = CreateDb())
        {
            var b = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "BURGLARY OF HABITATION", "Burglary", "A", "Property", "220",
                OffenseLevel.SecondDegreeFelony, false, "PC", "30.02(c)(2)", "22990006");
            var t = Charge.FromDpsList(JurisdictionId, AgencyA, "23990011", "THEFT PROP >=$100<$750", "PC", "31.03(e)(2)",
                OffenseLevel.ClassBMisdemeanor, 20, new DateOnly(2025, 9, 1));
            t.ApplyNibrsMapping(NibrsMappingKind.Reportable, ["23A", "23B", "23C", "23D", "23H"], "23A-23H");
            db.Charges.AddRange(b, t);
            await db.SaveChangesAsync();
            db.IncidentChargeLinks.Add(new IncidentChargeLink(JurisdictionId, incidentId, b.Id, UserA));
            db.IncidentChargeLinks.Add(new IncidentChargeLink(JurisdictionId, incidentId, t.Id, UserA));
            await db.SaveChangesAsync();
            (burglary, theft) = (b.Id, t.Id);
        }

        var before = await NibrsAsync(incidentId);
        Assert.True(before.ChargesSuggestGroupA);
        Assert.Equal(["220"], before.UnreportedChargeCodes);
        Assert.Equal(5, before.Charges.Single(c => c.ChargeId == theft).GroupACandidates.Count);

        var added = await Send(new AddOffensesFromChargesCommand(incidentId));

        Assert.Equal(["220"], added);
        var after = await NibrsAsync(incidentId);
        Assert.Equal("220", Assert.Single(after.Offenses).OffenseCode);
        Assert.Empty(after.UnreportedChargeCodes);
        Assert.Empty(await Send(new AddOffensesFromChargesCommand(incidentId))); // idempotent
        _ = burglary;
    }

    [Fact]
    public async Task Each_change_is_written_to_the_outbox_without_descriptors()
    {
        var incidentId = await CreateIncidentAsync(open: false);
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "13B", KnifeAssault));
        await Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails { VictimType = "I", OffenseCodes = ["13B"], Age = "34" }));

        await using var db = CreateDb();
        var payloads = await db.OutboxMessages
            .Where(m => m.Type.Contains(nameof(IncidentNibrsSegmentChangedDomainEvent)))
            .Select(m => m.Content)
            .ToListAsync();

        Assert.Equal(2, payloads.Count);
        Assert.Contains(payloads, p => p.Contains("Victim 001"));
        Assert.DoesNotContain(payloads, p => p.Contains("\"34\""));
    }

    [Fact]
    public void Audit_wording_names_the_segment()
    {
        var added = AuditLogEntryFactory.CreateFromDomainEvent(
            new IncidentNibrsSegmentChangedDomainEvent(Guid.NewGuid(), IncidentNibrsSegments.Offense, Guid.NewGuid(), IncidentNibrsChanges.Added, "13A", UserA),
            JurisdictionId, UserA);
        var removed = AuditLogEntryFactory.CreateFromDomainEvent(
            new IncidentNibrsSegmentChangedDomainEvent(Guid.NewGuid(), IncidentNibrsSegments.Victim, Guid.NewGuid(), IncidentNibrsChanges.Removed, "Victim 002", UserA),
            JurisdictionId, UserA);

        Assert.Equal(("Information", "NIBRS offense 13A added."), (added.Severity, added.Message));
        Assert.Equal(("Warning", "Victim 002 removed."), (removed.Severity, removed.Message));
    }

    private async Task SetOccurredOnAsync(Guid incidentId, DateTime occurredOn)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
        incident.UpdateDetails(incident.Details, occurredOn, new Modules.Records.Domain.Common.Implementations.UserModificationContext(UserA));
        await db.SaveChangesAsync();
    }
}
