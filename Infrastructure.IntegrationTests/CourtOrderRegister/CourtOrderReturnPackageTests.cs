using System.Text.Json;
using Authority.Records.Testing;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.RestoreArrest;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.ModuleAccess.Commands.SetAgencyModule;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Violations;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The return package (roadmap 1.20 PR 4, D14) through the real pipeline on SQLite: every record a Remove line takes, whole,
/// in one numbered print for the court; only for an order that could be carried out now, by someone who can read all of it;
/// and a trail that says the order's package was printed and nothing of what was in it.
/// </summary>
public sealed class CourtOrderReturnPackageTests : CourtOrderCarryOutHarness
{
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

        // Whole: every section the record's own print can have, but the incident's summary of the case that follows in full and the
        // family violence section nobody answered on a report with no sign of any (FamilyViolenceProtectionTests prints one); then
        // what the record holds that its report leaves out, where there is any (CourtOrderReturnPackageContentTests).
        List<string> CodesOf(string label) => report.Sections.Where(s => s.Title.StartsWith(label + ":", StringComparison.Ordinal)).Select(s => s.Code).ToList();
        Assert.Equal([PrintSections.Front, .. PrintSections.Arrest, RecordRemainderBuilder.Section], CodesOf("Arrest AR-26-CO1"));
        Assert.Equal([PrintSections.Front, .. PrintSections.Incident.Where(s => s is not (PrintSections.Case or PrintSections.FamilyViolence))],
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
    public async Task An_arrest_no_longer_a_juveniles_is_refused_to_a_clerk_its_relatives_names_are_withheld_from()
    {
        var r = await ArrestAsync();
        var held = new DateTime(2026, 1, 11, 18, 0, 0, DateTimeKind.Utc);
        var custody = new ArrestCustody(JurisdictionId, AgencyA, r.ArrestId);
        custody.Set(new ArrestCustodyEntry(ArrestCustodyAnswers.ProcessingOffice,
            Juvenile: new(ParentName: "Quillon Parentname", ParentRelation: JuvenileAdults.Parent, ParentToldAtUtc: held.AddMinutes(1))), held, held.AddDays(1), UserA, juvenile: true);
        await using (var db = CreateDb())
        {
            db.Add(custody);
            await db.SaveChangesAsync();
        }
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));

