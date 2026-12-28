using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Evidence.Inventories;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Evidence.Prints;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Evidence;

// The chain of custody for court (roadmap 1.11 PR 7b-1, D21): every act in sequence, checked against the audit trail as it is printed, and what
// the paper says when the two disagree. Holds, disposals and returns on it are EvidenceHoldFlowTests'; the check on PostgreSQL, with the
// triggers that protect the chain switched off, PostgresEvidenceChainVerificationTests'.
public sealed partial class EvidenceCustodyFlowTests
{
    private const string Verified = "Verified against the audit trail";
    private const string NotVerified = "NOT VERIFIED";

    private async Task<RecordReport> PrintChainAsync(Guid by, Guid item, string? recipient = null)
    {
        As(by);
        return await Send(new PrintEvidenceChainCommand(item, recipient));
    }

    private static ReportText CheckOf(RecordReport chain) => Assert.IsType<ReportText>(Assert.Single(chain.Sections[0].Blocks));

    private static T BlockOf<T>(RecordReport chain, string section) where T : ReportBlock =>
        chain.Sections.Single(s => s.Code == section).Blocks.OfType<T>().First();

    private static IReadOnlyList<IReadOnlyList<string?>> RowsOf(RecordReport chain, string section) => BlockOf<ReportTable>(chain, section).Rows;

    /// <summary>What the row of an entry says happened, and the answer of its check.</summary>
    private static (string Said, string Check) Entry(RecordReport chain, int sequence)
    {
        var row = RowsOf(chain, "chain")[sequence - 1];
        return (row[2]!, row[^1]!);
    }

    private async Task<Guid> WitnessedAsync(Guid by, Guid item, EvidenceCustodyKind kind, EvidenceValuesInput values)
    {
        var act = await ActAsync(by, On(kind, item) with { Values = values, WitnessUserId = Detective, Reason = "Counted again before court" });
        As(Detective);
        await Send(new ConfirmEvidenceActCommand(item, act.Items[0].EventId));
        return act.Items[0].EventId;
    }

