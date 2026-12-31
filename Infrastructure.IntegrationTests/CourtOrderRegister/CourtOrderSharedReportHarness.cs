using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Names.Commands.RecordNameDescriptors;
using Modules.Records.Application.Names.Commands.SaveNameAdditionalDateOfBirth;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.SaveNameEmail;
using Modules.Records.Application.Names.Commands.SaveNameEmployer;
using Modules.Records.Application.Names.Commands.SaveNameIdentifier;
using Modules.Records.Application.Names.Commands.SaveNameScarMarkTattoo;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Organizations.Contacts;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// A report that is also somebody else's, so that an order takes one person out of it and leaves it (roadmap 1.20 PR 5b, D14).
/// </summary>
public abstract class CourtOrderSharedReportHarness : CourtOrderExecutorHarness
{
    /// <summary>What is said where the crime data lists an offender without a name: the same whether an entry, an arrest or a vehicle on the report names the person.</summary>
    protected const string OffenderWithoutAName =
        "lists somebody and does not say who it is: this person, or somebody else. Link that entry to their name record, or list this person there as an entry of their own. "
        + "If they were never on the report as an offender, and no arrest or citation of theirs is on it (a deleted one counts), you can put them on it in the role they had instead, and say on the "
        + "line that they are taken off it.";

    /// <param name="Suspect">The person's entry in an offender's role.</param>
    /// <param name="Witness">Their entry on the same report as a witness.</param>
    protected sealed record SharedReport(
        Guid IncidentId, long IncidentNumber, Guid ArrestId, Guid PersonId, Guid OtherId, Guid OtherArrestId, Guid VictimId, Guid Suspect, Guid Witness, Guid VictimEntry);

