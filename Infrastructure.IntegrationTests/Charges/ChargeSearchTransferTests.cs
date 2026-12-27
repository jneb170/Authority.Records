using System.Text.Json;
using FluentValidation;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Charges.SearchEntries;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Charges;

/// <summary>
/// The agency's shorthand for charges and the charges it moved up travel in its configuration file (post-MVP item 11; roadmap
/// 1.26), through the real pipeline: by words and by the state's code or the statute and name, never by a catalog row or a
/// count of use; taken whole by the agency that imports it, under admin.charges, by the rules of that agency's state.
/// </summary>
public sealed class ChargeSearchTransferTests : MasterIndexHarness
{
    private const string Section = ConfigurationSections.ChargeSearch;

    private sealed class NoAgencyNames : IAgencyNameLookup
    {
        public Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        // What the export and the import ask for beside the records: no agency names, no accounts.
        services.AddSingleton<IAgencyNameLookup, NoAgencyNames>();
        services.TryAddSingleton<IUserRoleStore, TestInfrastructure.NoAccountsRoleStore>();
        services.TryAddSingleton<IRoleAssignments, TestInfrastructure.NoRoleAssignments>();
    }

    [Fact]
    public async Task TheList_TravelsInTheFile_AndAnImportMakesTheOtherAgencysTheSame()
    {
        var abandoned = Agency(AgencyA, "Abandoned Vehicle", "TRC", "683.002");
        var dwi = Charge.FromDpsList(JurisdictionId, AgencyA, "54040009", "DRIVING WHILE INTOXICATED", "PC", "49.04(b)",
            OffenseLevel.ClassBMisdemeanor, 20, new DateOnly(2025, 9, 1));
        await AddAsync(abandoned, dwi);
        await Send(new AddChargeShorthandCommand("Wreck", ["TRC 550.022", "TRC 550.024"]));
        await Send(new AddChargeShorthandCommand("DWI", null, IsEnabled: false));
        await Send(new MoveChargeUpCommand(dwi.Id));
        await Send(new MoveChargeUpCommand(abandoned.Id));

        var file = await Send(new ExportAgencyConfigurationQuery());

        Assert.Contains(Section, file.Sections);
        Assert.Equal([("DWI", "", false), ("Wreck", "TRC 550.022|TRC 550.024", true)],
            file.ChargeSearch!.Shorthands!.Select(s => (s.Words, string.Join('|', s.Finds!), s.Enabled)));
        Assert.Equal(
            [("DRIVING WHILE INTOXICATED", "54040009", "PC", "49.04(b)"), ("Abandoned Vehicle", null, "TRC", "683.002")],
            file.ChargeSearch.MovedUp!.Select(m => (m.OffenseName, m.StateCode, m.StatuteCode, m.StatuteCitation)));
        // No row of the catalog or of the list is named: another agency's rows have other ids.
        var json = JsonSerializer.Serialize(file.ChargeSearch);
        Assert.DoesNotContain(abandoned.Id.ToString(), json);
        Assert.DoesNotContain(dwi.Id.ToString(), json);
        Assert.DoesNotContain("\"Id\"", json);

        // The other agency has a line of its own for the same words, one the file does not have, and a charge moved up.
        ActAs(UserB, AgencyB);
        var zoning = Agency(AgencyB, "Zoning Violation", "LGC", "211.012");
        await AddAsync(zoning);
        await Send(new AddChargeShorthandCommand("wreck", ["PC 30.04"]));
        await Send(new AddChargeShorthandCommand("Old", ["PC 1.01"]));
        await Send(new AddChargeShorthandCommand("POM", null, IsEnabled: false));
        await Send(new MoveChargeUpCommand(zoning.Id));

        var preview = await Send(new PreviewAgencyConfigurationImportQuery(file, Sections: [Section]));

        Assert.True(preview.CanImport);
        Assert.Equal(
            [
                ("moved up: c:54040009", ImportRowKind.Add, null, "Place 1"),
                ("moved up: s:lgc|211.012|zoning violation", ImportRowKind.ResetToDefault, "Place 1", null),
                ("moved up: s:trc|683.002|abandoned vehicle", ImportRowKind.Add, null, "Place 2"),
                ("shorthand: dwi", ImportRowKind.Add, null, "Off"),
                ("shorthand: old", ImportRowKind.ResetToDefault, "PC 1.01", null),
                ("shorthand: pom", ImportRowKind.ResetToDefault, "Off", null),
                ("shorthand: wreck", ImportRowKind.Change, "PC 30.04", "TRC 550.022, TRC 550.024"),
            ],
            preview.Rows.OrderBy(r => r.Key.ToLowerInvariant(), StringComparer.Ordinal)
                .Select(r => (r.Key.ToLowerInvariant(), r.Kind, r.CurrentValue, r.IncomingValue)));
        Assert.Contains("the supplied shorthand is as supplied again", preview.Rows.Single(r => r.Key == "shorthand: pom").Reason);
        Assert.Equal("Shorthand \u201cWreck\u201d", preview.Rows.Single(r => r.Key == "shorthand: wreck").Title);

        var before = await ChangeRowsAsync();
        var result = await Send(new ImportAgencyConfigurationCommand(file, [Section], preview.BaseFingerprint));
        Assert.Equal((3, 1, 3), (result.Added, result.Changed, result.Reset));
        // Each change is a change row of its own, as on the Charges page.
        var written = (await ChangeRowsAsync()).Skip(before.Count).ToList();
        Assert.Equal([("Created", 3), ("Deleted", 3), ("Updated", 1)],
            written.GroupBy(r => r.ActionType).Select(g => (g.Key, g.Count())).OrderBy(g => g.Key, StringComparer.Ordinal));
        Assert.Equal("Charge shorthand \"wreck\" changed: finds TRC 550.022, TRC 550.024; it was: finds PC 30.04.",
            written.Single(r => r.ActionType == "Updated").Message);

        var list = await Send(new GetChargeSearchListQuery());
        Assert.Equal([("DRIVING WHILE INTOXICATED", 1), ("Abandoned Vehicle", 2)], list.MovedUp.Select(m => (m.OffenseName, m.Place)));
        Assert.Equal(
            [("DWI", ChargeShorthandSources.Changed, false), ("wreck", ChargeShorthandSources.Own, true)],
            list.Shorthands.Where(s => s.EntryId is not null).OrderBy(s => s.Words, StringComparer.OrdinalIgnoreCase)
                .Select(s => (s.Words, s.Source, s.IsEnabled)));
        Assert.Equal(ChargeShorthandSources.Supplied, list.Shorthands.Single(s => s.Words == "POM").Source);
        // This agency's catalog has neither charge yet: each stays moved up, by its code or statute, for when it does.
        Assert.All(list.MovedUp, m => Assert.Null(m.ChargeId));

        // The same file again changes nothing.
        var again = await Send(new PreviewAgencyConfigurationImportQuery(file, Sections: [Section]));
        Assert.All(again.Rows, r => Assert.Equal(ImportRowKind.Unchanged, r.Kind));
    }

