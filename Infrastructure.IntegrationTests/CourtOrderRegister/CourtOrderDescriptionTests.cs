using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.History;
using Modules.Records.Application.Names.Commands.RecordNameDescriptors;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// What an order does with the height, weight, hair, eyes and skin in the history of a name record (roadmap 1.29, PR 2b-1): in a mistaken identity each is decided by itself
/// and can go to whoever takes the person's place, and what was copied of the old list goes with the value it can repeat.
/// </summary>
public sealed class CourtOrderDescriptionTests : CourtOrderRestoreHarness
{
    private static readonly DateTime Day = DateTime.UtcNow.Date.AddDays(-30);
    private static readonly string OnDay = Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private Task DescribeAsync(Guid nameId, int? height, int? weight, string type, Guid report) =>
        Send(new RecordNameDescriptorsCommand(nameId, Day, height, weight, null, null, null, type, report));

    private async Task<(Record Arrest, Guid Real, Guid Third)> BesideAsync()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        return (r, await RealAsync(), await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3)));
    }

    private async Task<List<IndexFact>> FactsOfAsync(Guid nameId)
    {
        await using var db = CreateDb();
        return await db.IndexFacts.AsNoTracking().OfDescriptions().Where(f => f.SubjectId == nameId).OrderBy(f => f.Field).ThenBy(f => f.RecordedAtUtc).ToListAsync();
    }

    private async Task<List<Guid>> OldRowsOfAsync(Guid nameId)
    {
        await using var db = CreateDb();
        return await db.Names.Where(n => n.Id == nameId).SelectMany(n => n.DescriptorHistory).Select(e => e.Id).ToListAsync();
    }

    private async Task<(Guid Order, Guid Line)> OrderAsync(Record arrest, Guid? real)
    {
        var order = await MistakenAsync();
        return (order, await LineAsync(order, arrest.ArrestId, arrest.NameId, real));
    }

    [Fact]
    public async Task What_the_arrest_gave_goes_to_whoever_was_arrested_beside_what_their_record_has_shown_since_it_was_made()
    {
        var (r, real, third) = await BesideAsync();
        await using (var db = CreateDb())
            await db.Names.Where(n => n.Id == real).ExecuteUpdateAsync(s => s.SetProperty(n => n.HeightInches, 70)); // since it was made: no past value says it
        await DescribeAsync(third, 71, 180, InvolvementOwnerTypes.Arrest, r.ArrestId);
        var (order, line) = await OrderAsync(r, real);
        var rows = (await RowsAsync(order, line)).Rows;
        Assert.Equal([(CourtOrderLineRowKinds.Descriptor, $"Height: 5 ft 11 in on {OnDay}"), (CourtOrderLineRowKinds.Descriptor, $"Weight: 180 lb on {OnDay}")],
            rows.Select(d => (d.Kind, d.Text)));
        await DecideAsync(order, line, [.. rows.Select(d => (d.RowId, CourtOrders.MoveRow))]);
        await ConfirmAsync(order);
        BackUp();

        await CarryOutAsync(order);
        await IsTheirsAsync();

        // After a restore as well, and once.
        await RestoreAsync();
        Assert.Equal(2, (await FactsOfAsync(third)).Count);
        Assert.Equal(1, (await CheckAsync()).RemovedAgain);
        await IsTheirsAsync();

        async Task IsTheirsAsync()
        {
            Assert.Empty(await FactsOfAsync(third));
            var theirs = await FactsOfAsync(real);
            // Their record never showed what the arrest said until now. What it does show of a height is said before another value stands beside it, and as newer: it was made
            // since. Of a weight it says nothing else, so it shows that one.
            Assert.Equal([("height", "70", null, IndexFactKinds.First, true), ("height", "71", r.ArrestId, IndexFactKinds.Filled, false), ("weight", "180", r.ArrestId, IndexFactKinds.Filled, false)],
                theirs.Select(f => (f.Field, f.Value!, f.SourceOwnerId, f.Kind, f.ShownFromUtc is not null)));
            Assert.DoesNotContain(theirs, f => rows.Any(d => d.RowId == f.Id));
            await using var db = CreateDb();
            var name = await db.Names.SingleAsync(n => n.Id == real);
            Assert.Equal((70, 180, name.CreatedAt), (name.HeightInches, name.WeightLbs, theirs[0].RecordedAtUtc));
        }
    }

    [Fact]
    public async Task What_the_arrest_gave_the_other_as_well_is_said_once_and_what_another_report_gave_is_no_reason_to_leave_it_out()
    {
        var (r, real, third) = await BesideAsync();
        var report = await CreateIncidentAsync();
        await DescribeAsync(real, 71, null, InvolvementOwnerTypes.Arrest, r.ArrestId);
        await DescribeAsync(real, null, 180, InvolvementOwnerTypes.Incident, report);
        await DescribeAsync(third, 71, 180, InvolvementOwnerTypes.Arrest, r.ArrestId);
        var (order, line) = await OrderAsync(r, real);
        var rows = (await RowsAsync(order, line)).Rows;
        await DecideAsync(order, line, [.. rows.Select(d => (d.RowId, d.NameId == third ? CourtOrders.MoveRow : CourtOrders.KeepRow))]);
        await ConfirmAsync(order);

        await CarryOutAsync(order);

        Assert.Equal([("height", "71", r.ArrestId), ("weight", "180", r.ArrestId), ("weight", "180", report)],
            (await FactsOfAsync(real)).Select(f => (f.Field, f.Value!, f.SourceOwnerId!.Value)).OrderBy(f => f.Item1).ThenBy(f => f.Item3 == report));
    }

    [Fact]
    public async Task What_a_merge_brought_of_it_to_another_record_is_kept_there_or_goes()
    {
        var (r, real, third) = await BesideAsync();
        var retired = await CreateNameAsync("Harbingr", "Odalys", new DateTime(1971, 2, 3));
        await DescribeAsync(retired, 71, null, InvolvementOwnerTypes.Arrest, r.ArrestId);
        await Send(new MergeNamesCommand(third, retired, [NameMergeFields.HeightInches], "Same person: fingerprints match"));
        await DeliverOutboxAsync();
        var (order, line) = await OrderAsync(r, real);

        var rows = (await RowsAsync(order, line)).Rows.ToDictionary(d => d.NameId);

        Assert.Equal((CourtOrderLineRowKinds.Descriptor, CourtOrderLineRowKinds.PastValue), (rows[retired].Kind, rows[third].Kind));
        Assert.All(rows.Values, d => Assert.Equal($"Height: 5 ft 11 in on {OnDay}", d.Text));
        Assert.Equal([CourtOrders.KeepRow, CourtOrders.DeleteRow], rows[third].AllowedDecisions);
        Assert.Contains(CourtOrders.MoveRow, rows[retired].AllowedDecisions);
    }

    /// <summary>A later row of the old list holds the height that the removed arrest gave: copied at the next start, it would be the later report's.</summary>
    [Fact]
    public async Task A_record_that_loses_a_description_loses_its_whole_old_list_and_no_other_record_does()
    {
        var (r, real, third) = await BesideAsync();
        var (report, now) = (await CreateIncidentAsync(), DateTime.UtcNow);
        await PlantOldDescriptionAsync(third, Day, now.AddHours(-2), new(71, null, null, null, null), new SourceReport(InvolvementOwnerTypes.Arrest, r.ArrestId));
        foreach (var name in new[] { third, real })
            await PlantOldDescriptionAsync(name, Day.AddDays(1), now.AddHours(-1), new(71, 190, null, null, null), new SourceReport(InvolvementOwnerTypes.Incident, report));
        Assert.Equal(4, await CopyOldDescriptionsAsync());

        var order = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Assert.Empty((await TextsAsync(order)).Texts); // the other report loses nothing of its own, so nobody has to read it
        await CarryOutAsync(order);

        Assert.Empty(await OldRowsOfAsync(third));
        Assert.Single(await OldRowsOfAsync(real));
        Assert.Equal([("weight", "190", (Guid?)report)], (await FactsOfAsync(third)).Select(f => (f.Field, f.Value!, f.SourceOwnerId)));
    }

    [Fact]
    public async Task The_old_rows_of_a_mistaken_identitys_record_go_whatever_is_decided_of_its_values()
    {
        var (r, real, third) = await BesideAsync();
        await PlantOldDescriptionAsync(third, Day, DateTime.UtcNow.AddHours(-1), new(71, null, null, null, null), new SourceReport(InvolvementOwnerTypes.Arrest, r.ArrestId));
        Assert.Equal(1, await CopyOldDescriptionsAsync());
        var (order, line) = await OrderAsync(r, real);
        await DecideAsync(order, line, (Assert.Single((await RowsAsync(order, line)).Rows).RowId, CourtOrders.KeepRow)); // the old row is nobody's to decide
        await ConfirmAsync(order);

        await CarryOutAsync(order);

        Assert.Empty(await OldRowsOfAsync(third));
        Assert.Equal("71", Assert.Single(await FactsOfAsync(third)).Value);
    }

    /// <summary>What the other person's record shows is written as its first value beside what it is given: with its old list not copied, that would be another report's.</summary>
    [Fact]
    public async Task What_the_arrest_gave_waits_for_the_copy_of_the_list_of_whoever_gets_it()
    {
        var (r, real, third) = await BesideAsync();
        var report = await CreateIncidentAsync();
        await PlantOldDescriptionAsync(real, Day, DateTime.UtcNow.AddHours(-1), new(70, null, null, null, null), new SourceReport(InvolvementOwnerTypes.Incident, report));
        await using (var db = CreateDb())
            await db.Names.Where(n => n.Id == real).ExecuteUpdateAsync(s => s.SetProperty(n => n.HeightInches, 70));
        await DescribeAsync(third, 71, null, InvolvementOwnerTypes.Arrest, r.ArrestId);
        var (order, line) = await OrderAsync(r, real);
        await DecideAsync(order, line, (Assert.Single((await RowsAsync(order, line)).Rows).RowId, CourtOrders.MoveRow));
        await ConfirmAsync(order);

        Assert.Contains(CourtOrderRemoval.DescriptionsNotCopied, (await RefusedAsync(order)).Message, StringComparison.Ordinal);

        Assert.Equal(1, await CopyOldDescriptionsAsync());
        await CarryOutAsync(order);
        Assert.Equal([("70", (Guid?)report), ("71", r.ArrestId)], (await FactsOfAsync(real)).Select(f => (f.Value!, f.SourceOwnerId)));
    }

    /// <summary>The name's own change, old value and new, is in the entry of the description, which names the report: so it is emptied with it.</summary>
    [Fact]
    public async Task The_audit_log_keeps_no_value_that_the_expunged_arrest_gave()
    {
        var (r, _, third) = await BesideAsync();
        var red = await RoleAsync(PicklistTypes.HairColor, "RED");
        await Send(new RecordNameDescriptorsCommand(third, Day, null, null, red, null, null, InvolvementOwnerTypes.Arrest, r.ArrestId));
        await DeliverOutboxAsync();
        Assert.NotEmpty(await SayingAsync());

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId)));

        Assert.Empty(await SayingAsync());

        async Task<List<string>> SayingAsync()
        {
            await using var db = CreateDb();
            return await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.Payload.Contains(red.ToString()) && a.EventType.StartsWith("Name")).Select(a => a.EventType + " " + a.Payload).ToListAsync();
        }
    }
}
