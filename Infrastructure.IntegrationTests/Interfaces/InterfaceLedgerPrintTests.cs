using System.Text.Json;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// The print of what was sent and held back (roadmap 1G.0 PR 14b, D33): the lines the page would show the same person, never what a message said, and a log
/// that tells its readers no more of a court order than the page's own row does.
/// </summary>
public sealed class InterfaceLedgerPrintTests : InterfaceDeliveryHarness
{
    private void AsCustodian() => ActWith(new HashSet<string>(Permissions.Agency));

    /// <summary>Reads the ledger and neither carries orders out nor reads the register.</summary>
    private void AsAuditor() => ActWith(new HashSet<string> { Permissions.InterfaceAudit, Permissions.InterfaceRead, Permissions.ArrestRead });

    private static ReportTable Lines(RecordReport paper) => (ReportTable)paper.Sections.Single(s => s.Code == "lines").Blocks.Single();

    private static IReadOnlyList<string?> Column(RecordReport paper, string header)
    {
        var table = Lines(paper);
        var at = table.Headers.ToList().IndexOf(header);
        return table.Rows.Select(r => r[at]).ToList();
    }

    private static string? Said(RecordReport paper, string label) =>
        paper.Sections.Single(s => s.Code == "asked").Blocks.OfType<ReportFields>().Single().Fields.Single(f => f.Label == label).Value;

    [Fact]
    public async Task It_prints_the_lines_that_were_asked_for_the_latest_first_and_nothing_that_a_record_said()
    {
        var connection = await SendingAsync();
        var child = await ArrestAsync("AR-26-0801", new DateTime(2011, 6, 1), last: "Child");
        var adult = await ArrestAsync("AR-26-0802");
        await HoldBackAsync(connection, child);
        Time.Advance(TimeSpan.FromHours(1));
        await SentAsync(connection, adult);
        AsCustodian();

        var paper = await Send(new PrintInterfaceLedgerCommand(connection.Id, Recipient: "  County auditor "));

        Assert.Equal(["Arrest AR-26-0802", "Arrest AR-26-0801"], Column(paper, "Record"));
        Assert.Equal(["Sent", "Held back"], Column(paper, "What became of it"));
        Assert.StartsWith("Fields 1", Column(paper, "Why, or what was sent")[0], StringComparison.Ordinal);
        Assert.StartsWith("About a child", Column(paper, "Why, or what was sent")[1], StringComparison.Ordinal);
        var fields = (ReportTable)paper.Sections.Single(s => s.Code == "fields").Blocks.Single();
        Assert.Equal(["1", "Arrest for booking", "Last name, Offense"], Assert.Single(fields.Rows));
        Assert.Equal((connection.Name, "All", "All", "2"), (Said(paper, "Connection"), Said(paper, "Days"), Said(paper, "Why it was held back"), Said(paper, "Lines")));
        Assert.Equal(("County auditor", true), (paper.Header.Recipient, paper.Header.ContainsJuvenile));
        Assert.Empty(paper.NotIncluded);
        var text = JsonSerializer.Serialize(paper);
        foreach (var never in new[] { Last, License, Born, Narrated })
            Assert.DoesNotContain(never, text, StringComparison.Ordinal);

        // As the page lists them for the same choices.
        var held = await Send(new PrintInterfaceLedgerCommand(Reason: InterfaceWithheldReason.AboutAChild, From: new DateOnly(2026, 12, 1), To: new DateOnly(2026, 12, 31)));
        Assert.Equal(["Arrest AR-26-0801"], Column(held, "Record"));
        Assert.Equal(("12/01/2026 to 12/31/2026", "About a child"), (Said(held, "Days"), Said(held, "Why it was held back")));
        Assert.DoesNotContain(held.Sections, s => s.Code == "fields");
        Assert.Empty(Lines(await Send(new PrintInterfaceLedgerCommand(Outcome: InterfaceLedgerOutcome.Refused))).Rows);
    }

