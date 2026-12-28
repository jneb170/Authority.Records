using FluentValidation;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Queries.GetArrestsByIncident;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Queries.GetCitationsByIncident;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdatePropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateVehicleInvolvement;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Involvements.Queries.GetReportProperty;
using Modules.Records.Application.Involvements.Queries.GetReportVehicles;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Application.Names.Queries.GetNameLastReport;
using Modules.Records.Application.Names.Queries.GetNameProfile;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.PropertyItems.Queries.GetPropertyItemsPage;
using Modules.Records.Application.Relationships.Queries.GetRecordRelationships;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// A second name record of a victim who has a pseudonym, one nobody has merged into theirs, on a part of the report that keeps
/// no copy of the person: the owner of an item, the driver or owner of a vehicle, a victim or offender of the state report. Whoever
/// may not see the victim's name is shown the pseudonym there as in the list of the report's people, and is not told of the
/// report from that record's side (roadmap 1.27).
/// </summary>
public sealed class DuplicateRecordPseudonymTests : MasterIndexHarness
{
    private static readonly DateTime Born = new(1980, 6, 1);

    private readonly CapturingAuditWriter _audit = new();

    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();

    public DuplicateRecordPseudonymTests() => ActWith(Holder);

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<IAuditWriter>(_audit);

    private sealed record Report(Guid IncidentId, long RecordNumber, Guid Involvement, Guid Victim, Guid Duplicate, Guid Suspect, Guid Pseudonym);

    /// <summary>
    /// An incident with the victim Alma Pseudovictim, whose pseudonym is "A.B.", and a suspect; and a second record of the victim in the
    /// name index, that nothing ties to the incident yet.
    /// </summary>
    private async Task<Report> ReportAsync(string? victimsMiddle = null, string? duplicatesMiddle = null)
    {
        var incident = await CreateIncidentAsync(number: NextIncidentNumber("26-DUP"));
        var victim = await CreateNameAsync("Pseudovictim", "Alma", Born);
        var duplicate = await CreateNameAsync("Pseudovictim", "Alma", Born);
        await using (var names = CreateDb())
        {
            await names.Names.Where(n => n.Id == victim).ExecuteUpdateAsync(s => s.SetProperty(n => n.MiddleName, victimsMiddle));
            await names.Names.Where(n => n.Id == duplicate).ExecuteUpdateAsync(s => s.SetProperty(n => n.MiddleName, duplicatesMiddle));
        }
        var suspect = await CreateNameAsync("Suspectson", "Dale", new DateTime(1985, 1, 1));
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, suspect,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        var pseudonym = await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await using var db = CreateDb();
        var number = await db.Incidents.Where(i => i.Id == incident).Select(i => i.RecordNumber).SingleAsync();
        return new(incident, number, involvement, victim, duplicate, suspect, pseudonym);
    }

