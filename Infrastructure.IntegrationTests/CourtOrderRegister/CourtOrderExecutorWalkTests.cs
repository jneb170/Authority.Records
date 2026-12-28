using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Arrests.Affidavits;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock;
using Modules.Records.Application.Narratives.Commands.ReleaseNarrativeLock;
using Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Evidence;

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
                        // An item of evidence goes only once it is out of the agency's custody (roadmap 1.20 PR 4d; 1.11, D28).
                        (string Column, object? Value)[] set = store.Table == "EvidenceItems"
                            ? [(key.Column, records[of]), ("Status", EvidenceStatus.Disposed)]
                            : [(key.Column, records[of])];
                        planted.Add(new Planted(store.Table, key.Column, await PlantAsync(store.Table, set), records[of], key.Rule));
                        // A hold that somebody placed on the report goes once it was lifted.
                        if (store.Table == "EvidenceHolds")
                            await PlantAsync("EvidenceHoldReleases", ("EvidenceHoldId", planted[^1].Id));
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

    /// <summary>
    /// An arrest's affidavits (post-MVP item 12, PR 2) as the application writes them, one sworn and the one that corrects it: their rows,
    /// their statements and the papers that were printed and signed go with the arrest. A row of blanks says nothing of a kept file.
    /// </summary>
    [Fact]
    public async Task An_arrests_affidavits_go_with_it_and_so_does_the_paper_that_was_signed()
    {
        const string facts = "Quillfeather was seen behind the shed.";
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var sworn = await AffidavitAsync(r.ArrestId, null, facts);
        var print = await Send(new PrintArrestAffidavitCommand(r.ArrestId, sworn));
        await Send(new MarkArrestAffidavitSwornCommand(r.ArrestId, sworn, print.FileId!.Value,
            new CustodyTime(AgencyLocalTime.FromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)).Local), OathGiverName: "Mara Magistrate", OathGiverTitle: "Magistrate"));
        var correction = await AffidavitAsync(r.ArrestId, sworn, facts + " It was dark.");
        await Send(new PrintArrestAffidavitCommand(r.ArrestId, correction));

        List<Guid> ids;
        await using (var db = CreateDb())
        {
            var rows = await db.ArrestAffidavits.IgnoreQueryFilters().Where(a => a.ArrestId == r.ArrestId).ToListAsync();
            var files = await db.ArrestAffidavitFiles.IgnoreQueryFilters().Where(f => f.ArrestId == r.ArrestId).Select(f => f.Id).ToListAsync();
            Assert.Equal((2, 2), (rows.Count, files.Count));
            ids = [r.ArrestId, .. rows.Select(a => a.Id), .. rows.Select(a => a.NarrativeId), .. files];
        }

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        await using var after = CreateDb();
        Assert.False(await after.ArrestAffidavits.IgnoreQueryFilters().AnyAsync());
        Assert.False(await after.ArrestAffidavitFiles.IgnoreQueryFilters().AnyAsync());
        Assert.False(await after.Narratives.IgnoreQueryFilters().AnyAsync(n => ids.Contains(n.Id)));
        Assert.Empty(await TracesAsync([.. ids], MayNameIt));
    }

    /// <summary>
    /// The affidavit of an arrest that only pointed at the removed report, for an offense of another one: its statement is redacted and stays, and so
    /// does the row that says it was sworn, but not the paper, which holds the statement as it was. An affidavit that named nobody keeps its paper.
    /// </summary>
    [Fact]
    public async Task The_prints_of_an_affidavit_go_when_its_statement_is_redacted_and_the_affidavit_stays_sworn()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var alsoFor = await CreateIncidentAsync();
        await WithoutTextAsync(alsoFor);
        var partner = await CreateNameAsync("Partner", "Pat", new DateTime(1988, 8, 8));
        Guid theirs;
        await using (var db = CreateDb())
        {
            var numbers = await db.Incidents.Where(i => i.Id == r.IncidentId || i.Id == alsoFor).ToDictionaryAsync(i => i.Id, i => i.RecordNumber);
            var arrest = await Send(new CreateArrestCommand(partner, DateTime.UtcNow.Date.AddDays(-30).AddHours(11), [numbers[alsoFor], numbers[r.IncidentId]], "AR-26-CO8"));
            theirs = await db.Arrests.Where(a => a.RecordNumber == arrest).Select(a => a.Id).SingleAsync();
        }
        var named = await AffidavitAsync(theirs, null, "Partner ran from the shed with Quillfeather.");
        var print = await Send(new PrintArrestAffidavitCommand(theirs, named));
        await Send(new MarkArrestAffidavitSwornCommand(theirs, named, print.FileId!.Value,
            new CustodyTime(AgencyLocalTime.FromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null)).Local), OathGiverName: "Mara Magistrate", OathGiverTitle: "Magistrate"));
        var other = await AffidavitAsync(theirs, null, "Partner ran from the shed.");
        var kept = (await Send(new PrintArrestAffidavitCommand(theirs, other))).FileId;

        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.ArrestRecord, r.ArrestId));
        await ReadTextsAsync(orderId, "Quillfeather");
        await CarryOutAsync(orderId);

        await using var after = CreateDb();
        Assert.Equal(kept, (await after.ArrestAffidavitFiles.SingleAsync()).Id);
        var affidavit = await after.ArrestAffidavits.SingleAsync(a => a.Id == named);
        Assert.Equal((true, "Mara Magistrate"), (affidavit.IsSworn, affidavit.OathGiverName));
        Assert.DoesNotContain("Quillfeather", (await after.Narratives.SingleAsync(n => n.Id == affidavit.NarrativeId)).Content, StringComparison.Ordinal);
    }

    /// <summary>An affidavit of the arrest, with its statement written.</summary>
    private async Task<Guid> AffidavitAsync(Guid arrestId, Guid? replaces, string text)
    {
        var id = await Send(new StartArrestAffidavitCommand(arrestId, replaces));
        // Sworn by the arresting officer the arrest names: no account has a name here to be read for a writer of their own.
        await Send(new SaveArrestAffidavitChoicesCommand(arrestId, id, [], AffiantIsWriter: false));
        var statement = (await Send(new GetArrestAffidavitsQuery(arrestId)))!.Affidavits.Single(a => a.Id == id).Statement;
        await Send(new AcquireNarrativeLockCommand(statement.Id));
        await Send(new UpdateNarrativeContentCommand(statement.Id, statement.Title, text, statement.Version));
        await Send(new ReleaseNarrativeLockCommand(statement.Id));
        return id;
    }

    /// <summary>A row is found again by its own id, or by the record where the table's rows have none of their own.</summary>
    private static string KeyOf(Planted p, DbContext db)
    {
        var key = db.Model.GetEntityTypes().First(t => t.GetTableName() == p.Table).FindPrimaryKey()!.Properties;
        return key.Count == 1 && key[0].ClrType == typeof(Guid) && key[0].GetColumnName() != p.Column ? key[0].GetColumnName() : p.Column;
    }

    [Theory]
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