    [Fact]
    public async Task TheSection_NeedsAdminCharges_ToExportAndToImport()
    {
        await Send(new AddChargeShorthandCommand("Wreck", ["TRC 550.022"]));
        var file = await Send(new ExportAgencyConfigurationQuery());

        ActWith(Permissions.All.Except([Permissions.AdminCharges]).ToHashSet());
        Assert.DoesNotContain(Section, (await Send(new ExportAgencyConfigurationQuery())).Sections);

        ActAs(UserB, AgencyB);
        var row = Assert.Single((await Send(new PreviewAgencyConfigurationImportQuery(file, Sections: [Section]))).Rows);
        Assert.Equal(ImportRowKind.Skipped, row.Kind);
        Assert.Equal(
            "Importing the charge shorthand and charges moved up needs the admin.charges permission, so they are left as they are.",
            row.Reason);
    }

    /// <summary>What a line finds is judged by the state of the agency that imports it, as on its Charges page.</summary>
    [Fact]
    public async Task ATexasFile_InAnotherState_LeavesOutWhatMeansNothingThere()
    {
        var dwi = Charge.FromDpsList(JurisdictionId, AgencyA, "54040009", "DRIVING WHILE INTOXICATED", "PC", "49.04(b)",
            OffenseLevel.ClassBMisdemeanor, 20, new DateOnly(2025, 9, 1));
        var abandoned = Agency(AgencyA, "Abandoned Vehicle", "TRC", "683.002");
        await AddAsync(dwi, abandoned);
        await Send(new AddChargeShorthandCommand("BMV", ["22990011"]));
        await Send(new AddChargeShorthandCommand("DWI", null, IsEnabled: false));
        await Send(new AddChargeShorthandCommand("Wreck", ["TRC 550.022"]));
        await Send(new MoveChargeUpCommand(dwi.Id));
        await Send(new MoveChargeUpCommand(abandoned.Id));
        var file = await Send(new ExportAgencyConfigurationQuery());

        ActAs(UserB, AgencyB);
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyB, ConfigurationKeys.AgencyState, "WA"));
            await db.SaveChangesAsync();
        }

        var preview = await Send(new PreviewAgencyConfigurationImportQuery(file, Sections: [Section]));

        Assert.True(preview.CanImport);
        Assert.Equal(
            [
                ("moved up: c:54040009", ImportRowKind.Skipped),
                ("moved up: s:trc|683.002|abandoned vehicle", ImportRowKind.Add),
                ("shorthand: bmv", ImportRowKind.Skipped),
                ("shorthand: dwi", ImportRowKind.Skipped),
                ("shorthand: wreck", ImportRowKind.Add),
            ],
            preview.Rows.OrderBy(r => r.Key.ToLowerInvariant(), StringComparer.Ordinal).Select(r => (r.Key.ToLowerInvariant(), r.Kind)));
        Assert.Contains("Washington publishes no list of offense codes", preview.Rows.Single(r => r.Key == "shorthand: bmv").Reason);
        Assert.Contains("Washington has none for these words", preview.Rows.Single(r => r.Key == "shorthand: dwi").Reason);

        await Send(new ImportAgencyConfigurationCommand(file, [Section], preview.BaseFingerprint));
        var list = await Send(new GetChargeSearchListQuery());
        Assert.Equal(["Wreck"], list.Shorthands.Select(s => s.Words));
        Assert.Equal([("Abandoned Vehicle", 1)], list.MovedUp.Select(m => (m.OffenseName, m.Place)));
    }

    [Fact]
    public async Task ALineThatNamesNoStatuteOrCode_StopsTheImport_AndAFileOverItsBounds_IsNoFile()
    {
        var file = await Send(new ExportAgencyConfigurationQuery()) with
        {
            Sections = [Section],
            ChargeSearch = new ExportedChargeSearch([new ExportedChargeShorthand("BMV", ["burglary of a vehicle"], true)], []),
        };

        var preview = await Send(new PreviewAgencyConfigurationImportQuery(file));

        var row = Assert.Single(preview.Rows);
        Assert.Equal(ImportRowKind.Refused, row.Kind);
        Assert.Contains("is not a statute code and its section", row.Reason);
        Assert.False(preview.CanImport);
        await Assert.ThrowsAsync<ValidationException>(() => Send(new ImportAgencyConfigurationCommand(file, [Section], preview.BaseFingerprint)));

        // The same words twice, and a line with no words: refused as a file, before anything is compared.
        var twice = file with
        {
            ChargeSearch = new ExportedChargeSearch(
                [new ExportedChargeShorthand("BMV", ["PC 30.04"], true), new ExportedChargeShorthand("b.m.v.", ["PC 30.04"], true)], []),
        };
        var refused = await Assert.ThrowsAsync<ValidationException>(() => Send(new PreviewAgencyConfigurationImportQuery(twice)));
        Assert.Contains(refused.Errors, e => e.ErrorMessage == "A shorthand appears more than once in the file.");
        var listed = file with { ChargeSearch = null };
        refused = await Assert.ThrowsAsync<ValidationException>(() => Send(new PreviewAgencyConfigurationImportQuery(listed)));
        Assert.Contains(refused.Errors, e => e.ErrorMessage == "The file lists a charge search section but holds none.");
    }

    [Fact]
    public async Task ALineChangedAfterThePreview_AsksForANewPreview()
    {
        await Send(new AddChargeShorthandCommand("Wreck", ["TRC 550.022"]));
        var file = await Send(new ExportAgencyConfigurationQuery());
        ActAs(UserB, AgencyB);
        var preview = await Send(new PreviewAgencyConfigurationImportQuery(file, Sections: [Section]));

        await Send(new AddChargeShorthandCommand("Wreck", ["PC 30.04"]));

        var changed = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ImportAgencyConfigurationCommand(file, [Section], preview.BaseFingerprint)));
        Assert.Equal(ImportAgencyConfigurationCommand.ConfigurationChangedCode, changed.Code);
    }

    /// <summary>A file from before the section has none, and reads as before: nothing of the agency's list changes.</summary>
    [Fact]
    public async Task AFileWithoutTheSection_LeavesTheListAsItIs()
    {
        await Send(new AddChargeShorthandCommand("Wreck", ["TRC 550.022"]));
        var file = await Send(new ExportAgencyConfigurationQuery()) with { ChargeSearch = null };
        file = file with { Sections = file.Sections.Where(s => s != Section).ToList() };

        var preview = await Send(new PreviewAgencyConfigurationImportQuery(file));
        Assert.DoesNotContain(preview.Rows, r => r.Section == Section);
        await Send(new ImportAgencyConfigurationCommand(file, file.Sections, preview.BaseFingerprint));

        await using var db = CreateDb();
        Assert.Equal(1, await db.ChargeSearchEntries.CountAsync());
    }

    private async Task<List<AuditLogReadModel>> ChangeRowsAsync()
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.AsNoTracking()
            .Where(r => r.EventType == ChargeSearchChangeRows.EventType && r.AgencyId == AgencyB).OrderBy(r => r.OccurredOnUtc).ToListAsync();
    }

    private Charge Agency(Guid agencyId, string name, string statuteCode, string statuteCitation) =>
        new(JurisdictionId, agencyId, UsStates.Texas, name, "", "", "", "90Z", OffenseLevel.ClassCMisdemeanor, true, statuteCode, statuteCitation);

    private async Task AddAsync(params Charge[] charges)
    {
        await using var db = CreateDb();
        db.Charges.AddRange(charges);
        await db.SaveChangesAsync();
    }
}