        // Post-MVP item 6, D11: an adult by the dates on file, so anybody opens the arrest, but not the names of a child's relatives.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedJuvenile])));
        Assert.Equal("court-order.scope.unreadable",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new PrintCourtOrderReturnPackageCommand(orderId)))).Code);

        ActAs(UserA, AgencyA);
        ActWith(Clerk);
        Assert.Contains("Quillon Parentname", Text(await Send(new PrintCourtOrderReturnPackageCommand(orderId))));
    }

    [Fact]
    public async Task A_protected_victims_files_are_named_on_the_incidents_own_row_and_never_on_the_orders()
    {
        var r = await ArrestAsync();
        var victim = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1980, 6, 1));
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        var pseudonymId = await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await AddFileAsync(AttachmentOwnerTypes.Incident, r.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId));

        // Without records.pseudonym the file is listed as withheld, so the report is not whole and nothing is printed.
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RecordsPseudonym])));
        Assert.Equal("court-order.scope.unreadable",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new PrintCourtOrderReturnPackageCommand(orderId)))).Code);
        ActWith(Clerk);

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

        // As that print's own row reads, but for how long it took and how much it sent.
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
    public async Task A_citation_is_printed_with_every_field_it_holds()
    {
        var r = await ArrestAsync();
        var citationId = await CitationAsync(r.NameId, "CT-26-CO1", r.IncidentNumber);
        TestCitationChoices choices;
        await using (var db = CreateDb())
            choices = TestCitationChoices.Seed(db, JurisdictionId, AgencyA);
        async Task<Guid> ItemAsync(string type, string label)
        {
            await using var db = CreateDb();
            var item = new PicklistItem(JurisdictionId, AgencyA, type, label.ToUpperInvariant(), label, sortOrder: 1);
            db.PicklistItems.Add(item);
            await db.SaveChangesAsync();
            return item.Id;
        }
        await Send(Versioned(new SaveCitationPageCommand(citationId, r.NameId, "Speeding on Larkspur", DateTime.UtcNow.Date.AddDays(-30).AddHours(12),
            choices.CourtId, "CT-26-CO1", choices.LocationId,
            new NameSnapshotInput(NameTypes.Person, "Quillfeather", "Marlowe", "Ansel", await ItemAsync(PicklistTypes.Sex, "Sexlabel"),
                await ItemAsync(PicklistTypes.Race, "Racelabel"), new DateTime(1990, 4, 12), "DL5550001", await ItemAsync(PicklistTypes.State, "Statelabel"),
                71, 188, await ItemAsync(PicklistTypes.HairColor, "Hairlabel"), await ItemAsync(PicklistTypes.EyeColor, "Eyelabel"),
                await ItemAsync(PicklistTypes.Suffix, "Suffixlabel"), "Birthplace", "FBI5550002", "LOC5550003", "512-555-0101", "11", "512-555-0102", "12",
                "512-555-0103", "13", "123-45-6789", IsCitizen: true, new DateTime(2026, 1, 2), new NameSnapshotAddressDto(null, null, "1 First Ln"),
                new NameSnapshotAddressDto(null, null, "2 Second Ln"), await ItemAsync(PicklistTypes.Ethnicity, "Ethnicitylabel")),
            new CitationOfficerProfileInput(null, null, "M. Chen", "Police Officer", "Badge231", "Unit2B21"),
            new CitationTexasDetailsInput("DKT-77", "PG-78"),
            new CitationVehicleInput("PLT0001", null, 2027, 2019, "Makename", "Stylename", "Colorname", IsCommercial: true, CarriesHazardousMaterial: true),
            new CitationOffenseDetailsInput(choices.ViolationSourceTypeId, "545.351", await ItemAsync(PicklistTypes.ViolationGroup, "Grouplabel"),
                "Primarytext", 72, 55, await ItemAsync(PicklistTypes.SpeedBand, "Bandlabel"), "Othertext", "Occurredtext",
                DateTime.UtcNow.Date.AddDays(-5).AddHours(9), choices.CourtLocationId, new DateTime(2026, 2, 3), "Complainantsig", "Defendantsig",
                "Bondnote", "RCPT-79", DefendantDemandedEarlierHearing: true),
            ViolationFlags: [ViolationFlagKey.ImproperLeftTurn])));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Citation, citationId, "Notes", "Said the speedometer was broken.",
            KindId: await ItemAsync(PicklistTypes.NarrativeKind, "Kindlabel")));
        await AddFileAsync(AttachmentOwnerTypes.Citation, citationId);
        var orderId = await ConfirmedAsync((CourtOrders.CitationRecord, citationId));

        var report = await Send(new PrintCourtOrderReturnPackageCommand(orderId));

        Assert.Equal(["Citation CT-26-CO1", "Citation", "Draft, never completed", "1 file"], Contents(report).Rows[0].Skip(1));
        var text = Text(report with { Sections = report.Sections.Skip(1).ToList() }); // the cover names the person too
        Assert.All(
        [
            "Municipal Court", "Speeding on Larkspur", "100 Main St", "M. Chen, Police Officer, Badge231", "Unit2B21",
            "Quillfeather, Marlowe Ansel", "Suffixlabel", "US citizen", "04/12/1990", "Birthplace", "01/02/2026", "Sexlabel", "Racelabel", "Ethnicitylabel", "188 lb",
            "Hairlabel", "Eyelabel", "***-**-6789", "Statelabel DL5550001", "FBI5550002", "LOC5550003", "1 First Ln", "2 Second Ln", "512-555-0101 ext. 11",
            "512-555-0102 ext. 12", "512-555-0103 ext. 13", "2019 Colorname Makename Stylename", "PLT0001 2027", "Hazardous material",
            "Primarytext", "State Statute", "545.351", "Grouplabel", "72 mph", "55 mph", "Bandlabel", ViolationFlagCatalog.Label(ViolationFlagKey.ImproperLeftTurn),
            "Othertext", "Occurredtext", "200 Court St", "Demanded by the defendant", "02/03/2026", "Complainantsig", "Defendantsig", "Bondnote", "RCPT-79",
            "DKT-77", "PG-78", "Kindlabel: Notes", "Said the speedometer was broken.", "Front door",
        ], (string value) => Assert.Contains(value, text));
        Assert.DoesNotContain("123-45-6789", text);

        // A field added to what a citation holds is added to its report and to the list above, or the court is not given it.
        Assert.Equal((33, 6, 9, 2, 17), (typeof(NameSnapshotDto).GetProperties().Length, typeof(CitationOfficerProfileDto).GetProperties().Length,
            typeof(CitationVehicleDto).GetProperties().Length, typeof(CitationTexasDetailsDto).GetProperties().Length, typeof(CitationOffenseDetailsDto).GetProperties().Length));
    }

    [Fact]
    public async Task With_cases_switched_off_the_incident_is_printed_and_says_its_case_is_not()
    {
        var r = await ArrestAsync();
        await OpenCaseAsync(r.IncidentId);
        var orderId = await ConfirmedAsync((CourtOrders.IncidentRecord, r.IncidentId));
        await Send(new SetAgencyModuleCommand(ModuleCatalog.Cases, Enabled: false, ExpectedVersion: 0));
        // As sign-in gives them: no permission of a module the agency switched off.
        ActWith(new HashSet<string>(Clerk.Where(p => ModuleCatalog.ForPermission(p)?.Key != ModuleCatalog.Cases)));

        var report = await Send(new PrintCourtOrderReturnPackageCommand(orderId));

        Assert.Equal(["Incident report"], Contents(report).Rows.Select(x => x[2]));
        var left = Assert.Single(report.NotIncluded);
        Assert.StartsWith((string)Contents(report).Rows[0][1]!, left);
        Assert.EndsWith("Case (switched off at the agency)", left);
    }

    [Fact]
    public async Task A_long_package_is_printed_in_parts_that_say_so_and_hold_each_record_once()
    {
        const int most = PrintCourtOrderReturnPackageHandler.MaxRecords;
        var parts = Enumerable.Range(1, 3).Select(n => PrintCourtOrderReturnPackageHandler.PackagePart.Of(2 * most + 1, n)).ToList();
        Assert.Equal([0, most, 2 * most], parts.Select(p => p.Before));
        Assert.Equal("Part 2 of 3: records 51 to 100 of the 101 this order removes.", parts[1].Note);
        Assert.Equal("Part 3 of 3: records 101 to 101 of the 101 this order removes.", parts[2].Note);
        Assert.Null(PrintCourtOrderReturnPackageHandler.PackagePart.Of(most, 1).Note);
        Assert.Equal("court-order.part", Assert.Throws<DomainException>(() => PrintCourtOrderReturnPackageHandler.PackagePart.Of(2 * most + 1, 4)).Code);

        var r = await ArrestAsync();
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        Assert.Equal("court-order.part", (await Assert.ThrowsAsync<DomainException>(() => Send(new PrintCourtOrderReturnPackageCommand(orderId, 2)))).Code);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new PrintCourtOrderReturnPackageCommand(orderId, 0)));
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
