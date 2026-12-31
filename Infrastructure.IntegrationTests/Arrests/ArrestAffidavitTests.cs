using System.Text;
using System.Text.Json;
using Infrastructure.IntegrationTests.Audit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Affidavits;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Arrests.Review;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Locations.Commands.SoftDeleteLocation;
using Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Commands.ReleaseNarrativeLock;
using Modules.Records.Application.Narratives.Commands.RestoreNarrative;
using Modules.Records.Application.Narratives.Commands.SoftDeleteNarrative;
using Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;
using Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Audit.Values;

namespace Infrastructure.IntegrationTests.Arrests;

/// <summary>
/// The probable cause affidavit of an arrest (post-MVP item 12, PR 2; "The affidavit" in <c>Documents/specs/narrative-kinds.md</c>):
/// written, printed, signed on paper, marked as sworn and kept, whatever the arrest's review says. The PDF renderer is the host's;
/// here a print is every word of its model (<see cref="Release.TextReleaseCopyRenderer"/>).
/// </summary>
public sealed class ArrestAffidavitTests : ArrestCustodyHarness, IAsyncLifetime
{
    private const string Facts = "On 14 June 2026 I saw the accused strike the complainant in the 400 block of Main St.";
    private static readonly IReadOnlySet<string> Everything = Permissions.All.ToHashSet();

