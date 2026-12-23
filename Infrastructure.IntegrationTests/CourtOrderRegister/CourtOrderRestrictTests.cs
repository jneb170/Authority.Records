using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Restrictions;
using Modules.Records.Application.Warrants;
using Modules.Records.Application.Warrants.Commands;
using Modules.Records.Application.Warrants.Queries;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Warrants;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// An order of nondisclosure carried out, and lifted (roadmap 1.20 PR 6b, D15, D20): its records carry the mark that everything made for the public
/// asks for, and nothing else about them changes. What each output does with the mark is tested where the output is (PR 6a).
/// </summary>
public sealed class CourtOrderRestrictTests : CourtOrderExecutorHarness
{
    private const RecordRestrictions Marked = RecordRestrictions.Nondisclosed;

    /// <summary>The tables that say what an order did, or that somebody did something: everything else is the records.</summary>
    private static readonly string[] OfTheOrder =
    [
        "CourtOrders", "CourtOrderScopeLines", "CourtOrderStoreCounts", "CourtOrderCopiesLeft", "CourtOrderLifts", "CourtOrderSetAsides", "RestrictedRecords",
        "AuditLogReadModels", "AuditTrailEntries", "AuditEntrySubjects", "OutboxMessages",
    ];

    private async Task<string> RecordsAsync() =>
        string.Join('\n', (await ContentAsync()).Split('\n').Where(line => !OfTheOrder.Any(t => line.StartsWith(t + ".", StringComparison.Ordinal))));

    private async Task<CourtOrder> OrderInDbAsync(Guid orderId)
    {
        await using var db = CreateDb();
        return await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().SingleAsync(o => o.Id == orderId);
    }

    private async Task<List<CourtOrderJournalEntry>> JournalAsync()
    {
        await using var accounts = CreateAccountsDb();
        return await accounts.CourtOrderJournalEntries.AsNoTracking().OrderBy(e => e.WrittenAtUtc).ToListAsync();
    }

    private async Task<DomainException> RefusedAsync(Sending send)
    {
        var before = await ContentAsync();
        var refused = await Assert.ThrowsAsync<DomainException>(() => send());
        Assert.Equal(before, await ContentAsync());
        return refused;
    }

    private delegate Task Sending();

    private async Task<Guid> VersionAsync(Guid orderId) => Guid.Parse((await GetAsync(orderId)).Version);

    // ---- Carrying it out ----

    /// <summary>All the order reaches is a warrant, which no line carries: it is handled by hand, and the order still has its end, and its lift.</summary>
    [Fact]
    public async Task An_order_with_no_line_is_carried_out_and_lifted_and_marks_nothing()
    {
        var r = await ArrestAsync();
        var options = await Send(new GetWarrantOptionsQuery());
        var warrant = (await Send(new CreateWarrantCommand(new WarrantDetails
        {
            TypeId = options.Types.Single(t => t.Value == TexasWarrantTypes.CapiasProFine).Id,
            WarrantNumber = "MC-2026-0118",
            CourtCaseNumber = "C-118-2026",
            IssuingCourtName = "Springfield Municipal Court",
            IssuedOn = Today.AddDays(-10),
            ReceivedOn = Today.AddDays(-9),
            SubjectNameId = r.NameId,
            SubjectNameAsOnWarrant = "QUILLFEATHER, MARLOWE",
            Level = WarrantLevel.Misdemeanor,
            Charges = [new(null, "Failure to appear (traffic)", 1, "5015", "C-118-2026")],
            BondKind = WarrantBondKind.Amount,
            BondAmount = 425m,
            BondTypeId = options.BondTypes.Single(b => b.Value == "Cash").Id,
            CautionIds = [],
            Extradition = ExtraditionLimit.InStatePickupOnly,
            ExtraditionLimits = "Within the county only",
        }))).Id;
        var orderId = await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasNondisclosure);
        await Send(new SetAsideCourtOrderCandidatesCommand(orderId, null, [new(CourtOrders.WarrantRecord, warrant)], CourtOrders.HandledByHand, "Told the court."));
        await ConfirmAsync(orderId);

