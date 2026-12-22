using System.Text.Json;
using Authority.Records.Testing;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.RestoreArrest;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Shared.Infrastructure.Attachments;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The return package (roadmap 1.20 PR 4, D14) through the real pipeline on SQLite: every record a Remove line takes, whole,
/// in one numbered print for the court; only for an order that could be carried out now, by someone who can read all of it;
/// and a trail that says the order's package was printed and nothing of what was in it.
/// </summary>
public sealed class CourtOrderReturnPackageTests : CourtOrderCarryOutHarness
{
    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IRecordFileStore>(new MemoryRecordFileStore());
        services.AddSingleton<IAttachmentScanner, NoAttachmentScanner>();
    }

    private static string Text(RecordReport report) => JsonSerializer.Serialize(report.Sections.Select(s => new { s.Title, Blocks = s.Blocks.Cast<object>() }));

    private static ReportTable Contents(RecordReport report) => Assert.IsType<ReportTable>(Assert.Single(report.Sections[0].Blocks, b => b is ReportTable));

    [Fact]
    public async Task Every_removed_record_is_printed_whole_after_a_cover_that_lists_them()
    {
        var r = await ArrestAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, r.ArrestId, "Arrest narrative", "Taken into custody at the scene."));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "The register was short by forty dollars."));
        // The agency prints an arrest with no optional section by default; the court gets every one all the same.
        await Send(new SetAgencyConfigurationCommand(
            ConfigurationKeys.ArrestPrintSectionsOff, string.Join(",", PrintSections.Arrest)));
        await OpenCaseAsync(r.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.NameRecord, r.NameId));

        var report = await Send(new PrintCourtOrderReturnPackageCommand(orderId));

        var number = (await GetAsync(orderId)).Number;
        Assert.Equal(("Return package", $"Court order {number}", (string?)null), (report.Title, report.RecordLabel, report.Watermark));
        Assert.Equal(Court, report.Header.Recipient);
        Assert.Equal(PrintCourtOrderReturnPackageHandler.Marking, report.Header.Marking);
        Assert.DoesNotContain(ConfigurationKeys.PrintInternalCopyLine, report.Header.Marking);
        Assert.Empty(report.NotIncluded);

        var cover = Assert.IsType<ReportFields>(report.Sections[0].Blocks[0]);
        Assert.Contains(cover.Fields, f => f is { Label: "Cause number", Value: CauseNumber });
        Assert.Contains(cover.Fields, f => f is { Label: "Person named in the order", Value: SubjectName });
        Assert.Contains(report.Sections[0].Blocks, b => b is ReportNote { Text: PrintCourtOrderReturnPackageHandler.NeverPrinted });
        // In the scope's order, the incident's case with it though no line names it (D14).
        Assert.Equal(["Arrest report", "Incident report", "Case report", "Name record"], Contents(report).Rows.Select(x => x[2]));
        // A name's report lists none of its files, and the cover says so rather than that there are none (1.8, D12).
        Assert.Equal(["None", "None", "None", "Not listed on this report"], Contents(report).Rows.Select(x => x[4]));
        Assert.Contains(report.Sections[0].Blocks, b => b is ReportNote note && note.Text.EndsWith(PrintCourtOrderReturnPackageHandler.NameFiles, StringComparison.Ordinal));

        // Whole: every section the record's own print can have, but the incident's summary of the case that follows in full.
        List<string> CodesOf(string label) => report.Sections.Where(s => s.Title.StartsWith(label + ":", StringComparison.Ordinal)).Select(s => s.Code).ToList();
        Assert.Equal([PrintSections.Front, .. PrintSections.Arrest], CodesOf("Arrest AR-26-CO1"));
        Assert.Equal([PrintSections.Front, .. PrintSections.Incident.Where(s => s != PrintSections.Case)],
            CodesOf((string)Contents(report).Rows[1][1]!));
        Assert.Equal([PrintSections.Front, .. PrintSections.CaseReport], CodesOf((string)Contents(report).Rows[2][1]!));
        var text = Text(report);
        Assert.Contains("Taken into custody at the scene.", text);
        Assert.Contains("The register was short by forty dollars.", text);
    }

    [Fact]
    public async Task The_package_is_one_logged_output_and_the_trail_names_the_order_alone()
    {
        var r = await ArrestAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        DateTime before;
        await using (var db = CreateDb())
            before = await db.AuditLogReadModels.IgnoreQueryFilters().MaxAsync(a => a.OccurredOnUtc);

        var report = await Send(new PrintCourtOrderReturnPackageCommand(orderId));

        await using var read = CreateDb();
        var output = await read.RecordOutputs.IgnoreQueryFilters().SingleAsync();
        Assert.Equal((RecordOutputs.CourtOrderReturnPackage, AuditSubjects.CourtOrder, (Guid?)orderId, PrintSections.Front, (string?)null, RecordOutputs.Completed),
            (output.OutputType, output.SubjectRecordType, output.SubjectId, output.Sections, output.Recipient, output.Outcome));
        Assert.Equal(report.Header.OutputNumber, output.DisplayNumber);

        var rows = await read.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects).Where(a => a.OccurredOnUtc > before).ToListAsync();
        Assert.Contains(rows, a => a.RequestName == nameof(PrintCourtOrderReturnPackageCommand) && a.Outcome == AuditOutcomes.Succeeded);
        Assert.Contains(rows, a => a.ActionType == "Printed" && a.Message.StartsWith("Court order return package", StringComparison.Ordinal));
        Assert.All(rows.Where(a => a.RequestName != null), a => Assert.Equal([orderId], Named(a)));
        string[] records = [r.ArrestId.ToString(), r.IncidentId.ToString(), r.NameId.ToString(), "AR-26-CO1"];
        Assert.All(rows, a => Assert.All([.. Typed, .. records], t => Assert.DoesNotContain(t, a.Message + a.Payload)));
        var outbox = await read.OutboxMessages.IgnoreQueryFilters().Where(o => o.OccurredOnUtc > before).Select(o => o.Content).ToListAsync();
        Assert.All(outbox, o => Assert.All([.. Typed, .. records], t => Assert.DoesNotContain(t, o)));
    }

    [Fact]
    public async Task An_order_that_could_not_be_carried_out_now_prints_nothing()
    {
        var r = await ArrestAsync();
        async Task RefusedAsync(string code, Guid orderId)
        {
            Assert.Equal(code, (await Assert.ThrowsAsync<DomainException>(() => Send(new PrintCourtOrderReturnPackageCommand(orderId)))).Code);
        }

        // Not confirmed; final nowhere on record; on hold.
        var orderId = await LogAsync(finalOn: null);
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove));
        await RefusedAsync("court-order.status", orderId);
        await ConfirmAsync(orderId);
        await RefusedAsync("court-order.date", orderId);

        var final = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await Send(new HoldCourtOrderCommand(final, null, CourtOrders.AppealPending));
        await RefusedAsync("court-order.hold", final);
        await Send(new ReleaseCourtOrderHoldCommand(final, null));
        await Send(new PrintCourtOrderReturnPackageCommand(final));

        // An order that keeps its records returns none.
        var kept = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(kept, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Retain, Note: "Paragraph 6", RetainClosed: false));
        await ConfirmAsync(kept);
        await RefusedAsync("court-order.disposition", kept);

        await using var db = CreateDb();
        Assert.Equal(1, await db.RecordOutputs.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task A_deleted_record_is_restored_before_its_package_is_printed()
    {
        var r = await ArrestAsync();
        await Send(new SoftDeleteArrestCommand(r.ArrestId));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new PrintCourtOrderReturnPackageCommand(orderId)));
        Assert.Equal("court-order.deleted", refused.Code);
        Assert.DoesNotContain("AR-26-CO1", refused.Message);

        await Send(new RestoreArrestCommand(r.ArrestId));
        Assert.Single(Contents(await Send(new PrintCourtOrderReturnPackageCommand(orderId))).Rows);
    }

    [Fact]
    public async Task Only_someone_who_can_read_every_part_of_every_record_prints_it()
    {
        var r = await ArrestAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));

        ActWith(new HashSet<string>(Clerk.Except([Permissions.CourtOrderCarryOut])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PrintCourtOrderReturnPackageCommand(orderId)));
        // The register's own read, without which the order is not found.
        ActWith(new HashSet<string>(Clerk.Except([Permissions.CourtOrderRead])));
        Assert.Equal("Court order record not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PrintCourtOrderReturnPackageCommand(orderId)))).Message);
        foreach (var need in PrintCourtOrderReturnPackageHandler.Needs)
        {
            ActWith(new HashSet<string>(Clerk.Except([need])));
            var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PrintCourtOrderReturnPackageCommand(orderId)));
            Assert.DoesNotContain(need, refused.Message);
            // Held for some records only, it would leave a linked record out of a report and say nothing.
            ActWith(Clerk, new Dictionary<string, PermissionScope> { [need] = PermissionScope.Own });
            Assert.Contains("for the whole agency",
                (await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new PrintCourtOrderReturnPackageCommand(orderId)))).Message);
        }
        ActWith(Clerk);

        // Another agency's order is not found.
        ActAs(UserB, AgencyB);
        Assert.Equal("Court order record not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new PrintCourtOrderReturnPackageCommand(orderId)))).Message);
        await using var db = CreateDb();
        Assert.Empty(await db.RecordOutputs.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public async Task A_restricted_record_is_refused_to_a_clerk_who_may_not_see_it_and_its_print_is_audited_without_the_order()
    {
        var r = await ArrestAsync("AR-26-JUV", "Quillfeather", "Marlowe", DateTime.UtcNow.Date.AddYears(-14));
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedJuvenile])));
        Assert.Equal("court-order.scope.unreadable",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new PrintCourtOrderReturnPackageCommand(orderId)))).Code);

        ActAs(UserA, AgencyA);
        ActWith(Clerk);
        var report = await Send(new PrintCourtOrderReturnPackageCommand(orderId));
        Assert.EndsWith("Contains juvenile information.", report.Header.Marking);

        // 1.3 D22: opening a restricted record is always on its trail. D25: nothing there says that an order reached it.
        await using var db = CreateDb();
        var opened = await db.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects)
            .SingleAsync(a => a.EventType == IRestrictedRecordAccessLog.Opened && a.Category == nameof(AuditKind.Print));
        Assert.Equal((r.ArrestId, nameof(PrintArrestReportCommand), (Guid?)UserA),
            (Assert.Single(Named(opened))!.Value, opened.RequestName!, opened.UserId));
        Assert.DoesNotContain("ourt order", opened.Message + opened.Payload);
        Assert.DoesNotContain(orderId.ToString(), opened.Message + opened.Payload);
        var order = await db.AuditLogReadModels.IgnoreQueryFilters()
            .SingleAsync(a => a.RequestName == nameof(PrintCourtOrderReturnPackageCommand) && a.Outcome == AuditOutcomes.Succeeded);
        Assert.NotEqual(order.CorrelationId, opened.CorrelationId);
    }

    [Fact]
    public async Task A_protected_victims_files_are_named_on_the_incidents_own_row_and_never_on_the_orders()
    {
        await using var uploads = new TestUploads();
        var r = await ArrestAsync();
        var victim = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1980, 6, 1));
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        var pseudonymId = await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Incident, r.IncidentId,
            await uploads.BufferAsync(TestUploads.Jpeg()), "ScenePhotograph", "Front door"));
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId));

        var report = await Send(new PrintCourtOrderReturnPackageCommand(orderId));

        Assert.Equal("1 file", Contents(report).Rows[0][4]);
        await using var db = CreateDb();
        var order = await db.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects)
            .SingleAsync(a => a.RequestName == nameof(PrintCourtOrderReturnPackageCommand) && a.Outcome == AuditOutcomes.Succeeded);
        Assert.Equal([orderId], Named(order));

        // 1.27: a holder's view of a protected victim's file is always in the trail, as the incident's own print writes it.
        var shown = await db.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects)
            .SingleAsync(a => a.RequestName == nameof(PrintIncidentReportCommand));
        Assert.Equal([(AuditSubjects.Incident, (Guid?)r.IncidentId), (AuditSubjects.VictimPseudonym, pseudonymId)],
            shown.Subjects.OrderBy(s => s.RecordType).Select(s => (s.RecordType, s.RecordId)));
        Assert.Equal((nameof(AuditKind.Print), AuditOutcomes.Succeeded, (Guid?)UserA), (shown.Category, shown.Outcome, shown.UserId));
        Assert.NotEqual(order.CorrelationId, shown.CorrelationId);
        Assert.DoesNotContain("ourt order", shown.Message + shown.Payload);
        Assert.DoesNotContain(orderId.ToString(), shown.Message + shown.Payload);

        // The one difference from that print's own row: it says how long it took and how much it sent.
        await Send(new PrintIncidentReportCommand(r.IncidentId));
        var ordinary = (await db.AuditLogReadModels.IgnoreQueryFilters().Include(a => a.Subjects).AsNoTracking()
            .Where(a => a.RequestName == nameof(PrintIncidentReportCommand)).ToListAsync()).Single(a => a.Id != shown.Id);
        Assert.Equal((ordinary.Message, ordinary.Payload, ordinary.EventType, ordinary.ActionType, ordinary.Severity),
            (shown.Message, shown.Payload, shown.EventType, shown.ActionType, shown.Severity));
        Assert.Equal(Named(ordinary).Order(), Named(shown).Order());
    }

    [Fact]
    public async Task A_record_linked_to_one_in_the_package_that_the_clerk_cannot_see_refuses_the_print()
    {
        var r = await ArrestAsync();
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId));
        await Send(new RestrictRecordCommand(CourtOrders.ArrestRecord, r.ArrestId, nameof(RecordRestrictions.Internal), "Internal inquiry."));

        // The incident is open to this clerk, and its report would leave the arrest out without a word.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedInternal])));
        Assert.DoesNotContain("AR-26-CO1", Text(await Send(new PrintIncidentReportCommand(r.IncidentId))));
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new PrintCourtOrderReturnPackageCommand(orderId)));
        Assert.Equal("court-order.scope.unreadable", refused.Code);
        Assert.DoesNotContain("AR-26-CO1", refused.Message);

        ActAs(UserA, AgencyA);
        ActWith(Clerk);
        Assert.Contains("AR-26-CO1", Text(await Send(new PrintCourtOrderReturnPackageCommand(orderId))));
    }

    [Fact]
    public void Each_records_rows_are_named_for_a_request_the_record_has_anyway()
    {
        // A name only this package used would say, on the record's own trail, that an order reached it (D25).
        Assert.Equal(
            [nameof(PrintArrestReportCommand), nameof(GetCitationByIdQuery), nameof(PrintIncidentReportCommand), nameof(PrintCaseReportCommand), nameof(PrintNameReportCommand)],
            new[] { CourtOrders.ArrestRecord, CourtOrders.CitationRecord, CourtOrders.IncidentRecord, CourtOrders.CaseRecord, CourtOrders.NameRecord }
                .Select(t => PrintCourtOrderReturnPackageHandler.OpenedAs(t).RequestName));
        Assert.All([CourtOrders.ArrestRecord, CourtOrders.CitationRecord, CourtOrders.IncidentRecord, CourtOrders.CaseRecord, CourtOrders.NameRecord], type =>
        {
            var (name, kind) = PrintCourtOrderReturnPackageHandler.OpenedAs(type);
            var request = Assert.Single(typeof(PrintCourtOrderReturnPackageCommand).Assembly.GetTypes(), t => t.Name == name);
            Assert.Equal(kind, Assert.Single(request.GetCustomAttributes(typeof(AuditedAttribute), false).Cast<AuditedAttribute>()).Kind);
        });
    }
}