    /// <summary>
    /// The person was arrested on the report and is on it as a witness too, beside another who was arrested and a victim, with what the report
    /// tells the state of each, a vehicle, and what the report told the indices.
    /// </summary>
    protected async Task<SharedReport> SharedReportAsync()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var other = await CreateNameAsync("Vexley", "Orson", new DateTime(1979, 9, 1));
        var otherArrest = await Send(new CreateArrestCommand(other, DateTime.UtcNow.Date.AddDays(-30).AddHours(11), [r.IncidentNumber], "AR-26-CO2"));
        var victim = await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3));
        var victimEntry = await PutOnReportAsync(r.IncidentId, victim, "Victim");
        await PutOnReportAsync(r.IncidentId, other, "Suspect");
        await PutOnReportAsync(r.IncidentId, r.NameId, "Suspect");
        var witness = await PutOnReportAsync(r.IncidentId, r.NameId, "Witness");
        await Send(new RecordVictimPseudonymCommand(victimEntry, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));

        const string incident = InvolvementOwnerTypes.Incident;
        await Send(new SaveNameAliasCommand(r.NameId, null, null, "Wexcombe", "Mo", null, incident, r.IncidentId));
        await Send(new SaveNameAliasCommand(victim, null, null, "Harbour", "Ody", null, incident, r.IncidentId));
        var vehicle = (await Send(new CreateVehicleCommand(new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Known, Vin = "1HGCM82633A004352", ModelYear = 2003, MakeCode = "HOND", Model = "Accord", StyleCode = "4D", PrimaryColorCode = "SIL",
        }))).Id;
        await Send(new LinkVehicleInvolvementCommand(incident, r.IncidentId, vehicle, await RoleAsync(PicklistTypes.VehicleInvolvementRole, "SuspectVehicle"), null,
            new ReportVehicleFactsInput { DriverNameId = r.NameId, OwnerNameId = r.NameId }));

        await PlantAsync("IncidentOffenders", ("IncidentId", r.IncidentId), ("SequenceNumber", 1), ("NameId", r.NameId), ("Age", "36"), ("Sex", "M"), ("Race", "W"));
        await PlantAsync("IncidentOffenders", ("IncidentId", r.IncidentId), ("SequenceNumber", 2), ("NameId", other), ("Age", "47"), ("Sex", "M"), ("Race", "W"));
        await PlantAsync("IncidentVictims", ("IncidentId", r.IncidentId), ("SequenceNumber", 1), ("NameId", victim), ("VictimType", "I"), ("Relationships", "01AQ,02ST"));
        await PlantAsync("IncidentTexasSexOffenses", ("IncidentId", r.IncidentId), ("VictimSequenceNumber", 1), ("OffenderSequenceNumber", 1), ("HasExtended", true),
            ("VictimAge", "55"), ("OffenderAge", "36"), ("OffenderSex", "M"), ("OffenderRace", "W"), ("Relationship", "AQ"), ("OffenderSuspectedOfUsing", "A"));
        await PlantAsync("IncidentTexasSexOffenses", ("IncidentId", r.IncidentId), ("VictimSequenceNumber", 1), ("OffenderSequenceNumber", 2), ("HasExtended", true),
            ("VictimAge", "55"), ("OffenderAge", "47"), ("OffenderSex", "M"), ("OffenderRace", "W"), ("Relationship", "ST"));
        await DeliverOutboxAsync();

        await using var db = CreateDb();
        var suspect = await EntriesOf(db, r.IncidentId, r.NameId, except: witness).SingleAsync();
        var arrest = await db.Arrests.Where(a => a.RecordNumber == otherArrest).Select(a => a.Id).SingleAsync();
        return new SharedReport(r.IncidentId, r.IncidentNumber, r.ArrestId, r.NameId, other, arrest, victim, suspect, witness, victimEntry);
    }

    /// <summary>The victim's relationships, and answers on that victim listed as the entry page filled them in (4.13 entry by type, E13).</summary>
    /// <returns>The victim's id.</returns>
    protected async Task<Guid> FilledInAsync(Guid incidentId, string relationships, params (string Answer, string Value)[] listed)
    {
        Guid victim;
        await using (var db = CreateDb())
        {
            await db.Database.ExecuteSqlAsync($"UPDATE \"IncidentVictims\" SET \"Relationships\" = {relationships} WHERE \"IncidentId\" = {incidentId} AND \"SequenceNumber\" = 1");
            victim = (await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incidentId)).Victims.Single(v => v.SequenceNumber == 1).Id;
        }
        foreach (var (answer, value) in listed)
            await PlantAsync("IncidentFilledAnswers", ("IncidentId", incidentId), ("Answer", answer), ("EntryId", victim), ("Value", value), ("Kind", FilledAnswerKind.FromEntries));
        return victim;
    }

    /// <summary>The report as if one request had saved it whole (4.13 entry by type, E22): with the page's key and a digest of what was sent.</summary>
    protected async Task<Guid> SavedByOneRequestAsync(Guid incidentId)
    {
        var key = Guid.NewGuid();
        await using var db = CreateDb();
        Assert.Equal(1, await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId)
            .ExecuteUpdateAsync(set => set.SetProperty(i => i.StartKey, key).SetProperty(i => i.StartDigest, $"{key:N}{key:N}")));
        return key;
    }

    protected async Task<(Guid? Key, string? Digest)> StartOfAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        var start = await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).Select(i => new { i.StartKey, i.StartDigest }).SingleAsync();
        return (start.StartKey, start.StartDigest);
    }

    /// <summary>
    /// Where the person still is, but for the order and what is their own name record's, which these orders leave: whatever is listed
    /// says that they were on the report.
    /// </summary>
    protected async Task<List<string>> PlacesOfPersonAsync(SharedReport r, params object[] also)
    {
        var places = await TracesAsync([r.PersonId, r.Suspect, "Quillfeather", .. also], [.. MayNameIt, .. OwnRecord, "OutboxMessages", "AuditTrailEntries", "AuditEntrySubjects"]);
        await using var db = CreateDb();
        // The trail of the name record itself names it by right, and nothing about the report with it.
        foreach (var entry in await db.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects).ToListAsync())
        {
            var text = $"{entry.AggregateId} {entry.RestrictedRecordId} {entry.Message} {entry.Payload} {string.Join(' ', entry.Subjects.Select(s => s.RecordId))}";
            bool Says(params object[] values) => values.Any(v => text.Contains(v.ToString()!, StringComparison.OrdinalIgnoreCase));
            var ownRow = entry.AggregateId == r.PersonId || entry.Subjects.Any(s => s.RecordId == r.PersonId);
            if (Says([r.Suspect, .. also]) || (Says(r.PersonId, "Quillfeather") && (!ownRow || Says(r.IncidentId))))
                places.Add($"AuditTrailEntries: {entry.EventType}");
        }
        // The events of the name record itself name it by right.
        foreach (var message in await db.OutboxMessages.Where(m => m.AggregateId != r.PersonId).ToListAsync())
            if (new object[] { r.PersonId, r.Suspect, "Quillfeather" }.Concat(also).Any(v => $"{message.AggregateId} {message.Content}".Contains(v.ToString()!, StringComparison.OrdinalIgnoreCase)))
                places.Add($"OutboxMessages: {message.Type}");
        return places;
    }

    private static readonly string[] OwnRecord =
        ["Names", "NameReadModels", "NameAliases", "NameMatchKeyReadModels", "UserRecordChanges", "CourtOrders", "CourtOrderLineInvolvements"];

    protected static IQueryable<Guid> EntriesOf(AppDbContext db, Guid incidentId, Guid nameId, Guid? except = null) =>
        db.NameInvolvements.Where(x => x.OwnerId == incidentId && x.NameId == nameId && x.UnlinkedAtUtc == null && x.Id != except).Select(x => x.Id);

    protected async Task<Guid> PutOnReportAsync(Guid incidentId, Guid nameId, string role) =>
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, await RoleAsync(PicklistTypes.NameInvolvementRole, role)));

    /// <summary>The report as if the person had been arrested on it and never entered on it.</summary>
    protected async Task WithoutEntriesAsync(SharedReport r)
    {
        await using var db = CreateDb();
        var entries = await db.NameInvolvements.Where(x => x.OwnerId == r.IncidentId && x.NameId == r.PersonId).Select(x => x.Id).ToListAsync();
        await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => entries.Contains(a.AggregateId)).ExecuteDeleteAsync(); // nor did anybody record that they were
        await db.InvolvementReadModels.Where(x => x.OwnerId == r.IncidentId && x.IndexEntryId == r.PersonId).ExecuteDeleteAsync();
        await db.NameInvolvements.Where(x => x.OwnerId == r.IncidentId && x.NameId == r.PersonId).ExecuteDeleteAsync();
        await db.Database.ExecuteSqlAsync($"DELETE FROM \"IncidentOffenders\" WHERE \"IncidentId\" = {r.IncidentId} AND \"NameId\" = {r.PersonId}");
        await db.Database.ExecuteSqlAsync($"DELETE FROM \"IncidentTexasSexOffenses\" WHERE \"IncidentId\" = {r.IncidentId} AND \"OffenderSequenceNumber\" = 1");
        await db.Database.ExecuteSqlAsync($"UPDATE \"IncidentVictims\" SET \"Relationships\" = '02ST' WHERE \"IncidentId\" = {r.IncidentId}");
    }

    /// <summary>As if the report's vehicle had never named the person: it names nobody.</summary>
    protected async Task WithoutTheirVehicleAsync(SharedReport r)
    {
        await using var db = CreateDb();
        await db.VehicleInvolvements.Where(v => v.OwnerId == r.IncidentId)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.DriverNameId, (Guid?)null).SetProperty(v => v.OwnerNameId, (Guid?)null));
    }

    protected async Task TellAsync(Guid incidentId, string title, string content) =>
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, title, content));

    /// <summary>A vehicle on the incident, with what was typed of its damage; answers the entry of it.</summary>
    protected async Task<Guid> VehicleOnReportAsync(Guid incidentId, string damage)
    {
        var vehicle = (await Send(new CreateVehicleCommand(new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Unknown, MakeCode = "HOND", VehicleTypeCode = VehicleTypes.Automobile,
        }, null))).Id;
        return await Send(new LinkVehicleInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, vehicle,
            await RoleAsync(PicklistTypes.VehicleInvolvementRole, "SuspectVehicle"), null, new ReportVehicleFactsInput { Damage = damage }));
    }

    /// <summary>Puts on the order that the person is taken out of the report.</summary>
    protected async Task<Guid> TakeOutAsync(Guid orderId, string type, Guid recordId, Guid personId, params Guid[] entries) =>
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, type, recordId, CourtOrders.Obliterate, personId, "The report is the victim's too.",
            Instruction: "Adviser: take them out of it.", InvolvementIds: entries.Length == 0 ? null : entries));

    /// <summary>A final order, confirmed, that removes the person's arrest and takes these entries of theirs off the report.</summary>
    protected async Task<Guid> OrderedAsync(SharedReport r, params Guid[] entries)
    {
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, r.IncidentId, r.PersonId, entries);
        await ConfirmAsync(orderId);
        return orderId;
    }

    /// <summary>Opens every file the order waits for, as the clerk does, and says which go.</summary>
    protected async Task DecideFilesAsync(Guid orderId, params Guid[] goes)
    {
        var review = await TextsAsync(orderId);
        var ids = goes.Select(id => CourtOrderTextReview.IdOf(orderId, "Attachments", id, nameof(Attachment.StorageKey))).ToHashSet();
        foreach (var file in review.Texts.Where(t => t is { IsFile: true, Decision: null }))
            await Send(ids.Contains(file.ItemId)
                ? new DeleteCourtOrderFileCommand(orderId, review.ScopeVersion, file.ItemId, file.Digest, file.DecisionVersion)
                : (IRequest)new KeepCourtOrderFileCommand(orderId, review.ScopeVersion, file.ItemId, file.Digest, file.DecisionVersion));
    }

    // ---- A mistaken identity ----

    /// <summary>Who was really arrested.</summary>
    protected Task<Guid> RealAsync() => CreateNameAsync("Vexley", "Orson", new DateTime(1979, 9, 1));

    protected Task<Guid> MistakenAsync() => LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasExpunctionIdentity);

    protected Task<Guid> AliasAsync(Guid nameId, Guid arrestId, string last, string first) =>
        Send(new SaveNameAliasCommand(nameId, null, null, last, first, null, InvolvementOwnerTypes.Arrest, arrestId));

    protected Task<Guid> LineAsync(
        Guid orderId, Guid recordId, Guid? person, Guid? substitute = null, string type = CourtOrders.ArrestRecord, string? basis = CourtOrders.GivenFalsely,
        bool? protectionOrder = null, string? instruction = null) =>
        Send(new AddCourtOrderScopeLineCommand(orderId, null, type, recordId, CourtOrders.ReIdentify, person, Instruction: instruction,
            IdentityBasis: basis, SubstituteNameId: substitute, ProtectionOrderNamedWrongPerson: protectionOrder));

    protected async Task<CourtOrderLineRowsDto> RowsAsync(Guid orderId, Guid lineId) => (await Send(new GetCourtOrderLineRowsQuery(orderId, lineId)))!;

    /// <summary>Decides the details as the caller reads them now.</summary>
    protected async Task DecideAsync(Guid orderId, Guid lineId, params (Guid Row, string Decision)[] decisions)
    {
        var read = await RowsAsync(orderId, lineId);
        await Send(new DecideCourtOrderLineRowsCommand(orderId, Guid.Parse(read.Version), lineId,
            [.. decisions.Select(d => new CourtOrderLineRowInput(d.Row, read.Rows.Single(r => r.RowId == d.Row).Digest, d.Decision))]));
    }

    /// <summary>No entry of the trail, and no event, names the person, by id or by number, beside a record they were taken off.</summary>
    protected async Task NoEntryPutsThemOnAsync(Guid person, params Guid[] records)
    {
        await using var db = CreateDb();
        var number = await db.Names.IgnoreQueryFilters().Where(n => n.Id == person).Select(n => n.RecordNumber).SingleAsync();
        bool Says(string text, Guid id) => text.Contains(id.ToString(), StringComparison.OrdinalIgnoreCase);
        foreach (var row in await db.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects).AsNoTracking().ToListAsync())
        {
            var text = $"{row.AggregateId} {row.RestrictedRecordId} {row.Message} {row.Payload} {string.Join(' ', row.Subjects.Select(s => s.RecordId))}";
            var isNamed = Says(text, person) || (row.RecordType == AuditSubjects.Name && row.RecordNumber == number)
                          || row.Subjects.Any(s => s.RecordType == AuditSubjects.Name && s.RecordNumber == number);
            Assert.False(isNamed && records.Any(r => Says(text, r)), $"{row.EventType} {row.ActionType}: {row.Message}");
        }
        foreach (var message in await db.OutboxMessages.AsNoTracking().ToListAsync())
            Assert.False(Says(message.Content, person) && records.Any(r => Says(message.Content, r)), message.Type);
    }

    protected async Task MergeAsync(Guid survivor, Guid retired) => await Send(new MergeNamesCommand(survivor, retired, [], "Same person: fingerprints match"));

    /// <summary>One detail of every kind, learned from the arrest: a contact on an organization, the rest on <paramref name="nameId"/>.</summary>
    protected async Task LearnEverythingAsync(Guid arrestId, Guid nameId, Guid contact)
    {
        await AliasAsync(nameId, arrestId, "Vexen", "Orson");
        await Send(new SaveNameAdditionalDateOfBirthCommand(nameId, null, new DateTime(1979, 1, 9), InvolvementOwnerTypes.Arrest, arrestId));
        await Send(new SaveNameIdentifierCommand(nameId, null, await RoleAsync(PicklistTypes.NameIdentifierType, "SID"), "TX7654321", "TX", InvolvementOwnerTypes.Arrest, arrestId));
        await Send(new SaveNameScarMarkTattooCommand(nameId, null, null, null, "Feather, left wrist", InvolvementOwnerTypes.Arrest, arrestId));
        await Send(new SaveNameAddressCommand(nameId, null, await CreateLocationAsync("Larkspur Ln"), null, null, null, InvolvementOwnerTypes.Arrest, arrestId));
        await Send(new SaveNameEmailCommand(nameId, null, "orson@example.test", InvolvementOwnerTypes.Arrest, arrestId));
        await Send(new SaveNameEmployerCommand(nameId, null, "Example Freight", null, "Driver", null, null, InvolvementOwnerTypes.Arrest, arrestId));
        await Send(new RecordNameDescriptorsCommand(nameId, DateTime.UtcNow.Date.AddDays(-30), 71, 180, null, null, null, InvolvementOwnerTypes.Arrest, arrestId));
        var bakery = await CreateNameAsync("Larkspur Bakery", null, nameType: NameTypes.Business);
        await Send(new SaveNameOrganizationContactCommand(bakery, null, contact, OrganizationContactRoles.KeyHolder, null, null, null, InvolvementOwnerTypes.Arrest, arrestId));
        var vehicle = (await Send(new CreateVehicleCommand(new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Known, Vin = "1FTFW1ET3EFA00001", ModelYear = 2014, MakeCode = "FORD", Model = "F-150", StyleCode = "PK", PrimaryColorCode = "SIL",
        }))).Id;
        await Send(new LinkVehiclePersonCommand(vehicle, nameId, VehiclePersonRoles.KnownUser, VehiclePersonBases.Report, SourceOwnerType: InvolvementOwnerTypes.Arrest, SourceOwnerId: arrestId));
        await DeliverOutboxAsync();
    }
}
