using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Involvements.Commands.RefreshReportPerson;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.3, D15: what the juvenile-only step (<c>JuvenileOnlyNames</c>, run by the stamper in every save) reads as a
/// name's places and as its facts. A child who is a juvenile subject of one report and is on another as a vehicle's driver or
/// owner, as a NIBRS offender or victim, is not only a juvenile subject; one cited as a defendant is on a juvenile's record;
/// a corrected date of birth, a deleted report and an unmerge each work the rows out again.
/// </summary>
public sealed class JuvenileOnlyNameInputTests : MasterIndexHarness
{
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);
    private static readonly IReadOnlySet<string> Supervisor = RolePermissions.For(RoleNames.Supervisor);

    private static DateTime YearsAgo(int years) => DateTime.UtcNow.Date.AddYears(-years).AddDays(-10);
    private static string Suffix() => Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();

    /// <summary>A fourteen-year-old who is the suspect on UserA's report: only a juvenile subject, with one row.</summary>
    private async Task<(Guid IncidentId, Guid Juvenile)> JuvenileSuspectAsync(bool open = true)
    {
        ActAs(UserA, AgencyA);
        ActWith(Officer);
        var incidentId = await CreateIncidentAsync(open);
        var juvenile = await CreateNameAsync("YOUNG", "KID" + Suffix(), YearsAgo(14));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, juvenile,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        Assert.Equal(1, await RowsAsync(juvenile));
        return (incidentId, juvenile);
    }

    private async Task<int> RowsAsync(Guid nameId)
    {
        await using var db = CreateDb();
        return await db.JuvenileOnlyNameRecords.CountAsync(j => j.NameId == nameId);
    }

    private async Task<Guid> VehicleAsync() => (await Send(new CreateVehicleCommand(
        new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Unknown, ModelYear = 2003, MakeCode = "HOND", Model = "Accord", StyleCode = "4D",
            PrimaryColorCode = "SIL", VehicleTypeCode = VehicleTypes.Automobile,
        }, null))).Id;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_child_who_drives_or_owns_a_vehicle_on_another_report_is_no_longer_only_a_juvenile_subject(bool asDriver)
    {
        var (_, juvenile) = await JuvenileSuspectAsync();
        var other = await CreateIncidentAsync();
        var facts = asDriver ? new ReportVehicleFactsInput { DriverNameId = juvenile } : new ReportVehicleFactsInput { OwnerNameId = juvenile };
        await Send(new LinkVehicleInvolvementCommand(InvolvementOwnerTypes.Incident, other, await VehicleAsync(),
            await RoleAsync(PicklistTypes.VehicleInvolvementRole, "SuspectVehicle"), null, facts));

        Assert.Equal(0, await RowsAsync(juvenile));
    }

    [Fact]
    public async Task A_child_entered_as_a_nibrs_offender_on_another_report_is_a_juvenile_subject_of_that_report_too()
    {
        var (_, juvenile) = await JuvenileSuspectAsync();
        var other = await CreateIncidentAsync();
        await Send(new AcquireIncidentLockCommand(other));
        await Send(new SaveIncidentOffenderCommand(other, null, new IncidentOffenderDetails { NameId = juvenile, Age = "30", Sex = "M", Race = "W" }));

        // An offender is a subject of the report: the child is a juvenile subject of both, so both carry a row.
        Assert.Equal(2, await RowsAsync(juvenile));
    }

    [Fact]
    public async Task A_child_entered_as_a_nibrs_victim_on_another_report_is_no_longer_only_a_juvenile_subject()
    {
        var (_, juvenile) = await JuvenileSuspectAsync();
        var other = await CreateIncidentAsync();
        await Send(new AcquireIncidentLockCommand(other));
        await Send(new SaveIncidentVictimCommand(other, null, new IncidentVictimDetails { VictimType = "I", NameId = juvenile }));

        Assert.Equal(0, await RowsAsync(juvenile));
    }

    [Fact]
    public async Task A_child_cited_as_the_defendant_is_on_the_citation_as_well_as_the_report()
    {
        var (incidentId, juvenile) = await JuvenileSuspectAsync();
        await Send(new CreateCitationCommand("Curfew", DateTime.UtcNow.Date.AddDays(-1), [], "CT-" + Suffix(), DefendantNameId: juvenile));

        await using var db = CreateDb();
        var rows = await db.JuvenileOnlyNameRecords.Where(j => j.NameId == juvenile).ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => r.RecordId == incidentId && r.RecordType == RestrictableRecordTypes.Incident);
        Assert.Contains(rows, r => r.RecordType == RestrictableRecordTypes.Citation);
    }

    [Fact]
    public async Task A_corrected_date_of_birth_that_makes_the_name_an_adult_takes_its_rows_away_once_the_report_takes_the_correction()
    {
        // The report keeps its own copy of the person (as reported) until it is refreshed from the name record.
        ActAs(UserA, AgencyA);
        ActWith(Officer);
        var incidentId = await CreateIncidentAsync();
        var juvenile = await CreateNameAsync("YOUNG", "KID" + Suffix(), YearsAgo(14));
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, juvenile,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        Assert.Equal(1, await RowsAsync(juvenile));

        await Send(new AcquireNameLockCommand(juvenile));
        await Send(Versioned(new UpdateNameDetailsCommand(juvenile, NameTypes.Person, "YOUNG", "KIDCORRECTED", null, null, null, YearsAgo(40),
            null, null, null, null, null, null, null, null, null, null, null, false, null)));
        await Send(new AcquireIncidentLockCommand(incidentId));
        await Send(new RefreshReportPersonCommand(involvement));

        Assert.Equal(0, await RowsAsync(juvenile));
    }

    [Fact]
    public async Task A_deleted_report_keeps_the_names_row_marked_deleted()
    {
        var (incidentId, juvenile) = await JuvenileSuspectAsync(open: false); // only a draft can be deleted
        await WithAsync(Permissions.IncidentDelete, async () => { await Send(new SoftDeleteIncidentCommand(incidentId)); return 0; });

        await using var db = CreateDb();
        var row = await db.JuvenileOnlyNameRecords.SingleAsync(j => j.NameId == juvenile);
        Assert.True(row.RecordDeleted);
    }

    [Fact]
    public async Task Unmerging_a_name_gives_the_restored_name_its_own_rows_again_and_none_when_it_is_on_no_record()
    {
        var (_, juvenile) = await JuvenileSuspectAsync();
        var duplicate = await CreateNameAsync("YOUNG", "KID" + Suffix(), YearsAgo(14));
        ActWith(Supervisor);
        var merge = await WithAsync(Permissions.NameMerge, () => Send(new MergeNamesCommand(juvenile, duplicate, [], "The same child entered twice.")));
        // The duplicate follows the survivor: it holds a row for the survivor's record.
        Assert.Equal(1, await RowsAsync(duplicate));

        await WithAsync(Permissions.NameMerge, () => Send(new UnmergeNameCommand(merge.MergeId, "Two children after all.")));

        Assert.Equal(1, await RowsAsync(juvenile));
        Assert.Equal(0, await RowsAsync(duplicate));
    }

    private async Task<T> WithAsync<T>(string extra, Func<Task<T>> send)
    {
        var (_, _, held) = Acting;
        ActWith(new HashSet<string>(held ?? new HashSet<string>(), StringComparer.Ordinal) { extra });
        try { return await send(); }
        finally { ActWith(held!); }
    }
}