    public ArrestAffidavitTests()
    {
        ActWith(Everything);
        UserNames[UserA] = "Ula Writer";
        UserNames[UserB] = "Bo Reviewer";
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddScoped<ILifecyclePolicy<Arrest>>(_ => new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>()));
    }

    public async Task InitializeAsync()
    {
        await using var db = CreateDb();
        string[] keys = [ConfigurationKeys.ReportApprovalRequired];
        await db.AgencyConfigurations.Where(c => c.AgencyId == AgencyA && keys.Contains(c.Key)).ExecuteDeleteAsync();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.Arrest));
        await db.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ---- Helpers ----

    /// <summary>An arrest with one charge, an arresting officer (UserA, "Ula Writer", badge 417) and, unless told not to, an incident.</summary>
    private async Task<Guid> ArrestWithOfficerAsync(bool linked = true, DateTime? born = null)
    {
        var arrestId = await ArrestAsync(OffenseLevel.SecondDegreeFelony, born: born);
        await using (var db = CreateDb())
        {
            db.OfficersOfRecord.Add(OfficerOfRecord.ForUser(OfficerOwner.Of(await db.Arrests.SingleAsync(a => a.Id == arrestId)),
                OfficerOfRecordRoles.Arresting, UserA, "Ula Writer", "417", 0, UserA, ArrestedAt));
            await db.SaveChangesAsync();
        }
        if (linked)
            await PrimaryIncidentAsync(arrestId);
        return arrestId;
    }

    /// <summary>Links the arrest to a new report and makes that its primary incident. Its id.</summary>
    private async Task<Guid> PrimaryIncidentAsync(Guid arrestId)
    {
        var incidentId = await LinkedAsync(arrestId);
        await SavePageAsync(arrestId, incidentId);
        return incidentId;
    }

    /// <summary>Gives the incident the date and the place of its offense: 9:15 PM on 14 June 2026 at 100 Main St.</summary>
    private async Task OccurredAsync(Guid incidentId)
    {
        var locationId = await CreateLocationAsync();
        var on = new DateTime(2026, 6, 15, 2, 15, 0, DateTimeKind.Utc);
        await using var db = CreateDb();
        await db.Incidents.Where(i => i.Id == incidentId).ExecuteUpdateAsync(s => s.SetProperty(i => i.OccurredOn, on).SetProperty(i => i.LocationId, locationId));
        await db.IncidentReadModels.Where(i => i.Id == incidentId).ExecuteUpdateAsync(s => s.SetProperty(i => i.OccurredOn, on).SetProperty(i => i.LocationId, locationId));
    }

    private async Task<ArrestAffidavitsDto> AffidavitsAsync(Guid arrestId) => (await Send(new GetArrestAffidavitsQuery(arrestId)))!;

    private async Task<ArrestAffidavitDto> AffidavitAsync(Guid arrestId, Guid affidavitId) =>
        (await AffidavitsAsync(arrestId)).Affidavits.Single(a => a.Id == affidavitId);

    private async Task WriteAsync(Guid arrestId, Guid affidavitId, string text)
    {
        var statement = (await AffidavitAsync(arrestId, affidavitId)).Statement;
        await Send(new AcquireNarrativeLockCommand(statement.Id));
        await Send(Versioned(new UpdateNarrativeContentCommand(statement.Id, statement.Title, text)));
        await Send(new ReleaseNarrativeLockCommand(statement.Id));
    }

    /// <summary>An affidavit with its statement written.</summary>
    private async Task<Guid> WrittenAsync(Guid arrestId, string text = Facts)
    {
        var id = await Send(new StartArrestAffidavitCommand(arrestId));
        await WriteAsync(arrestId, id, text);
        return id;
    }

    private Task<AffidavitFileDto> PrintAsync(Guid arrestId, Guid affidavitId) => Send(new PrintArrestAffidavitCommand(arrestId, affidavitId));

    private static string TextOf(AffidavitFileDto print) => Encoding.UTF8.GetString(print.Content);

    private Task SwearAsync(Guid arrestId, Guid affidavitId, Guid fileId, string before = "Mara Magistrate") =>
        Send(new MarkArrestAffidavitSwornCommand(arrestId, affidavitId, fileId, At(Now.AddMinutes(-2)), OathGiverName: before, OathGiverTitle: "Magistrate"));

    private async Task<Guid> SwornAsync(Guid arrestId, string text = Facts)
    {
        var id = await WrittenAsync(arrestId, text);
        await SwearAsync(arrestId, id, (await PrintAsync(arrestId, id)).FileId!.Value);
        return id;
    }

    // ---- It never waits for the report ----

    [Fact]
    public async Task An_affidavit_is_written_printed_and_sworn_while_the_arrest_waits_for_review_and_after_approval()
    {
        var arrestId = await ArrestWithOfficerAsync();
        var reviewId = await Send(new SubmitArrestForReviewCommand(arrestId));

        // Waiting for review: an ordinary narrative is frozen, the affidavit is not.
        await Assert.ThrowsAsync<DomainException>(() => Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrestId, "Report", "More.")));
        var first = await SwornAsync(arrestId);
        Assert.Equal("Sworn", (await AffidavitAsync(arrestId, first)).State);

        // Approved: still frozen for the report, still open for an affidavit, and no amendment is asked for.
        ActAs(UserB, AgencyA);
        await Send(new ApproveArrestReportCommand(arrestId, reviewId, "Good."));
        ActAs(UserA, AgencyA);
        await Assert.ThrowsAsync<DomainException>(() => Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrestId, "Report", "More.")));
        var second = await Send(new StartArrestAffidavitCommand(arrestId, first));
        await WriteAsync(arrestId, second, Facts + " Corrected: the 500 block.");
        await SwearAsync(arrestId, second, (await PrintAsync(arrestId, second)).FileId!.Value);

        var read = await AffidavitsAsync(arrestId);
        Assert.Equal(["Replaced", "Sworn"], read.Affidavits.Select(a => a.State));
        Assert.Equal((1, 2), (read.Affidavits[1].ReplacesNumber, read.Affidavits[0].ReplacedByNumber));
    }

    [Fact]
    public async Task A_closed_arrest_takes_none_and_neither_does_a_user_who_may_not_edit_arrests()
    {
        var arrestId = await ArrestWithOfficerAsync();
        var id = await WrittenAsync(arrestId);

        ActWith(Everything.Except([Permissions.ArrestWrite]).ToHashSet());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new StartArrestAffidavitCommand(arrestId)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => PrintAsync(arrestId, id));
        Assert.False((await AffidavitsAsync(arrestId)).CanWrite);

        ActWith(Everything);
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == arrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, RecordStatus.Closed));
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new StartArrestAffidavitCommand(arrestId)));
        Assert.Equal("arrest.narrative.closed", refused.Code);
        await Assert.ThrowsAsync<DomainException>(() => PrintAsync(arrestId, id));
        Assert.False((await AffidavitsAsync(arrestId)).CanWrite);
    }

    // ---- The print and what is kept ----

    [Fact]
    public async Task A_print_holds_the_filled_parts_and_blank_lines_and_its_file_is_kept_byte_for_byte()
    {
        var arrestId = await ArrestWithOfficerAsync(linked: false);
        await OccurredAsync(await PrimaryIncidentAsync(arrestId));
        var id = await WrittenAsync(arrestId);
        Assert.Empty((await AffidavitAsync(arrestId, id)).Missing!);

        var print = await PrintAsync(arrestId, id);
        var text = TextOf(print);

        Assert.False(print.IsDraft);
        Assert.Contains("Date of offense: 06/14/2026 21:15", text);
        Assert.Contains("Place of offense: 100 Main St", text);
        Assert.Contains("Incident: 26-LNK", text);
        Assert.Contains("Probable cause affidavit", text);
        Assert.Contains("Name: HELD1, PAT", text);
        Assert.Contains("Date of birth: 01/01/1980", text);
        Assert.Contains("OFFENSE A26-0001", text);
        Assert.Contains("Affiant: Ula Writer, badge 417", text);
        Assert.Contains(Facts, text);
        Assert.Contains("Sworn to and subscribed before me on", text);
        Assert.Contains("__________ Signature of the person giving the oath", text);
        Assert.Contains("For the court.", text);
        Assert.DoesNotContain("DRAFT", text);
        Assert.DoesNotContain("Mara Magistrate", text);

        var kept = await Send(new GetArrestAffidavitFileQuery(arrestId, print.FileId!.Value));
        Assert.Equal(print.Content, kept.Content);
        Assert.Equal(print.Sha256, kept.Sha256);
        await using var db = CreateDb();
        var output = await db.RecordOutputs.SingleAsync(o => o.OutputType == RecordOutputs.ProbableCauseAffidavit);
        Assert.Equal((arrestId, print.OutputNumber), (output.SubjectId, output.DisplayNumber));
    }

    [Fact]
    public async Task Marking_one_print_as_signed_keeps_its_file_alone_and_every_output_row()
    {
        var arrestId = await ArrestWithOfficerAsync();
        var id = await WrittenAsync(arrestId);
        var unsigned = await PrintAsync(arrestId, id);
        var signed = await PrintAsync(arrestId, id);
        Assert.Equal([true, true], (await AffidavitAsync(arrestId, id)).Prints.Select(p => p.IsCurrent));

        await SwearAsync(arrestId, id, signed.FileId!.Value);

        var read = await AffidavitAsync(arrestId, id);
        Assert.Equal("Sworn", read.State);
        Assert.Equal(signed.FileId, Assert.Single(read.Prints).FileId);
        Assert.Equal(("Paper", "Mara Magistrate", "Magistrate", "Ula Writer"),
            (read.Sworn!.SignedHow, read.Sworn.OathGiverName, read.Sworn.OathGiverTitle, read.Sworn.MarkedBy));
        Assert.Equal(signed.Content, (await Send(new GetArrestAffidavitFileQuery(arrestId, signed.FileId.Value))).Content);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetArrestAffidavitFileQuery(arrestId, unsigned.FileId!.Value)));
        await using var db = CreateDb();
        Assert.Equal(2, await db.RecordOutputs.CountAsync(o => o.OutputType == RecordOutputs.ProbableCauseAffidavit));
        Assert.Equal(1, await db.ArrestAffidavitFiles.CountAsync());
    }

    [Fact]
    public async Task A_print_is_not_marked_as_signed_once_the_statement_or_a_charge_has_changed()
    {
        var arrestId = await ArrestWithOfficerAsync();
        var id = await WrittenAsync(arrestId);
        var print = await PrintAsync(arrestId, id);
        var lines = (await AffidavitAsync(arrestId, id)).ChargeLineIds;

        await WriteAsync(arrestId, id, Facts + " And more.");
        var textChanged = await Assert.ThrowsAsync<DomainException>(() => SwearAsync(arrestId, id, print.FileId!.Value));
        Assert.Equal(MarkArrestAffidavitSwornHandler.ChangedCode, textChanged.Code);
        Assert.Equal(false, Assert.Single((await AffidavitAsync(arrestId, id)).Prints).IsCurrent);

        await WriteAsync(arrestId, id, Facts);
        await Send(new SaveArrestAffidavitChoicesCommand(arrestId, id, [], AffiantIsWriter: false));
        var chargeChanged = await Assert.ThrowsAsync<DomainException>(() => SwearAsync(arrestId, id, print.FileId!.Value));
        Assert.Equal(MarkArrestAffidavitSwornHandler.ChangedCode, chargeChanged.Code);

        // Put back as it was printed, the print is the affidavit again.
        await Send(new SaveArrestAffidavitChoicesCommand(arrestId, id, lines, AffiantIsWriter: false));
        await SwearAsync(arrestId, id, print.FileId!.Value);
        Assert.Equal("Sworn", (await AffidavitAsync(arrestId, id)).State);
    }

    /// <summary>No event tells of the choices, so what they were and became has an entry of its own, beside the one that says what was asked.</summary>
    [Fact]
    public async Task The_choices_are_in_the_audit_log_as_they_were_and_as_they_became()
    {
        var arrestId = await ArrestWithOfficerAsync();
        var id = await WrittenAsync(arrestId);
        var lines = (await AffidavitAsync(arrestId, id)).ChargeLineIds;
        Assert.NotEmpty(lines);
        await Send(new SaveArrestAffidavitChoicesCommand(arrestId, id, [], AffiantIsWriter: false));

        await using var db = CreateDb();
        var row = Assert.Single(await db.AuditLogReadModels.Where(r => r.EventType == RecordValueCapture.EntryEventType).ToListAsync());
        Assert.Equal(("Arrest", arrestId, arrestId, AuditCategories.Change), (row.RecordType, row.AggregateId, row.RestrictedRecordId, row.Category));
        var change = Assert.Single(JsonDocument.Parse(row.Payload).RootElement.GetProperty(AuditLogReadModel.ValuesProperty).EnumerateArray());
        Assert.Equal((nameof(ArrestAffidavit), id.ToString()), (change.GetProperty("Entity").GetString(), change.GetProperty("Id").GetString()));
        var field = Assert.Single(change.GetProperty("Fields").EnumerateArray(), f => f.GetProperty("Field").GetString() == nameof(ArrestAffidavit.ChargeLineIds));
        Assert.Equal(string.Join(',', lines), field.GetProperty("Old").GetString());
        Assert.True(string.IsNullOrEmpty(field.GetProperty("New").GetString()));
        Assert.Contains(row.CorrelationId, await db.AuditLogReadModels.Where(r => r.EventType == nameof(SaveArrestAffidavitChoicesCommand)).Select(r => r.CorrelationId).ToListAsync());
    }

    /// <summary>The narrative's copy for reading is written after the narrative: marking compares the text that it locks.</summary>
    [Fact]
    public async Task What_is_printed_and_marked_is_the_statement_as_it_is_stored_and_not_its_copy_for_reading()
    {
        var arrestId = await ArrestWithOfficerAsync();
        var id = await WrittenAsync(arrestId);
        var print = await PrintAsync(arrestId, id);
        await WriteAsync(arrestId, id, Facts + " And more.");
        await using (var db = CreateDb())
            Assert.Equal(1, await db.NarrativeReadModels.Where(n => n.Content == Facts + " And more.").ExecuteUpdateAsync(s => s.SetProperty(n => n.Content, Facts)));

        var refused = await Assert.ThrowsAsync<DomainException>(() => SwearAsync(arrestId, id, print.FileId!.Value));

        Assert.Equal(MarkArrestAffidavitSwornHandler.ChangedCode, refused.Code);
        Assert.Contains("And more.", TextOf(await PrintAsync(arrestId, id)));
    }

    /// <summary>The charge is told of until the writer saves the ticks again, which the charge does not stop.</summary>
    [Fact]
    public async Task A_ticked_charge_that_is_taken_off_the_arrest_is_told_of_and_keeps_no_choice_from_being_saved()
    {
        var arrestId = await ArrestWithOfficerAsync();
        var id = await WrittenAsync(arrestId);
        var line = Assert.Single((await AffidavitAsync(arrestId, id)).ChargeLineIds);
        await using (var db = CreateDb())
            Assert.Equal(1, await db.ArrestChargeLinks.Where(l => l.Id == line).ExecuteDeleteAsync());

        var read = await AffidavitAsync(arrestId, id);

        Assert.Empty(read.ChargeLineIds);
        Assert.Contains(read.Missing!, m => m.StartsWith("A charge that was ticked is no longer on the arrest", StringComparison.Ordinal));
        await Send(new SaveArrestAffidavitChoicesCommand(arrestId, id, read.ChargeLineIds, AffiantIsWriter: false));
        Assert.DoesNotContain((await AffidavitAsync(arrestId, id)).Missing!, m => m.StartsWith("A charge that was ticked", StringComparison.Ordinal));
    }

    [Fact]
    public async Task With_no_statement_it_prints_as_a_draft_keeps_no_file_and_is_never_sworn()
    {
        var arrestId = await ArrestWithOfficerAsync();
        var id = await Send(new StartArrestAffidavitCommand(arrestId));

        var read = await AffidavitAsync(arrestId, id);
        Assert.True(read.PrintsAsDraft);
        Assert.Contains(read.Missing!, m => m.StartsWith("The statement", StringComparison.Ordinal));

        var print = await PrintAsync(arrestId, id);
        Assert.True(print.IsDraft);
        Assert.Null(print.FileId);
        Assert.Contains("DRAFT", TextOf(print));
        await using var db = CreateDb();
        Assert.Equal(0, await db.ArrestAffidavitFiles.CountAsync());
        Assert.Equal(1, await db.RecordOutputs.CountAsync(o => o.OutputType == RecordOutputs.ProbableCauseAffidavit));
        var refused = await Assert.ThrowsAsync<DomainException>(() => SwearAsync(arrestId, id, Guid.NewGuid()));
        Assert.Equal("arrest.affidavit.print.missing", refused.Code);
    }

    [Fact]
    public async Task Each_missing_fact_is_named_and_never_filled_from_the_arrest()
    {
        // No incident, no arresting officer, no statement, and after the tick is taken off no charge.
        var arrestId = await ArrestAsync(OffenseLevel.SecondDegreeFelony);
        var id = await Send(new StartArrestAffidavitCommand(arrestId));
        await Send(new SaveArrestAffidavitChoicesCommand(arrestId, id, [], AffiantIsWriter: false));

        var read = await AffidavitAsync(arrestId, id);
        Assert.Equal(4, read.Missing!.Count);
        Assert.Contains(read.Missing, m => m.StartsWith("A charge", StringComparison.Ordinal));
        Assert.Contains(read.Missing, m => m.StartsWith("The date and place of the offense", StringComparison.Ordinal));
        Assert.Contains(read.Missing, m => m.StartsWith("An affiant", StringComparison.Ordinal));
        Assert.Contains(read.Missing, m => m.StartsWith("The statement", StringComparison.Ordinal));
        var text = TextOf(await PrintAsync(arrestId, id));
        Assert.Contains("Date of offense: Not recorded", text);
        Assert.Contains("Place of offense: Not recorded", text);

        // The writer as affiant, and an incident with no date or place: each is named for what it lacks.
        await Send(new SaveArrestAffidavitChoicesCommand(arrestId, id, [], AffiantIsWriter: true));
        await PrimaryIncidentAsync(arrestId);
        read = await AffidavitAsync(arrestId, id);
        Assert.True(read.AffiantIsWriter);
        Assert.Equal("Ula Writer", read.Affiant);
        Assert.DoesNotContain(read.Missing!, m => m.StartsWith("An affiant", StringComparison.Ordinal));
        Assert.Contains(read.Missing!, m => m.StartsWith("The date of the offense", StringComparison.Ordinal));
        Assert.Contains(read.Missing!, m => m.StartsWith("The place of the offense", StringComparison.Ordinal));
        // The arrest has a date and no place is put in the offense's: the print says "Not recorded" for both.
        text = TextOf(await PrintAsync(arrestId, id));
        Assert.Contains("Date of offense: Not recorded", text);
        Assert.Contains("Arrested: 06/14/2026 23:30", text);
    }

    [Fact]
    public async Task A_charge_of_article_17_292_reminds_of_the_protective_order_and_fills_nothing_in()
    {
        var arrestId = await ArrestWithOfficerAsync();
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlRawAsync("UPDATE \"Charges\" SET \"StatuteCitation\" = '22.011(a)(1)'");
        var id = await WrittenAsync(arrestId);

        var read = await AffidavitAsync(arrestId, id);
        Assert.Contains(AffidavitRules.Texas.ProtectiveOrderReminder!, read.Missing!);
        Assert.DoesNotContain("protective order", TextOf(await PrintAsync(arrestId, id)), StringComparison.OrdinalIgnoreCase);
    }

    // ---- Where it shows ----

    [Fact]
    public async Task An_affidavit_is_not_among_the_arrests_narratives_and_the_arrest_report_names_it_by_its_state()
    {
        var arrestId = await ArrestWithOfficerAsync();
        var id = await WrittenAsync(arrestId);

        Assert.Empty(await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Arrest, arrestId)));
        var report = await Send(new PrintArrestReportCommand(arrestId));
        var notes = report.Sections.SelectMany(s => s.Blocks).OfType<ReportNote>().Select(n => n.Text).ToList();
        Assert.Contains("Probable cause affidavit 1: not sworn.", notes);
        Assert.DoesNotContain(report.Sections.SelectMany(s => s.Blocks).OfType<ReportText>(), t => t.Body.Contains(Facts, StringComparison.Ordinal));

        Assert.Null((await ReadAsync(arrestId)).SwornAffidavit);
        await SwearAsync(arrestId, id, (await PrintAsync(arrestId, id)).FileId!.Value);
        var custody = await ReadAsync(arrestId);
        Assert.Equal(1, custody.SwornAffidavit!.Number);
        Assert.False(custody.AffidavitWritten);
        report = await Send(new PrintArrestReportCommand(arrestId));
        Assert.Contains(report.Sections.SelectMany(s => s.Blocks).OfType<ReportNote>(), n => n.Text.StartsWith("Probable cause affidavit 1: sworn ", StringComparison.Ordinal));
    }

    // ---- Once sworn ----

    [Fact]
    public async Task A_sworn_affidavit_is_locked_and_only_its_marking_is_corrected_with_a_reason()
    {
        var arrestId = await ArrestWithOfficerAsync();
        var id = await SwornAsync(arrestId);
        var statement = (await AffidavitAsync(arrestId, id)).Statement;

        foreach (var change in new Func<Task>[]
                 {
                     () => Send(new AcquireNarrativeLockCommand(statement.Id)),
                     () => Send(new SoftDeleteNarrativeCommand(statement.Id)),
                     () => Send(new SaveArrestAffidavitChoicesCommand(arrestId, id, [], AffiantIsWriter: true)),
                 })
            Assert.Equal("arrest.affidavit.sworn", (await Assert.ThrowsAsync<DomainException>(change)).Code);
        Assert.Equal("arrest.affidavit.sworn.print", (await Assert.ThrowsAsync<DomainException>(() => PrintAsync(arrestId, id))).Code);

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new CorrectArrestAffidavitMarkingCommand(
            arrestId, id, At(Now.AddMinutes(-2)), "", OathGiverName: "Mara Magistrate", OathGiverTitle: "Judge")));
        await Send(new CorrectArrestAffidavitMarkingCommand(
            arrestId, id, At(Now.AddMinutes(-2)), "The title was mistyped.", OathGiverName: "Mara Magistrate", OathGiverTitle: "Judge"));

        var read = await AffidavitAsync(arrestId, id);
        Assert.Equal(("Judge", "The title was mistyped.", "Ula Writer"), (read.Sworn!.OathGiverTitle, read.Sworn.CorrectionReason, read.Sworn.CorrectedBy));
        Assert.Equal(Facts, read.Statement.Content);

        // The history says that it was marked and corrected, and before whom only among the old and new values, which take opening the arrest.
        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.Where(r => r.ActionType.StartsWith("Affidavit")).OrderBy(r => r.OccurredOnUtc).ToListAsync();
        Assert.Equal(["AffidavitSworn", "AffidavitMarkingCorrected"], rows.Select(r => r.ActionType));
        Assert.All(rows, r => Assert.Equal("Arrest", r.RecordType));
        Assert.Contains("their title", rows[1].Message);
        Assert.All(rows, r => Assert.DoesNotContain("Magistrate", r.Message + AuditLogValues.WithoutValues(r.Payload), StringComparison.OrdinalIgnoreCase));
        Assert.All(rows, r => Assert.Contains("Mara Magistrate", r.Payload, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_affiant_does_not_give_their_own_oath_and_a_time_ahead_is_refused()
    {
        var arrestId = await ArrestWithOfficerAsync();
        var id = await WrittenAsync(arrestId);
        var fileId = (await PrintAsync(arrestId, id)).FileId!.Value;

        var own = await Assert.ThrowsAsync<DomainException>(() => SwearAsync(arrestId, id, fileId, before: "ula  WRITER"));
        Assert.Equal("arrest.affidavit.oath-giver.affiant", own.Code);
        var ahead = await Assert.ThrowsAsync<DomainException>(() => Send(new MarkArrestAffidavitSwornCommand(
            arrestId, id, fileId, At(Now.AddHours(2)), OathGiverName: "Mara Magistrate")));
        Assert.Equal("arrest.affidavit.sworn-at.future", ahead.Code);
        Assert.Equal("Draft", (await AffidavitAsync(arrestId, id)).State);
    }

    [Fact]
    public async Task Only_a_sworn_affidavit_is_replaced_once_and_the_new_one_starts_from_it()
    {
        var arrestId = await ArrestWithOfficerAsync();
        var draft = await WrittenAsync(arrestId);
        Assert.Equal("arrest.affidavit.replaces.not-sworn",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new StartArrestAffidavitCommand(arrestId, draft)))).Code);

        await SwearAsync(arrestId, draft, (await PrintAsync(arrestId, draft)).FileId!.Value);
        var next = await Send(new StartArrestAffidavitCommand(arrestId, draft));
        var read = await AffidavitsAsync(arrestId);
        Assert.Equal(["Sworn", "Draft"], read.Affidavits.Select(a => a.State));
        Assert.Equal((2, 1, Facts), (read.Affidavits[1].Number, read.Affidavits[1].ReplacesNumber, read.Affidavits[1].Statement.Content));
        Assert.Equal("arrest.affidavit.replaces.already",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new StartArrestAffidavitCommand(arrestId, draft)))).Code);

        // A draft is deleted by deleting its narrative: its number is not reused, and the sworn one can be replaced again.
        await Send(new SoftDeleteNarrativeCommand(read.Affidavits[1].Statement.Id));
        Assert.Single((await AffidavitsAsync(arrestId)).Affidavits);
        var third = await Send(new StartArrestAffidavitCommand(arrestId, draft));
        Assert.Equal(3, (await AffidavitAsync(arrestId, third)).Number);
        Assert.NotEqual(next, third);
    }

    [Fact]
    public async Task None_is_written_on_a_juveniles_arrest()
    {
        var arrestId = await ArrestWithOfficerAsync(born: new DateTime(2012, 3, 1));

        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new StartArrestAffidavitCommand(arrestId)));
        Assert.Equal("arrest.affidavit.juvenile", refused.Code);
        Assert.Equal(AffidavitRules.Texas.JuvenileNote, (await AffidavitsAsync(arrestId)).NotOffered);
    }

    // ---- Protected names ----

    [Fact]
    public async Task A_protected_victims_name_in_the_statement_is_replaced_on_the_print()
    {
        var arrestId = await ArrestAsync(OffenseLevel.SecondDegreeFelony);
        await using (var db = CreateDb())
        {
            db.OfficersOfRecord.Add(OfficerOfRecord.ForUser(OfficerOwner.Of(await db.Arrests.SingleAsync(a => a.Id == arrestId)),
                OfficerOfRecordRoles.Arresting, UserA, "Ula Writer", "417", 0, UserA, ArrestedAt));
            await db.SaveChangesAsync();
        }
        await LinkedWithVictimAsync(arrestId, "Pseudovictim", "Alma", "A.B.");
        var id = await WrittenAsync(arrestId, "Alma Pseudovictim told me the accused struck her.");

        var text = TextOf(await PrintAsync(arrestId, id));

        Assert.DoesNotContain("Pseudovictim", text);
        Assert.Contains("A.B.", text);
    }

    [Fact]
    public async Task Where_the_arrested_person_is_a_protected_victim_it_is_refused_with_the_reason()
    {
        var arrestId = await ArrestWithOfficerAsync(linked: false);
        var incidentId = await PrimaryIncidentAsync(arrestId);
        Guid nameId;
        await using (var db = CreateDb())
            nameId = (await db.Arrests.Where(a => a.Id == arrestId).Select(a => a.NameId).SingleAsync())!.Value;
        var involvement = await Send(new LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, incidentId, nameId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "C.D.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 6, 10)));
        var id = await WrittenAsync(arrestId);

        var refused = await Assert.ThrowsAsync<DomainException>(() => PrintAsync(arrestId, id));

        Assert.Equal("arrest.affidavit.protected-accused", refused.Code);
        Assert.Equal(refused.Message, (await AffidavitAsync(arrestId, id)).CannotPrint);
    }

    [Fact]
    public async Task A_print_made_before_a_pseudonym_is_kept_from_a_user_who_may_not_see_the_victims_name()
    {
        var arrestId = await ArrestWithOfficerAsync(linked: false);
        var incidentId = await PrimaryIncidentAsync(arrestId);
        var id = await WrittenAsync(arrestId, "Alma Pseudovictim told me the accused struck her.");
        var print = await PrintAsync(arrestId, id);
        await SwearAsync(arrestId, id, print.FileId!.Value);
        Assert.Contains("Pseudovictim", TextOf(print));

        var victim = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1980, 6, 1));
        var involvement = await Send(new LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, incidentId, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 6, 10)));

        Assert.Equal(print.Content, (await Send(new GetArrestAffidavitFileQuery(arrestId, print.FileId.Value))).Content);
        ActWith(Everything.Except([Permissions.RecordsPseudonym]).ToHashSet());
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new GetArrestAffidavitFileQuery(arrestId, print.FileId.Value)));
        Assert.Equal(GetArrestAffidavitFileHandler.PseudonymCode, refused.Code);
    }

    [Fact]
    public async Task A_print_with_a_name_that_was_protected_since_stays_kept_after_the_statement_was_put_right()
    {
        var arrestId = await ArrestWithOfficerAsync(linked: false);
        var incidentId = await PrimaryIncidentAsync(arrestId);
        var id = await WrittenAsync(arrestId, "Alma Pseudovictim told me the accused struck her.");
        var print = await PrintAsync(arrestId, id);
        await ProtectAsync(incidentId, "Pseudovictim", "Alma", "A.B.");
        await WriteAsync(arrestId, id, "A.B. told me the accused struck her.");
        var current = await PrintAsync(arrestId, id);

        ActWith(Everything.Except([Permissions.RecordsPseudonym]).ToHashSet());

        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new GetArrestAffidavitFileQuery(arrestId, print.FileId!.Value)));
        Assert.Equal(GetArrestAffidavitFileHandler.PseudonymCode, refused.Code);
        // The one that reads as today's is opened by whoever could print it.
        Assert.Equal(current.Content, (await Send(new GetArrestAffidavitFileQuery(arrestId, current.FileId!.Value))).Content);
    }

    [Fact]
    public async Task A_print_whose_place_reads_otherwise_now_is_kept_from_whoever_may_not_see_every_protected_name()
    {
        var arrestId = await ArrestWithOfficerAsync(linked: false);
        var incidentId = await PrimaryIncidentAsync(arrestId);
        await OccurredAsync(incidentId);
        var print = await PrintAsync(arrestId, await WrittenAsync(arrestId));
        await using (var db = CreateDb())
            await db.LocationReadModels.ExecuteUpdateAsync(s => s.SetProperty(l => l.StreetNumber, "200"));
        ActWith(Everything.Except([Permissions.RecordsPseudonym]).ToHashSet());
        // Nobody's name is protected anywhere: a print that reads otherwise is only an older one.
        Assert.Equal(print.Content, (await Send(new GetArrestAffidavitFileQuery(arrestId, print.FileId!.Value))).Content);

        ActWith(Everything);
        await ProtectAsync(await PrimaryIncidentAsync(await ArrestWithOfficerAsync(linked: false)), "Othervictim", "Olga", "O.V.");
        ActWith(Everything.Except([Permissions.RecordsPseudonym]).ToHashSet());

        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new GetArrestAffidavitFileQuery(arrestId, print.FileId.Value)));
        Assert.Equal(GetArrestAffidavitFileHandler.PseudonymCode, refused.Code);
    }

    [Fact]
    public async Task A_reader_who_may_not_open_the_incident_prints_nothing_and_opens_no_print_and_is_not_told_that_there_is_one()
    {
        var arrestId = await ArrestWithOfficerAsync();
        var id = await WrittenAsync(arrestId);
        var print = await PrintAsync(arrestId, id);

        ActWith(Everything.Except([Permissions.IncidentRead]).ToHashSet());

        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => PrintAsync(arrestId, id));
        Assert.DoesNotContain("incident", refused.Message, StringComparison.OrdinalIgnoreCase);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetArrestAffidavitFileQuery(arrestId, print.FileId!.Value)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SwearAsync(arrestId, id, print.FileId!.Value));
        var affidavit = await AffidavitAsync(arrestId, id);
        Assert.Null(affidavit.Missing);
        Assert.Null(Assert.Single(affidavit.Prints).IsCurrent);

        // An arrest with none says so to them, as to everybody.
        ActWith(Everything);
        var alone = await ArrestWithOfficerAsync(linked: false);
        var other = await WrittenAsync(alone);
        ActWith(Everything.Except([Permissions.IncidentRead]).ToHashSet());
        Assert.NotNull((await PrintAsync(alone, other)).FileId);
        Assert.True(Assert.Single((await AffidavitAsync(alone, other)).Prints).CanOpen);
    }

    /// <summary>
    /// A pseudonym is shown only to who may open its incident, so such a print would read by who makes it. It is made by those who may, and the
    /// affidavit whose words none of it touches reads the same, note and all, for one who may not.
    /// </summary>
    [Fact]
    public async Task A_name_protected_on_another_incident_closed_to_the_printer_stops_only_an_affidavit_that_has_it()
    {
        var arrestId = await ArrestWithOfficerAsync();
        var closed = await LinkedWithVictimAsync(arrestId, "Pseudovictim", "Alma", "A.B.");
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, closed, RestrictionCategories.Sensitive, "Named in a pending inquiry."));
        var id = await WrittenAsync(arrestId, "Alma Pseudovictim told me the accused struck her.");
        var named = await PrintAsync(arrestId, id);
        Assert.Contains("[A.B.] told me", TextOf(named));
        Assert.Contains(ConfigurationKeys.PseudonymPrintLine, TextOf(named));

        AsOneWhoMayNotOpenIt();
        var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => PrintAsync(arrestId, id));
        Assert.DoesNotContain("incident", refused.Message, StringComparison.OrdinalIgnoreCase);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetArrestAffidavitFileQuery(arrestId, named.FileId!.Value)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SwearAsync(arrestId, id, named.FileId!.Value));
        Assert.Null((await AffidavitAsync(arrestId, id)).Missing);

        // The writer who typed the pseudonym in place of the name: the note says whose word it is, and only to those who may know.
        ActAs(UserA, AgencyA);
        ActWith(Everything);
        await WriteAsync(arrestId, id, "A.B. told me the accused struck her.");
        Assert.Contains(ConfigurationKeys.PseudonymPrintLine, TextOf(await PrintAsync(arrestId, id)));
        AsOneWhoMayNotOpenIt();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => PrintAsync(arrestId, id));

        // Nothing of hers in it: the same words for both, no note, and what one printed the other marks.
        ActAs(UserA, AgencyA);
        ActWith(Everything);
        await WriteAsync(arrestId, id, Facts);
        var print = await PrintAsync(arrestId, id);
        Assert.DoesNotContain(ConfigurationKeys.PseudonymPrintLine, TextOf(print));
        AsOneWhoMayNotOpenIt();
        Assert.Equal(true, (await AffidavitAsync(arrestId, id)).Prints.Single(p => p.FileId == print.FileId).IsCurrent);
        await SwearAsync(arrestId, id, print.FileId!.Value);
        Assert.Equal(print.Content, (await Send(new GetArrestAffidavitFileQuery(arrestId, print.FileId.Value))).Content);

        void AsOneWhoMayNotOpenIt()
        {
            ActAs(UserB, AgencyA);
            ActWith(Everything.Except([Permissions.RestrictedSensitive]).ToHashSet());
        }
    }

    /// <summary>Who opens a print is asked of the incident it was made for: the arrest can have another one since.</summary>
    [Fact]
    public async Task Each_print_says_whether_the_reader_may_open_it_by_the_incident_it_was_made_for()
    {
        var arrestId = await ArrestWithOfficerAsync(linked: false);
        var before = await PrimaryIncidentAsync(arrestId);
        var id = await WrittenAsync(arrestId);
        var first = await PrintAsync(arrestId, id);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, before, RestrictionCategories.Sensitive, "Named in a pending inquiry."));
        await PrimaryIncidentAsync(arrestId);
        var second = await PrintAsync(arrestId, id);

        ActAs(UserB, AgencyA);
        ActWith(Everything.Except([Permissions.RestrictedSensitive]).ToHashSet());

        Assert.Equal([(second.FileId!.Value, true), (first.FileId!.Value, false)],
            (await AffidavitAsync(arrestId, id)).Prints.OrderByDescending(p => p.CanOpen).Select(p => (p.FileId, p.CanOpen)));
        Assert.Equal(second.Content, (await Send(new GetArrestAffidavitFileQuery(arrestId, second.FileId.Value))).Content);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetArrestAffidavitFileQuery(arrestId, first.FileId.Value)));
    }

    /// <summary>What was sworn to can still be opened after its incident was deleted, by whoever could before; a new print has no incident.</summary>
    [Fact]
    public async Task A_deleted_incident_closes_no_print_and_counts_as_none_for_the_next()
    {
        var arrestId = await ArrestWithOfficerAsync(linked: false);
        var incidentId = await PrimaryIncidentAsync(arrestId);
        await OccurredAsync(incidentId);
        var sworn = await WrittenAsync(arrestId);
        var signed = await PrintAsync(arrestId, sworn);
        await SwearAsync(arrestId, sworn, signed.FileId!.Value);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, RestrictionCategories.Sensitive, "Named in a pending inquiry."));
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == incidentId).ExecuteUpdateAsync(s => s.SetProperty(i => i.IsDeleted, true));

        Assert.True(Assert.Single((await AffidavitAsync(arrestId, sworn)).Prints).CanOpen);
        Assert.Equal(signed.Content, (await Send(new GetArrestAffidavitFileQuery(arrestId, signed.FileId.Value))).Content);
        var next = await Send(new StartArrestAffidavitCommand(arrestId, sworn));
        Assert.Contains("The date and place of the offense: the arrest has no incident on file.", (await AffidavitAsync(arrestId, next)).Missing!);
        Assert.Contains("Place of offense: Not recorded", TextOf(await PrintAsync(arrestId, next)));

        // Deleting it opened nothing to one it was closed to.
        ActAs(UserB, AgencyA);
        ActWith(Everything.Except([Permissions.RestrictedSensitive]).ToHashSet());
        Assert.False(Assert.Single((await AffidavitAsync(arrestId, sworn)).Prints).CanOpen);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetArrestAffidavitFileQuery(arrestId, signed.FileId.Value)));
    }

    /// <summary>A location is deleted by itself, whatever names it: that closes no print, and stops none.</summary>
    [Fact]
    public async Task A_deleted_place_closes_no_print_and_the_next_says_that_none_is_recorded()
    {
        var arrestId = await ArrestWithOfficerAsync(linked: false);
        var incidentId = await PrimaryIncidentAsync(arrestId);
        await OccurredAsync(incidentId);
        var sworn = await WrittenAsync(arrestId);
        var signed = await PrintAsync(arrestId, sworn);
        Assert.Contains("Place of offense: 100 Main St", TextOf(signed));
        await SwearAsync(arrestId, sworn, signed.FileId!.Value);
        var next = await Send(new StartArrestAffidavitCommand(arrestId, sworn));
        Guid place;
        await using (var db = CreateDb())
        {
            place = (await db.Incidents.SingleAsync(i => i.Id == incidentId)).LocationId!.Value;
            // The arrest was made there too.
            await db.Arrests.Where(a => a.Id == arrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.LocationId, place));
            await db.ArrestReadModels.Where(a => a.Id == arrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.LocationId, place));
        }
        await Send(new SoftDeleteLocationCommand(place));

        Assert.True(Assert.Single((await AffidavitAsync(arrestId, sworn)).Prints).CanOpen);
        Assert.Equal(signed.Content, (await Send(new GetArrestAffidavitFileQuery(arrestId, signed.FileId.Value))).Content);
        Assert.Contains("The place of the offense: the incident's location is no longer on file.", (await AffidavitAsync(arrestId, next)).Missing!);
        var again = await PrintAsync(arrestId, next);
        Assert.Contains("Place of offense: Not recorded", TextOf(again));
        Assert.Contains("Place of arrest: Not recorded", TextOf(again));
        await SwearAsync(arrestId, next, again.FileId!.Value);
        Assert.Equal("Sworn", (await AffidavitAsync(arrestId, next)).State);
    }

    // ---- Court orders (roadmap 1.20) ----

    /// <summary>
    /// An affidavit is read outside the agency, so none is made for an arrest that a court sealed, for its custodian of records neither (3.3 B9). What
    /// was signed before is opened as the arrest is; to anybody else there is no such arrest.
    /// </summary>
    [Fact]
    public async Task None_is_started_printed_or_marked_on_a_sealed_arrest_and_the_signed_print_stays()
    {
        var arrestId = await ArrestWithOfficerAsync();
        var sworn = await SwornAsync(arrestId);
        var signed = Assert.Single((await AffidavitAsync(arrestId, sworn)).Prints).FileId;
        var draft = await WrittenAsync(arrestId);
        var printed = (await PrintAsync(arrestId, draft)).FileId!.Value;
        await SealAsync(RestrictableRecordTypes.Arrest, arrestId);

        var read = await AffidavitsAsync(arrestId);
        Assert.Equal(SealedMarking.OutwardMessage, read.NotOffered);
        Assert.Equal(SealedMarking.OutwardMessage, read.Affidavits.Single(a => a.Id == draft).CannotPrint);
        Assert.Null(read.Affidavits.Single(a => a.Id == sworn).CannotPrint);
        foreach (var refused in new Func<Task>[]
                 {
                     () => Send(new StartArrestAffidavitCommand(arrestId)),
                     () => PrintAsync(arrestId, draft),
                     () => SwearAsync(arrestId, draft, printed),
                 })
            Assert.Equal(SealedMarking.OutwardCode, (await Assert.ThrowsAsync<DomainException>(refused)).Code);
        Assert.Contains(Facts, TextOf(await Send(new GetArrestAffidavitFileQuery(arrestId, signed))), StringComparison.Ordinal);

        AsNoCustodian();
        Assert.Null(await Send(new GetArrestAffidavitsQuery(arrestId)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => PrintAsync(arrestId, draft));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetArrestAffidavitFileQuery(arrestId, signed)));
    }

    /// <summary>
    /// The incident alone is sealed: its number, date and place are on the paper, so nobody prints it. The refusal has no code that tells of a seal: its row
    /// in the audit log is the arrest's, which anybody may read. Only the custodian of records is told why.
    /// </summary>
    [Fact]
    public async Task An_arrest_whose_incident_is_sealed_has_no_new_print_and_only_the_custodian_is_told_why()
    {
        var arrestId = await ArrestWithOfficerAsync(linked: false);
        var incidentId = await PrimaryIncidentAsync(arrestId);
        var id = await WrittenAsync(arrestId);
        var printed = (await PrintAsync(arrestId, id)).FileId!.Value;
        await SealAsync(RestrictableRecordTypes.Incident, incidentId);

        foreach (var refused in new Func<Task>[] { () => PrintAsync(arrestId, id), () => SwearAsync(arrestId, id, printed) })
            Assert.Equal(SealedMarking.OutwardMessage, (await Assert.ThrowsAsync<UnauthorizedAccessException>(refused)).Message);
        var read = await AffidavitAsync(arrestId, id);
        Assert.Equal((null, SealedMarking.OutwardMessage), (read.Missing, read.CannotPrint));
        Assert.Contains(Facts, TextOf(await Send(new GetArrestAffidavitFileQuery(arrestId, printed))), StringComparison.Ordinal);

        AsNoCustodian();
        Assert.Equal(AffidavitDocumentBuilder.NotOpenMessage, (await Assert.ThrowsAsync<UnauthorizedAccessException>(() => PrintAsync(arrestId, id))).Message);
        var untold = await AffidavitAsync(arrestId, id);
        Assert.Equal((null, null), (untold.Missing, untold.CannotPrint));
        Assert.False(Assert.Single(untold.Prints).CanOpen);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetArrestAffidavitFileQuery(arrestId, printed)));
    }

    /// <summary>A paper that is read outside the agency does not tell its reader of an order of nondisclosure (3.3 B9; <c>NondisclosureMarking</c>).</summary>
    [Fact]
    public async Task A_print_says_nothing_of_an_order_that_restricts_the_arrest_from_the_public()
    {
        var arrestId = await ArrestWithOfficerAsync();
        var id = await WrittenAsync(arrestId);
        await RestrictFromPublicAsync(CourtOrders.ArrestRecord, arrestId);

        Assert.Contains("court order", (await Send(new PrintArrestReportCommand(arrestId))).Header.Marking, StringComparison.Ordinal);
        var print = TextOf(await PrintAsync(arrestId, id));
        Assert.Contains(PrintArrestAffidavitHandler.Marking, print, StringComparison.Ordinal);
        Assert.DoesNotContain("court order", print, StringComparison.OrdinalIgnoreCase);
    }

    private void AsNoCustodian()
    {
        ActAs(UserB, AgencyA);
        ActWith(Everything.Except([Permissions.RestrictedSealed]).ToHashSet());
    }

    // ---- What changed since it was started ----

    [Fact]
    public async Task One_started_before_the_arrested_person_was_known_to_be_a_child_is_neither_printed_nor_sworn()
    {
        var arrestId = await ArrestWithOfficerAsync();
        var id = await WrittenAsync(arrestId);
        var print = await PrintAsync(arrestId, id);
        await BornAsync(arrestId, new DateTime(2012, 3, 1));

        Assert.Equal("arrest.affidavit.juvenile", (await Assert.ThrowsAsync<DomainException>(() => PrintAsync(arrestId, id))).Code);
        Assert.Equal("arrest.affidavit.juvenile", (await Assert.ThrowsAsync<DomainException>(() => SwearAsync(arrestId, id, print.FileId!.Value))).Code);
        var affidavit = await AffidavitAsync(arrestId, id);
        Assert.Equal(AffidavitRules.Texas.JuvenileNote, affidavit.CannotPrint);
        Assert.Null(affidavit.Missing);
    }

    [Fact]
    public async Task A_choice_of_the_closing_words_no_longer_counts_once_the_agency_takes_the_choice_away()
    {
        var arrestId = await ArrestWithOfficerAsync();
        await SettingAsync(ConfigurationKeys.AffidavitForm, AffidavitForms.Declaration);
        var id = await WrittenAsync(arrestId);
        await Send(new SaveArrestAffidavitChoicesCommand(arrestId, id, [], AffiantIsWriter: false, AffidavitForms.Oath));
        Assert.Equal(AffidavitForms.Oath, (await AffidavitAsync(arrestId, id)).OwnForm);

        await SettingAsync(ConfigurationKeys.AffidavitForm, AffidavitForms.Oath);

        // What the screen reads is what it sends back with the next tick.
        var read = await AffidavitAsync(arrestId, id);
        Assert.Null(read.OwnForm);
        await Send(new SaveArrestAffidavitChoicesCommand(arrestId, id, [], AffiantIsWriter: false, read.OwnForm));
    }

    [Fact]
    public async Task An_arresting_officer_who_replaces_their_own_affidavit_stays_its_affiant_as_the_arresting_officer()
    {
        var arrestId = await ArrestWithOfficerAsync();
        var sworn = await SwornAsync(arrestId);

        var replacement = await AffidavitAsync(arrestId, await Send(new StartArrestAffidavitCommand(arrestId, sworn)));

        Assert.False(replacement.AffiantIsWriter);
        Assert.Null(replacement.AffiantUserId);
        Assert.Equal("Ula Writer, badge 417", replacement.Affiant);
    }

    [Fact]
    public async Task Marking_it_as_sworn_writes_the_statement_so_an_edit_that_saves_meanwhile_conflicts()
    {
        var arrestId = await ArrestWithOfficerAsync();
        var id = await WrittenAsync(arrestId);
        var print = await PrintAsync(arrestId, id);
        var narrativeId = (await AffidavitAsync(arrestId, id)).Statement.Id;
        await using var editing = CreateDb();
        var open = await editing.Narratives.SingleAsync(n => n.Id == narrativeId);

        await SwearAsync(arrestId, id, print.FileId!.Value);

        open.MarkContentChanged();
        await Assert.ThrowsAnyAsync<DbUpdateConcurrencyException>(() => editing.SaveChangesAsync());
    }

    /// <summary>Marking keeps the signed print alone, so one saved in between would stay beside it: a file that nobody signed.</summary>
    [Fact]
    public async Task A_print_that_saves_while_another_is_marked_conflicts_with_the_marking()
    {
        var arrestId = await ArrestWithOfficerAsync();
        var id = await WrittenAsync(arrestId);
        await using var marking = CreateDb();
        var open = await marking.ArrestAffidavits.SingleAsync(a => a.Id == id);

        Assert.NotNull((await PrintAsync(arrestId, id)).FileId);

        Assert.True(open.SetChoices([], UserB, null));
        await Assert.ThrowsAnyAsync<DbUpdateConcurrencyException>(() => marking.SaveChangesAsync());
    }

    [Fact]
    public async Task Two_affidavits_started_at_the_same_moment_do_not_take_one_number()
    {
        var arrestId = await ArrestWithOfficerAsync();
        await Send(new StartArrestAffidavitCommand(arrestId));
        await using var other = CreateDb();
        var narrative = new Narrative(JurisdictionId, "Probable cause affidavit 1", "");
        other.Narratives.Add(narrative);
        other.ArrestAffidavits.Add(new ArrestAffidavit(JurisdictionId, AgencyA, arrestId, narrative.Id, 1, null));

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => other.SaveChangesAsync());
    }

    [Fact]
    public async Task A_deleted_replacement_is_not_restored_beside_the_one_written_since()
    {
        var arrestId = await ArrestWithOfficerAsync();
        var sworn = await SwornAsync(arrestId);
        var first = (await AffidavitAsync(arrestId, await Send(new StartArrestAffidavitCommand(arrestId, sworn)))).Statement.Id;
        await Send(new SoftDeleteNarrativeCommand(first));
        await Send(new RestoreNarrativeCommand(first));
        await Send(new SoftDeleteNarrativeCommand(first));
        await Send(new StartArrestAffidavitCommand(arrestId, sworn));

        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new RestoreNarrativeCommand(first)));

        Assert.Equal("arrest.affidavit.replaces.already", refused.Code);
    }

    private async Task ProtectAsync(Guid incidentId, string last, string first, string pseudonym)
    {
        var victim = await CreateNameAsync(last, first, new DateTime(1980, 6, 1));
        var involvement = await Send(new LinkNameInvolvementCommand(
            InvolvementOwnerTypes.Incident, incidentId, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new RecordVictimPseudonymCommand(involvement, pseudonym, VictimPseudonyms.SexOffense, null, new DateOnly(2026, 6, 10)));
    }

    // ---- The state and the agency's form ----

    [Fact]
    public async Task Outside_Texas_the_document_has_a_neutral_title_and_no_Texas_word()
    {
        await StateIsAsync("OK");
        var arrestId = await ArrestWithOfficerAsync();
        var id = await WrittenAsync(arrestId);

        var read = await AffidavitsAsync(arrestId);
        var text = TextOf(await PrintAsync(arrestId, id));

        Assert.Equal(("Affidavit in support of arrest", false, AffidavitForms.Oath), (read.Title, read.WriterChoosesForm, read.AgencyForm));
        Assert.Empty(read.OathGiverTitles);
        Assert.Null(read.OathNote);
        Assert.Contains("Affidavit in support of arrest", text);
        Assert.Contains("Sworn to and subscribed before me on", text);
        foreach (var word in new[] { "Texas", "Probable cause affidavit", "art.", "Code of Criminal Procedure", "peace officer", "penalty of perjury" })
            Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("arrest.affidavit.form.agency", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new SaveArrestAffidavitChoicesCommand(arrestId, id, read.Affidavits[0].ChargeLineIds, false, AffidavitForms.Declaration)))).Code);
    }

    [Fact]
    public async Task The_agencys_added_line_is_printed_above_the_signature_and_a_print_made_before_it_is_no_longer_the_affidavit()
    {
        const string line = "I ask that a magistrate find probable cause.";
        var arrestId = await ArrestWithOfficerAsync();
        var id = await WrittenAsync(arrestId);
        var sworn = await SwornAsync(arrestId);
        var before = await PrintAsync(arrestId, id);
        Assert.DoesNotContain(line, TextOf(before));

        await SettingAsync(ConfigurationKeys.AffidavitAddedLine, line);
        Assert.False(Assert.Single((await AffidavitAsync(arrestId, id)).Prints).IsCurrent);
        Assert.Equal(MarkArrestAffidavitSwornHandler.ChangedCode,
            (await Assert.ThrowsAsync<DomainException>(() => SwearAsync(arrestId, id, before.FileId!.Value))).Code);

        var text = TextOf(await PrintAsync(arrestId, id));
        var at = new[] { Facts, line, AffidavitRules.AffiantSignatureLabel, "Sworn to and subscribed before me on" }
            .Select(words => text.IndexOf(words, StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(-1, at);
        Assert.Equal(at.Order(), at);

        // It stands above a declaration too, and what was sworn before it says what was signed.
        await SettingAsync(ConfigurationKeys.AffidavitForm, AffidavitForms.Declaration);
        text = TextOf(await PrintAsync(arrestId, id));
        Assert.InRange(text.IndexOf(line, StringComparison.Ordinal), 0, text.IndexOf("I declare under penalty of perjury", StringComparison.Ordinal));
        var kept = await AffidavitAsync(arrestId, sworn);
        Assert.DoesNotContain(line, TextOf(await Send(new GetArrestAffidavitFileQuery(arrestId, kept.Sworn!.SignedFileId!.Value))));
    }

    [Fact]
    public async Task An_agency_that_chose_the_declaration_prints_its_words_and_records_a_county_and_nobody_else()
    {
        await SettingAsync(ConfigurationKeys.AffidavitForm, AffidavitForms.Declaration);
        var arrestId = await ArrestWithOfficerAsync();
        var id = await WrittenAsync(arrestId);

        var print = await PrintAsync(arrestId, id);
        var text = TextOf(print);
        Assert.Contains("My name is Ula Writer, and I am an employee of the following governmental agency:", text);
        Assert.Contains("I declare under penalty of perjury that the foregoing is true and correct.", text);
        Assert.Contains("Executed in ____________________ County", text);
        Assert.DoesNotContain("Sworn to and subscribed", text);

        Assert.Equal("arrest.affidavit.declaration.oath", (await Assert.ThrowsAsync<DomainException>(() => Send(new MarkArrestAffidavitSwornCommand(
            arrestId, id, print.FileId!.Value, At(Now.AddMinutes(-2)), OathGiverName: "Mara Magistrate", DeclarationCounty: "Collin")))).Code);
        await Send(new MarkArrestAffidavitSwornCommand(arrestId, id, print.FileId!.Value, At(Now.AddMinutes(-2)), DeclarationCounty: "Collin"));
        var read = await AffidavitAsync(arrestId, id);
        Assert.Equal((AffidavitForms.Declaration, "Collin", null), (read.Form, read.Sworn!.DeclarationCounty, read.Sworn.OathGiverName));

        // The writer may choose the oath for one document where the agency prints the declaration.
        var other = await WrittenAsync(arrestId);
        await Send(new SaveArrestAffidavitChoicesCommand(arrestId, other, (await AffidavitAsync(arrestId, other)).ChargeLineIds, false, AffidavitForms.Oath));
        Assert.Contains("Sworn to and subscribed before me on", TextOf(await PrintAsync(arrestId, other)));
    }
}