    [Fact]
    public async Task A_chain_prints_every_act_in_sequence_with_corrections_and_late_entries_and_is_verified()
    {
        var locations = await SeedAsync();
        var (incident, entry) = await IncidentItemAsync();
        var number = "";

        // Cash: submitted late, witnessed, sent back, submitted again and accepted.
        var cash = new EvidenceValuesInput(1, "TamperEvidentBag", "S-7", 340.25m);
        var taken = await TakeInAsync(Intake(incident, entry, locations["MAIN-DROP"], EvidenceCategories.Currency, values: cash) with
        {
            WitnessUserId = Detective, OccurredAtUtc = new DateTime(2026, 11, 2, 3, 30, 0, DateTimeKind.Utc), Reason = "Entered from the paper form",
        }, Investigator);
        var item = taken.Id;
        number = await IncidentNumberAsync(item);
        As(Detective);
        await Send(new ConfirmEvidenceActCommand(item, taken.EventId));
        await ActAsync(Tech, On(EvidenceCustodyKind.Rejected, item) with { Reason = "Seal number not on the bag" });
        var again = await ActAsync(Investigator, On(EvidenceCustodyKind.Resubmitted, item) with { LocationId = locations["MAIN-DROP"], WitnessUserId = Detective, Values = cash with { SealNumber = "S-8" } });
        As(Detective);
        await Send(new ConfirmEvidenceActCommand(item, again.Items[0].EventId));
        await ActAsync(Tech, On(EvidenceCustodyKind.Accepted, item) with { LocationId = locations["MAIN-CASH"], SealIntact = true, Values = cash with { SealNumber = "S-8", CurrencyAmount = 340.20m } });

        // Moved to the wrong place, as the correction says; out to the sergeant and on; to the laboratory and back.
        var moved = await ActAsync(Tech, On(EvidenceCustodyKind.Moved, item) with { LocationId = locations["MAIN-GEN"] });
        As(Tech);
        await Send(new CorrectCustodyEventCommand(item, moved.Items[0].EventId, "Shelved in bulk", To: new EvidenceEndpointInput(LocationId: locations["MAIN-BULK"])));
        var toSergeant = await ActAsync(Tech, On(EvidenceCustodyKind.CheckedOut, item) with { UserId = Sergeant, PurposeCode = "Court", DueOn = DueOn });
        await ActAsync(Tech, On(EvidenceCustodyKind.Withdrawn, item));
        toSergeant = await ActAsync(Tech, On(EvidenceCustodyKind.CheckedOut, item) with { UserId = Sergeant, PurposeCode = "Court", DueOn = DueOn });
        As(Sergeant);
        await Send(new ConfirmEvidenceActCommand(item, toSergeant.Items[0].EventId));
        var handed = await ActAsync(Sergeant, On(EvidenceCustodyKind.HandedOver, item) with { UserId = Detective });
        As(Detective);
        await Send(new ConfirmEvidenceActCommand(item, handed.Items[0].EventId));
        await ActAsync(Tech, On(EvidenceCustodyKind.CheckedIn, item) with { LocationId = locations["MAIN-CASH"], SealIntact = false });
        await ActAsync(Tech, ToLab(item));
        await ActAsync(Tech, On(EvidenceCustodyKind.CheckoutExtended, item) with { DueOn = DueOn.AddDays(30) });
        await ActAsync(Detective, On(EvidenceCustodyKind.ReturnedFromParty, item));
        await ActAsync(Tech, On(EvidenceCustodyKind.CheckedIn, item) with { LocationId = locations["MAIN-CASH"], SealIntact = true });

        // Counted and sealed again before a witness, held for another reason, and missing for a while.
        await WitnessedAsync(Tech, item, EvidenceCustodyKind.Recounted, cash with { SealNumber = "S-8", CurrencyAmount = 340.10m });
        await WitnessedAsync(Tech, item, EvidenceCustodyKind.Resealed, cash with { SealNumber = "S-10", CurrencyAmount = 340.10m });
        foreach (var confirm in new[] { false, true })
        {
            As(Tech);
            var asked = await Send(new RequestReclassificationCommand(item, EvidenceCustodyReason.Safekeeping, EvidenceCategories.Currency, "The owner's own money"));
            As(Sergeant);
            await Send(new ConfirmReclassificationCommand(item, asked.EventId, confirm, confirm ? null : "Ask the prosecutor first"));
        }
        await ActAsync(Tech, On(EvidenceCustodyKind.ReportedMissing, item) with { Reason = "Not on the shelf at the count" });
        await ActAsync(Sergeant, On(EvidenceCustodyKind.MissingConfirmed, item));
        await ActAsync(Tech, On(EvidenceCustodyKind.Found, item) with { LocationId = locations["MAIN-BULK"] });

        var chain = await PrintChainAsync(Investigator, item, "Example County District Attorney");

        // Every act but the disposals, in the order they were recorded, and each of them checked.
        As(Tech);
        var events = (await Send(new GetEvidenceChainQuery(item)))!.Events;
        Assert.Equal(Enum.GetValues<EvidenceCustodyKind>().Except(EvidenceDispositionActs).Order(), events.Select(e => e.Kind).Distinct().Order());
        Assert.Equal(Verified, CheckOf(chain).Heading);
        // What no such paper says is named on each, whether or not there is any.
        Assert.Equal(["Any custody of the same property under a tag that is not in the printing person's sight",
            "Any order or other basis of a disposition request that this paper does not name, and any change of a request that was only about one",
            "Whom a disposition request named for a return that was not carried out, and the grounds and notices it gives under the law of the state"], chain.NotIncluded.Where(n => !n.Contains("no permission")));
        Assert.StartsWith($"When this was printed, each of the {events.Count} entries below agreed", CheckOf(chain).Body);
        var rows = RowsOf(chain, "chain");
        Assert.Equal(Enumerable.Range(1, events.Count).Select(n => n.ToString()), rows.Select(r => r[0]));
        Assert.All(rows, r => Assert.Equal("Verified", r[^1]));
        Assert.Equal(events.Select(e => EvidenceChainDocument.Kind(e.Kind)), rows.Select(r => r[2]!.Split('\n')[0]));

        // The day it happened and the day it was entered, in the agency's zone with the offset in force on each.
        Assert.Matches(@"^11/01/2026 21:30 CST \(UTC-06:00\)\nLATE ENTRY, recorded \d{2}/\d{2}/\d{4} \d{2}:\d{2} C[SD]T \(UTC-0[56]:00\)$", rows[0][1]);
        Assert.Contains("Reason: Entered from the paper form", rows[0][2]);
        Assert.Contains("Witness: Det. Moss, confirmed by entry 2", rows[0][2]);
        Assert.Contains("Of entry 1", rows[1][2]);

        // The move as it was recorded, and what the correction says of it.
        int At(EvidenceCustodyKind kind) => events.ToList().FindIndex(e => e.Kind == kind);
        Assert.Contains($"CORRECTED by entry {At(EvidenceCustodyKind.Corrected) + 1}, which says where it went to", rows[At(EvidenceCustodyKind.Moved)][2]);
        Assert.Contains("MAIN-GEN", rows[At(EvidenceCustodyKind.Moved)][4]);
        Assert.Contains($"Corrects entry {At(EvidenceCustodyKind.Moved) + 1}", rows[At(EvidenceCustodyKind.Corrected)][2]);
        Assert.Contains("MAIN-BULK", rows[At(EvidenceCustodyKind.Corrected)][4]);
        Assert.Contains("SEAL NOT INTACT", rows[At(EvidenceCustodyKind.CheckedIn)][2]);
        var lab = rows.Single(r => r[4]?.Contains("Analyst Kim", StringComparison.Ordinal) == true && r[2]!.StartsWith("Checked out", StringComparison.Ordinal));
        Assert.Equal("Crime laboratory: Analyst Kim (L-55)", lab[4]);
        foreach (var line in new[] { "Purpose: Laboratory analysis", "Due back: 01/15/2099", "Reference: LAB-26-0042" })
            Assert.Contains(line, lab[2]);
        Assert.DoesNotContain(rows, r => Regex.IsMatch(r[2]!, "NOT CONFIRMED|Waiting|not answered"));

        // The values fixed at acceptance and each act that changed them: neither what was only asked for nor its witness's word is one.
        Assert.Equal(["As submitted", "As submitted again", "Fixed at acceptance", "Recounted", "Repackaged or resealed", "Reclassification confirmed"],
            RowsOf(chain, "values").Select(r => r[2]!.Split(", confirmed by")[0]));
        Assert.Equal(["$340.25", "$340.25", "$340.20", "$340.10", "$340.10"], RowsOf(chain, "values").Take(5).Select(r => r[4]));
        Assert.Equal("Safekeeping, Currency, retention class Currency", RowsOf(chain, "values")[^1][^1]);

        // The item, by its report, and the access row and the log name what was printed.
        var tag = (await ItemOfAsync(item)).TagNumber;
        Assert.Equal((tag, $"Incident {number}, item 1", "Safekeeping", "In storage"),
            (Field(chain, "Tag"), Field(chain, "Report"), Field(chain, "Held as"), Field(chain, "Status when printed")));
        Assert.Equal("Example County District Attorney", chain.Header.Recipient);
        var output = Assert.Single(await OutputsAsync());
        Assert.Equal((RecordOutputs.EvidenceChain, (Guid?)item, "Example County District Attorney", Investigator), (output.OutputType, output.SubjectId, output.Recipient, output.ByUserId));
        Assert.Contains(incident, chain.AlsoNames.Select(s => s.RecordId!.Value));
    }

