using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// Moving a record to another name (<c>name.merge</c>) by a user who may not see a protected victim's name (roadmap 1.27): the
/// refusals told a right guess at the victim's name record from a wrong one, both as the name a link is moved from ("changed since
/// the page loaded") and as the one it is moved to ("already lists that name"). A filing's defendant is
/// <see cref="Cases.CaseFilingPseudonymTests"/>', a field contact's people <c>FieldContactReadTests</c>'.
/// </summary>
public sealed class PseudonymRelinkTests : MasterIndexHarness
{
    private static readonly DateTime Adult = new(1980, 6, 1);

    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();

    public PseudonymRelinkTests() => ActWith(Holder);

    private sealed record Links(Guid Incident, Guid Victim, Guid Suspect, IReadOnlyDictionary<string, (Guid OfVictim, Guid OfSuspect)> Records);

    /// <summary>
    /// A report that names a victim and a suspect in each way a link can be moved: as a person on it, a property item's owner, a vehicle's
    /// driver and owner, a NIBRS victim and an offender, and as whom an arrest and a citation on it are of.
    /// </summary>
    private async Task<Links> ReportAsync(bool pseudonym = true)
    {
        var incident = await CreateIncidentAsync(open: false, NextIncidentNumber("26-PRL"));
        var victim = await CreateNameAsync("Pseudovictim", "Alma", Adult);
        var suspect = await CreateNameAsync("Suspectson", "Dale", Adult);
        var records = new Dictionary<string, (Guid, Guid)>();

        var victimRole = await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim");
        async Task<Guid> PersonAsync(Guid name) =>
            await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, name, victimRole));
        records[NameLinkRecordTypes.Involvement] = (await PersonAsync(victim), await PersonAsync(suspect));

        async Task<Guid> OwnedAsync(Guid name, string serial)
        {
            var item = await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
            {
                PropertyDescriptionCode = "07", IsIdentifiable = true, Make = "Apple",
                SerialNumberState = PropertySerialStates.Known, SerialNumber = serial
            }));
            return await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, item.Id,
                await RoleAsync(PicklistTypes.PropertyInvolvementRole, "7"), null, new ReportPropertyFactsInput { OwnerNameId = name }));
        }
        records[NameLinkRecordTypes.PropertyOwner] = (await OwnedAsync(victim, "C02XK1234"), await OwnedAsync(suspect, "C02XK9999"));

        async Task<Guid> DrivenAsync(Guid name, string vin, string plate)
        {
            var vehicle = await Send(new CreateVehicleCommand(
                new VehicleDetailsInput
                {
                    VinState = VehicleVinStates.Known, Vin = vin, ModelYear = 2003, MakeCode = "HOND", Model = "Accord",
                    StyleCode = "4D", PrimaryColorCode = "SIL", VehicleTypeCode = VehicleTypes.Automobile
                },
                new VehiclePlateInput(plate, "TX", false, 2027, false, "PC", null, null, null, null)));
            return await Send(new LinkVehicleInvolvementCommand(InvolvementOwnerTypes.Incident, incident, vehicle.Id,
                await RoleAsync(PicklistTypes.VehicleInvolvementRole, "VictimVehicle"), null,
                new ReportVehicleFactsInput { DriverNameId = name, OwnerNameId = name }));
        }
        var driven = (await DrivenAsync(victim, "1HGCM82633A004352", "ABC1234"), await DrivenAsync(suspect, "1M8GDM9AXKP042788", "DEF5678"));
        records[NameLinkRecordTypes.VehicleDriver] = driven;
        records[NameLinkRecordTypes.VehicleOwner] = driven;

        await Send(new SaveIncidentOffenseCommand(incident, null, "13B", new IncidentOffenseDetails
        {
            AttemptedCompleted = "C", OffenderSuspectedOfUsing = ["A"], BiasMotivations = ["88"], LocationType = "20", Weapons = [new NibrsWeapon("40")]
        }));
        async Task<Guid> SegmentAsync(Guid name) => await Send(new SaveIncidentVictimCommand(incident, null,
            new IncidentVictimDetails { VictimType = "I", NameId = name, OffenseCodes = ["13B"] }));
        records[NameLinkRecordTypes.IncidentVictim] = (await SegmentAsync(victim), await SegmentAsync(suspect));
        async Task<Guid> OffenderAsync(Guid name) => await Send(new SaveIncidentOffenderCommand(incident, null, new IncidentOffenderDetails { NameId = name }));
        records[NameLinkRecordTypes.IncidentOffender] = (await OffenderAsync(victim), await OffenderAsync(suspect));

        await using (var db = CreateDb())
        {
            var number = await db.Incidents.Where(i => i.Id == incident).Select(i => i.RecordNumber).SingleAsync();
            var on = DateTime.UtcNow.Date.AddDays(-3).AddHours(9);
            await Send(new CreateArrestCommand(victim, on, [number], "AR-26-PRL1"));
            await Send(new CreateArrestCommand(suspect, on, [number], "AR-26-PRL2"));
            records[NameLinkRecordTypes.Arrest] = (await db.Arrests.Where(a => a.NameId == victim).Select(a => a.Id).SingleAsync(),
                await db.Arrests.Where(a => a.NameId == suspect).Select(a => a.Id).SingleAsync());
            async Task<Guid> CitedAsync(Guid name, string citation)
            {
                var recorded = await Send(new CreateCitationCommand("Disorderly conduct", on, [number], citation, DefendantNameId: name));
                return await db.Citations.Where(c => c.RecordNumber == recorded).Select(c => c.Id).SingleAsync();
            }
            records[NameLinkRecordTypes.Citation] = (await CitedAsync(victim, "CT-26-PRL1"), await CitedAsync(suspect, "CT-26-PRL2"));
        }

        if (pseudonym)
            await Send(new RecordVictimPseudonymCommand(records[NameLinkRecordTypes.Involvement].Item1, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        return new Links(incident, victim, suspect, records);
    }

    private async Task<Guid?> NameOfAsync(string recordType, Guid id)
    {
        await using var db = CreateDb();
        return recordType switch
        {
            NameLinkRecordTypes.Involvement => (await db.NameInvolvements.SingleAsync(i => i.Id == id)).NameId,
            NameLinkRecordTypes.PropertyOwner => (await db.PropertyInvolvements.SingleAsync(i => i.Id == id)).OwnerNameId,
            NameLinkRecordTypes.VehicleDriver => (await db.VehicleInvolvements.SingleAsync(i => i.Id == id)).DriverNameId,
            NameLinkRecordTypes.VehicleOwner => (await db.VehicleInvolvements.SingleAsync(i => i.Id == id)).OwnerNameId,
            NameLinkRecordTypes.IncidentVictim => (await db.Incidents.SingleAsync(i => i.Victims.Any(v => v.Id == id))).Victims.Single(v => v.Id == id).NameId,
            NameLinkRecordTypes.IncidentOffender => (await db.Incidents.SingleAsync(i => i.Offenders.Any(o => o.Id == id))).Offenders.Single(o => o.Id == id).NameId,
            NameLinkRecordTypes.Arrest => (await db.Arrests.SingleAsync(a => a.Id == id)).NameId,
            NameLinkRecordTypes.Citation => (await db.Citations.SingleAsync(c => c.Id == id)).DefendantNameId,
            _ => throw new ArgumentOutOfRangeException(nameof(recordType))
        };
    }

    private Task<RelinkNameRecordResult> MoveAsync(string recordType, Guid record, Guid from, Guid to) =>
        Send(new RelinkNameRecordCommand(recordType, record, from, to, "Wrong person linked"));

    public static TheoryData<string> Kinds() =>
    [
        NameLinkRecordTypes.Involvement, NameLinkRecordTypes.PropertyOwner, NameLinkRecordTypes.VehicleDriver,
        NameLinkRecordTypes.VehicleOwner, NameLinkRecordTypes.IncidentVictim, NameLinkRecordTypes.IncidentOffender,
        NameLinkRecordTypes.Arrest, NameLinkRecordTypes.Citation
    ];

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task A_guess_at_the_victims_name_record_gets_one_answer_right_or_wrong_and_moves_nobody(string recordType)
    {
        var report = await ReportAsync();
        var (ofVictim, ofSuspect) = report.Records[recordType];
        var stranger = await CreateNameAsync("Wrong", "Guess", new DateTime(1970, 1, 1));
        var other = await CreateNameAsync("Another", "Guess", new DateTime(1971, 1, 1));
        ActWith(NonHolder);

        // The victim as the name the link is moved from, and as the one somebody else's is moved to: each beside a wrong guess.
        var answers = new List<(string, string)>();
        foreach (var (record, from, to) in new[]
                 {
                     (ofVictim, report.Victim, stranger), (ofVictim, other, stranger), (ofVictim, report.Victim, report.Suspect),
                     (ofSuspect, report.Suspect, report.Victim), (ofSuspect, report.Suspect, stranger), (ofSuspect, report.Victim, stranger)
                 })
        {
            var refused = await Record.ExceptionAsync(() => MoveAsync(recordType, record, from, to));
            answers.Add((refused is DomainException domain ? domain.Code : refused?.GetType().Name ?? "moved", refused?.Message ?? "moved"));
        }

        Assert.Equal((RelinkNameRecordHandler.HeldCode, RelinkNameRecordHandler.HeldMessage), Assert.Single(answers.Distinct()));
        Assert.Equal((report.Victim, report.Suspect), (await NameOfAsync(recordType, ofVictim), await NameOfAsync(recordType, ofSuspect)));

        // Whoever may see the name moves them, as before.
        ActWith(Holder);
        await MoveAsync(recordType, ofVictim, report.Victim, stranger);
        Assert.Equal(stranger, await NameOfAsync(recordType, ofVictim));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task On_a_report_with_no_pseudonym_the_same_user_moves_a_link(string recordType)
    {
        var report = await ReportAsync(pseudonym: false);
        var stranger = await CreateNameAsync("Right", "Person", new DateTime(1970, 1, 1));
        ActWith(NonHolder);
        var record = report.Records[recordType].OfSuspect;

        await MoveAsync(recordType, record, report.Suspect, stranger);

        Assert.Equal(stranger, await NameOfAsync(recordType, record));
    }

    /// <summary>An arrest or a citation on an incident the user cannot open: that the incident has a victim to protect is not theirs to learn.</summary>
    /// <param name="alsoOnAnother">It is on another incident too, which the user can open and which hides nobody.</param>
    [Theory]
    [InlineData(NameLinkRecordTypes.Arrest, false)]
    [InlineData(NameLinkRecordTypes.Arrest, true)]
    [InlineData(NameLinkRecordTypes.Citation, false)]
    [InlineData(NameLinkRecordTypes.Citation, true)]
    public async Task On_an_incident_hidden_from_the_user_the_refusal_does_not_say_that_it_has_a_victim(string recordType, bool alsoOnAnother)
    {
        var report = await ReportAsync();
        var stranger = await CreateNameAsync("Wrong", "Guess", new DateTime(1970, 1, 1));
        await SealAsync(RestrictableRecordTypes.Incident, report.Incident);
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(NonHolder.Where(p => p != Permissions.RestrictedSealed).ToHashSet());
        var record = report.Records[recordType].OfSuspect;
        if (alsoOnAnother)
        {
            var other = await CreateIncidentAsync(open: false, NextIncidentNumber("26-PRL"));
            await using var db = CreateDb();
            db.Add(recordType == NameLinkRecordTypes.Arrest
                ? new IncidentArrestLink(JurisdictionId, other, record, UserA) : new IncidentCitationLink(JurisdictionId, other, record, UserA));
            await db.SaveChangesAsync();
        }

        foreach (var (from, to) in new[] { (report.Suspect, report.Victim), (report.Suspect, stranger), (stranger, report.Victim) })
        {
            var refused = await Assert.ThrowsAsync<DomainException>(() => MoveAsync(recordType, record, from, to));
            Assert.Equal((RelinkNameRecordHandler.WithheldCode, RelinkNameRecordHandler.WithheldMessage), (refused.Code, refused.Message));
        }
        Assert.Equal(report.Suspect, await NameOfAsync(recordType, record));
    }
}