    private async Task<Guid> OwnsAsync(Report report, Guid owner, string? remarks = null)
    {
        var item = (await Send(new CreatePropertyItemCommand(new PropertyItemDetailsInput
        {
            PropertyDescriptionCode = "07", IsIdentifiable = false, SerialNumberState = PropertySerialStates.None, Description = "Watch",
        }))).Id;
        return await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, item,
            await RoleAsync(PicklistTypes.PropertyInvolvementRole, "7"), null, new ReportPropertyFactsInput { Value = 900, OwnerNameId = owner, Remarks = remarks }));
    }

    private async Task<Guid> VehicleAsync(Report report, Guid? driver, Guid? owner, string? remarks = null)
    {
        var vehicle = (await Send(new CreateVehicleCommand(new VehicleDetailsInput
        {
            ModelYear = 2003, VehicleTypeCode = "Automobile", VinState = VehicleVinStates.Unknown, OwnerAppliedNumber = "UNIT 7",
        }))).Id;
        return await Send(new LinkVehicleInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, vehicle,
            await RoleAsync(PicklistTypes.VehicleInvolvementRole, "SuspectVehicle"), null, new ReportVehicleFactsInput { DriverNameId = driver, OwnerNameId = owner, Remarks = remarks }));
    }

    private async Task<(Guid Victim, Guid Offender)> StateReportAsync(Report report, Guid victim, Guid offender)
    {
        await Send(new AcquireIncidentLockCommand(report.IncidentId));
        return (await Send(new SaveIncidentVictimCommand(report.IncidentId, null, new IncidentVictimDetails { VictimType = "I", NameId = victim })),
            await Send(new SaveIncidentOffenderCommand(report.IncidentId, null, new IncidentOffenderDetails { NameId = offender })));
    }

    [Fact]
    public async Task The_owner_of_an_item_is_shown_by_the_pseudonym()
    {
        var report = await ReportAsync();
        await OwnsAsync(report, report.Duplicate);

        ActWith(NonHolder);
        var row = Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))!);
        Assert.Equal((true, "A.B.", (Guid?)null), (row.OwnerWithheld, row.OwnerPseudonym, row.OwnerNameId));
    }

    [Fact]
    public async Task The_driver_and_the_owner_of_a_vehicle_are_shown_by_the_pseudonym()
    {
        var report = await ReportAsync();
        await VehicleAsync(report, report.Duplicate, report.Duplicate);

        ActWith(NonHolder);
        var row = Assert.Single((await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))!.Vehicles);
        Assert.Equal((true, "A.B.", (Guid?)null), (row.DriverWithheld, row.DriverPseudonym, row.DriverNameId));
        Assert.Equal((true, "A.B.", (Guid?)null), (row.OwnerWithheld, row.OwnerPseudonym, row.OwnerNameId));
    }

    [Fact]
    public async Task A_victim_and_an_offender_of_the_state_report_are_shown_by_the_pseudonym()
    {
        var report = await ReportAsync();
        await StateReportAsync(report, report.Duplicate, report.Duplicate);

        ActWith(NonHolder);
        var nibrs = await Send(new GetIncidentNibrsQuery(report.IncidentId));
        var victim = Assert.Single(nibrs.Victims);
        Assert.Equal(("A.B. (pseudonym)", "A.B.", null, null), (victim.NameDisplay, victim.Pseudonym, victim.NameRecordNumber, victim.Details.NameId));
        var offender = Assert.Single(nibrs.Offenders);
        Assert.Equal(("A.B. (pseudonym)", "A.B.", null, null), (offender.NameDisplay, offender.Pseudonym, offender.NameRecordNumber, offender.Details.NameId));
    }

    [Theory]
    [InlineData("property")]
    [InlineData("driver")]
    [InlineData("vehicle owner")]
    [InlineData("state victim")]
    [InlineData("state offender")]
    [InlineData("person")]
    public async Task What_points_at_the_duplicate_does_not_name_the_report(string how)
    {
        var report = await ReportAsync();
        switch (how)
        {
            case "property": await OwnsAsync(report, report.Duplicate); break;
            case "driver": await VehicleAsync(report, report.Duplicate, null); break;
            case "vehicle owner": await VehicleAsync(report, null, report.Duplicate); break;
            case "state victim": await StateReportAsync(report, report.Duplicate, report.Suspect); break;
            case "state offender": await StateReportAsync(report, report.Victim, report.Duplicate); break;
            default:
                await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, report.Duplicate,
                    await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
                break;
        }

        ActWith(NonHolder);
        var link = Assert.Single(await Send(new GetNameLinksQuery(report.Duplicate)));
        Assert.Equal((GetNameLinksHandler.WithheldType, Guid.Empty, GetNameLinksHandler.WithheldLink, string.Empty, (DateTime?)null),
            (link.RecordType, link.RecordId, link.Description, link.Url, link.Date));
    }

    // ---- Who is the victim, and who is not ----

    /// <summary>The name record as somebody corrects it, so that what the index finds it by follows; what the reports copied from it stays.</summary>
    private async Task CorrectAsync(Guid name, string? last = null, DateTime? born = null)
    {
        await using var db = CreateDb();
        var now = await db.Names.Where(n => n.Id == name).Select(n => new { n.LastOrBusinessName, n.FirstName, n.MiddleName }).SingleAsync();
        await SendPastDuplicateCheckAsync(Versioned(new UpdateNameDetailsCommand(name, NameTypes.Person, last ?? now.LastOrBusinessName, now.FirstName, now.MiddleName,
            null, null, born, null, null, null, null, null, null, null, null, null, null, null, false, null)),
            (command, reviewed, reason) => command with { ReviewedMatchNameIds = reviewed, NotDuplicateReason = reason });
    }

    private async Task<(bool Withheld, Guid? Id)> OwnerAsync(Report report)
    {
        var row = Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))!);
        return (row.OwnerWithheld, row.OwnerNameId);
    }

    /// <summary>How many of the records that point at the name are named, and how many are withheld.</summary>
    private async Task<(int Named, int Withheld)> PointingAsync(Guid name)
    {
        var links = await Send(new GetNameLinksQuery(name));
        var withheld = links.Count(l => l.RecordType == GetNameLinksHandler.WithheldType);
        return (links.Count - withheld, withheld);
    }

    [Fact]
    public async Task Somebody_of_the_same_name_who_was_born_on_another_day_is_shown()
    {
        var report = await ReportAsync();
        var namesake = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1991, 2, 3));
        await OwnsAsync(report, namesake);
        await VehicleAsync(report, namesake, null);
        await StateReportAsync(report, report.Victim, namesake);

        ActWith(NonHolder);
        Assert.Equal((false, namesake), await OwnerAsync(report));
        Assert.Equal(namesake, Assert.Single((await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))!.Vehicles).DriverNameId);
        Assert.Equal(namesake, Assert.Single((await Send(new GetIncidentNibrsQuery(report.IncidentId))).Offenders).Details.NameId);
        Assert.Equal((3, 0), await PointingAsync(namesake));
        Assert.Equal(report.IncidentId, (await Send(new GetNameLastReportQuery(namesake)))!.LastReport?.ReportId);
    }

    [Fact]
    public async Task A_duplicate_with_no_date_of_birth_or_corrected_since_the_report_copied_it_is_still_the_victim()
    {
        var report = await ReportAsync();
        await OwnsAsync(report, report.Duplicate);
        await CorrectAsync(report.Duplicate, born: null);
        ActWith(NonHolder);
        Assert.Equal((true, null), await OwnerAsync(report));

        // The report lists the duplicate too, and copied its name before it was corrected.
        ActWith(Holder);
        await CorrectAsync(report.Duplicate, born: Born);
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, report.Duplicate,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        await CorrectAsync(report.Duplicate, "Marsh", Born);
        ActWith(NonHolder);
        Assert.Equal((true, null), await OwnerAsync(report));
        Assert.Equal((0, 2), await PointingAsync(report.Duplicate));

        // Nor is the vehicle they drove identified beside the pseudonym, as none of the victim's is: its own page can name them.
        ActWith(Holder);
        await VehicleAsync(report, report.Duplicate, null);
        ActWith(NonHolder);
        var vehicle = Assert.Single((await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))!.Vehicles);
        Assert.Equal((true, "A.B.", true, (Guid?)null), (vehicle.DriverWithheld, vehicle.DriverPseudonym, vehicle.VehicleWithheld, vehicle.VehicleId));
    }

    /// <summary>
    /// An entry recorded against the victim's record by mistake and moved to whom it was meant for keeps the copy it was made with, so the report calls them by
    /// the victim's name there. They are not the victim: their own record gives another name and was born on another day. Without a date of birth on it nothing
    /// says so, and they stay withheld.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Somebody_an_entry_was_moved_to_from_the_victims_record_is_shown_where_their_date_of_birth_is_known(bool isBornKnown)
    {
        var report = await ReportAsync();
        var witness = await CreateNameAsync("Walker", "Wendy", isBornKnown ? new DateTime(1992, 2, 3) : null);
        var entry = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, report.Victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.Involvement, entry, report.Victim, witness, "Picked the wrong person"));
        await VehicleAsync(report, witness, witness);
        await Send(new CreateArrestCommand(witness, DateTime.UtcNow.Date.AddDays(-3).AddHours(9), [report.RecordNumber], "AR-26-DUP4"));

        ActWith(NonHolder);
        var arrest = Assert.Single(await Send(new GetArrestsByIncidentQuery(report.IncidentId)));
        var row = Assert.Single((await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))!.Vehicles);
        var paper = string.Join("\n", RecordPrintFlowTests.AllText(await Send(new PrintIncidentReportCommand(report.IncidentId))));
        Assert.Equal((!isBornKnown, !isBornKnown, !isBornKnown, !isBornKnown, isBornKnown),
            (arrest.NameWithheld, row.DriverWithheld, row.OwnerWithheld, row.VehicleWithheld, paper.Contains("Walker", StringComparison.OrdinalIgnoreCase)));
        Assert.DoesNotContain("Pseudovictim", paper, StringComparison.OrdinalIgnoreCase);
        // The entry itself says "A.B.", so their own page does not name it: it would say who that is.
        var pointing = await Send(new GetNameLinksQuery(witness));
        Assert.DoesNotContain(pointing, l => l.RecordType == NameLinkRecordTypes.Involvement);
        Assert.Equal(isBornKnown, pointing.Any(l => l.RecordType == NameLinkRecordTypes.VehicleDriver));
    }

    /// <summary>
    /// A date of birth recorded since tells a namesake whom the report copied without one from the victim. Not one that contradicts what the report copied
    /// from a record that still has the victim's name: that can as well be the victim, whose own date was entered wrong.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task A_date_of_birth_recorded_since_tells_a_namesake_from_the_victim_unless_the_report_copied_the_victims(bool isCopiedWithBirth, bool isVictim)
    {
        var report = await ReportAsync();
        if (!isCopiedWithBirth)
            await CorrectAsync(report.Duplicate, born: null);
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, report.Duplicate,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        await OwnsAsync(report, report.Duplicate);
        ActWith(NonHolder);
        Assert.Equal((true, null), await OwnerAsync(report));

        ActWith(Holder);
        await CorrectAsync(report.Duplicate, born: new DateTime(1992, 2, 3));
        ActWith(NonHolder);
        Assert.Equal((isVictim, isVictim ? null : report.Duplicate), await OwnerAsync(report));
    }

    /// <summary>
    /// Several reports are read together where a name's own page asks about all of them, and one of them can list a duplicate that another names by the record
    /// alone. Each is answered for as when it is opened by itself.
    /// </summary>
    [Fact]
    public async Task Two_protected_reports_read_together_answer_as_each_does_alone()
    {
        var report = await ReportAsync(duplicatesMiddle: "Jane");
        await OwnsAsync(report, report.Duplicate);
        var other = await CreateIncidentAsync(number: NextIncidentNumber("26-DUP"));
        await Send(new RecordVictimPseudonymCommand(await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, other, report.Victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim"))), "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, other, report.Duplicate, await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));

        ActWith(NonHolder);
        Assert.Equal((true, null), await OwnerAsync(report));
        Assert.Equal((0, 2), await PointingAsync(report.Duplicate));
        Assert.Null((await Send(new GetNameLastReportQuery(report.Duplicate)))!.LastReport);
    }

    /// <summary>
    /// A middle name that one of the two records does not give, or gives as an initial, does not tell them apart; another middle name does. Every part of the
    /// report answers alike, on screen and on paper: those that keep a copy of the person, those that do not, and the vehicle beside them.
    /// </summary>
    [Theory]
    [InlineData(null, "Jane", true)]
    [InlineData("Jane", null, true)]
    [InlineData("J.", "Jane", true)]
    [InlineData("Jane", "J", true)]
    [InlineData("Jane Marie", "Jane", true)]
    [InlineData("Rose", "Jane", false)]
    [InlineData("R", "Jane", false)]
    public async Task A_middle_name_that_only_one_record_gives_does_not_tell_them_apart(string? victims, string? duplicates, bool isVictim)
    {
        var report = await ReportAsync(victims, duplicates);
        await OwnsAsync(report, report.Duplicate);
        await VehicleAsync(report, report.Duplicate, null);
        var entry = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, report.Duplicate,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));

        ActWith(NonHolder);
        Assert.Equal((isVictim, isVictim ? null : report.Duplicate), await OwnerAsync(report));
        Assert.Equal(isVictim, Assert.Single((await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))!.Vehicles).DriverWithheld);
        Assert.Equal(isVictim, (await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report.IncidentId))).People.Single(p => p.InvolvementId == entry).NameWithheld);
        Assert.Equal(isVictim ? (0, 3) : (3, 0), await PointingAsync(report.Duplicate));
        var paper = string.Join("\n", RecordPrintFlowTests.AllText(await Send(new PrintIncidentReportCommand(report.IncidentId))));
        Assert.Contains("A.B. (pseudonym)", paper);
        Assert.Equal(!isVictim, paper.Contains("Pseudovictim", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Nor does it where the record gives no date of birth, while one that shows somebody else still does.</summary>
    [Fact]
    public async Task A_record_with_another_middle_name_or_date_of_birth_is_somebody_else()
    {
        var report = await ReportAsync(victimsMiddle: null, duplicatesMiddle: "Jane");
        await OwnsAsync(report, report.Duplicate);
        await CorrectAsync(report.Duplicate, born: null);
        ActWith(NonHolder);
        Assert.Equal((true, null), await OwnerAsync(report));

        await CorrectAsync(report.Duplicate, born: new DateTime(1991, 2, 3));
        Assert.Equal((false, report.Duplicate), await OwnerAsync(report));
    }

    /// <summary>The state report's link to them keeps the record a person; the refusal does not name the report, which would say who "A.B." is.</summary>
    [Fact]
    public async Task Making_the_duplicate_an_organization_is_refused_without_naming_the_report()
    {
        var report = await ReportAsync();
        await StateReportAsync(report, report.Duplicate, report.Suspect);
        await using var db = CreateDb();
        var number = await db.Incidents.Where(i => i.Id == report.IncidentId).Select(i => i.IncidentNum).SingleAsync();
        async Task<string> RefusedAsync()
        {
            var refused = await Assert.ThrowsAsync<DomainException>(() => Send(Versioned(new UpdateNameDetailsCommand(report.Duplicate, NameTypes.Business, "Pseudovictim Holdings",
                null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null))));
            Assert.Equal(NibrsNameLinkKinds.TypeChangeRefusedCode, refused.Code);
            return refused.Message;
        }

        Assert.Contains(number, await RefusedAsync());
        ActWith(NonHolder);
        Assert.DoesNotContain(number, await RefusedAsync());
    }

    [Fact]
    public async Task Whoever_may_see_the_name_sees_it_and_the_audit_row_names_the_pseudonym()
    {
        var report = await ReportAsync();
        await OwnsAsync(report, report.Duplicate);
        await VehicleAsync(report, report.Duplicate, null);
        await StateReportAsync(report, report.Duplicate, report.Suspect);

        var row = Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))!);
        Assert.Equal((false, "A.B.", report.Duplicate), (row.OwnerWithheld, row.OwnerPseudonym, row.OwnerNameId!.Value));
        var vehicle = Assert.Single((await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))!.Vehicles);
        Assert.Equal((false, "A.B.", report.Duplicate), (vehicle.DriverWithheld, vehicle.DriverPseudonym, vehicle.DriverNameId!.Value));
        Assert.Equal(report.Duplicate, Assert.Single((await Send(new GetIncidentNibrsQuery(report.IncidentId))).Victims).Details.NameId);
        Assert.Equal((3, 0), await PointingAsync(report.Duplicate));
        foreach (var request in new[] { nameof(GetReportPropertyQuery), nameof(GetReportVehiclesQuery), nameof(GetIncidentNibrsQuery), nameof(GetNameLinksQuery) })
            Assert.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, report.Pseudonym), _audit.Entries.Last(e => e.RequestName == request).Subjects);
    }

    // ---- What the duplicate's own page, a search and the incident's other lists say ----

    [Fact]
    public async Task The_duplicates_page_and_a_search_by_owner_do_not_lead_to_the_report_either()
    {
        var report = await ReportAsync();
        await OwnsAsync(report, report.Duplicate);
        await Send(new SaveNameAliasCommand(report.Duplicate, null, null, "Pseudo", null, null, InvolvementOwnerTypes.Incident, report.IncidentId));
        await Send(new CreateArrestCommand(report.Duplicate, DateTime.UtcNow.Date.AddDays(-3).AddHours(9), [report.RecordNumber], "AR-26-DUP1"));
        Assert.Single((await Send(new GetPropertyItemsPageQuery(OwnerNameId: report.Duplicate))).Items);
        Assert.Equal(report.IncidentId, Assert.Single((await Send(new GetNameProfileQuery(report.Duplicate)))!.Aliases).Provenance.SourceOwnerId);

        ActWith(NonHolder);
        Assert.Empty((await Send(new GetPropertyItemsPageQuery(OwnerNameId: report.Duplicate))).Items);
        var source = Assert.Single((await Send(new GetNameProfileQuery(report.Duplicate)))!.Aliases).Provenance;
        Assert.Equal((null, null, null), (source.SourceOwnerType, source.SourceOwnerId, source.SourceNumber));
        // Their own arrest is told of, as it is of the victim's own record: its screens show the true name.
        Assert.Equal(InvolvementOwnerTypes.Arrest, (await Send(new GetNameLastReportQuery(report.Duplicate)))!.LastReport?.ReportType);
        var related = await Send(new GetRecordRelationshipsQuery(RecordRelationshipRecordTypes.Incident, report.RecordNumber));
        var arrest = related!.Groups.Single(g => g.Title == "Linked Arrests").Items.Single();
        Assert.Contains("A.B. (pseudonym)", arrest.Subtitle);
        Assert.DoesNotContain("Pseudovictim", arrest.Subtitle);
    }

    /// <summary>
    /// The incident's lists of its arrests, its citations and its people keep the name that each copied, and lead to the record, which can say the victim's by
    /// now. They hide whoever it says, as the owner of an item is hidden, on paper too, and so say nothing that tells the one apart from the other.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Somebody_the_report_copied_by_another_name_is_the_victim_once_their_record_says_so(bool isCopied)
    {
        var report = await ReportAsync();
        await CorrectAsync(report.Duplicate, "Marsh", Born);
        await Send(new CreateArrestCommand(report.Duplicate, DateTime.UtcNow.Date.AddDays(-3).AddHours(9), [report.RecordNumber], "AR-26-DUP2"));
        await Send(new CreateCitationCommand("Speeding", DateTime.UtcNow.Date.AddDays(-3).AddHours(9), [report.RecordNumber], "CT-26-DUP2", DefendantNameId: report.Duplicate));
        var entry = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, report.Duplicate,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        if (!isCopied)
        {
            // As a record is that was entered before copies were kept.
            await using var db = CreateDb();
            Assert.Equal(1, await db.ArrestNameSnapshots.ExecuteDeleteAsync());
            Assert.Equal(1, await db.CitationNameSnapshots.ExecuteDeleteAsync());
        }
        ActWith(NonHolder);
        Assert.Equal((report.Duplicate, report.Duplicate, report.Duplicate, 0), await ShownAsync());

        await CorrectAsync(report.Duplicate, "Pseudovictim", Born);
        Assert.Equal((null, null, Guid.Empty, 5), await ShownAsync());
        var paper = string.Join("\n", RecordPrintFlowTests.AllText(await Send(new PrintIncidentReportCommand(report.IncidentId))));
        Assert.DoesNotContain("Pseudovictim", paper, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Marsh", paper, StringComparison.OrdinalIgnoreCase);

        ActWith(Holder);
        Assert.Equal((report.Duplicate, report.Duplicate, report.Duplicate, 0), await ShownAsync());
        foreach (var request in new[] { nameof(GetArrestsByIncidentQuery), nameof(GetCitationsByIncidentQuery), nameof(GetReportPersonsQuery) })
            Assert.Contains(AuditSubject.ById(AuditSubjects.VictimPseudonym, report.Pseudonym), _audit.Entries.Last(e => e.RequestName == request).Subjects);

        // Whom each list names, and how many of the rows about them, the arrest and the citation among the people included, are withheld.
        async Task<(Guid? Arrested, Guid? Cited, Guid Listed, int Withheld)> ShownAsync()
        {
            var arrest = Assert.Single(await Send(new GetArrestsByIncidentQuery(report.IncidentId)));
            var citation = Assert.Single(await Send(new GetCitationsByIncidentQuery(report.IncidentId)));
            var people = await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, report.IncidentId));
            var listed = people.People.Single(p => p.InvolvementId == entry);
            Assert.Equal((arrest.NameWithheld ? "A.B. (pseudonym)" : arrest.SuspectName, citation.NameWithheld ? "A.B. (pseudonym)" : citation.DefendantName),
                (arrest.SuspectName, citation.DefendantName));
            Assert.Equal(2, people.Arrestees.Count);
            return (arrest.NameId, citation.DefendantNameId, listed.NameId, new[] { arrest.NameWithheld, citation.NameWithheld, listed.NameWithheld }
                .Concat(people.Arrestees.Select(a => a.NameWithheld)).Count(withheld => withheld));
        }
    }

    /// <summary>Two victims of whom the second has the first one's names and one more: a duplicate goes by whose recorded name it gives.</summary>
    [Fact]
    public async Task A_duplicate_of_a_victim_whose_name_holds_anothers_is_shown_by_their_own_pseudonym()
    {
        var report = await ReportAsync(duplicatesMiddle: "Jane");
        var second = await CreateNameAsync("Pseudovictim", "Alma");
        await using (var db = CreateDb())
            await db.Names.Where(n => n.Id == second).ExecuteUpdateAsync(s => s.SetProperty(n => n.MiddleName, "Jane"));
        await CorrectAsync(report.Duplicate, born: null);
        await Send(new RecordVictimPseudonymCommand(await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, second,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim"))), "C.D.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await OwnsAsync(report, report.Duplicate);

        ActWith(NonHolder);
        var row = Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))!);
        Assert.Equal((true, "C.D."), (row.OwnerWithheld, row.OwnerPseudonym));
    }

    /// <summary>
    /// A vehicle's own page can name who drove it, so none of the victim's is identified beside the pseudonym. Nor is a duplicate's, whichever of the two
    /// records was corrected since, and where the only copy that says the victim's name is an arrest's.
    /// </summary>
    [Theory]
    [InlineData("the duplicate listed on the report")]
    [InlineData("the duplicate listed on an arrest")]
    [InlineData("the victim")]
    public async Task The_vehicle_of_a_duplicate_is_not_identified_beside_the_pseudonym(string corrected)
    {
        var report = await ReportAsync();
        var witness = await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness");
        await VehicleAsync(report, report.Duplicate, null);
        switch (corrected)
        {
            case "the victim": await CorrectAsync(report.Victim, "Marsh", Born); break;
            case "the duplicate listed on the report":
                await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, report.IncidentId, report.Duplicate, witness));
                await CorrectAsync(report.Duplicate, "Marsh", Born);
                break;
            default:
                var number = await Send(new CreateArrestCommand(report.Suspect, DateTime.UtcNow.Date.AddDays(-3).AddHours(9), [report.RecordNumber], "AR-26-DUP3"));
                await using (var db = CreateDb())
                    await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Arrest,
                        await db.Arrests.Where(a => a.RecordNumber == number).Select(a => a.Id).SingleAsync(), report.Duplicate, witness));
                await CorrectAsync(report.Duplicate, "Marsh", Born);
                break;
        }

        ActWith(NonHolder);
        var row = Assert.Single((await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))!.Vehicles);
        Assert.Equal((true, "A.B.", true, (Guid?)null), (row.DriverWithheld, row.DriverPseudonym, row.VehicleWithheld, row.VehicleId));
    }

    // ---- What a save keeps ----

    /// <summary>
    /// A text is read again when it is saved, by a request that asks about nobody. So it says the same to both, or whoever may not see the name could
    /// save nothing on an entry whose text names somebody by a name that only their record gives.
    /// </summary>
    [Fact]
    public async Task A_text_that_names_the_duplicate_comes_back_as_it_was_shown_and_is_kept()
    {
        const string written = "Belongs to Alma Jane Pseudovictim, call back";
        var report = await ReportAsync(duplicatesMiddle: "Jane");
        var (item, vehicle) = (await OwnsAsync(report, report.Duplicate, written), await VehicleAsync(report, report.Duplicate, report.Duplicate, written));

        ActWith(NonHolder);
        var owned = Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))!);
        var driven = Assert.Single((await Send(new GetReportVehiclesQuery(InvolvementOwnerTypes.Incident, report.IncidentId)))!.Vehicles);
        Assert.True(owned.OwnerWithheld && driven.DriverWithheld && driven.OwnerWithheld);
        Assert.All([owned.Remarks, driven.Remarks], shown => Assert.DoesNotContain("Pseudovictim", shown, StringComparison.OrdinalIgnoreCase));
        await Send(new UpdatePropertyInvolvementCommand(item, new ReportPropertyFactsInput { Value = 950, OwnerWithheld = true, Remarks = owned.Remarks }));
        await Send(new UpdateVehicleInvolvementCommand(vehicle, new ReportVehicleFactsInput { DriverWithheld = true, OwnerWithheld = true, Remarks = driven.Remarks }));

        await using var db = CreateDb();
        var (property, seen) = (await db.PropertyInvolvements.SingleAsync(p => p.Id == item), await db.VehicleInvolvements.SingleAsync(v => v.Id == vehicle));
        Assert.Equal((written, 950, report.Duplicate), (property.Remarks, property.Value, property.OwnerNameId));
        Assert.Equal((written, report.Duplicate, report.Duplicate), (seen.Remarks, seen.DriverNameId!.Value, seen.OwnerNameId!.Value));
    }

    [Fact]
    public async Task A_save_by_someone_who_may_not_see_them_keeps_the_person_and_refuses_every_guess_alike()
    {
        var report = await ReportAsync();
        var (item, vehicle) = (await OwnsAsync(report, report.Duplicate), await VehicleAsync(report, report.Duplicate, report.Duplicate));
        var (victim, offender) = await StateReportAsync(report, report.Duplicate, report.Duplicate);

        ActWith(NonHolder);
        await Send(new UpdatePropertyInvolvementCommand(item, new ReportPropertyFactsInput { Value = 950 }));
        await Send(new UpdateVehicleInvolvementCommand(vehicle, new ReportVehicleFactsInput { Remarks = "Seen again." }));
        await Send(new SaveIncidentVictimCommand(report.IncidentId, victim, new IncidentVictimDetails { VictimType = "I", Age = "46" }));
        await Send(new SaveIncidentOffenderCommand(report.IncidentId, offender, new IncidentOffenderDetails { Age = "46" }));
        await AssertAllNamedAsync(report.Duplicate);

        foreach (var guess in new[] { report.Duplicate, report.Victim, report.Suspect })
        {
            IRequest[] saves =
            [
                new UpdatePropertyInvolvementCommand(item, new ReportPropertyFactsInput { OwnerNameId = guess }),
                new UpdateVehicleInvolvementCommand(vehicle, new ReportVehicleFactsInput { DriverNameId = guess }),
                new UpdateVehicleInvolvementCommand(vehicle, new ReportVehicleFactsInput { OwnerNameId = guess }),
            ];
            var refused = new List<ValidationException>();
            foreach (var save in saves)
                refused.Add(await Assert.ThrowsAsync<ValidationException>(() => Send(save)));
            refused.Add(await Assert.ThrowsAsync<ValidationException>(() => Send(new SaveIncidentVictimCommand(
                report.IncidentId, victim, new IncidentVictimDetails { VictimType = "I", NameId = guess }))));
            refused.Add(await Assert.ThrowsAsync<ValidationException>(() => Send(new SaveIncidentOffenderCommand(
                report.IncidentId, offender, new IncidentOffenderDetails { NameId = guess }))));
            Assert.All(refused, r => Assert.Equal(PseudonymScreens.LinkWithheldMessage, Assert.Single(r.Errors).ErrorMessage));
        }
        await AssertAllNamedAsync(report.Duplicate);

        async Task AssertAllNamedAsync(Guid expected)
        {
            await using var db = CreateDb();
            Assert.Equal(expected, (await db.PropertyInvolvements.SingleAsync(p => p.Id == item)).OwnerNameId);
            var seen = await db.VehicleInvolvements.SingleAsync(v => v.Id == vehicle);
            Assert.Equal((expected, expected), (seen.DriverNameId!.Value, seen.OwnerNameId!.Value));
            var incident = await db.Incidents.SingleAsync(i => i.Id == report.IncidentId);
            Assert.Equal((expected, expected), (Assert.Single(incident.Victims).NameId!.Value, Assert.Single(incident.Offenders).NameId!.Value));
        }
    }

    /// <summary>
    /// A correction of the duplicate's own record moves no version of the report. So a form that was opened while the person was withheld says that they
    /// were, or its save would take them off.
    /// </summary>
    [Fact]
    public async Task A_form_opened_while_they_were_withheld_keeps_them_though_their_record_was_corrected_since()
    {
        var report = await ReportAsync();
        var (item, vehicle) = (await OwnsAsync(report, report.Duplicate), await VehicleAsync(report, report.Duplicate, report.Duplicate));
        await CorrectAsync(report.Duplicate, "Marsh", Born);

        ActWith(NonHolder);
        await Send(new UpdatePropertyInvolvementCommand(item, new ReportPropertyFactsInput { Value = 950, OwnerWithheld = true }));
        await Send(new UpdateVehicleInvolvementCommand(vehicle, new ReportVehicleFactsInput { DriverWithheld = true, OwnerWithheld = true }));
        Assert.Equal((report.Duplicate, report.Duplicate, report.Duplicate), await NamedAsync());

        // Somebody else picked in their place is saved: nothing hides them now.
        await Send(new UpdateVehicleInvolvementCommand(vehicle, new ReportVehicleFactsInput { DriverNameId = report.Suspect, DriverWithheld = true, OwnerWithheld = true }));
        Assert.Equal((report.Duplicate, report.Suspect, report.Duplicate), await NamedAsync());
        // A form that showed them and has nobody now takes them off, as before.
        await Send(new UpdatePropertyInvolvementCommand(item, new ReportPropertyFactsInput { Value = 950 }));
        await Send(new UpdateVehicleInvolvementCommand(vehicle, new ReportVehicleFactsInput()));
        Assert.Equal(((Guid?)null, null, null), await NamedAsync());

        async Task<(Guid?, Guid?, Guid?)> NamedAsync()
        {
            await using var db = CreateDb();
            var seen = await db.VehicleInvolvements.SingleAsync(v => v.Id == vehicle);
            return ((await db.PropertyInvolvements.SingleAsync(p => p.Id == item)).OwnerNameId, seen.DriverNameId, seen.OwnerNameId);
        }
    }
}