    /// <summary>The check covers codes. What the agency calls one can be changed at any time, and would else change what a verified entry says.</summary>
    [Fact]
    public async Task A_code_whose_word_was_changed_is_printed_with_it_and_a_change_of_the_retention_class_alone_is_said()
    {
        var locations = await SeedAsync();
        var item = await InStorageAsync(locations);
        As(Tech);
        var asked = await Send(new RequestReclassificationCommand(item, EvidenceCustodyReason.Evidence, EvidenceCategories.GeneralEvidence, "Blood was found on it", EvidenceRetentionClasses.Biological));
        As(Sergeant);
        await Send(new ConfirmReclassificationCommand(item, asked.EventId, true, null));
        await ActAsync(Tech, ToLab(item));
        await AtTheConsoleAsync(db => db.PicklistItems.Where(p => p.PicklistType == PicklistTypes.EvidenceExternalParty && p.Value == "CrimeLaboratory")
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Label, "Court")));

        var chain = await PrintChainAsync(Tech, item);
        Assert.Equal(Verified, CheckOf(chain).Heading);
        Assert.Contains("the agency's words for its codes are printed as they are today", CheckOf(chain).Body);
        Assert.Equal("Court (code CrimeLaboratory): Analyst Kim (L-55)", RowsOf(chain, "chain")[^1][4]);
        // The standard word stands alone.
        Assert.Contains("Purpose: Laboratory analysis\n", RowsOf(chain, "chain")[^1][2]);

        Assert.Contains("Held as: Evidence, General evidence, retention class Biological evidence. Before: Evidence, General evidence, retention class General evidence", RowsOf(chain, "chain").Single(r => r[2]!.StartsWith("Reclassification confirmed", StringComparison.Ordinal))[2]);
        Assert.Equal("Evidence, General evidence, retention class Biological evidence", RowsOf(chain, "values")[^1][^1]);
        Assert.Equal("Biological evidence", Field(chain, "Retention class"));
    }

    private static readonly EvidenceCustodyKind[] EvidenceDispositionActs =
    [
        EvidenceCustodyKind.ReleasedToOwner, EvidenceCustodyKind.Destroyed, EvidenceCustodyKind.Sold, EvidenceCustodyKind.Delivered, EvidenceCustodyKind.Converted,
        EvidenceCustodyKind.TransferredPermanently, EvidenceCustodyKind.KeptByParty, EvidenceCustodyKind.WrittenOff, EvidenceCustodyKind.Retained,
    ];

    [Fact]
    public async Task What_is_asked_for_or_half_done_prints_as_waiting_and_an_act_set_aside_as_set_aside()
    {
        var locations = await SeedAsync();
        var item = await InStorageAsync(locations);
        var moved = await ActAsync(Tech, On(EvidenceCustodyKind.Moved, item) with { LocationId = locations["MAIN-BULK"] });
        As(Tech);
        await Send(new CorrectCustodyEventCommand(item, moved.Items[0].EventId, "Never moved"));
        await ActAsync(Tech, On(EvidenceCustodyKind.Recounted, item) with { Values = new EvidenceValuesInput(3, "PaperBag", "S-100"), WitnessUserId = Detective, Reason = "Three, not one" });

        var chain = await PrintChainAsync(Tech, item);
        Assert.Equal(Verified, CheckOf(chain).Heading);
        Assert.Contains("SET ASIDE by entry 4", Entry(chain, 3).Said);
        Assert.Contains("RECORDED, NOT CONFIRMED: it waits for its witness, and changed nothing yet", Entry(chain, 5).Said);
        Assert.Equal(["As submitted", "Fixed at acceptance"], RowsOf(chain, "values").Select(r => r[2]));
        Assert.EndsWith("MAIN-GEN General shelving", Field(chain, "Where it was"), StringComparison.Ordinal);

        // The values of a submission set aside were never the item's.
        var (incident, entry) = await IncidentItemAsync();
        var back = (await TakeInAsync(Intake(incident, entry, locations["MAIN-DROP"]), Investigator)).Id;
        await ActAsync(Tech, On(EvidenceCustodyKind.Rejected, back) with { Reason = "Seal number not on the bag" });
        var again = await ActAsync(Investigator, On(EvidenceCustodyKind.Resubmitted, back) with { LocationId = locations["MAIN-DROP"], Values = new EvidenceValuesInput(2, "PaperBag", "S-101") });
        As(Tech);
        await Send(new CorrectCustodyEventCommand(back, again.Items[0].EventId, "Still with the detective"));
        chain = await PrintChainAsync(Tech, back);
        Assert.Equal(Verified, CheckOf(chain).Heading);
        Assert.Contains("SET ASIDE by entry 4", Entry(chain, 3).Said);
        Assert.Equal(["As submitted"], RowsOf(chain, "values").Select(r => r[2]));

        // Handed to one person and corrected to another, who has yet to receive it.
        var handed = await InStorageAsync(locations);
        var toSergeant = await ActAsync(Tech, On(EvidenceCustodyKind.CheckedOut, handed) with { UserId = Sergeant, PurposeCode = "Court", DueOn = DueOn });
        As(Tech);
        await Send(new CorrectCustodyEventCommand(handed, toSergeant.Items[0].EventId, "It is for the detective", To: new EvidenceEndpointInput(UserId: Detective)));
        chain = await PrintChainAsync(Tech, handed);
        Assert.Contains("CORRECTED by entry 4, which says where it went to\nWaiting to be received", Entry(chain, 3).Said);

        // A witness who was named, and never asked again once the item was sent back.
        (incident, entry) = await IncidentItemAsync();
        var unseen = (await TakeInAsync(Intake(incident, entry, locations["MAIN-DROP"], EvidenceCategories.Currency, values: new EvidenceValuesInput(1, "TamperEvidentBag", "S-9", 20m)) with { WitnessUserId = Detective },
            Investigator)).Id;
        Assert.Contains("Witness: Det. Moss, NOT CONFIRMED by them in any entry below", Entry(await PrintChainAsync(Tech, unseen), 1).Said);
        await ActAsync(Tech, On(EvidenceCustodyKind.Rejected, unseen) with { Reason = "Seal number not on the bag" });
        chain = await PrintChainAsync(Tech, unseen);
        Assert.Contains("Witness: Det. Moss, NOT CONFIRMED by them in any entry below", Entry(chain, 1).Said);
        Assert.DoesNotContain("Waiting for its witness", Entry(chain, 1).Said);
    }

    [Fact]
    public async Task A_chain_leaves_out_a_report_the_printer_may_not_see_and_says_so()
    {
        var locations = await SeedAsync();
        var item = await InStorageAsync(locations);
        var number = await IncidentNumberAsync(item);
        await using (var db = CreateDb())
            await db.EvidenceItems.Where(i => i.Id == item).ExecuteUpdateAsync(s => s.SetProperty(i => i.Notes, "Unprinted note"));
        await RestrictAsync((await ItemOfAsync(item)).OwnerId);

        var chain = await PrintChainAsync(Tech, item);
        const string notShown = "Not shown to the person who printed this";
        Assert.Equal((notShown, notShown), (Field(chain, "Report"), Field(chain, "Description")));
        Assert.Contains(chain.NotIncluded, n => n.StartsWith("The report the item was taken in on", StringComparison.Ordinal));
        Assert.DoesNotContain(number, System.Text.Json.JsonSerializer.Serialize(chain.Sections.SelectMany(s => s.Blocks).Select(b => (object)b)), StringComparison.Ordinal);
        Assert.Empty(chain.AlsoNames);
        Assert.Equal(Verified, CheckOf(chain).Heading);
        // The note is not printed, and the paper says that there is one.
        Assert.Contains("The property room's note on the item, which is no part of its chain", chain.NotIncluded);
        Assert.DoesNotContain("Unprinted", System.Text.Json.JsonSerializer.Serialize(chain.Sections.SelectMany(s => s.Blocks).Select(b => (object)b).Append(chain.NotIncluded)), StringComparison.Ordinal);

        // Neither one who sees neither, nor one without the permissions, nor another agency's item: nothing is printed.
        await Assert.ThrowsAsync<InvalidOperationException>(() => PrintChainAsync(Detective, item));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => PrintChainAsync(Dispatcher, item));
        await Assert.ThrowsAsync<InvalidOperationException>(() => PrintChainAsync(Tech, Guid.NewGuid()));
        Assert.Single(await OutputsAsync());
    }

    [Fact]
    public async Task A_chain_is_printed_no_further_than_the_print_permissions_scope()
    {
        var locations = await SeedAsync();
        var item = await InStorageAsync(locations);
        async Task<RecordReport> WithOwnPrintsAsync(Guid by)
        {
            ActAs(by, AgencyA);
            ActWith(RolePermissions.For(RoleNames.EvidenceTechnician), new Dictionary<string, PermissionScope> { [Permissions.RecordsPrint] = PermissionScope.Own });
            return await Send(new PrintEvidenceChainCommand(item));
        }

        // A custodian reads every item of the room, and may print their own records only.
        await Assert.ThrowsAsync<EvidencePrintScopeException>(() => WithOwnPrintsAsync(Tech2));
        Assert.Empty(await OutputsAsync());
        Assert.Equal(Verified, CheckOf(await PrintChainAsync(Tech2, item)).Heading);
    }

    [Fact]
    public async Task What_a_description_took_from_a_vehicle_record_is_printed_only_for_a_reader_of_vehicles()
    {
        var locations = await SeedAsync();
        var item = await InStorageAsync(locations);
        await AtTheConsoleAsync(db => db.EvidenceItems.Where(i => i.Id == item).ExecuteUpdateAsync(s => s
            .SetProperty(i => i.IntakeCopy.TakenFromVehicle, true).SetProperty(i => i.IntakeCopy.Make, "Zorbo").SetProperty(i => i.IntakeCopy.Model, "Quicksilver")
            .SetProperty(i => i.IntakeCopy.Color, "Vermilion").SetProperty(i => i.IntakeCopy.SerialNumberState, PropertySerialStates.Known)
            .SetProperty(i => i.IntakeCopy.SerialNumberAsMarked, "1ZVFT80N475211367")));

        foreach (var reads in new[] { true, false })
        {
            ActAs(Tech, AgencyA);
            ActWith(RolePermissions.For(RoleNames.EvidenceTechnician).Except([Permissions.VehicleRead]).Concat(reads ? [Permissions.VehicleRead] : []).ToHashSet());
            var chain = await Send(new PrintEvidenceChainCommand(item));
            var words = System.Text.Json.JsonSerializer.Serialize(chain.Sections.SelectMany(s => s.Blocks).Select(b => (object)b));
            foreach (var word in new[] { "Zorbo", "Quicksilver", "Vermilion", "1ZVFT80N475211367" })
                Assert.Equal(reads, words.Contains(word, StringComparison.Ordinal));
            Assert.Equal(reads ? "1ZVFT80N475211367" : "Not shown to the person who printed this", Field(chain, "Serial number"));
            Assert.Equal(!reads, chain.NotIncluded.Contains("The vehicle's make, model, color and numbers (no permission)"));
        }
    }

    [Fact]
    public async Task A_count_is_printed_whether_it_found_the_item_or_not_and_an_audit_only_for_an_auditor()
    {
        var locations = await SeedAsync();
        var item = await InStorageAsync(locations);
        foreach (var scan in new[] { true, false })
        {
            As(Tech);
            var count = await Send(new OpenEvidenceInventoryCommand(EvidenceInventoryKind.Inventory, locations["MAIN-GEN"]));
            if (scan)
                await Send(new RecordInventoryScansCommand(count.Id, locations["MAIN-GEN"], [(await ItemOfAsync(item)).TagNumber]));
            await Send(new CompleteEvidenceInventoryCommand(count.Id));
        }
        // An audit, by somebody with no part in the room.
        void AsAuditor()
        {
            ActAs(Dispatcher, AgencyA);
            ActWith(new HashSet<string> { Permissions.EvidenceRead, Permissions.EvidenceAudit, Permissions.RecordsPrint });
        }
        AsAuditor();
        var audit = await Send(new OpenEvidenceInventoryCommand(EvidenceInventoryKind.Audit, locations["MAIN-GEN"]));
        await Send(new RecordInventoryScansCommand(audit.Id, locations["MAIN-GEN"], [(await ItemOfAsync(item)).TagNumber]));
        await Send(new CompleteEvidenceInventoryCommand(audit.Id));
        // One nobody completed says nothing, and the paper says that it does not list one.
        As(Tech);
        await Send(new OpenEvidenceInventoryCommand(EvidenceInventoryKind.Inventory, locations["MAIN-GEN"]));

        const string audits = "Audits (no permission)";
        var chain = await PrintChainAsync(Tech, item);
        Assert.Equal(["Found where it was expected", "NOT FOUND"], RowsOf(chain, "counts").Select(r => r[^1]));
        Assert.All(RowsOf(chain, "counts"), r => Assert.StartsWith("Inventory ", r[0], StringComparison.Ordinal));
        Assert.Contains(audits, chain.NotIncluded);
        Assert.Contains("not one that is still open or was called off", BlockOf<ReportNote>(chain, "counts").Text);

        AsAuditor();
        chain = await Send(new PrintEvidenceChainCommand(item));
        Assert.Equal(["Inventory", "Inventory", "Audit"], RowsOf(chain, "counts").Select(r => r[0]!.Split(' ')[0]));
        Assert.DoesNotContain(audits, chain.NotIncluded);
        Assert.Contains(audit.Id, chain.AlsoNames.Select(s => s.RecordId!.Value));

        // Who took the item in prints it within their own scope, and is told that inventories are left out too.
        ActAs(Investigator, AgencyA);
        ActWith(new HashSet<string> { Permissions.EvidenceRead, Permissions.RecordsPrint }, new Dictionary<string, PermissionScope> { [Permissions.EvidenceRead] = PermissionScope.Own });
        chain = await Send(new PrintEvidenceChainCommand(item));
        Assert.Empty(RowsOf(chain, "counts"));
        Assert.Contains("Inventories the printing person had no part in (no permission)", chain.NotIncluded);
    }

    // ---- What the check finds ----

    /// <summary>Changes the records database as somebody at its console could: past the application and its audit.</summary>
    private async Task AtTheConsoleAsync(Func<AppDbContext, Task<int>> change)
    {
        await using var db = CreateDb();
        Assert.True(await change(db) > 0);
    }

    private async Task<RecordReport> FailedAsync(Guid item, params string[] said)
    {
        var chain = await PrintChainAsync(Tech, item);
        Assert.Equal(NotVerified, CheckOf(chain).Heading);
        foreach (var words in said)
            Assert.True(CheckOf(chain).Body.Contains(words, StringComparison.Ordinal), $"\"{words}\" is not in:\n{CheckOf(chain).Body}");
        return chain;
    }

    [Fact]
    public async Task An_altered_event_or_item_an_event_gone_and_an_altered_entry_each_fail_the_check_and_the_paper_says_which()
    {
        var locations = await SeedAsync();
        async Task<Guid> MovedAsync()
        {
            var item = await InStorageAsync(locations);
            await ActAsync(Tech, On(EvidenceCustodyKind.Moved, item) with { LocationId = locations["MAIN-BULK"] });
            await ActAsync(Tech, On(EvidenceCustodyKind.Moved, item) with { LocationId = locations["MAIN-GEN"] });
            return item;
        }

        // An event altered: only it fails.
        var altered = await MovedAsync();
        await AtTheConsoleAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE EvidenceCustodyEvents SET ToLocationPath = 'Elsewhere' WHERE EvidenceItemId = {0} AND Sequence = 3", altered));
        var chain = await FailedAsync(altered, "This chain of custody does not agree with the audit trail:\n- Entry 3 (Moved, recorded ", ") is not as the audit trail recorded it.");
        Assert.Equal(["Verified", "Verified", "FAILED: differs from the audit trail", "Verified"], RowsOf(chain, "chain").Select(r => r[^1]));

        // The last event gone: the trail still has it, and the item is where no entry put it.
        var gone = await MovedAsync();
        await AtTheConsoleAsync(db => db.Database.ExecuteSqlRawAsync("DELETE FROM EvidenceCustodyEvents WHERE EvidenceItemId = {0} AND Sequence = 4", gone));
        chain = await FailedAsync(gone, "- The audit trail recorded an entry that is not below: entry 4, Moved, ", "- The item's own record of its values, or of where it is and who has it, is not what its chain says.");
        Assert.Equal(3, RowsOf(chain, "chain").Count);

        // One before the last gone: the chain cannot be followed over the gap, and where the item is now is only the item's word.
        var broken = await MovedAsync();
        await AtTheConsoleAsync(db => db.Database.ExecuteSqlRawAsync("DELETE FROM EvidenceCustodyEvents WHERE EvidenceItemId = {0} AND Sequence = 3", broken));
        chain = await FailedAsync(broken, "- The audit trail recorded an entry that is not below: entry 3, Moved, ", "- The entries cannot be followed as far as entry 4: ",
            "where it is and who has it is then the item's own record, which no chain bears out.");
        Assert.EndsWith("MAIN-GEN General shelving", Field(chain, "Where it was"), StringComparison.Ordinal);

        // What only the item says, its tag here, is what the check of its first entry covers.
        var retagged = await MovedAsync();
        await AtTheConsoleAsync(db => db.EvidenceItems.Where(i => i.Id == retagged).ExecuteUpdateAsync(s => s.SetProperty(i => i.TagNumber, "EV-1999-000001")));
        await FailedAsync(retagged, "- Entry 1 (Submitted, recorded ", "It covers the item's tag, its report and its description at intake as well.");

        // The values the item says it has now.
        var recounted = await MovedAsync();
        await AtTheConsoleAsync(db => db.EvidenceItems.Where(i => i.Id == recounted).ExecuteUpdateAsync(s => s.SetProperty(i => i.Quantity, 9)));
        chain = await FailedAsync(recounted, "No entry below was found to differ from the audit trail, but the chain of custody does not hold together:\n- The item's own record of its values");
        Assert.All(RowsOf(chain, "chain"), r => Assert.Equal("Verified", r[^1]));

        // The audit trail's own entry altered, to agree with nothing or with what was done to the event: neither is believed.
        var covered = await MovedAsync();
        await AtTheConsoleAsync(db => db.AuditLogReadModels.IgnoreQueryFilters().Where(r => r.AggregateId == covered && r.Payload!.Contains("\"Sequence\":2"))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.UserDisplayName, "Someone else")));
        chain = await FailedAsync(covered, "- The audit trail's record of entry 2 was altered, so the entry cannot be vouched for.");
        Assert.Equal("FAILED: its audit record was altered", Entry(chain, 2).Check);

        // Or gone, with its event left.
        var unrecorded = await MovedAsync();
        await AtTheConsoleAsync(db => db.AuditLogReadModels.IgnoreQueryFilters().Where(r => r.AggregateId == unrecorded && r.Payload!.Contains("\"Sequence\":2")).ExecuteDeleteAsync());
        chain = await FailedAsync(unrecorded, "- Entry 2 (Accepted into storage, recorded ", ") has no record in the audit trail.");
        Assert.Equal("FAILED: no audit record", Entry(chain, 2).Check);
    }

    [Fact]
    public async Task An_event_moved_to_another_item_fails_the_chain_of_both()
    {
        var locations = await SeedAsync();
        var (from, to) = (await InStorageAsync(locations), await InStorageAsync(locations));
        await ActAsync(Tech, On(EvidenceCustodyKind.Moved, from) with { LocationId = locations["MAIN-BULK"] });
        await AtTheConsoleAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE EvidenceCustodyEvents SET EvidenceItemId = {1} WHERE EvidenceItemId = {0} AND Sequence = 3", from, to));

        await FailedAsync(from, "- The audit trail recorded an entry that is not below: entry 3, Moved, ");
        await FailedAsync(to, "- Entry 3 (Moved, recorded ", ") has no record in the audit trail.");
    }

    /// <summary>
    /// The last act and its record in the trail both gone, and the item put back to before it: nothing is left to compare. The place its record had
    /// in the log is what the trail's own check finds, and until that is settled no chain of the agency is called verified.
    /// </summary>
    [Fact]
    public async Task An_act_removed_with_its_record_is_for_the_trails_own_check_and_nothing_is_verified_while_that_is_open()
    {
        var locations = await SeedAsync();
        var (robbed, other) = (await InStorageAsync(locations), await InStorageAsync(locations));
        Assert.Contains("No completed run of that check can be shown.", CheckOf(await PrintChainAsync(Tech, robbed)).Body);

        await AtTheConsoleAsync(async db => 1 + await db.Database.ExecuteSqlRawAsync("CREATE TABLE Kept AS SELECT * FROM EvidenceItems WHERE Id = {0}", robbed));
        await ActAsync(Tech, On(EvidenceCustodyKind.Moved, robbed) with { LocationId = locations["MAIN-BULK"] });
        // An act after it, so that its record's place is inside the log.
        await ActAsync(Tech, On(EvidenceCustodyKind.Moved, other) with { LocationId = locations["MAIN-BULK"] });
        await _keys.SealAsync(CreateDb, verify: true);
        var body = CheckOf(await PrintChainAsync(Tech, robbed)).Body;
        const string time = @"\d{2}/\d{2}/\d{4} \d{2}:\d{2} C[SD]T \(UTC-0[56]:00\)";
        Assert.Matches($@"It last ran {time}, last read the whole log {time}, and has nothing open in the log that holds this item's records\.", body);
        Assert.DoesNotContain("found something in that log before", body);
        // When it read the log whole is believed only as the application wrote it.
        foreach (var hours in new[] { 1, -1 })
        {
            await _keys.InAccountsAsync(async db =>
            {
                foreach (var read in await db.AuditChainVerifications.ToListAsync())
                    db.Entry(read).Property(v => v.FullVerifiedUtc).CurrentValue = read.FullVerifiedUtc.AddHours(hours);
                await db.SaveChangesAsync();
            });
            Assert.Equal(hours > 0, CheckOf(await PrintChainAsync(Tech, robbed)).Body!.Contains(", has no reading of the whole log to show, and has nothing open", StringComparison.Ordinal));
        }

        await AtTheConsoleAsync(db => db.Database.ExecuteSqlRawAsync("DELETE FROM EvidenceCustodyEvents WHERE EvidenceItemId = {0} AND Sequence = 3", robbed));
        await AtTheConsoleAsync(db => db.AuditLogReadModels.IgnoreQueryFilters().Where(r => r.AggregateId == robbed && r.Payload!.Contains("\"Sequence\":3")).ExecuteDeleteAsync());
        await AtTheConsoleAsync(async db =>
        {
            var columns = string.Join(", ", (await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('Kept')").ToListAsync()).Select(c => $"\"{c}\""));
            return await db.Database.ExecuteSqlRawAsync($"UPDATE EvidenceItems SET ({columns}) = (SELECT {columns} FROM Kept) WHERE Id = {{0}}", robbed);
        });
        // Until the trail's check runs again the paper says when it last did.
        Assert.Equal(Verified, CheckOf(await PrintChainAsync(Tech, robbed)).Heading);

        await _keys.SealAsync(CreateDb, verify: true);
        foreach (var item in new[] { robbed, other })
        {
            var chain = await PrintChainAsync(Tech, item);
            Assert.Equal("Could not be checked in full", CheckOf(chain).Heading);
            Assert.StartsWith("Nothing was found wrong with the entries below.\nThe audit trail's own check found something in the log that holds this item's records that is not settled yet.", CheckOf(chain).Body);
            Assert.All(RowsOf(chain, "chain"), r => Assert.Equal("Verified", r[^1]));
        }

        // Settled, but only by the application: a record of it changed at the database's console settles nothing.
        await _keys.InAccountsAsync(db => db.AuditChainBreaks.ExecuteUpdateAsync(s => s.SetProperty(b => b.AcknowledgedUtc, DateTime.UtcNow)));
        Assert.Equal("Could not be checked in full", CheckOf(await PrintChainAsync(Tech, other)).Heading);
        await _keys.InAccountsAsync(async db =>
        {
            var key = await _keys.AuditRing.CurrentAsync(CancellationToken.None);
            foreach (var found in await db.AuditChainBreaks.ToListAsync())
                found.Acknowledge(Tech, "Looked into.", DateTime.UtcNow, key);
            await db.SaveChangesAsync();
        });
        // Settled is somebody's word for it: the paper says that there was something and who called it settled, as what is gone is still gone.
        async Task SaysAsync(Guid item, string said)
        {
            var check = CheckOf(await PrintChainAsync(Tech, item));
            Assert.Equal(Verified, check.Heading);
            Assert.True(Regex.IsMatch(check.Body, said), $"{said}\ndoes not match:\n{check.Body}");
        }
        foreach (var item in new[] { robbed, other })
            await SaysAsync(item, $@"It has found something in that log before: 1 finding, first made {time}\. A person accepted it as known, the last time {time}\. That puts nothing back: "
                + "what was found may still be so. Whether any of it had to do with this item is not said by the check made here.");

        // And of an epoch before this one, which nobody accepted.
        await _keys.InAccountsAsync(async db =>
        {
            var key = await _keys.AuditRing.CurrentAsync(CancellationToken.None);
            db.AuditChainBreaks.Add(AuditChainBreak.Detected(AuditChains.For(AuditCategories.Change, JurisdictionId, null), 0, 1, AuditBreakKinds.MissingRows, null, DateTime.UtcNow, key));
            await db.SaveChangesAsync();
        });
        await SaysAsync(other, $@"before: 2 findings, the latest first made {time}\. A person accepted 1 of them as known, .* 1 of them is from before that check was begun again, and nobody accepted it\. Whether");
    }

    /// <summary>
    /// "Could not be checked" is no way out for whoever alters an act: a record sealed since the keys were lost names keys that can be read, and a
    /// custody key nobody has is believed only of a record that checks out.
    /// </summary>
    [Fact]
    public async Task An_altered_act_whose_record_is_made_to_name_a_key_nobody_can_read_fails()
    {
        var locations = await SeedAsync();
        var before = await InStorageAsync(locations);
        await _keys.SealAsync(CreateDb);
        var lost = (await _keys.AuditRing.CurrentAsync(CancellationToken.None)).Id;
        var lostCustody = (await _keys.Ring.CurrentAsync(CancellationToken.None)).Id;
        _keys.LoseDataProtectionKeys();
        await _keys.SealAsync(CreateDb);
        var (seal, custody) = (await InStorageAsync(locations), await InStorageAsync(locations));
        await _keys.SealAsync(CreateDb);

        async Task AlterAsync(Guid item, Func<AuditLogReadModel, string> payload, bool unseal, DateTime? writtenAt = null)
        {
            await AtTheConsoleAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE EvidenceCustodyEvents SET ToLocationPath = 'Elsewhere' WHERE EvidenceItemId = {0} AND Sequence = 2", item));
            await AtTheConsoleAsync(async db =>
            {
                var id = await db.AuditLogReadModels.IgnoreQueryFilters().Where(r => r.AggregateId == item && r.Payload!.Contains("\"Sequence\":2")).Select(r => r.Id).SingleAsync();
                if (writtenAt is { } then)
                    await db.AuditLogReadModels.IgnoreQueryFilters().Where(r => r.Id == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.OccurredOnUtc, then));
                var row = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.Id == id);
                row.ScrubPayload(_ => payload(row));
                var digest = AuditCanonical.Sha256(AuditCanonical.Content(row, await db.Set<AuditEntrySubjectReadModel>().AsNoTracking().Where(s => s.AuditEntryId == row.Id).OrderBy(s => s.Ordinal).ToListAsync()));
                var changed = await db.AuditLogReadModels.IgnoreQueryFilters().Where(r => r.Id == row.Id).ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Payload, row.Payload).SetProperty(r => r.ContentDigest, digest).SetProperty(r => r.RowMacKeyId, lost).SetProperty(r => r.HashKeyId, lost));
                return unseal
                    ? await db.AuditLogReadModels.IgnoreQueryFilters().Where(r => r.Id == row.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.ChainId, (string?)null)
                        .SetProperty(r => r.ChainSequence, (long?)null).SetProperty(r => r.PreviousHash, (string?)null).SetProperty(r => r.Hash, (string?)null).SetProperty(r => r.HashKeyId, (Guid?)null))
                    : changed;
            });
        }

        await AlterAsync(seal, row => row.Payload, unseal: false);
        await FailedAsync(seal, "- The audit trail's record of entry 2 was altered, so the entry cannot be vouched for.");
        Assert.Equal("Verified", Entry(await PrintChainAsync(Tech, seal), 1).Check);
        await AlterAsync(custody, row => CustodyDigest.WithStamp(row.Payload, CustodyDigest.Read(row.Payload)! with { KeyId = Guid.NewGuid() }), unseal: true);
        await FailedAsync(custody, "- The audit trail's record of entry 2 was altered, so the entry cannot be vouched for.");

        // Both keys the lost ones, out of its place in the log and even as if it were written before they were lost: an act before it was not. The
        // same once the sealer, which could not check it, has it in the log again, and once a person accepted what the check found of it.
        var (unplaced, backdated) = (await InStorageAsync(locations), await InStorageAsync(locations));
        await _keys.SealAsync(CreateDb);
        var longAgo = DateTime.UtcNow.AddDays(-2);
        foreach (var item in new[] { unplaced, backdated })
        {
            await AlterAsync(item, row => CustodyDigest.WithStamp(row.Payload, CustodyDigest.Read(row.Payload)! with { KeyId = lostCustody }), unseal: true, writtenAt: item == backdated ? longAgo : null);
            if (item == backdated)
                await AtTheConsoleAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE EvidenceCustodyEvents SET RecordedAtUtc = {1} WHERE EvidenceItemId = {0} AND Sequence = 2", item, longAgo));
            await FailedAsync(item, "- The audit trail's record of entry 2 was altered, so the entry cannot be vouched for.");
        }
        await _keys.SealAsync(CreateDb, verify: true);
        await _keys.InAccountsAsync(async db =>
        {
            var key = await _keys.AuditRing.CurrentAsync(CancellationToken.None);
            foreach (var found in await db.AuditChainBreaks.ToListAsync())
                found.Acknowledge(Tech, "Looked into.", DateTime.UtcNow, key);
            await db.SaveChangesAsync();
        });
        foreach (var item in new[] { unplaced, backdated })
            await FailedAsync(item, "- The audit trail's record of entry 2 was altered, so the entry cannot be vouched for.");

        // What was sealed before the keys were lost is no failure.
        var chain = await PrintChainAsync(Tech, before);
        Assert.Equal("Could not be checked", CheckOf(chain).Heading);
    }

    // ---- What cannot be checked ----

    [Fact]
    public async Task An_entry_whose_key_is_lost_or_whose_record_was_emptied_could_not_be_checked_which_is_no_failure()
    {
        var locations = await SeedAsync();
        var (emptied, item) = (await InStorageAsync(locations), await InStorageAsync(locations));

        // One entry's record emptied as a court's order has it done: the paper does not say why it cannot be read.
        Guid second;
        await using (var db = CreateDb())
        {
            second = await db.EvidenceCustodyEvents.Where(e => e.EvidenceItemId == emptied && e.Sequence == 2).Select(e => e.Id).SingleAsync();
            await using var transaction = await db.Database.BeginTransactionAsync();
            Assert.NotEmpty(await new AuditTombstoner(TimeProvider.System).ReplaceAsync(db,
                new AuditTombstoneRequest(JurisdictionId) { Removed = new Dictionary<Guid, Guid> { [second] = Guid.NewGuid() } }, CancellationToken.None));
            await transaction.CommitAsync();
        }
        var chain = await PrintChainAsync(Tech, emptied);
        Assert.Equal("Could not be checked in full", CheckOf(chain).Heading);
        Assert.StartsWith("Nothing was found wrong with the other entry below.\nEntry 2 could not be checked: a key or a record that the check needs cannot be read now. Whether it was changed is not known.\n",
            CheckOf(chain).Body);
        Assert.Equal(["Verified", "Could not be checked"], RowsOf(chain, "chain").Select(r => r[^1]));

        // With its event gone too there is nothing for the emptied record to answer to: it is found, and which it was is not known, only when it was written.
        await AtTheConsoleAsync(db => db.Database.ExecuteSqlRawAsync("DELETE FROM EvidenceCustodyEvents WHERE Id = {0}", second));
        await FailedAsync(emptied, "- The audit trail recorded an entry that is not below: its record written ");

        // The keys of this installation lost: nothing can be verified, and nothing is called altered.
        _keys.LoseDataProtectionKeys();
        chain = await PrintChainAsync(Tech, item);
        Assert.Equal("Could not be checked", CheckOf(chain).Heading);
        Assert.StartsWith("No entry below could be compared with its record in the audit trail.\nEntries 1 and 2 could not be checked", CheckOf(chain).Body);
        // What needs no key is still compared.
        await AtTheConsoleAsync(db => db.EvidenceItems.Where(i => i.Id == item).ExecuteUpdateAsync(s => s.SetProperty(i => i.Quantity, 9)));
        await FailedAsync(item, "- The item's own record of its values", "Entries 1 and 2 could not be checked");
    }
}