        await CarryOutAsync(orderId);
        Assert.Equal(CourtOrders.CarriedOut, (await OrderInDbAsync(orderId)).Status);
        Assert.Empty(await JournalAsync());
        Assert.Equal(RecordRestrictions.None, await MarksOfAsync(r.ArrestId));

        await LiftAsync(orderId);
        Assert.True((await OrderInDbAsync(orderId)).IsLifted);
        Assert.Equal(CourtOrderJournalEntry.Lifted, Assert.Single(await JournalAsync()).Disposition);
    }

    [Fact]
    public async Task The_records_of_the_order_are_marked_and_nothing_else_about_them_changes()
    {
        var r = await ArrestAsync();
        var caseId = await OpenCaseAsync(r.IncidentId);
        await IssueReleaseCopyAsync(await DraftReleaseCopyAsync(r.IncidentId));
        await DeliverOutboxAsync();
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CaseRecord, caseId));
        await DeliverOutboxAsync();
        var before = await RecordsAsync();
        DateTime started = DateTime.UtcNow;

        await CarryOutAsync(orderId);

        Assert.Equal(before, await RecordsAsync());
        Assert.Equal((Marked, Marked, RecordRestrictions.None), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(r.IncidentId), await MarksOfAsync(caseId)));
        var order = await OrderInDbAsync(orderId);
        Assert.Equal((CourtOrders.CarriedOut, UserA, false), (order.Status, order.CarriedOutByUserId, order.IsLifted));
        Assert.All(order.ScopeLines, l => Assert.True(l.DoneAtUtc is not null && l.JournalEntryId is not null && !l.WasRestricted));

        // One journal entry a line, complete, that says which record is marked and that nothing went.
        var journal = await JournalAsync();
        Assert.Equal(order.ScopeLines.Select(l => l.JournalEntryId!.Value).Order(), journal.Select(e => e.Id).Order());
        Assert.All(journal, e => Assert.True(e is { Disposition: CourtOrders.Restrict, Format: CourtOrderJournalEntry.FormatOfMark, CompletedAtUtc: not null }));
        Assert.Equal(3, Directory.EnumerateFiles(Executor.JournalFolder, "*.complete.json").Count());

        await using var db = CreateDb();
        Assert.Equal([("RestrictedRecords", 1, 1), ("RestrictedRecords", 1, 1)],
            (await db.CourtOrderStoreCounts.IgnoreQueryFilters().Where(c => c.OrderId == orderId).ToListAsync()).Select(c => (c.Store, c.Found, c.Cleared)));
        // The copy that is out (D30): the agency has to know whom it told before the order.
        Assert.Contains(await db.CourtOrderCopiesLeft.IgnoreQueryFilters().Where(c => c.OrderId == orderId).ToListAsync(), c => c.Kind == CourtOrders.ReleasedCopy);
        // No event and no audit row says which records the order reached (D21, D31).
        var said = await db.OutboxMessages.IgnoreQueryFilters().Where(m => m.OccurredOnUtc >= started).ToListAsync();
        Assert.NotEmpty(said);
        Assert.All(said, m => Assert.Equal(orderId, m.AggregateId));
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.OccurredOnUtc >= started && a.Category == AuditCategories.Change).ToListAsync();
        Assert.All(rows, a => Assert.DoesNotContain(new[] { r.ArrestId, r.IncidentId, caseId, r.NameId }, id => $"{a.AggregateId} {a.Payload} {a.Message}".Contains(id.ToString(), StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task The_records_stay_in_use_inside_and_the_case_can_still_be_filed()
    {
        var r = await ArrestAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "Quillfeather was found behind the shed."));
        var caseId = await OpenCaseAsync(r.IncidentId);
        // No text waits to be read, as it does under an order that removes: nothing is taken out of the report.
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CaseRecord, caseId));
        await CarryOutAsync(orderId);

        await FileAsync(caseId, r.NameId, r.ArrestId); // a prosecutor is not the public (D15)
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedNondisclosure])));
        Assert.NotNull(await Send(new GetArrestByIdQuery(r.ArrestId)));

        // Where the agency says that only holders of the permission open them, they do.
        ActWith(Clerk);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NondisclosureAccess, NondisclosureAccesses.PermissionOnly));
        Assert.NotNull(await Send(new GetArrestByIdQuery(r.ArrestId)));
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedNondisclosure])));
        ActAs(UserB, AgencyA);
        Assert.Null(await Send(new GetArrestByIdQuery(r.ArrestId)));

        // Until the order is lifted.
        ActAs(UserA, AgencyA);
        ActWith(Clerk);
        await LiftAsync(orderId);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedNondisclosure])));
        ActAs(UserB, AgencyA);
        Assert.NotNull(await Send(new GetArrestByIdQuery(r.ArrestId)));
    }

    [Fact]
    public async Task What_the_trail_says_of_a_restricted_record_is_never_emptied()
    {
        var r = await ArrestAsync();
        await Send(new GetArrestByIdQuery(r.ArrestId));
        await CarryOutAsync(await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId)));
        await using (var accounts = CreateAccountsDb())
        {
            var long_ago = DateTime.UtcNow - CourtOrderAfterCommit.SweepAgainAfter - TimeSpan.FromMinutes(1);
            await accounts.CourtOrderJournalEntries.ExecuteUpdateAsync(s => s.SetProperty(e => e.WrittenAtUtc, long_ago).SetProperty(e => e.CompletedAtUtc, long_ago));
        }
        async Task<string> TrailAsync()
        {
            await using var db = CreateDb();
            return string.Join('\n', (await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().OrderBy(a => a.Id).ToListAsync())
                .Select(a => $"{a.Id} {a.Category} {a.ActionType} {a.AggregateId} {a.Message} {a.Payload}"));
        }
        var before = await TrailAsync();
        Assert.Contains(r.ArrestId.ToString(), before, StringComparison.OrdinalIgnoreCase);

        await AfterCommit.RunAsync(null, CancellationToken.None); // the second look, which an order that removes something has

        Assert.Equal(before, await TrailAsync());
        Assert.DoesNotContain(Executor.Said.Lines, l => l.Level >= Microsoft.Extensions.Logging.LogLevel.Warning);
    }

    [Fact]
    public async Task A_deleted_or_already_restricted_record_is_marked_beside_what_it_carries()
    {
        var r = await ArrestAsync();
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, r.ArrestId, RestrictionCategories.Sensitive, "Informant."));
        var citation = await CitationAsync(r.NameId, "CT-26-ND");
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.CitationRecord, citation));
        await using (var db = CreateDb())
            await db.Citations.Where(c => c.Id == citation).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsDeleted, true));

        await CarryOutAsync(orderId);

        Assert.Equal(RecordRestrictions.Sensitive | Marked, await MarksOfAsync(r.ArrestId));
        Assert.Equal(Marked, await MarksOfAsync(citation)); // one that is undeleted comes back restricted
        Assert.All((await OrderInDbAsync(orderId)).ScopeLines, l => Assert.True(l.WasRestricted));
        await LiftAsync(orderId);
        Assert.Equal((RecordRestrictions.Sensitive, RecordRestrictions.None), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(citation)));
    }

    [Fact]
    public async Task Nothing_is_marked_when_a_record_is_gone_or_the_journal_cannot_be_written_and_no_visitor_of_the_demo_restricts()
    {
        var r = await ArrestAsync();
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));

        ActAsDemoVisitor();
        Assert.Equal(CourtOrderRules.DemoCode, (await RefusedAsync(orderId)).Code);
        ActAsDemoVisitor(false);
        Executor.JournalFails = new IOException("No space left on device");
        Assert.Equal("court-order.journal", (await RefusedAsync(orderId)).Code);
        Executor.JournalFails = null;
        await using (var db = CreateDb())
        {
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys=OFF");
            await db.Arrests.Where(a => a.Id == r.ArrestId).ExecuteDeleteAsync();
        }
        var gone = await RefusedAsync(orderId);
        Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, gone.Code);
        Assert.StartsWith("The order was not carried out, and nothing was restricted. Line 1:", gone.Message, StringComparison.Ordinal);
        Assert.Equal(RecordRestrictions.None, await MarksOfAsync(r.ArrestId));
        Assert.Empty(await JournalAsync());
    }

    [Fact]
    public async Task A_case_is_restricted_with_its_report_and_never_alone()
    {
        var r = await ArrestAsync();
        var caseId = await OpenCaseAsync(r.IncidentId);
        var orderId = await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasNondisclosure);
        AddCourtOrderScopeLineCommand Line(string type, Guid id) => new(orderId, null, type, id, CourtOrders.Restrict, r.NameId);

        Assert.Equal(CourtOrders.CaseAloneCode, (await RefusedAsync(() => Send(Line(CourtOrders.CaseRecord, caseId)))).Code);
        await Send(Line(CourtOrders.IncidentRecord, r.IncidentId));
        await Send(Line(CourtOrders.CaseRecord, caseId));

        // The report comes off the order again: whoever declares the scope complete is told, and not of which kind of record.
        var lines = (await GetAsync(orderId)).ScopeLines;
        var (report, ofCase) = (lines.Single(l => l.RecordId == r.IncidentId), lines.Single(l => l.RecordId == caseId));
        await Send(new RemoveCourtOrderScopeLineCommand(orderId, null, report.Id));
        Assert.Equal(CourtOrders.CaseAloneCode, (await RefusedAsync(() =>
            Send(new ChangeCourtOrderScopeLineCommand(orderId, null, ofCase.Id, CourtOrders.Restrict, r.NameId)))).Code);
        await Send(new SetAsideCourtOrderCandidatesCommand(orderId, null,
            [.. (await Send(new GetCourtOrderCandidatesQuery(orderId)))!.Candidates.Where(c => c.Decision == GetCourtOrderCandidatesHandler.Undecided)
                .Select(c => new CourtOrderCandidateRef(c.RecordType, c.RecordId))], CourtOrders.DifferentPerson));
        var refused = await RefusedAsync(() => Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null)));
        Assert.Equal(CourtOrders.CaseAloneCode, refused.Code);
        Assert.DoesNotContain("case", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("report", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    // ---- Lifting it ----

    [Fact]
    public async Task Two_people_lift_an_order_and_its_records_are_public_again()
    {
        var r = await ArrestAsync();
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        await CarryOutAsync(orderId);

        await Send(new LiftCourtOrderCommand(orderId, null, $"  {Vacated} "));
        var asked = (await GetAsync(orderId)).Lift!;
        Assert.Equal((Vacated, UserA, null, null, false), (asked.Authority, asked.Asked!.ByUserId, asked.LiftedAtUtc, asked.Confirmed, asked.CanBeConfirmedByCaller));
        Assert.Equal(Marked, await MarksOfAsync(r.ArrestId)); // nothing yet
        var version = await VersionAsync(orderId);
        Assert.Equal("court-order.second-person", (await RefusedAsync(() => Send(new ConfirmCourtOrderLiftCommand(orderId, version)))).Code);

        var before = await RecordsAsync();
        ActAs(Supervisor, AgencyA);
        Assert.True((await GetAsync(orderId)).Lift!.CanBeConfirmedByCaller);
        await Send(new ConfirmCourtOrderLiftCommand(orderId, version));

        Assert.Equal(before, await RecordsAsync());
        Assert.Equal((RecordRestrictions.None, RecordRestrictions.None), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(r.IncidentId)));
        var lifted = await GetAsync(orderId);
        Assert.Equal((CourtOrders.CarriedOut, Supervisor), (lifted.Status, lifted.Lift!.Confirmed!.ByUserId));
        Assert.True(lifted.Lift is { LiftedAtUtc: not null, CanBeConfirmedByCaller: false });
        var entry = (await JournalAsync())[^1];
        Assert.Equal((CourtOrderJournalEntry.Lifted, orderId, orderId, (await OrderInDbAsync(orderId)).Lift!.JournalEntryId),
            (entry.Disposition, entry.OrderId, entry.LineId, entry.Id));
        Assert.NotNull(entry.CompletedAtUtc);
        foreach (var never in new[] { r.ArrestId, r.IncidentId, r.NameId })
            Assert.DoesNotContain(never.ToString(), entry.Content, StringComparison.OrdinalIgnoreCase);

        // Once is once.
        var status = await RefusedAsync(() => Send(new LiftCourtOrderCommand(orderId, null, Vacated)));
        Assert.Equal(("court-order.status", "The order has already been lifted."), (status.Code, status.Message));
        Assert.Equal("court-order.status", (await RefusedAsync(() => Send(new CancelCourtOrderLiftCommand(orderId, null)))).Code);
    }

    [Fact]
    public async Task What_restricted_the_records_by_the_order_stops_when_it_is_lifted_and_not_before()
    {
        var r = await ArrestAsync();
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        await CarryOutAsync(orderId);

        async Task<(int Named, bool Printed, bool Booking)> SaidAsync()
        {
            await using var scope = Provider.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
            using var system = SystemAccess.Begin();
            var settings = await AgencySettings.ReadAsync(db, AgencyA, CancellationToken.None);
            return ((await ReleaseDecideReads.NondisclosedNamesAsync(db, db.Access, r.IncidentId, CancellationToken.None)).Count,
                await NondisclosureMarking.ForRecordAsync(db, r.ArrestId, CancellationToken.None) is not null,
                (await ArrestForBookingReader.StatesAsync(db, settings, AgencyA, [r.ArrestId], CancellationToken.None)).Single().Facts.UnderNondisclosure);
        }
        Assert.Equal((1, true, true), await SaidAsync());
        await Send(new LiftCourtOrderCommand(orderId, null, Vacated));
        Assert.Equal((1, true, true), await SaidAsync());
        await ConfirmLiftAsync(orderId);
        Assert.Equal((0, false, false), await SaidAsync());

        // Another order on the report since: the lifted one's person is not withheld again, and only the other's law is printed.
        var other = await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3));
        await CarryOutAsync(await RestrictingAsync(CourtOrderKinds.GenericRestrict, "Example Code sec. 5.01", other, (CourtOrders.IncidentRecord, r.IncidentId)));
        await using var read = Provider.CreateAsyncScope();
        var records = read.ServiceProvider.GetRequiredService<IApplicationDbContext>();
        using var asSystem = SystemAccess.Begin();
        Assert.Equal([other], (await ReleaseDecideReads.NondisclosedNamesAsync(records, records.Access, r.IncidentId, CancellationToken.None)).Select(n => n.NameId));
        Assert.Equal($"{NondisclosureMarking.Restricted} (Example Code sec. 5.01). {NondisclosureMarking.NotForRelease}", await NondisclosureMarking.ForRecordAsync(records, r.IncidentId, CancellationToken.None));
    }

    [Fact]
    public async Task A_copy_in_preparation_is_decided_again_when_the_order_is_lifted()
    {
        var r = await ArrestAsync();
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        await CarryOutAsync(orderId);
        var copyId = await DraftReleaseCopyAsync(r.IncidentId);
        async Task<(int Withheld, int Undecided)> CopyAsync()
        {
            var copy = (await Send(new GetReleaseCopyQuery(copyId)))!;
            return (copy.Sections.SelectMany(s => s.Elements).Count(e => e.Protection == nameof(ReleaseProtection.Withheld)), copy.Undecided);
        }
        var under = await CopyAsync();
        Assert.True(under is { Withheld: > 0, Undecided: 0 }, under.ToString());

        await LiftAsync(orderId);

        Assert.Equal((0, under.Withheld), await CopyAsync());
        Assert.Equal("release.changed", (await Assert.ThrowsAsync<DomainException>(() => IssueReleaseCopyAsync(copyId))).Code);
    }

    [Fact]
    public async Task A_record_that_another_order_restricts_stays_restricted()
    {
        var r = await ArrestAsync();
        var first = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        await CarryOutAsync(first);
        var second = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutAsync(second);
        // One that names the report and is not carried out keeps nothing.
        await NondisclosureAsync(r.NameId, (CourtOrders.IncidentRecord, r.IncidentId));

        await LiftAsync(first);
        Assert.Equal((Marked, RecordRestrictions.None), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(r.IncidentId)));
        await LiftAsync(second);
        Assert.Equal(RecordRestrictions.None, await MarksOfAsync(r.ArrestId));
    }

    [Fact]
    public async Task A_lift_is_confirmed_as_it_was_shown_and_can_be_taken_back()
    {
        var r = await ArrestAsync();
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        Assert.Equal("court-order.status", (await RefusedAsync(() => Send(new LiftCourtOrderCommand(orderId, null, Vacated)))).Code); // not carried out
        await CarryOutAsync(orderId);

        await Send(new LiftCourtOrderCommand(orderId, null, "An order nobody can find"));
        var shown = await VersionAsync(orderId);
        await Send(new LiftCourtOrderCommand(orderId, null, Vacated)); // takes its place
        ActAs(Supervisor, AgencyA);
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new ConfirmCourtOrderLiftCommand(orderId, shown)));
        await Send(new CancelCourtOrderLiftCommand(orderId, null));

        Assert.Null((await GetAsync(orderId)).Lift);
        var version = await VersionAsync(orderId);
        Assert.Equal("court-order.status", (await RefusedAsync(() => Send(new ConfirmCourtOrderLiftCommand(orderId, version)))).Code);
        Assert.Equal(Marked, await MarksOfAsync(r.ArrestId));
    }

    [Fact]
    public async Task Whoever_cannot_open_a_record_of_the_order_neither_asks_for_its_lift_nor_confirms_it()
    {
        var r = await ArrestAsync();
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutAsync(orderId);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, r.ArrestId, RestrictionCategories.Sensitive, "Informant."));
        await Send(new LiftCourtOrderCommand(orderId, null, Vacated));

        ActAs(Supervisor, AgencyA);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedSensitive])));
        Assert.False((await GetAsync(orderId)).Lift!.CanBeConfirmedByCaller);
        var version = await VersionAsync(orderId);
        Assert.Equal("court-order.scope.unreadable", (await RefusedAsync(() => Send(new ConfirmCourtOrderLiftCommand(orderId, version)))).Code);
        Assert.Equal("court-order.scope.unreadable", (await RefusedAsync(() => Send(new LiftCourtOrderCommand(orderId, null, "Another")))).Code);
    }

    [Fact]
    public async Task No_order_that_removes_is_lifted_and_a_lift_that_cannot_be_journaled_is_not_one()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutAsync(orderId);
        await Send(new LiftCourtOrderCommand(orderId, null, Vacated));
        ActAs(Supervisor, AgencyA);
        var version = await VersionAsync(orderId);
        ActAsDemoVisitor();
        Assert.Equal(CourtOrderRules.DemoCode, (await RefusedAsync(() => Send(new ConfirmCourtOrderLiftCommand(orderId, version)))).Code);
        ActAsDemoVisitor(false);
        Executor.JournalFails = new IOException("No space left on device");
        Assert.Equal("court-order.journal", (await RefusedAsync(() => Send(new ConfirmCourtOrderLiftCommand(orderId, version)))).Code);
        Executor.JournalFails = null;
        ActAs(UserA, AgencyA);

        // Another order takes the arrest away for good; the first is lifted all the same, and has nothing left to open.
        var removal = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutAsync(removal);
        Assert.Equal("court-order.status", (await RefusedAsync(() => Send(new LiftCourtOrderCommand(removal, null, Vacated)))).Code);
        await ConfirmLiftAsync(orderId);
        Assert.True((await OrderInDbAsync(orderId)).IsLifted);
    }
}
