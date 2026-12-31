using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.PropertyItems;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Involvements.Commands.LinkPropertyInvolvement;
using Modules.Records.Application.Involvements.Commands.RefreshReportProperty;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdateInvolvement;
using Modules.Records.Application.Involvements.Commands.UpdatePropertyInvolvement;
using Modules.Records.Application.Involvements.Queries.GetReportProperty;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Picklists.Commands.DeactivatePicklistItem;
using Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;
using Modules.Records.Application.PropertyItems.Commands.SoftDeletePropertyItem;
using Modules.Records.Application.PropertyItems.Commands.UpdatePropertyItemDetails;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Property on reports (roadmap 1.10, PR 3a) through the real pipeline: the role as type of loss,
/// item numbers, what the report says and drug lines, the report status rules, the guards on the
/// shared item, agency isolation, and the read model and rebuild.
/// </summary>
public sealed class PropertyOnReportsFlowTests : MasterIndexHarness
{
    private static PropertyItemDetailsInput Laptop(string serial = "C02XK1234") => new()
    {
        PropertyDescriptionCode = "07",
        IsIdentifiable = true,
        Make = "Apple",
        SerialNumberState = PropertySerialStates.Known,
        SerialNumber = serial
    };

    private static PropertyItemDetailsInput Drugs() => new()
    {
        PropertyDescriptionCode = "10",
        IsIdentifiable = false,
        SerialNumberState = PropertySerialStates.None
    };

    private Task<Guid> Role(string value) => RoleAsync(PicklistTypes.PropertyInvolvementRole, value);

