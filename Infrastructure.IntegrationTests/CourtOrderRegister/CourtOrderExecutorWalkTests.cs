using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The walk itself (roadmap 1.20 PR 4b, D22), one row planted in every table the catalog says can name a record: what the
/// catalog says of a table is what carrying an order out does to it, a table added tomorrow included.
/// </summary>
public sealed class CourtOrderExecutorWalkTests : CourtOrderExecutorHarness
{
    // Read back by the application while it works on the order, which a row of blanks cannot stand in for; each has a test of its own.
    private static readonly string[] MadeByTheFeature =
        ["NibrsReportStates", "Attachments", "RecordOutputs", "Cases", "Names", "ReleaseCopies", "MugshotLinks", "NarrativeLinks"];

    private sealed record Planted(string Table, string Column, Guid Id, Guid Names, CourtOrderKeyRule Rule);

    [Fact]
    public async Task Every_kind_of_row_that_names_a_removed_record_goes_with_it_or_lets_go_of_it()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var citation = await CitationAsync(r.NameId, "CT-26-WALK", r.IncidentNumber);
        var caseId = await OpenCaseAsync(r.IncidentId);
        var person = await CreateNameAsync("Unlinked", "Una", new DateTime(1955, 5, 5));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.CitationRecord, citation),
            (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CaseRecord, caseId), (CourtOrders.NameRecord, person));
        var records = new Dictionary<string, Guid>
        {
            ["Arrests"] = r.ArrestId, ["Citations"] = citation, ["Incidents"] = r.IncidentId, ["Cases"] = caseId, ["Names"] = person,
        };
        var planted = new List<Planted>();
        foreach (var store in CourtOrderStoreCatalog.All.Where(s => s.OwnRule is null && !MadeByTheFeature.Contains(s.Table)))
            foreach (var key in store.Keys.Where(k => k.Rule is CourtOrderKeyRule.GoesWith or CourtOrderKeyRule.Empties && k.Column != "Id"))
                foreach (var of in key.Of.Where(records.ContainsKey))
                    try
                    {
                        planted.Add(new Planted(store.Table, key.Column, await PlantAsync(store.Table, (key.Column, records[of])), records[of], key.Rule));
                    }
                    catch (SqliteException taken) when (taken.Message.Contains("UNIQUE", StringComparison.Ordinal))
                    {
                        // The record has its one row there already; the look through every table below finds it if it stays.
                    }
        Assert.True(planted.Count > 100, $"{planted.Count} rows planted");

        await CarryOutAsync(orderId);

        var wrong = new List<string>();
        await using var db = CreateDb();
        await db.Database.OpenConnectionAsync();
        foreach (var p in planted)
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = $"SELECT COUNT(*), COUNT(\"{p.Column}\") FROM \"{p.Table}\" WHERE \"{KeyOf(p, db)}\" = '{(KeyOf(p, db) == p.Column ? p.Names : p.Id).ToString("D").ToUpperInvariant()}'";
            await using var reader = await command.ExecuteReaderAsync();
            await reader.ReadAsync();
            var (rows, named) = (reader.GetInt32(0), reader.GetInt32(1));
            if (p.Rule == CourtOrderKeyRule.GoesWith ? rows != 0 : rows != 1 || named != 0)
                wrong.Add($"{p.Table}.{p.Column} ({p.Rule}): {rows} left, {named} naming the record");
        }
        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
        Assert.Empty(await TracesAsync([.. records.Values], MayNameIt));
    }

    /// <summary>A row is found again by its own id, or by the record where the table's rows have none of their own.</summary>
    private static string KeyOf(Planted p, DbContext db)
    {
        var key = db.Model.GetEntityTypes().First(t => t.GetTableName() == p.Table).FindPrimaryKey()!.Properties;
        return key.Count == 1 && key[0].ClrType == typeof(Guid) && key[0].GetColumnName() != p.Column ? key[0].GetColumnName() : p.Column;
    }

    [Theory]
    [InlineData("EvidenceItems", "OwnerId", "Evidence was taken on it")]
    [InlineData("EvidenceHolds", "OwnerId", "A hold on its evidence is on file")]
    [InlineData("EvidenceHoldReleases", "OwnerId", "A hold on its evidence is on file")]
    [InlineData("InterfaceMessageRecords", "RecordId", "Another part of the system still names it")]
    [InlineData("RecordOutputSubjects", "RecordId", "Another part of the system still names it")]
    public async Task A_row_that_another_slice_has_to_deal_with_first_refuses_the_order_and_nothing_changes(string table, string column, string says)
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await PlantAsync(table, (column, r.ArrestId));

        var refused = await RefusedAsync(orderId);

        Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, refused.Code);
        Assert.Contains("Line 1: " + says, refused.Message, StringComparison.Ordinal);
    }
}
