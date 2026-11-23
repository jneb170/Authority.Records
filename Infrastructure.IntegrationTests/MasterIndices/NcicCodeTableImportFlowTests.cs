using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Picklists.Commands.CreatePicklistItem;
using Modules.Records.Application.Picklists.Commands.DeactivatePicklistItem;
using Modules.Records.Application.Picklists.Commands.ImportNcicCodeTable;
using Modules.Records.Application.Picklists.Commands.UpdatePicklistItem;
using Modules.Records.Application.Picklists.Ncic;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Loading an NCIC code table into an agency's picklist through the real pipeline: it adds
/// what is missing, leaves what the agency has alone, and audits the load once.
/// </summary>
public sealed class NcicCodeTableImportFlowTests : MasterIndexHarness
{
    [Fact]
    public async Task Vehicle_makes_load_once_with_one_audit_entry_and_no_per_code_outbox_rows()
    {
        var table = NcicCodeTables.For(PicklistTypes.VehicleMake)!;

        var first = await Send(new ImportNcicCodeTableCommand(PicklistTypes.VehicleMake));

        Assert.Equal((table.Codes.Count, 0), (first.Added, first.AlreadyPresent));
        Assert.Empty(first.NotInTable);

        await using (var db = CreateDb())
        {
            var items = await db.PicklistItems.AsNoTracking()
                .Where(p => p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.VehicleMake)
                .OrderBy(p => p.SortOrder)
                .ToListAsync();
            Assert.Equal(table.Codes.Select(c => c.Value), items.Select(i => i.Value));
            Assert.All(items, i => Assert.True(i.IsActive && i.IsSystemDefault));
            Assert.Equal("CHEVROLET", items.Single(i => i.Value == "CHEV").Label);

            var audit = Assert.Single(await db.AuditLogReadModels.AsNoTracking().Where(a => a.RecordType == "Picklist").ToListAsync());
            Assert.Equal(("Imported", UserA, AgencyA), (audit.ActionType, audit.UserId, audit.AgencyId));
            Assert.Contains($"{table.Codes.Count} codes loaded into the VehicleMake picklist", audit.Message);
            Assert.Contains("NIEM 6.0", audit.Message);

            Assert.True(await db.OutboxMessages.CountAsync() < 5);
        }

        var again = await Send(new ImportNcicCodeTableCommand(PicklistTypes.VehicleMake));
        Assert.Equal((0, table.Codes.Count), (again.Added, again.AlreadyPresent));
        await using (var db = CreateDb())
            Assert.Single(await db.AuditLogReadModels.AsNoTracking().Where(a => a.RecordType == "Picklist").ToListAsync());
    }

    [Fact]
    public async Task Items_the_agency_already_has_keep_their_label_state_and_order()
    {
        var relabelled = await Send(new CreatePicklistItemCommand(PicklistTypes.VehicleStyle, "4D", "Sedan, 4 door", 0));
        var retired = await Send(new CreatePicklistItemCommand(PicklistTypes.VehicleStyle, "2D", "Coupe", 1));
        await Send(new DeactivatePicklistItemCommand(retired));
        var local = await Send(new CreatePicklistItemCommand(PicklistTypes.VehicleStyle, "GOLF", "Golf cart", 5));
        await Send(new UpdatePicklistItemCommand(local, "Golf cart (local)", 5));

        var result = await Send(new ImportNcicCodeTableCommand(PicklistTypes.VehicleStyle));

        var table = NcicCodeTables.For(PicklistTypes.VehicleStyle)!;
        Assert.Equal((table.Codes.Count - 2, 2), (result.Added, result.AlreadyPresent));
        Assert.Equal(new NcicCodeNotInTable("GOLF", "Golf cart (local)", true), Assert.Single(result.NotInTable));

        await using var db = CreateDb();
        var items = await db.PicklistItems.AsNoTracking().Where(p => p.PicklistType == PicklistTypes.VehicleStyle).ToListAsync();
        var byValue = items.ToDictionary(i => i.Value);
        Assert.Equal(("Sedan, 4 door", true, 0), (byValue["4D"].Label, byValue["4D"].IsActive, byValue["4D"].SortOrder));
        Assert.False(byValue["2D"].IsActive);
        Assert.All(items.Where(i => i.IsSystemDefault), i => Assert.True(i.SortOrder > 5));
    }

    [Fact]
    public async Task A_list_with_system_defaults_is_seeded_first_and_reports_its_NIBRS_only_codes()
    {
        var result = await Send(new ImportNcicCodeTableCommand(PicklistTypes.Race));

        // Every NCIC race code is a default, so nothing is added in capitals beside it; NIBRS
        // race P is not an NCIC code.
        Assert.Equal(0, result.Added);
        var notInTable = Assert.Single(result.NotInTable);
        Assert.Equal("P", notInTable.Value);

        await using var db = CreateDb();
        var labels = await db.PicklistItems.AsNoTracking()
            .Where(p => p.PicklistType == PicklistTypes.Race).Select(p => p.Label).ToListAsync();
        Assert.Contains("White", labels);
        Assert.DoesNotContain("WHITE", labels);
    }

    [Fact]
    public async Task A_load_is_for_the_acting_agency_only()
    {
        await Send(new ImportNcicCodeTableCommand(PicklistTypes.PlateType));

        await using var db = CreateDb();
        Assert.True(await db.PicklistItems.AnyAsync(p => p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.PlateType));
        Assert.False(await db.PicklistItems.IgnoreQueryFilters()
            .AnyAsync(p => p.AgencyId == AgencyB && p.PicklistType == PicklistTypes.PlateType));
    }

    [Fact]
    public async Task A_picklist_with_no_NCIC_table_is_refused()
    {
        await Assert.ThrowsAsync<ValidationException>(() => Send(new ImportNcicCodeTableCommand(PicklistTypes.State)));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new ImportNcicCodeTableCommand("NoSuchList")));
    }
}