    /// <summary>Whoever reads the audit log or the output log learns who printed and for whom; a count, or the reason asked for, could say that an order is on a record (D23).</summary>
    [Fact]
    public async Task The_logs_say_that_it_was_printed_and_for_whom_and_neither_what_was_asked_nor_how_many()
    {
        var connection = await SendingAsync();
        var held = await ArrestAsync("AR-26-0810", last: "Held");
        await HoldForCourtOrderAsync(RestrictableRecordTypes.Arrest, held);
        await HoldBackAsync(connection, held);
        var sent = await ArrestAsync("AR-26-0811");
        await SentAsync(connection, sent);
        AsCustodian();

        var all = await Send(new PrintInterfaceLedgerCommand(Recipient: "County auditor"));
        Assert.Equal(2, Lines(all).Rows.Count);
        var asked = await Send(new PrintInterfaceLedgerCommand(Reason: InterfaceWithheldReason.HeldForCourtOrder));
        Assert.Equal(["Arrest AR-26-0810"], Column(asked, "Record"));

        var rows = (await AuditRowsAsync(nameof(PrintInterfaceLedgerCommand))).OrderBy(r => r.OccurredOnUtc).ToList();
        Assert.Equal(2, rows.Count);
        // The one that left is named, as the list's own row names it; the one an order holds never is.
        Assert.Equal([sent, Guid.Empty], rows.Select(r => r.AggregateId));
        Assert.All(rows, r =>
        {
            Assert.Equal(AuditOutcomes.Succeeded, r.Outcome);
            Assert.DoesNotContain(held.ToString(), r.Payload + r.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(nameof(InterfaceWithheldReason.HeldForCourtOrder), r.Payload + r.Message, StringComparison.Ordinal);
        });

        await using var db = CreateDb();
        var outputs = await db.RecordOutputs.AsNoTracking().OrderBy(o => o.Number).ToListAsync();
        Assert.Equal(["County auditor", null], outputs.Select(o => o.Recipient));
        Assert.All(outputs, o => Assert.Equal((RecordOutputs.InterfaceLedger, RecordOutputs.Completed, AuditSubjects.Agency, (Guid?)AgencyA, null, null, (string?)null),
            (o.OutputType, o.Outcome, o.SubjectRecordType, o.SubjectId, o.SubjectRecordNumber, o.RowCount, o.FilterDescription)));
    }

    [Fact]
    public async Task Who_may_not_know_of_court_orders_gets_a_paper_that_says_so_whether_or_not_there_are_any()
    {
        var connection = await SendingAsync();
        AsAuditor();
        ActAs(UserB, AgencyA);
        const string leftOut = "Some or all lines about court orders";
        Assert.StartsWith(leftOut, Assert.Single((await Send(new PrintInterfaceLedgerCommand())).NotIncluded), StringComparison.Ordinal);

        ActWith(null);
        ActAs(UserA, AgencyA);
        var held = await ArrestAsync("AR-26-0820", last: "Held");
        await HoldForCourtOrderAsync(RestrictableRecordTypes.Arrest, held);
        await HoldBackAsync(connection, held);
        var closed = await ArrestAsync("AR-26-0821", last: "Closed");
        await MarkAsync(closed, RecordRestrictions.Sealed);
        await HoldBackAsync(connection, closed);
        var restricted = await ArrestAsync("AR-26-0822", last: "Quiet");
        await MarkAsync(restricted, RecordRestrictions.Internal);
        await HoldBackAsync(connection, restricted);

        AsAuditor();
        ActAs(UserB, AgencyA);
        var paper = await Send(new PrintInterfaceLedgerCommand());
        // A sealed record's line says that and no more; one they may not see is there without its number; the one held for an order is not there.
        Assert.Equivalent(new[] { "Arrest, not shown to the printing person", "A sealed record" }, Column(paper, "Record"), strict: true);
        Assert.Equal("2", Said(paper, "Lines"));
        Assert.StartsWith(leftOut, Assert.Single(paper.NotIncluded), StringComparison.Ordinal);
        Assert.Empty(paper.AlsoNames);
        Assert.DoesNotContain("AR-26-082", JsonSerializer.Serialize(paper), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_paper_that_names_a_record_under_nondisclosure_says_that_it_is_not_for_the_public()
    {
        var own = await SendingAsync(SendingApart);
        var arrest = await ArrestAsync("AR-26-0830");
        await SentAsync(own, arrest);
        await MarkAsync(arrest, RecordRestrictions.Nondisclosed);
        AsCustodian();

        Assert.Contains("Not for release to the public.", (await Send(new PrintInterfaceLedgerCommand())).Header.Marking, StringComparison.Ordinal);
    }

    /// <summary>A copy is often printed for somebody else, whom nobody may tell of an order.</summary>
    [Fact]
    public async Task A_paper_of_who_is_told_of_court_orders_says_so_and_what_they_may_not_open()
    {
        AsCustodian();
        var paper = await Send(new PrintInterfaceLedgerCommand());
        Assert.Contains(InterfaceLedgerDocument.TellsOfOrders, JsonSerializer.Serialize(paper.Sections.SelectMany(s => s.Blocks).OfType<ReportNote>()), StringComparison.Ordinal);

        ActWith(Permissions.Agency.Except([Permissions.RestrictedSealed]).ToHashSet());
        Assert.StartsWith("Some or all lines about records that a court sealed", Assert.Single((await Send(new PrintInterfaceLedgerCommand())).NotIncluded), StringComparison.Ordinal);

        AsAuditor();
        paper = await Send(new PrintInterfaceLedgerCommand());
        Assert.DoesNotContain(InterfaceLedgerDocument.TellsOfOrders, JsonSerializer.Serialize(paper.Sections.SelectMany(s => s.Blocks).OfType<ReportNote>()), StringComparison.Ordinal);
    }

    /// <summary>One who reads the register and carries no order out is shown a line with the order as its reason, though the arrest carries no mark yet.</summary>
    [Fact]
    public async Task A_paper_of_who_only_reads_the_register_warns_of_the_orders_it_names()
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0832");
        await using (var db = CreateDb())
        {
            db.InterfaceLedgerEntries.Add(InterfaceLedgerEntry.Withheld(connection, new InterfaceLedgerDestination(CountyJail, null, InterfaceDestinationKind.Jail),
                Booking.Key, 1, RestrictableRecordTypes.Arrest, arrest, 1, "TX-1", [InterfaceWithheldReason.UnderNondisclosure], Now));
            await db.SaveChangesAsync();
        }
        ActWith(new HashSet<string> { Permissions.InterfaceAudit, Permissions.ArrestRead, Permissions.CourtOrderRead });

        var paper = await Send(new PrintInterfaceLedgerCommand());

        Assert.Equal(["Arrest AR-26-0832"], Column(paper, "Record"));
        Assert.Contains(InterfaceLedgerDocument.TellsOfOrders, JsonSerializer.Serialize(paper.Sections.SelectMany(s => s.Blocks).OfType<ReportNote>()), StringComparison.Ordinal);
        Assert.Contains("Not for release to the public.", paper.Header.Marking, StringComparison.Ordinal);
        Assert.StartsWith("Some or all lines about court orders", Assert.Single(paper.NotIncluded), StringComparison.Ordinal);
        Assert.Empty(paper.AlsoNames);
    }

    [Fact]
    public async Task A_paper_that_names_the_arrest_of_somebody_who_turned_out_to_be_a_child_is_marked_so()
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0831");
        await SentAsync(connection, arrest);
        AsCustodian();
        var before = (await Send(new PrintInterfaceLedgerCommand())).Header.Marking;
        ActWith(null);
        await MarkAsync(arrest, RecordRestrictions.Juvenile);
        AsCustodian();

        Assert.NotEqual(before, (await Send(new PrintInterfaceLedgerCommand())).Header.Marking);
    }

    [Fact]
    public async Task Too_many_lines_for_one_paper_are_refused_and_so_are_days_the_wrong_way_round_and_another_agencys_connection()
    {
        await SetSettingAsync(ConfigurationKeys.ExportMaxRows, $"{ConfigurationKeys.MinExportMaxRows}");
        var connection = await SendingAsync();
        var theirs = await ConnectionAsync(InterfaceConnectionStatus.Live, AgencyB, connectorKey: SendingJail);
        var arrest = await ArrestAsync("AR-26-0840");
        for (var i = 0; i < ConfigurationKeys.MinExportMaxRows; i++)
            await SentAsync(connection, arrest);
        AsCustodian();
        Assert.Equal(ConfigurationKeys.MinExportMaxRows, Lines(await Send(new PrintInterfaceLedgerCommand())).Rows.Count);

        await SentAsync(connection, arrest);
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new PrintInterfaceLedgerCommand()));
        Assert.Equal(PrintInterfaceLedgerHandler.TooManyCode, refused.Code);
        Assert.Contains("more than 100 lines", refused.Message, StringComparison.Ordinal);

        await Assert.ThrowsAsync<ValidationException>(() => Send(new PrintInterfaceLedgerCommand(From: new DateOnly(2026, 12, 2), To: new DateOnly(2026, 12, 1))));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new PrintInterfaceLedgerCommand(Recipient: new string('x', RecordOutputs.RecipientMaxLength + 1))));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PrintInterfaceLedgerCommand(theirs.Id)));
    }
}
