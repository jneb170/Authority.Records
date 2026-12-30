using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The certificate of a court order (roadmap 1.20 PR 10a, D27) through the real pipeline: it says what was found and cleared, what was not and why, which copies
/// left and what the order does not cover, by what the order stores; and never a word of a record, nor of somebody else's.
/// </summary>
public sealed class CourtOrderCertificateTests : CourtOrderRetainedLineHarness
{
    private sealed class HostStates : ICourtOrderHostFacts
    {
        public int? BackupRetentionDays { get; set; }
        public IReadOnlyList<string> PreservedBackups { get; set; } = [];
        public IReadOnlyList<string> OtherCopies { get; set; } = [];
    }

    private readonly HostStates _host = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<ICourtOrderHostFacts>(_host);
    }

    public CourtOrderCertificateTests() => AsCustodian();

    private const string Note = "The adviser says that it is of another day.";
    private const string NotStated = "Not stated by the host.";

    private Task<RecordReport> CertificateAsync(Guid orderId) => Send(new PrintCourtOrderCertificateCommand(orderId));

    private static async Task<string?> CodeAsync(Func<Task> step) => (await Assert.ThrowsAsync<DomainException>(step)).Code;

    private static string Text(RecordReport report) => JsonSerializer.Serialize(report.Sections.Select(s => new { s.Title, Blocks = s.Blocks.Cast<object>() }));

    private static List<ReportTable> Tables(RecordReport report, string code) =>
        report.Sections.Single(s => s.Code == code).Blocks.OfType<ReportTable>().ToList();

    private static List<string> Notes(RecordReport report, string code) =>
        report.Sections.Single(s => s.Code == code).Blocks.OfType<ReportNote>().Select(n => n.Text).ToList();

    /// <summary>The rows of a section's table, each as one line.</summary>
    private static List<string> Rows(RecordReport report, string code, int table = 0) =>
        Tables(report, code)[table].Rows.Select(r => string.Join(" | ", r)).ToList();

    private static string Day(DateOnly day) => day.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);

    private async Task VerifyAsync(Guid orderId) => await Send(new VerifyCourtOrderCommand(orderId, Guid.Parse((await GetAsync(orderId)).Version)));

    private async Task SentAsync(Guid orderId, string kind) =>
        await Send(new RecordCourtOrderLetterCommand(orderId, Guid.Parse((await GetAsync(orderId)).Version), kind, Today, CourtOrders.CertifiedMail));

    private async Task SetAsideAsync(Guid orderId, Record of, string reason) =>
        await Send(new SetAsideCourtOrderCandidatesCommand(orderId, null, [new(CourtOrders.ArrestRecord, of.ArrestId)], reason,
            reason == CourtOrders.DifferentPerson ? null : Note));

    [Fact]
    public async Task It_says_what_was_cleared_of_each_record_and_what_was_not_and_nothing_a_record_says()
    {
        var removed = await ArrestAsync("AR-26-CF1");
        await WithoutTextAsync(removed.IncidentId);
        var (another, notCovered, other) = (await ArrestAsync("AR-26-CF2"), await ArrestAsync("AR-26-CF3"), await ArrestAsync("AR-26-CF4"));
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, removed.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await SetAsideAsync(orderId, another, CourtOrders.DifferentPerson);
        await SetAsideAsync(orderId, notCovered, CourtOrders.NotCoveredByOrder);
        await SetAsideAsync(orderId, other, CourtOrders.OtherSetAside);
        await ConfirmAsync(orderId);
        Assert.Equal("court-order.status", await CodeAsync(() => CertificateAsync(orderId)));
        await CarryOutAsync(orderId);
        await using (var write = CreateDb())
        {
            var line = await write.CourtOrders.Where(o => o.Id == orderId).SelectMany(o => o.ScopeLines).Select(l => l.Id).SingleAsync();
            write.CourtOrderCopiesLeft.Add(new(orderId, 1, CourtOrders.ProsecutorFilingCopy, "Example County District Attorney", Today.AddDays(-20), "PDF", "CR-26-0413", UserA, [line], false, null));
            await write.SaveChangesAsync();
        }
        DateTime before;
        await using (var db = CreateDb())
            before = await db.AuditLogReadModels.IgnoreQueryFilters().MaxAsync(a => a.OccurredOnUtc);

        var report = await CertificateAsync(orderId);

        var order = await GetAsync(orderId);
        Assert.Equal(("Certificate", $"Court order {order.Number}"), (report.Title, report.RecordLabel));
        Assert.Equal((Court, PrintCourtOrderCertificateHandler.Marking), (report.Header.Recipient, report.Header.Marking));
        var fields = report.Sections[0].Blocks.OfType<ReportFields>().Single().Fields.ToDictionary(f => f.Label, f => f.Value);
        Assert.Equal((SubjectName, CauseNumber, order.Number), (fields["Person named in the order"], fields["Cause number"], fields["Agency's order number"]));
        Assert.Equal(["Logged", "Records listed", "Confirmed", "Carried out"], Tables(report, PrintSections.Front)[0].Rows.Select(r => r[0]));
        Assert.All(Tables(report, PrintSections.Front)[0].Rows, r => Assert.All(r, cell => Assert.False(string.IsNullOrEmpty(cell))));

        // Each part of the system that held something of the record, as the order counted it.
        var done = Assert.Single(Tables(report, "records")[0].Rows);
        Assert.Equal(["1", $"Arrest {removed.ArrestRecordNumber}", "Removed"], done.Take(3));
        await using var read = CreateDb();
        var counts = await read.CourtOrderStoreCounts.Where(c => c.OrderId == orderId).ToListAsync();
        Assert.Contains(counts, c => c.Store == "Arrests" && (c.Found, c.Cleared) == (1, 1));
        Assert.Equal(counts.GroupBy(c => CourtOrderCertificate.Store(c.Store)).Select(g => $"1 | {g.Key} | {g.Sum(c => c.Found)} | {g.Sum(c => c.Cleared)}").Order(StringComparer.Ordinal),
            Rows(report, "records", 1).Order(StringComparer.Ordinal));

        // What the system does not reach is there whatever the host states.
        var notCleared = Tables(report, "not-cleared")[0].Rows.ToDictionary(r => r[0]!, r => r[1]!);
        Assert.Contains("not stated by the host", notCleared["Backups of the system"], StringComparison.Ordinal);
        Assert.Contains("except a copy preserved for a security incident, which is deleted when the incident closes", notCleared["Backups of the system"], StringComparison.Ordinal);
        Assert.Equal(NotStated, notCleared["Other copies the host keeps"]);
        Assert.Contains("backed up apart from the databases", notCleared["The system's journal of what was carried out"], StringComparison.Ordinal);
        Assert.True(notCleared.ContainsKey("Server logs") && notCleared.ContainsKey("Paper prints and downloaded files"));

        var copy = Assert.Single(Rows(report, "copies"), r => r.Contains("CR-26-0413", StringComparison.Ordinal));
        Assert.StartsWith($"Filed with the prosecutor | Example County District Attorney | {Day(Today.AddDays(-20))} | CR-26-0413, PDF | ", copy, StringComparison.Ordinal);
        Assert.EndsWith(" | 1", copy, StringComparison.Ordinal);

        // What the order does not cover: by type and number, never the note, and never whose record it was not.
        Assert.Equal(new[] { $"Arrest {notCovered.ArrestRecordNumber} | Not covered by this order", $"Arrest {other.ArrestRecordNumber} | Left as it is, for another reason" }
            .Order(StringComparer.Ordinal), Rows(report, "not-covered").Order(StringComparer.Ordinal));
        var page = Text(report);
        Assert.DoesNotContain($"\"Arrest {another.ArrestRecordNumber}\"", page);
        Assert.All([Note, "Adviser", "Elm Street", "TRN-9911223344", removed.ArrestId.ToString(), another.ArrestId.ToString()], t => Assert.DoesNotContain(t, page));
        Assert.DoesNotContain(report.Sections, s => s.Code == "to-do");

        // One numbered output, and a trail that says only that the order's certificate was printed.
        var output = await read.RecordOutputs.IgnoreQueryFilters().SingleAsync();
        Assert.Equal((RecordOutputs.CourtOrderCertificate, AuditSubjects.CourtOrder, (Guid?)orderId, (string?)null, RecordOutputs.Completed),
            (output.OutputType, output.SubjectRecordType, output.SubjectId, output.Recipient, output.Outcome));
        Assert.Equal(report.Header.OutputNumber, output.DisplayNumber);
        var rows = await read.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects).Where(a => a.OccurredOnUtc > before).ToListAsync();
        Assert.Contains(rows, a => a.RequestName == nameof(PrintCourtOrderCertificateCommand) && a.Outcome == AuditOutcomes.Succeeded);
        Assert.All(rows.Where(a => a.RequestName != null), a => Assert.Equal([orderId], Named(a)));
        Assert.All(rows, a => Assert.All([.. Typed, removed.ArrestId.ToString(), "AR-26-CF1", "Example County"], t => Assert.DoesNotContain(t, a.Message + a.Payload)));

        // It is printed before the order is verified: afterwards the register has forgotten what it would say.
        await SentAsync(orderId, CourtOrders.ReturnOfRecordsLetter);
        await SentAsync(orderId, CourtOrders.CertificateLetter);
        Assert.Equal([$"Certificate | {Day(Today)} | Certified mail", $"Return of records | {Day(Today)} | Certified mail"], Rows(await CertificateAsync(orderId), PrintSections.Front, 1));
        await VerifyAsync(orderId);
        Assert.Equal(CourtOrders.ReducedCode, await CodeAsync(() => CertificateAsync(orderId)));
    }

    [Fact]
    public async Task What_the_host_states_of_its_copies_is_named_with_the_day_the_last_backup_goes()
    {
        (_host.BackupRetentionDays, _host.PreservedBackups, _host.OtherCopies) =
            (35, ["The snapshot of 12 December 2026"], ["The copy made before a deployment, until the next one"]);
        var removed = await ArrestAsync("AR-26-CF5");
        await WithoutTextAsync(removed.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, removed.ArrestId));
        await CarryOutAsync(orderId);

        var rows = Rows(await CertificateAsync(orderId), "not-cleared");

        DateTime carriedOut;
        await using (var db = CreateDb())
            carriedOut = (await db.CourtOrders.Where(o => o.Id == orderId).Select(o => o.CarriedOutAtUtc).SingleAsync())!.Value;
        var zone = Provider.GetRequiredService<IAgencyTimeZoneProvider>().GetTimeZone(AgencyA);
        var last = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(carriedOut, DateTimeKind.Utc), zone)).AddDays(35);
        Assert.Contains(rows, r => r.Contains($"kept 35 days, so the last of them is deleted by {Day(last)}, {CourtOrderCertificate.PreservedCopies}.", StringComparison.Ordinal));
        Assert.Contains("Copy preserved for a security incident | The snapshot of 12 December 2026", rows);
        Assert.Contains("Other copy the host keeps | The copy made before a deployment, until the next one", rows);
        Assert.DoesNotContain(rows, r => r.Contains("tated by the host", StringComparison.Ordinal) || r.Contains("names no such copy", StringComparison.Ordinal));

        // A file that could not be deleted until three days later is in the backups made in those days.
        await using (var db = CreateDb())
            await db.CourtOrders.Where(o => o.Id == orderId).ExecuteUpdateAsync(s => s.SetProperty(o => o.LastClearedAtUtc, carriedOut.AddDays(3)));
        Assert.Contains(Rows(await CertificateAsync(orderId), "not-cleared"),
            r => r.Contains($"One made before {Day(last.AddDays(-32))}, or on that day,", StringComparison.Ordinal)
                 && r.Contains($"deleted by {Day(last.AddDays(3))}, ", StringComparison.Ordinal));

        // It is so whether or not the host says how long a backup is kept.
        _host.BackupRetentionDays = null;
        Assert.Contains(Rows(await CertificateAsync(orderId), "not-cleared"),
            r => r.Contains($"One made before {Day(last.AddDays(-32))}, or on that day, can still hold the records as they were. How long each is kept is not stated by the host.",
                StringComparison.Ordinal));
    }

    /// <summary>
    /// The clerk leaves the person on the report as a witness (D14). What the court reads says that they stay, on the certificate and beside the agency's own words
    /// in the notice of obliteration: once the order has forgotten the person nobody can tell any more.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_person_who_stays_on_a_report_in_another_role_is_said_to_stay(bool stays)
    {
        var r = await SharedReportAsync();
        var orderId = await OrderedAsync(r, stays ? [r.Suspect] : [r.Suspect, r.Witness]);
        await CarryOutAsync(orderId);
        await using (var db = CreateDb())
            Assert.Equal(stays, await db.NameInvolvements.AnyAsync(x => x.OwnerId == r.IncidentId && x.NameId == r.PersonId && x.UnlinkedAtUtc == null));

        var report = await CertificateAsync(orderId);
        var done = Tables(report, "records")[0].Rows.Single(row => row[1]!.StartsWith("Incident report", StringComparison.Ordinal))[2]!;
        Assert.StartsWith(stays ? "The person was taken out of it in part: they stay on it in another role" : "The person was taken out of it. ", done, StringComparison.Ordinal);
        Assert.Equal(stays ? 1 : 0, Rows(report, "not-cleared").Count(row => row.StartsWith("Name involvements: 1 | The person stays on the report in another role", StringComparison.Ordinal)));

        var letter = await Send(new PrintCourtOrderLetterCommand(orderId, CourtOrders.ObliterationLetter));
        var notes = letter.Sections.SelectMany(s => s.Blocks).OfType<ReportNote>().Select(n => n.Text).ToList();
        Assert.Equal(CourtOrderLetterTexts.TexasObliteration, notes[0]);
        Assert.Equal(stays ? 1 : 0, notes.Count(n => n.StartsWith("On 1 of these records the person named above stays in another role", StringComparison.Ordinal)));

        // Whoever cannot open the report is told neither, and the refusal is the same whether or not somebody stays on it.
        ActWith(new HashSet<string>(Clerk.Except([Permissions.IncidentRead])));
        Assert.Equal("court-order.scope.unreadable", await CodeAsync(() => Send(new PrintCourtOrderLetterCommand(orderId, CourtOrders.ObliterationLetter))));
        await Send(new PrintCourtOrderLetterCommand(orderId, CourtOrders.ReturnOfRecordsLetter));
    }

    /// <summary>The journal says neither who logged an order nor who carried it out, so one written again by it has no such person, and no day it was logged.</summary>
    [Fact]
    public async Task An_order_that_was_written_again_after_a_restore_says_what_is_not_known_of_it()
    {
        var r = await ArrestAsync("AR-26-CH1");
        BackUp();
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutAsync(orderId);
        await RestoreAsync();
        Assert.Equal(1, (await CheckAsync()).MarksSet);

        AsCustodian();
        var steps = Rows(await CertificateAsync(orderId), PrintSections.Front);
        Assert.Contains(steps, s => s.StartsWith("Logged | Not known: the system wrote the order again after a restored backup", StringComparison.Ordinal));
        Assert.Contains(steps, s => s.StartsWith("Carried out | ", StringComparison.Ordinal) && s.EndsWith(" | Not known since a backup was restored", StringComparison.Ordinal));
        Assert.All(steps, s => Assert.DoesNotContain("Unknown user", s, StringComparison.Ordinal));
        Assert.NotNull((await OrderInDbAsync(orderId)).LastClearedAtUtc);
    }

    /// <summary>
    /// Who opens an arrest need not be able to open a warrant on it, and is told of none by the count of one table (D8): such records are counted together, in
    /// the same words whatever they are.
    /// </summary>
    [Fact]
    public async Task Records_of_other_kinds_and_who_could_open_the_record_are_counted_together()
    {
        var removed = await ArrestAsync("AR-26-CF9");
        await WithoutTextAsync(removed.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, removed.ArrestId));
        await CarryOutAsync(orderId);
        await using (var db = CreateDb())
        {
            var line = await db.CourtOrders.Where(o => o.Id == orderId).SelectMany(o => o.ScopeLines).Select(l => l.Id).SingleAsync();
            await db.CourtOrderStoreCounts.Where(c => c.OrderId == orderId && c.Store != "Arrests").ExecuteDeleteAsync();
            db.CourtOrderStoreCounts.AddRange(
                new(orderId, line, "WarrantServices", 2, 1), new(orderId, line, "VictimPseudonyms", 1, 1), new(orderId, line, "RecordAccessGrants", 3, 3));
            await db.SaveChangesAsync();
        }

        var report = await CertificateAsync(orderId);

        Assert.Equal([$"1 | {CourtOrderCertificate.OtherParts} | 6 | 5", "1 | Arrests | 1 | 1"], Rows(report, "records", 1).OrderDescending(StringComparer.Ordinal));
        Assert.Contains(Rows(report, "not-cleared"), r => r.StartsWith($"{CourtOrderCertificate.OtherParts}: 1 | Not cleared when", StringComparison.Ordinal));
        Assert.All(["Warrant services", "Victim pseudonyms", "Record access grants"], t => Assert.DoesNotContain(t, Text(report)));
        Assert.All(CourtOrderStoreCatalog.All.Where(s => s.Class == CourtOrderStoreClass.OtherRecord),
            s => Assert.Equal(CourtOrderCertificate.OtherParts, CourtOrderCertificate.Store(s.Table)));
    }

    [Fact]
    public async Task What_was_found_and_not_cleared_is_listed_with_why_and_the_state_files_by_month()
    {
        var removed = await ArrestAsync("AR-26-CF6");
        await WithoutTextAsync(removed.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, removed.ArrestId));
        await CarryOutAsync(orderId);
        await using (var db = CreateDb())
        {
            var line = await db.CourtOrders.Where(o => o.Id == orderId).SelectMany(o => o.ScopeLines).Select(l => l.Id).SingleAsync();
            db.CourtOrderStoreCounts.AddRange(
                new(orderId, line, "NibrsSubmissionFiles", 3, 0), new(orderId, line, "NibrsSubmissionResponses", 4, 0),
                new(orderId, line, "InterfaceMessageContents", 1, 0), new(orderId, line, "PremiseNotes", 2, 1));
            // Two submissions of one month, and a report keyed in by hand, whose reference is the state's own.
            string[] references = [CourtOrderCopies.SubmissionReference(12, 2025, 1), $"{CourtOrderCopies.SubmissionReference(12, 2025, 2)}, TX-2025-12", "TX-ACCEPTED-7"];
            db.CourtOrderCopiesLeft.AddRange(references.Select((reference, i) => new CourtOrderCopyLeft(
                orderId, i + 1, CourtOrders.StateReportCopy, CourtOrderCopies.StateProgram, Today.AddDays(-20), null, reference, null, [line], false, null)));
            await db.SaveChangesAsync();
        }

        var rows = Rows(await CertificateAsync(orderId), "not-cleared");

        Assert.Contains(rows, r => r.StartsWith("NIBRS submission files: 3 | ", StringComparison.Ordinal)
            && r.EndsWith("Reported for 12/2025. The register does not say the month of 1 of them.", StringComparison.Ordinal));
        Assert.Contains(rows, r => r.StartsWith("NIBRS submission responses: 4 | ", StringComparison.Ordinal) && r.EndsWith("Reported for 12/2025.", StringComparison.Ordinal));
        Assert.Contains(rows, r => r.StartsWith("Interface message contents: 1 | What another system sent", StringComparison.Ordinal));
        Assert.Contains(rows, r => r.StartsWith("Premise notes: 1 | Not cleared when", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, r => r.StartsWith("Arrests", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Whoever_cannot_open_a_record_on_the_order_gets_none_and_what_else_they_cannot_open_is_only_counted()
    {
        var removed = await ArrestAsync("AR-26-CF7");
        await WithoutTextAsync(removed.IncidentId);
        var citation = await CitationAsync(removed.NameId, "CT-26-CF8", removed.IncidentNumber);
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, removed.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await Send(new SetAsideCourtOrderCandidatesCommand(orderId, null, [new(CourtOrders.CitationRecord, citation)], CourtOrders.NotCoveredByOrder, Note));
        await ConfirmAsync(orderId);
        await CarryOutAsync(orderId);
        await using (var db = CreateDb())
        {
            var line = await db.CourtOrders.Where(o => o.Id == orderId).SelectMany(o => o.ScopeLines).Select(l => l.Id).SingleAsync();
            // Of a report that a later order removed: nobody can be asked any more whether they may open it.
            db.CourtOrderCopiesLeft.Add(new(orderId, 1, CourtOrders.ReleasedCopy, "The Example Gazette", Today.AddDays(-20), null, "PIR-2026-0009", null, [line], true, null));
            await db.SaveChangesAsync();
        }

        ActWith(new HashSet<string>(Clerk.Except([Permissions.ArrestRead])));
        Assert.Equal("court-order.scope.unreadable", await CodeAsync(() => CertificateAsync(orderId)));
        await using (var db = CreateDb())
            Assert.False(await db.RecordOutputs.IgnoreQueryFilters().AnyAsync());

        ActWith(new HashSet<string>(Clerk.Except([Permissions.CitationRead])));
        var report = await CertificateAsync(orderId);
        var set = (await GetAsync(orderId)).SetAsides.Count(a => !a.Readable);
        Assert.True(set > 0);
        Assert.DoesNotContain(Rows(report, "not-covered"), r => r.StartsWith("Citation", StringComparison.Ordinal));
        Assert.Contains(Notes(report, "not-covered"), n => n.StartsWith($"{set} more record", StringComparison.Ordinal));
        Assert.Contains(Notes(report, "copies"), n => n.StartsWith("1 more copy is of a report", StringComparison.Ordinal));
        Assert.All(["The Example Gazette", "PIR-2026-0009", Note], t => Assert.DoesNotContain(t, Text(report)));

        ActWith(new HashSet<string>(Clerk.Except([Permissions.CourtOrderCarryOut])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => CertificateAsync(orderId));
    }

    [Fact]
    public async Task An_order_of_nondisclosure_counts_one_mark_for_each_record_and_none_for_a_case_and_says_when_it_was_lifted()
    {
        var r = await ArrestAsync("AR-26-CF9");
        var caseId = await OpenCaseAsync(r.IncidentId);
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CaseRecord, caseId));
        await CarryOutAsync(orderId);
        await VerifyAsync(orderId);

        var report = await CertificateAsync(orderId);
        Assert.Equal([$"Arrest {r.ArrestRecordNumber}", $"Incident report {r.IncidentNumber}", "Case of a report"], Tables(report, "records")[0].Rows.Select(row => row[1]));
        Assert.Equal(["1 | Marks that restrict the record | 1 | Marked", "2 | Marks that restrict the record | 1 | Marked"], Rows(report, "records", 1));
        Assert.Equal("Verified", Tables(report, PrintSections.Front)[0].Rows[^1][0]);
        Assert.Empty(Notes(report, PrintSections.Front));

        await LiftAsync(orderId);
        var lifted = await CertificateAsync(orderId);
        var row = Tables(lifted, PrintSections.Front)[0].Rows[^1];
        Assert.Equal("Lifted by a later order", row[0]);
        Assert.NotEqual("Not recorded", row[1]);
        Assert.Contains("lifted", Assert.Single(Notes(lifted, PrintSections.Front)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sealing_orders_certificate_is_a_custodians_and_says_what_was_found_since_and_left_as_it_is()
    {
        var closed = await ArrestAsync("AR-26-CG1");
        await SayAsync(closed.IncidentId, "Marlowe Quillfeather was arrested at the scene.");
        var orderId = await SealedAsync((CourtOrders.ArrestRecord, closed.ArrestId));
        int left;
        await using (var db = CreateDb())
            left = await db.CourtOrderTextReviews.CountAsync(t => t.OrderId == orderId && t.Decision == CourtOrderTexts.LeftAsItIs);
        Assert.True(left > 0);
        await ArrestAsync("AR-26-CG2");
        var undecided = (await GetAsync(orderId)).UndecidedCandidates;

        var report = await CertificateAsync(orderId);
        Assert.Equal("Sealed", Assert.Single(Tables(report, "records")[0].Rows)[2]);
        Assert.Contains("1 | Marks that restrict the record | 1 | Marked", Rows(report, "records", 1));
        Assert.Contains(Notes(report, "records"), n => n.StartsWith($"Text on other records: {left} read by a person", StringComparison.Ordinal));
        Assert.True(undecided > 0);
        Assert.Contains(Notes(report, "not-covered"), n => n.StartsWith($"The search finds {undecided} record", StringComparison.Ordinal));

        AsClerk();
        await Assert.ThrowsAsync<InvalidOperationException>(() => CertificateAsync(orderId));
    }

    [Fact]
    public async Task A_record_the_order_lets_the_agency_keep_is_said_to_be_kept_and_to_a_custodian_alone()
    {
        var order = await RetainedAsync();

        var kept = Tables(await CertificateAsync(order.OrderId), "records")[0].Rows.Single(r => r[1] == $"Arrest {order.Kept.ArrestRecordNumber}");
        Assert.Equal("Kept, as the order allows, and closed to all but the agency's custodians of records", kept[2]);
        await AskEndAsync(order);
        await ConfirmEndAsync(order);
        var report = await CertificateAsync(order.OrderId);
        Assert.StartsWith("Kept, as the order allows. It was closed until ", Tables(report, "records")[0].Rows.Single(r => r[1] == kept[1])[2], StringComparison.Ordinal);
        Assert.All([Clause, LiftCondition, NewCharge], t => Assert.DoesNotContain(t, Text(report)));

        // Also once it is in ordinary use again: that it was the one kept is the custodians' to know.
        AsClerk();
        Assert.Equal("court-order.scope.unreadable", await CodeAsync(() => CertificateAsync(order.OrderId)));
    }

    [Fact]
    public async Task A_mistaken_identity_leaves_the_arrested_person_and_their_photograph_to_enter()
    {
        var r = await ArrestAsync("AR-26-CG3");
        await WithoutTextAsync(r.IncidentId);
        var real = await RealAsync();
        var orderId = await MistakenAsync();
        await LineAsync(orderId, r.ArrestId, r.NameId, real);
        await ConfirmAsync(orderId);
        await CarryOutAsync(orderId);

        var report = await CertificateAsync(orderId);
        Assert.StartsWith("The person was taken out of it: a mistaken identity", Assert.Single(Tables(report, "records")[0].Rows)[2], StringComparison.Ordinal);
        Assert.StartsWith("On record 1 ", Notes(report, "to-do")[0], StringComparison.Ordinal);
        // Who was in fact arrested is on the record, and not on a paper about the person who was not.
        Assert.All(["Vexley", "Orson", real.ToString()], t => Assert.DoesNotContain(t, Text(report)));
    }
}