    /// <summary>Today in the test agency's zone (the default zone: no zone is configured).</summary>
    private static DateTime LocalToday => IncidentNibrsSupport.ToAgencyDate(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null));

    private async Task<Guid> ItemAsync(PropertyItemDetailsInput details) => (await Send(new CreatePropertyItemCommand(details))).Id;

    private async Task SetIncidentStatusAsync(Guid incidentId, RecordStatus status)
    {
        await using var db = CreateDb();
        await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, status));
    }

    [Fact]
    public async Task StolenThenRecovered_IsTwoEntriesWithOneItemNumber()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var laptop = await ItemAsync(Laptop());
        var other = await ItemAsync(Laptop("ZZZZ9999"));

        var stolen = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, laptop,
            await Role("7"), null, new ReportPropertyFactsInput { Value = 1800 }));
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, other, await Role("7"), null));
        var recovered = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, laptop,
            await Role("5"), LocalToday, new ReportPropertyFactsInput { Value = 900 }));

        var property = (await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!;
        Assert.Equal(3, property.Count);
        var theft = property.Single(p => p.InvolvementId == stolen);
        var recovery = property.Single(p => p.InvolvementId == recovered);
        Assert.Equal(1, theft.ItemNumber);
        Assert.Equal(1, recovery.ItemNumber);
        Assert.Equal(2, property.Single(p => p.PropertyItemId == other).ItemNumber);
        Assert.Equal("7", theft.NibrsLossType);
        Assert.Equal("5", recovery.NibrsLossType);
        Assert.Equal(1800, theft.Value);
        Assert.Equal(900, recovery.Value);
        Assert.Equal("C02XK1234", theft.SerialNumberAsMarked);

        // Linking the same item in the same role again returns the same entry.
        Assert.Equal(stolen, await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, laptop, await Role("7"), null)));
    }

    [Fact]
    public async Task ARecovery_NeedsItsDate_AndNoDateBeforeTheIncidentOrInTheFuture()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == incident)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.OccurredOn, LocalToday.AddDays(-3)));
        var laptop = await ItemAsync(Laptop());

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new LinkPropertyInvolvementCommand(
            InvolvementOwnerTypes.Incident, incident, laptop, await Role("5"), null)));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new LinkPropertyInvolvementCommand(
            InvolvementOwnerTypes.Incident, incident, laptop, await Role("5"), LocalToday.AddDays(-10))));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new LinkPropertyInvolvementCommand(
            InvolvementOwnerTypes.Incident, incident, laptop, await Role("7"), LocalToday.AddDays(5))));
    }

    [Fact]
    public async Task ARecovery_OnTheLocalDayOfAnEveningIncident_IsNotBeforeIt()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var zone = AgencyTimeZone.FromConfigValue(null);
        var yesterday = LocalToday.AddDays(-1);
        // 23:30 local yesterday: in a US zone, already today in UTC.
        var occurredUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(yesterday.AddHours(23.5), DateTimeKind.Unspecified), zone);
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == incident)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.OccurredOn, occurredUtc));
        var laptop = await ItemAsync(Laptop());

        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, laptop, await Role("5"), yesterday));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new LinkPropertyInvolvementCommand(
            InvolvementOwnerTypes.Incident, incident, laptop, await Role("6"), yesterday.AddDays(-1))));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new LinkPropertyInvolvementCommand(
            InvolvementOwnerTypes.Incident, incident, laptop, await Role("6"), LocalToday.AddDays(1))));
    }

    [Fact]
    public async Task AChoiceSwitchedOff_StillSavesOnTheReportsThatUseIt_ButIsNotChosenAgain()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var insurer = await RoleAsync(PicklistTypes.PropertyValueSource, "Insurer");
        var stolen = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, await ItemAsync(Laptop()),
            await Role("7"), null, new ReportPropertyFactsInput { Value = 1800, ValueSourceId = insurer }));

        await Send(new DeactivatePicklistItemCommand(insurer));

        await Send(new UpdatePropertyInvolvementCommand(stolen, new ReportPropertyFactsInput
        {
            Value = 1800, ValueSourceId = insurer, Remarks = "Receipt to follow"
        }));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new LinkPropertyInvolvementCommand(
            InvolvementOwnerTypes.Incident, incident, await ItemAsync(Laptop("ZZZZ9999")), await Role("7"), null,
            new ReportPropertyFactsInput { ValueSourceId = insurer })));
    }

    [Fact]
    public async Task AnItemOnAReportAsSeveral_CannotBeCorrectedToAVehicle()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var tyres = Laptop() with { PropertyDescriptionCode = "38", SerialNumberState = PropertySerialStates.None, SerialNumber = null };
        var item = await ItemAsync(tyres);
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, item, await Role("7"), null,
            new ReportPropertyFactsInput { Quantity = 4 }));

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(Versioned(new UpdatePropertyItemDetailsCommand(item,
            tyres with { PropertyDescriptionCode = "03" }))));
    }

    [Fact]
    public async Task AnItemNumber_StaysTheItemsAfterAnUnlink_AndTwoItemsNeverShareOne()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var first = await ItemAsync(Laptop());
        var second = await ItemAsync(Laptop("ZZZZ9999"));
        var stolen = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, first, await Role("7"), null));
        await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Property, stolen));

        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, second, await Role("7"), null));
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, first, await Role("7"), null));

        var property = (await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!;
        Assert.Equal(1, property.Single(p => p.PropertyItemId == first).ItemNumber);
        Assert.Equal(2, property.Single(p => p.PropertyItemId == second).ItemNumber);

        // The register is what settles two people numbering at once: a second item cannot take a number.
        await using var db = CreateDb();
        db.PropertyReportItemNumbers.Add(new PropertyReportItemNumber(InvolvementOwnerTypes.Incident, incident, await ItemAsync(Laptop("YYYY8888")), 2));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task ADeletedLocation_StillSavesOnTheReportThatNamesIt()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var location = await CreateLocationAsync();
        var recovered = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, await ItemAsync(Laptop()),
            await Role("5"), LocalToday, new ReportPropertyFactsInput { LocationId = location }));
        await using (var db = CreateDb())
            await db.Locations.IgnoreQueryFilters().Where(l => l.Id == location)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.IsDeleted, true));

        await Send(new UpdatePropertyInvolvementCommand(recovered, new ReportPropertyFactsInput { LocationId = location, Value = 300 }));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new LinkPropertyInvolvementCommand(
            InvolvementOwnerTypes.Incident, incident, await ItemAsync(Laptop("ZZZZ9999")), await Role("6"), null,
            new ReportPropertyFactsInput { LocationId = location })));
    }

    [Fact]
    public async Task ATheftCannotBeMovedToRecovered_ByWayOfAnotherRole()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var stolen = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, await ItemAsync(Laptop()),
            await Role("7"), null));

        var seized = await Send(new UpdateInvolvementCommand(MasterIndexTypes.Property, stolen, await Role("6"), null));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new UpdateInvolvementCommand(
            MasterIndexTypes.Property, seized, await Role("5"), LocalToday)));

        // An item never stolen on the report can be moved into Recovered.
        var found = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, await ItemAsync(Laptop("ZZZZ9999")),
            await Role("FOUND"), null));
        await Send(new UpdateInvolvementCommand(MasterIndexTypes.Property, found, await Role("5"), LocalToday));
    }

    [Fact]
    public async Task ARoleMove_KeepsTheDrugLines()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var cocaine = await RoleAsync(PicklistTypes.DrugType, "B");
        var grams = await RoleAsync(PicklistTypes.DrugMeasurement, "GM");
        var seized = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, await ItemAsync(Drugs()),
            await Role("6"), null, new ReportPropertyFactsInput { DrugLines = [new(cocaine, 3.5m, grams)] }));

        var moved = await Send(new UpdateInvolvementCommand(MasterIndexTypes.Property, seized, await Role("EVIDENCE"), null));

        var entry = Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!);
        Assert.Equal(moved, entry.InvolvementId);
        Assert.Equal(3.5m, Assert.Single(entry.DrugLines).Quantity);
    }

    [Fact]
    public async Task AnItemOnOneReportOfItsOwnAgency_CanBeMadeOneThatCannotBeToldApart()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var bag = Laptop() with { PropertyDescriptionCode = "25", SerialNumberState = PropertySerialStates.None, SerialNumber = null };
        var item = await ItemAsync(bag);
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, item, await Role("7"), null));

        await Send(Versioned(new UpdatePropertyItemDetailsCommand(item, bag with { IsIdentifiable = false })));

        Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!);
    }

    [Fact]
    public async Task AReportWaitingForReview_TakesNoPropertyChange_NotEvenADrugLineAlone()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var drugs = await ItemAsync(Drugs());
        var cocaine = await RoleAsync(PicklistTypes.DrugType, "B");
        var grams = await RoleAsync(PicklistTypes.DrugMeasurement, "GM");
        var seized = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, drugs, await Role("6"), null,
            new ReportPropertyFactsInput { DrugLines = [new(cocaine, 3.5m, grams)] }));
        await using (var db = CreateDb())
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incident)
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.ReviewStatus, ReviewStatuses.Pending));

        static void Pending(DomainException ex) => Assert.Equal("incident.review.pending", ex.Code);
        Pending(await Assert.ThrowsAsync<DomainException>(() => Send(new UpdatePropertyInvolvementCommand(seized,
            new ReportPropertyFactsInput { DrugLines = [new(cocaine, 4m, grams)] }))));
        Pending(await Assert.ThrowsAsync<DomainException>(async () => await Send(new LinkPropertyInvolvementCommand(
            InvolvementOwnerTypes.Incident, incident, await ItemAsync(Laptop()), await Role("7"), null))));
        Pending(await Assert.ThrowsAsync<DomainException>(() => Send(new UnlinkInvolvementCommand(MasterIndexTypes.Property, seized))));

        var line = Assert.Single(Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!).DrugLines);
        Assert.Equal(3.5m, line.Quantity);
    }

    [Fact]
    public async Task AnApprovedReport_TakesPropertyChangesOnlyInAnAmendment()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var drugs = await ItemAsync(Drugs());
        var cocaine = await RoleAsync(PicklistTypes.DrugType, "B");
        var grams = await RoleAsync(PicklistTypes.DrugMeasurement, "GM");
        var seized = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, drugs, await Role("6"), null,
            new ReportPropertyFactsInput { DrugLines = [new(cocaine, 3.5m, grams)] }));
        await using (var db = CreateDb())
            await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incident)
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.ReviewStatus, ReviewStatuses.Approved));

        // Property is linked without the report's lock: the freeze refuses each change for want of an amendment (1.1 PR 3c).
        static void AmendmentRequired(DomainException ex) => Assert.Equal("incident.amendment.required", ex.Code);
        AmendmentRequired(await Assert.ThrowsAsync<DomainException>(() => Send(new UpdatePropertyInvolvementCommand(seized,
            new ReportPropertyFactsInput { DrugLines = [new(cocaine, 4m, grams)] }))));
        AmendmentRequired(await Assert.ThrowsAsync<DomainException>(async () => await Send(new LinkPropertyInvolvementCommand(
            InvolvementOwnerTypes.Incident, incident, await ItemAsync(Laptop()), await Role("7"), null))));
        AmendmentRequired(await Assert.ThrowsAsync<DomainException>(() => Send(new UnlinkInvolvementCommand(MasterIndexTypes.Property, seized))));
        Assert.Equal(3.5m, Assert.Single(Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!).DrugLines).Quantity);

        // In an amendment the change is saved and noted on it.
        await Send(new Modules.Records.Application.Incidents.Review.Commands.StartIncidentAmendmentCommand(incident, "Correct the weight from the lab."));
        await Send(new UpdatePropertyInvolvementCommand(seized, new ReportPropertyFactsInput { DrugLines = [new(cocaine, 4m, grams)] }));
        Assert.Equal(4m, Assert.Single(Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!).DrugLines).Quantity);
        await using var check = CreateDb();
        Assert.NotNull(Assert.Single((await check.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incident)).Amendments).FirstChangedAtUtc);
    }

    [Fact]
    public async Task WithoutPropertyRead_TheReportsPropertyIsNeitherShownNorTouched()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var laptop = await ItemAsync(Laptop());
        var stolen = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, laptop, await Role("7"), null));
        var seized = await Role("6");

        // Every other permission, the report's own included.
        ActWith(Modules.Records.Application.Abstractions.Permissions.All
            .Where(p => p != Modules.Records.Application.Abstractions.Permissions.PropertyRead).ToHashSet());
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new LinkPropertyInvolvementCommand(
            InvolvementOwnerTypes.Incident, incident, laptop, seized, null)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new UpdatePropertyInvolvementCommand(stolen, new ReportPropertyFactsInput { Value = 1 })));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new RefreshReportPropertyCommand(stolen)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new UpdateInvolvementCommand(MasterIndexTypes.Property, stolen, seized, null)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new UnlinkInvolvementCommand(MasterIndexTypes.Property, stolen)));

        ActWith(null);
        Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!);
    }

    [Fact]
    public async Task StolenCannotBeMovedToRecovered_ButAWrongRoleCanBeCorrected()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var laptop = await ItemAsync(Laptop());
        var stolen = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, laptop, await Role("7"), null,
            new ReportPropertyFactsInput { Value = 1800 }));

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new UpdateInvolvementCommand(
            MasterIndexTypes.Property, stolen, await Role("5"), LocalToday)));

        var moved = await Send(new UpdateInvolvementCommand(MasterIndexTypes.Property, stolen, await Role("4"), null));
        var property = Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!);
        Assert.Equal(moved, property.InvolvementId);
        Assert.Equal("4", property.NibrsLossType);
        Assert.Equal(1800, property.Value);
        Assert.Equal(1, property.ItemNumber);
    }

    [Fact]
    public async Task NoneAndUnknown_AreNotItemRoles()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var laptop = await ItemAsync(Laptop());
        await using (var db = CreateDb())
        {
            db.PicklistItems.Add(new PicklistItem(JurisdictionId, AgencyA, PicklistTypes.PropertyInvolvementRole, "8", "Unknown", 99));
            await db.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new LinkPropertyInvolvementCommand(
            InvolvementOwnerTypes.Incident, incident, laptop, await Role("8"), null)));
    }

    [Fact]
    public async Task DrugsSeized_KeepTheirLinesWithNibrsCodes()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var drugs = await ItemAsync(Drugs());
        var cocaine = await RoleAsync(PicklistTypes.DrugType, "B");
        var grams = await RoleAsync(PicklistTypes.DrugMeasurement, "GM");
        var lab = await RoleAsync(PicklistTypes.DrugMeasurement, "XX");

        var seized = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, drugs, await Role("6"), null,
            new ReportPropertyFactsInput { DrugLines = [new(cocaine, 3.5m, grams), new(cocaine, null, lab)] }));

        var line = Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!).DrugLines.First();
        Assert.Equal("B", line.DrugTypeCode);
        Assert.Equal("GM", line.MeasurementCode);
        Assert.Equal(3.5m, line.Quantity);

        // A save replaces the lines.
        await Send(new UpdatePropertyInvolvementCommand(seized, new ReportPropertyFactsInput { DrugLines = [new(cocaine, 7m, grams)] }));
        Assert.Equal(7m, Assert.Single(Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!).DrugLines).Quantity);

        // The item cannot stop being drugs while a report lists drug lines for it.
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(Versioned(new UpdatePropertyItemDetailsCommand(drugs,
            Drugs() with { PropertyDescriptionCode = "11" }))));
    }

    [Fact]
    public async Task ACorrectionRefusedOverAnotherAgencysReport_DoesNotSayWhatThatReportRecords()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        // An identifiable item, shared with agency B, that agency A's report lists drug lines for.
        var shared = Drugs() with { IsIdentifiable = true, Description = "Marked kilo brick" };
        var drugs = await ItemAsync(shared);
        var cocaine = await RoleAsync(PicklistTypes.DrugType, "B");
        var grams = await RoleAsync(PicklistTypes.DrugMeasurement, "GM");
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, drugs, await Role("6"), null,
            new ReportPropertyFactsInput { DrugLines = [new(cocaine, 1000m, grams)] }));

        ActAs(UserB, AgencyB);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Send(Versioned(new UpdatePropertyItemDetailsCommand(drugs, shared with { PropertyDescriptionCode = "11" }))));
        Assert.DoesNotContain("drug", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("depends on its present description", refused.Message);

        // The report's own agency is told why.
        ActAs(UserA, AgencyA);
        var own = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Send(Versioned(new UpdatePropertyItemDetailsCommand(drugs, shared with { PropertyDescriptionCode = "11" }))));
        Assert.Contains("list drugs", own.Message);
    }

    [Fact]
    public async Task AnItemThatCannotBeToldApart_BelongsToOneReport()
    {
        ActAs(UserA, AgencyA);
        var first = await CreateIncidentAsync();
        var second = await CreateIncidentAsync();
        var drugs = await ItemAsync(Drugs());
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, first, drugs, await Role("6"), null));
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, first, drugs, await Role("EVIDENCE"), null));

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new LinkPropertyInvolvementCommand(
            InvolvementOwnerTypes.Incident, second, drugs, await Role("6"), null)));
    }

    [Fact]
    public async Task ASharedItemOnSeveralReports_CannotBeMadeOneThatCannotBeToldApart()
    {
        var bag = Laptop() with { PropertyDescriptionCode = "25", SerialNumberState = PropertySerialStates.None, SerialNumber = null };
        ActAs(UserA, AgencyA);
        var item = await ItemAsync(bag);
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, await CreateIncidentAsync(), item, await Role("7"), null));
        ActAs(UserB, AgencyB);
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, await CreateIncidentAsync(), item, await Role("FOUND"), null));

        ActAs(UserA, AgencyA);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(Versioned(new UpdatePropertyItemDetailsCommand(item, bag with { IsIdentifiable = false }))));
    }

    [Fact]
    public async Task AnItemOnAnotherAgencysReport_CannotBeDeleted_AndTheRefusalNamesNoOne()
    {
        ActAs(UserA, AgencyA);
        var item = await ItemAsync(Laptop());
        ActAs(UserB, AgencyB);
        await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, await CreateIncidentAsync(), item, await Role("5"), LocalToday));

        ActAs(UserA, AgencyA);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new SoftDeletePropertyItemCommand(item)));
        Assert.Equal("This property item is on reports, so it cannot be deleted.", refused.Message);
    }

    [Fact]
    public async Task AnotherAgency_SeesNeitherTheReportsPropertyNorItsEntries()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var laptop = await ItemAsync(Laptop());
        var stolen = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, laptop, await Role("7"), null));

        var drugs = await ItemAsync(Drugs());
        var roleOfA = await Role("7");

        ActAs(UserB, AgencyB);
        Assert.Null(await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new UpdatePropertyInvolvementCommand(stolen, new ReportPropertyFactsInput { Value = 1 })));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Property, stolen)));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new RefreshReportPropertyCommand(stolen)));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new UpdateInvolvementCommand(
            MasterIndexTypes.Property, stolen, await Role("6"), null)));

        // B cannot put property on A's report, nor A's item that cannot be told apart on its own,
        // nor use A's role on its own report.
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new LinkPropertyInvolvementCommand(
            InvolvementOwnerTypes.Incident, incident, laptop, await Role("7"), null)));
        var incidentOfB = await CreateIncidentAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new LinkPropertyInvolvementCommand(
            InvolvementOwnerTypes.Incident, incidentOfB, drugs, await Role("6"), null)));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new LinkPropertyInvolvementCommand(
            InvolvementOwnerTypes.Incident, incidentOfB, laptop, roleOfA, null)));

        ActAs(UserA, AgencyA);
        Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!);
    }

    [Fact]
    public async Task AClosedIncident_TakesChangesButKeepsItsCopy_AndAnArchivedOneTakesOnlyARecovery()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var laptop = await ItemAsync(Laptop());
        var stolen = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, laptop, await Role("7"), null));

        await SetIncidentStatusAsync(incident, RecordStatus.Closed);
        await Send(new UpdatePropertyInvolvementCommand(stolen, new ReportPropertyFactsInput { Value = 50 }));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new RefreshReportPropertyCommand(stolen)));

        var found = await Send(new LinkPropertyInvolvementCommand(
            InvolvementOwnerTypes.Incident, incident, await ItemAsync(Laptop("FOUND1234")), await Role("FOUND"), null));

        await SetIncidentStatusAsync(incident, RecordStatus.Archived);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new UpdatePropertyInvolvementCommand(stolen, new ReportPropertyFactsInput { Value = 60 })));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Property, stolen)));
        var recovered = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, laptop, await Role("5"), LocalToday));

        // A recovery can be corrected, but nothing the archived report records is taken off it:
        // not the recovery, and not another entry moved into a recovery.
        await Send(new UpdatePropertyInvolvementCommand(recovered, new ReportPropertyFactsInput { Value = 70 }));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Property, recovered)));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new UpdateInvolvementCommand(
            MasterIndexTypes.Property, found, await Role("5"), LocalToday)));
        Assert.Equal(3, (await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!.Count);

        await SetIncidentStatusAsync(incident, RecordStatus.Voided);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await Send(new LinkPropertyInvolvementCommand(
            InvolvementOwnerTypes.Incident, incident, laptop, await Role("SAFEKEEPING"), null)));
    }

    [Fact]
    public async Task ARefresh_TakesTheCorrectedItem_WhileTheReportIsOpen()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var laptop = await ItemAsync(Laptop());
        var stolen = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, laptop, await Role("7"), null));
        await Send(Versioned(new UpdatePropertyItemDetailsCommand(laptop, Laptop("C02XK1235"))));

        Assert.Equal("C02XK1234", Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!).SerialNumberAsMarked);
        await Send(new RefreshReportPropertyCommand(stolen));
        Assert.Equal("C02XK1235", Assert.Single((await Send(new GetReportPropertyQuery(InvolvementOwnerTypes.Incident, incident)))!).SerialNumberAsMarked);
    }

    [Fact]
    public async Task TheSixOfficialRoles_CannotBeSwitchedOff()
    {
        ActAs(UserA, AgencyA);
        await Assert.ThrowsAsync<DomainException>(async () => await Send(new DeactivatePicklistItemCommand(await Role("7"))));
        await Send(new DeactivatePicklistItemCommand(await Role("LOST")));
    }

    [Fact]
    public async Task Rebuild_RestoresPropertyEntriesForEveryAgency()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var laptop = await ItemAsync(Laptop());
        var stolen = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, laptop, await Role("7"), null));
        await using (var lost = CreateDb())
            await lost.InvolvementReadModels.IgnoreQueryFilters().ExecuteDeleteAsync();

        await Send(new RebuildReadModelsCommand());

        await using var db = CreateDb();
        var row = await db.InvolvementReadModels.IgnoreQueryFilters().SingleAsync(r => r.Id == stolen);
        Assert.Equal(MasterIndexTypes.Property, row.IndexType);
        Assert.Equal(laptop, row.IndexEntryId);
    }

    [Fact]
    public async Task OutboxAndAudit_HoldNoRemarksOrNumbers()
    {
        ActAs(UserA, AgencyA);
        var incident = await CreateIncidentAsync();
        var laptop = await ItemAsync(Laptop());
        var stolen = await Send(new LinkPropertyInvolvementCommand(InvolvementOwnerTypes.Incident, incident, laptop, await Role("7"), null,
            new ReportPropertyFactsInput { Remarks = "Taken from the blue backpack", Value = 1800 }));

        await Send(new UpdatePropertyInvolvementCommand(stolen, new ReportPropertyFactsInput { Remarks = "Left in the red car", Value = 1900 }));

        await using var db = CreateDb();
        var payloads = await db.OutboxMessages.Where(o => o.AggregateId == stolen).Select(o => o.Content).ToListAsync();
        Assert.NotEmpty(payloads);
        var audit = await db.AuditLogReadModels.Where(a => a.AggregateId == stolen).Select(a => a.Payload).ToListAsync();
        Assert.NotEmpty(audit);
        Assert.All(audit, a => Assert.DoesNotContain("C02XK1234", a));
        // The remarks are among the old and new values, which take opening the report.
        Assert.Contains(audit, a => a.Contains("Taken from the blue backpack", StringComparison.Ordinal) && a.Contains("Left in the red car", StringComparison.Ordinal));
        payloads.AddRange(audit.Select(AuditLogValues.WithoutValues));
        Assert.All(payloads, p =>
        {
            Assert.DoesNotContain("backpack", p);
            Assert.DoesNotContain("red car", p);
            Assert.DoesNotContain("C02XK1234", p);
        });
    }
}
