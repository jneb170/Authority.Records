using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.CloseIncident;
using Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Files;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// "Accept incoming data automatically" on a connection (roadmap 1G.0, D17): from an imported call, through the inbound worker's suggestion
/// and the engine's own pass with no signed-in user, to the draft or the corrected report. What it does not do cleanly waits for a person.
/// </summary>
public sealed class AutomaticAcceptanceTests : SuggestionHarness
{
    private static readonly DateTime Taken = new(2026, 12, 20, 20, 5, 0), Corrected = new(2026, 12, 20, 19, 45, 0);

    /// <summary>The call 26-0001 as it came first (14:05), and as dispatch corrects it (13:45).</summary>
    private static readonly Row First = new("26-0001") { Seq = "1" }, Second = new("26-0001") { Seq = "2", Received = "12/20/2026 13:45" };

    private async Task AcceptByItselfAsync(InterfaceConnection connection, bool on = true)
    {
        AsAdmin();
        var shown = await Send(new GetInterfaceConnectionQuery(connection.Id));
        await Send(new SetAutomaticAcceptanceCommand(connection.Id, on, shown.Version));
    }

    private async Task<InterfaceConnection> OnAsync()
    {
        var connection = await DispatchAsync();
        await AcceptByItselfAsync(connection);
        return connection;
    }

    /// <summary>A report the officer started from the call, on a connection that accepts by itself, before dispatch corrects the call.</summary>
    private async Task<(Guid Report, InterfaceConnection Connection)> ReportedAsync(Guid? place = null)
    {
        var connection = await OnAsync();
        await ImportAsync(connection, First);
        var report = await StartAsync(Officer, "26-0001", place);
        AsAdmin();
        return (report, connection);
    }

    /// <summary>The call as the connected system hands it in with its key: as an import, received from nobody.</summary>
    private async Task SystemSendsAsync(InterfaceConnection connection, Row row)
    {
        AsAdmin();
        Time.Advance(TimeSpan.FromMinutes(1));
        var receipt = await Send(new ImportInterfaceFileCommand(connection.Id, File(row)));
        await using (var db = CreateDb())
            Assert.Equal(1, await db.InterfaceMessages.IgnoreQueryFilters().Where(m => m.BatchId == receipt.BatchId)
                .ExecuteUpdateAsync(m => m.SetProperty(x => x.ReceivedByUserId, (Guid?)null).SetProperty(x => x.ReceivedByKeyId, Guid.NewGuid())));
        await RunWorkerAsync();
    }

    /// <summary>The report still says what it took from the call; the suggestion waits with <paramref name="why"/> and is not tried again.</summary>
    private async Task LeftAsync(Guid report, InterfaceNoDraftReason? why)
    {
        Assert.Equal(Taken, (await ReportAsync(report)).ReportedOnUtc);
        var suggestion = await StoredSuggestionAsync();
        Assert.Equal((InterfaceSuggestionStatus.Waiting, why, null), (suggestion.Status, suggestion.NoDraftReason, suggestion.DraftDueUtc));
        Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, await MakeDraftsAsync());
        Assert.Equal(Taken, (await ReportAsync(report)).ReportedOnUtc);
    }

    private async Task SaveAsync(
        Guid report, Func<IncidentDetails, IncidentDetails> details, DateTime? occurredOn = null, DateTime? reportedOn = null)
    {
        var shown = (await Send(new GetIncidentByIdQuery(report)))!;
        await Send(new SaveIncidentPageCommand(report, details(shown.Details), shown.LocationId, OccurredOn: occurredOn, ExpectedVersion: shown.Version,
            When: new IncidentWhen(null, reportedOn ?? shown.ReportedOn)));
    }

    [Fact]
    public async Task Off_unless_somebody_turns_it_on()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, First);
        var report = await StartAsync(Officer, "26-0001");
        AsAdmin();
        await ImportAsync(connection, Second, Needed("26-0002") with { Badge = "412" });

        Assert.False((await Send(new GetInterfaceConnectionQuery(connection.Id))).AcceptsAutomatically);
        Assert.Equal(0, await MakeDraftsAsync());
        Assert.Equal(Taken, Assert.Single(await ReportsAsync()).ReportedOnUtc);
        Assert.Equal(report, Assert.Single(await ReportsAsync()).Id);
        Assert.All(await StoredSuggestionsAsync(), s => Assert.Equal((InterfaceSuggestionStatus.Waiting, null), (s.Status, s.NoDraftReason)));
    }

    [Fact]
    public async Task A_call_that_needs_a_report_starts_its_officers_draft_though_the_agency_setting_is_off()
    {
        await ImportAsync(await OnAsync(), Needed("26-0001") with { Badge = "412" }, Needed("26-0002"));

        Assert.Equal(2, await MakeDraftsAsync());

        var report = Assert.Single(await ReportsAsync());
        Assert.Equal((RecordStatus.Draft, "26-0001", Guid.Empty), (report.Status, report.Details.CFSNum, report.CreatedBy));
        var suggestions = await StoredSuggestionsAsync();
        Assert.Equal((Officer, null), Assert.Single(suggestions, s => s.Status == InterfaceSuggestionStatus.Accepted) is var made ? (made.DraftedForUserId, made.AnsweredByUserId) : default);
        Assert.Equal(InterfaceNoDraftReason.OfficerNotMatched, Assert.Single(suggestions, s => s.Status == InterfaceSuggestionStatus.Waiting).NoDraftReason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_correction_goes_into_the_report_with_nobodys_name_and_moves_nothing_else(bool open)
    {
        var (report, connection) = await ReportedAsync();
        As(Officer);
        await SaveAsync(report, d => d with { Description = "Bicycle taken from the porch.", LocalNum = "L-7" });
        if (open)
            await OpenAsync(report);
        var before = await ReportAsync(report);
        AsAdmin();
        await ImportAsync(connection, Second);
        Assert.Equal(Taken, (await ReportAsync(report)).ReportedOnUtc);

        Assert.Equal(1, await MakeDraftsAsync());

        var after = await ReportAsync(report);
        Assert.Equal((Corrected, open ? RecordStatus.Open : RecordStatus.Draft), (after.ReportedOnUtc, after.Status));
        Assert.Equal((before.Description, before.LocalNum, before.CFSNum, before.IncidentNum, before.OccurredOn, before.LocationId, before.TimeZoneId, before.CreatedBy, before.OwningUnitId),
            (after.Description, after.LocalNum, after.CFSNum, after.IncidentNum, after.OccurredOn, after.LocationId, after.TimeZoneId, after.CreatedBy, after.OwningUnitId));
        Assert.Equal((false, before.ReviewStatus), (after.IsLocked, after.ReviewStatus));
        // Its last change has a time and nobody's name.
        Assert.Equal(((Guid?)Officer, (Guid?)Guid.Empty), (before.ModifiedBy, after.ModifiedBy));
        Assert.True(after.ModifiedAt > before.ModifiedAt);

        var suggestion = await StoredSuggestionAsync();
        Assert.Equal((InterfaceSuggestionStatus.Accepted, null, null, null), (suggestion.Status, suggestion.AnsweredByUserId, suggestion.DraftedForUserId, suggestion.DraftDueUtc));
        await using var db = CreateDb();
        var source = await db.InterfaceRecordSources.IgnoreQueryFilters().SingleAsync();
        Assert.Equal((report, false, Guid.Empty), (source.RecordId, source.MadeRecord, source.AcceptedByUserId));
        Assert.Equal([new InterfaceFieldChange(InterfaceReportField.ReportedOn, "2026-12-20T20:05:00Z", "2026-12-20T19:45:00Z")], source.Changes);
        // Nobody becomes one of its writers by it.
        Assert.False(await db.IncidentContributors.IgnoreQueryFilters().AnyAsync(c => c.IncidentId == report && c.UserId == Guid.Empty));

        // The audit log says it was automatic, and what changed, by nobody.
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.AggregateId == report || a.Payload.Contains(report.ToString())).ToListAsync();
        var row = Assert.Single(rows, a => a.ActionType == "SuggestionAppliedAutomatically");
        Assert.Equal(Guid.Empty, row.UserId ?? Guid.Empty);
        Assert.Contains("reported on", row.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(rows, a => a.ActionType == "SuggestionAccepted");
        Assert.Equal(Corrected, (await db.IncidentReadModels.IgnoreQueryFilters().SingleAsync(i => i.Id == report)).ReportedOnUtc);
        Assert.DoesNotContain(Logs.Lines, l => l.StartsWith("[Error]", StringComparison.Ordinal) || l.Contains("dispatch failed", StringComparison.OrdinalIgnoreCase));

        // The queue and the report's Dispatch part say that nobody accepted it.
        As(Supervisor);
        var item = Assert.Single((await QueueAsync(SuggestionQueueView.Accepted)).Items);
        Assert.Equal(((string?)null, (string?)null), (item.AnsweredBy, item.DraftedFor));
        var shown = Assert.Single(await Send(new GetIncidentSourcesQuery(report)));
        Assert.Equal((false, (string?)null, (string?)null), (shown.MadeReport, shown.AcceptedBy, shown.DraftedFor));
        Assert.Equal([InterfaceReportField.ReportedOn], shown.Fields);

        // The same message again changes nothing more.
        AsAdmin();
        await ImportAsync(connection, Second with { Seq = "3" });
        Assert.Equal(0, await MakeDraftsAsync());
    }

    [Fact]
    public async Task A_draft_it_started_itself_is_corrected_too()
    {
        var connection = await OnAsync();
        await ImportAsync(connection, Needed("26-0001") with { Badge = "412", Seq = "1" });
        await MakeDraftsAsync();
        await ImportAsync(connection, Needed("26-0001") with { Badge = "412", Seq = "2", Received = "12/20/2026 13:45" });

        Assert.Equal(1, await MakeDraftsAsync());

        var report = Assert.Single(await ReportsAsync());
        Assert.Equal((Corrected, Guid.Empty), (report.ReportedOnUtc, report.CreatedBy));
        Assert.All(await StoredSuggestionsAsync(), s => Assert.Equal(InterfaceSuggestionStatus.Accepted, s.Status));
    }

    [Fact]
    public async Task A_correction_is_undone_as_an_accepted_one_is()
    {
        var (report, connection) = await ReportedAsync();
        await ImportAsync(connection, Second);
        await MakeDraftsAsync();

        As(Supervisor);
        await Send(new UndoSuggestionCommand((await StoredSuggestionAsync()).Id));

        Assert.Equal((Taken, Supervisor), ((await ReportAsync(report)).ReportedOnUtc, (await ReportAsync(report)).ModifiedBy));
        Assert.Equal(InterfaceSuggestionStatus.Undone, (await StoredSuggestionAsync()).Status);
        // What dispatch still says does not go in again behind who undid it.
        AsAdmin();
        await ImportAsync(connection, Second with { Seq = "3" });
        await MakeDraftsAsync();
        Assert.Equal(Taken, (await ReportAsync(report)).ReportedOnUtc);
    }

    [Fact]
    public async Task A_corrected_call_number_goes_into_the_report_and_its_cases_row_keeps_up()
    {
        var connection = await OnAsync();
        // Dispatch's own identifier says it is the same call, whatever its number.
        await PutLiveAsync(connection.Id, [.. Lines, Copy(CallForServiceMessage.CallId, "Case")]);
        await ImportAsync(connection, First with { Case = "C-1" });
        var report = await StartAsync(Officer, "26-0001");
        await OpenAsync(report);
        AsAdmin();
        await Send(new OpenCaseCommand(report));
        // Its case's row in the statistics is behind, so the correction's own save brings it up to date.
        await using (var behind = CreateDb())
            Assert.Equal(1, await behind.CaseFacts.IgnoreQueryFilters().Where(f => f.IncidentId == report).ExecuteDeleteAsync());
        await ImportAsync(connection, Second with { Number = "26-0009", Case = "C-1" });

        Assert.Equal(1, await MakeDraftsAsync());

        var after = await ReportAsync(report);
        Assert.Equal(("26-0009", Corrected), (after.CFSNum, after.ReportedOnUtc));
        await using var db = CreateDb();
        Assert.Equal([InterfaceReportField.CallNumber, InterfaceReportField.ReportedOn],
            (await db.InterfaceRecordSources.IgnoreQueryFilters().SingleAsync()).Changes.Select(c => c.Field).Order());
        Assert.Equal("26-0009", (await db.IncidentReadModels.IgnoreQueryFilters().SingleAsync(i => i.Id == report)).CFSNum);
        // Its copies in the read models, its case's row among them, pass the save guard with it.
        Assert.True(await db.CaseReadModels.IgnoreQueryFilters().AnyAsync(c => c.IncidentId == report));
        Assert.True(await db.CaseFacts.IgnoreQueryFilters().AnyAsync(f => f.IncidentId == report));
        Assert.DoesNotContain(Logs.Lines, l => l.StartsWith("[Error]", StringComparison.Ordinal) || l.Contains("dispatch failed", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("undone")]
    [InlineData("rejected")]
    public async Task What_a_person_undid_or_rejected_is_not_written_over_by_dispatchs_next_word(string decided)
    {
        var (report, connection) = await ReportedAsync();
        if (decided == "rejected")
            await AcceptByItselfAsync(connection, on: false);
        await ImportAsync(connection, Second);
        await MakeDraftsAsync();
        As(Supervisor);
        var first = await StoredSuggestionAsync();
        if (decided == "undone")
            await Send(new UndoSuggestionCommand(first.Id));
        else
            await Send(new RejectSuggestionCommand(first.Id, first.Revision, InterfaceSuggestionRejection.ReportStands));
        if (decided == "rejected")
            await AcceptByItselfAsync(connection);

        // Back and forth, and to another time.
        AsAdmin();
        await ImportAsync(connection, First with { Seq = "3" });
        await MakeDraftsAsync();
        await ImportAsync(connection, Second with { Seq = "4" });
        await MakeDraftsAsync();
        await ImportAsync(connection, Second with { Seq = "5", Received = "12/20/2026 13:40" });
        await MakeDraftsAsync();

        Assert.Equal(Taken, (await ReportAsync(report)).ReportedOnUtc);
        var left = Assert.Single(await StoredSuggestionsAsync(), s => s.Status == InterfaceSuggestionStatus.Waiting);
        Assert.Equal(InterfaceNoDraftReason.DecidedBefore, left.NoDraftReason);
        // A person takes it, as before.
        As(Supervisor);
        await AcceptAsync(left.Id);
        Assert.Equal(new DateTime(2026, 12, 20, 19, 40, 0), (await ReportAsync(report)).ReportedOnUtc);
    }

    [Theory]
    [InlineData("typed back by its officer")]
    [InlineData("kept by who accepted the rest")]
    public async Task What_a_person_put_back_or_kept_is_not_written_over_by_dispatchs_next_word(string decided)
    {
        // Dispatch's own identifier says it is the same call, whatever its number.
        var connection = await OnAsync();
        await PutLiveAsync(connection.Id, [.. Lines, Copy(CallForServiceMessage.CallId, "Case")]);
        await ImportAsync(connection, First with { Case = "C-1" });
        var report = await StartAsync(Officer, "26-0001");
        if (decided == "typed back by its officer")
        {
            AsAdmin();
            await ImportAsync(connection, Second with { Number = "26-0009", Case = "C-1" });
            await MakeDraftsAsync();
            Assert.Equal(Corrected, (await ReportAsync(report)).ReportedOnUtc);
            // Who wrote the report does not work the queue: the report is where they say that dispatch is wrong.
            As(Officer);
            await SaveAsync(report, d => d, reportedOn: DateTime.SpecifyKind(Taken, DateTimeKind.Utc));
        }
        else
        {
            await AcceptByItselfAsync(connection, on: false);
            await ImportAsync(connection, Second with { Number = "26-0009", Case = "C-1" });
            As(Supervisor);
            await AcceptAsync((await StoredSuggestionAsync()).Id, new SuggestedReportValues(ReportedOn: DateTime.SpecifyKind(Taken, DateTimeKind.Utc)));
            await AcceptByItselfAsync(connection);
        }
        var stood = await ReportAsync(report);
        Assert.Equal(("26-0009", Taken), (stood.CFSNum, stood.ReportedOnUtc));

        AsAdmin();
        await ImportAsync(connection, Second with { Number = "26-0009", Case = "C-1", Seq = "3", Received = "12/20/2026 13:40" });
        await MakeDraftsAsync();

        var after = await ReportAsync(report);
        Assert.Equal((Taken, stood.ModifiedBy, stood.Version), (after.ReportedOnUtc, after.ModifiedBy, after.Version));
        var left = Assert.Single(await StoredSuggestionsAsync(), s => s.Status == InterfaceSuggestionStatus.Waiting);
        Assert.Equal(InterfaceNoDraftReason.DecidedBefore, left.NoDraftReason);

        // Of the number nobody said otherwise: a correction of that alone goes in once a person has answered this one.
        As(Supervisor);
        await AcceptAsync(left.Id);
        AsAdmin();
        await ImportAsync(connection, Second with { Number = "26-0010", Case = "C-1", Seq = "4", Received = "12/20/2026 13:40" });
        await MakeDraftsAsync();
        Assert.Equal("26-0010", (await ReportAsync(report)).CFSNum);
    }

    [Fact]
    public async Task What_a_person_typed_over_a_correction_is_left_to_a_person_though_dispatch_came_to_say_the_same()
    {
        var (report, connection) = await ReportedAsync();
        await ImportAsync(connection, Second);
        await MakeDraftsAsync();
        // Its officer knows better than the correction, and dispatch then says what they wrote: there is nothing to suggest.
        var theirs = Corrected.AddMinutes(-5);
        As(Officer);
        await SaveAsync(report, d => d, reportedOn: DateTime.SpecifyKind(theirs, DateTimeKind.Utc));
        AsAdmin();
        await ImportAsync(connection, Second with { Seq = "3", Received = "12/20/2026 13:40" });
        Assert.Equal(InterfaceSuggestionStatus.Accepted, (await StoredSuggestionAsync()).Status);

        // The value on the report is still the one a person gave it, so dispatch's next word is not written over it.
        await ImportAsync(connection, Second with { Seq = "4", Received = "12/20/2026 13:35" });
        await MakeDraftsAsync();

        var after = await ReportAsync(report);
        Assert.Equal((theirs, Officer), (after.ReportedOnUtc, after.ModifiedBy));
        Assert.Equal(InterfaceNoDraftReason.DecidedBefore,
            Assert.Single(await StoredSuggestionsAsync(), s => s.Status == InterfaceSuggestionStatus.Waiting).NoDraftReason);
    }

    [Fact]
    public async Task One_correction_after_another_goes_in_and_dispatchs_first_word_again_too()
    {
        var (report, connection) = await ReportedAsync();
        foreach (var (seq, received, says) in new[]
                 {
                     ("2", "12/20/2026 13:45", Corrected), ("3", "12/20/2026 13:40", Corrected.AddMinutes(-5)), ("4", First.Received, Taken), ("5", "12/20/2026 13:45", Corrected),
                 })
        {
            await ImportAsync(connection, First with { Seq = seq, Received = received });
            Assert.Equal(1, await MakeDraftsAsync());
            Assert.Equal(says, (await ReportAsync(report)).ReportedOnUtc);
        }
    }

    [Theory]
    [InlineData("restricted from them")]
    [InlineData("may not write reports")]
    [InlineData("no longer active")]
    [InlineData("may write their unit's reports only")]
    [InlineData("a colleague who may")]
    [InlineData("a supervisor, whose unit is the agency")]
    public async Task A_file_changes_no_report_its_uploader_could_not_change_themselves(string uploader)
    {
        var (report, connection) = await ReportedAsync();
        // A records clerk works the queue and imports the day's file; a restricted report is not theirs to see.
        var role = uploader is "a supervisor, whose unit is the agency" or "may write their unit's reports only" ? RoleNames.Supervisor : RoleNames.Records;
        ChangeAccount(Investigator, u => u with { Roles = [role] });
        UserRoles[Investigator] = role;
        if (uploader == "restricted from them")
            await RestrictAsync(report);
        As(Investigator);
        await ImportAsync(connection, Second);
        if (uploader == "may not write reports")
            UserRoles[Investigator] = RoleNames.Auditor;
        if (uploader == "no longer active")
            ChangeAccount(Investigator, u => u with { IsActive = false });
        if (uploader == "may write their unit's reports only")
        {
            await SettingAsync(ConfigurationKeys.OrganizationScope, OrganizationScopes.Units);
            Provider.GetRequiredService<IUserOrganization>().Invalidate(AgencyA);
        }

        await MakeDraftsAsync();

        if (uploader.StartsWith("a ", StringComparison.Ordinal))
        {
            Assert.Equal(Corrected, (await ReportAsync(report)).ReportedOnUtc);
            return;
        }
        await LeftAsync(report, InterfaceNoDraftReason.UploaderCannotChange);
        // Who may see it is not told whose access it was.
        As(Supervisor);
        Assert.Equal(InterfaceNoDraftReason.NotMade, Assert.Single((await QueueAsync()).Items).NoDraft);
    }

    [Fact]
    public async Task What_the_connected_system_sends_itself_corrects_a_restricted_report_too()
    {
        var (report, connection) = await ReportedAsync();
        await RestrictAsync(report);
        await SystemSendsAsync(connection, Second);

        await MakeDraftsAsync();

        Assert.Equal(Corrected, (await ReportAsync(report)).ReportedOnUtc);
    }

    [Fact]
    public async Task What_a_file_said_first_goes_in_once_the_connected_system_says_it_itself()
    {
        var (report, connection) = await ReportedAsync();
        await RestrictAsync(report);
        ChangeAccount(Investigator, u => u with { Roles = [RoleNames.Records] });
        UserRoles[Investigator] = RoleNames.Records;
        As(Investigator);
        await ImportAsync(connection, Second);
        await MakeDraftsAsync();
        await LeftAsync(report, InterfaceNoDraftReason.UploaderCannotChange);

        // The same from another file of theirs changes nothing; from the system itself it is the system's word.
        await ImportAsync(connection, Second with { Seq = "3" });
        await MakeDraftsAsync();
        await LeftAsync(report, InterfaceNoDraftReason.UploaderCannotChange);
        await SystemSendsAsync(connection, Second with { Seq = "4" });
        await MakeDraftsAsync();

        Assert.Equal(Corrected, (await ReportAsync(report)).ReportedOnUtc);
    }

    [Fact]
    public async Task A_corrected_address_leaves_the_whole_correction_to_a_person_who_chooses_the_place()
    {
        var oak = await CreateLocationAsync("Oak", "Plano");
        var elm = await CreateLocationAsync("Elm", "Plano");
        var (report, connection) = await ReportedAsync(oak);
        await ImportAsync(connection, Second with { Address = "700 Elm St" });

        Assert.Equal(1, await MakeDraftsAsync());
        await LeftAsync(report, InterfaceNoDraftReason.PlaceToChoose);
        Assert.Equal(oak, (await ReportAsync(report)).LocationId);

        // The queue says why, and a person accepts it as before.
        As(Supervisor);
        Assert.Equal(InterfaceNoDraftReason.PlaceToChoose, Assert.Single((await QueueAsync()).Items).NoDraft);
        await AcceptAsync((await StoredSuggestionAsync()).Id, new SuggestedReportValues(LocationId: elm));
        Assert.Equal((Corrected, elm, Supervisor), ((await ReportAsync(report)).ReportedOnUtc, (await ReportAsync(report)).LocationId, (await ReportAsync(report)).ModifiedBy));
    }

    [Fact]
    public async Task A_report_somebody_is_editing_is_left_until_dispatch_says_something_new()
    {
        var (report, connection) = await ReportedAsync();
        As(Officer);
        await Send(new AcquireIncidentLockCommand(report));
        AsAdmin();
        await ImportAsync(connection, Second);

        Assert.Equal(1, await MakeDraftsAsync());
        await LeftAsync(report, InterfaceNoDraftReason.ReportLocked);
        Assert.Equal((true, Officer), ((await ReportAsync(report)).IsLocked, (await ReportAsync(report)).LockedByUserId));

        As(Officer);
        await Send(new ReleaseIncidentLockCommand(report));
        AsAdmin();
        await ImportAsync(connection, Second with { Seq = "3" });
        Assert.Equal(1, await MakeDraftsAsync());
        Assert.Equal(Corrected, (await ReportAsync(report)).ReportedOnUtc);
    }

    [Theory]
    [InlineData("in review", InterfaceNoDraftReason.ReportInReview)]
    [InlineData("approved", InterfaceNoDraftReason.ReportApproved)]
    [InlineData("amendment open", InterfaceNoDraftReason.ReportApproved)]
    [InlineData("closed", InterfaceNoDraftReason.ReportFinished)]
    public async Task A_report_in_review_once_approved_or_closed_is_never_changed_by_itself(string stands, InterfaceNoDraftReason why)
    {
        var (report, connection) = await ReportedAsync();
        As(Officer);
        if (stands == "closed")
        {
            await OpenAsync(report);
            await Send(new CloseIncidentCommand(report, Force: true));
        }
        var review = stands == "closed" ? Guid.Empty : await SubmitAsync(report);
        As(Supervisor);
        if (stands is "approved" or "amendment open")
            await Send(new ApproveIncidentReportCommand(report, review));
        if (stands == "amendment open")
        {
            await Send(new StartIncidentAmendmentCommand(report, "Add the serial number."));
            await Send(new ReleaseIncidentLockCommand(report));
        }
        var before = await ReportAsync(report);
        AsAdmin();
        await ImportAsync(connection, Second);

        Assert.Equal(1, await MakeDraftsAsync());

        await LeftAsync(report, why);
        var after = await ReportAsync(report);
        Assert.Equal((before.ReviewStatus, before.ApprovedAtUtc, before.Version), (after.ReviewStatus, after.ApprovedAtUtc, after.Version));
    }

    [Fact]
    public async Task What_the_report_says_by_now_decides()
    {
        // The writer wrote another time after dispatch's correction came and before the engine's turn.
        var (report, connection) = await ReportedAsync();
        await ImportAsync(connection, Second);
        var written = new DateTime(2026, 12, 20, 19, 50, 0, DateTimeKind.Utc);
        As(Officer);
        await SaveAsync(report, d => d, reportedOn: written);
        await MakeDraftsAsync();
        Assert.Equal(written, (await ReportAsync(report)).ReportedOnUtc);
        var left = await StoredSuggestionAsync();
        Assert.Equal((InterfaceSuggestionStatus.Waiting, InterfaceNoDraftReason.ReportDiffers), (left.Status, left.NoDraftReason));

        // Or the very time dispatch gives: nothing is left to answer.
        await SaveAsync(report, d => d, reportedOn: DateTime.SpecifyKind(Corrected, DateTimeKind.Utc));
        AsAdmin();
        await ImportAsync(connection, Second with { Seq = "3" });
        await MakeDraftsAsync();
        Assert.Equal((Corrected, Officer), ((await ReportAsync(report)).ReportedOnUtc, (await ReportAsync(report)).ModifiedBy));
        Assert.Equal(InterfaceSuggestionStatus.Withdrawn, (await StoredSuggestionAsync()).Status);
    }

    [Fact]
    public async Task What_a_person_wrote_themselves_before_the_engines_turn_leaves_nothing_to_answer()
    {
        var (report, connection) = await ReportedAsync();
        await ImportAsync(connection, Second);
        As(Officer);
        await SaveAsync(report, d => d, reportedOn: DateTime.SpecifyKind(Corrected, DateTimeKind.Utc));
        Assert.Equal(InterfaceSuggestionStatus.Waiting, (await StoredSuggestionAsync()).Status);

        Assert.Equal(1, await MakeDraftsAsync());

        Assert.Equal((InterfaceSuggestionStatus.Withdrawn, null), ((await StoredSuggestionAsync()).Status, (await StoredSuggestionAsync()).NoDraftReason));
        Assert.Equal((Corrected, Officer), ((await ReportAsync(report)).ReportedOnUtc, (await ReportAsync(report)).ModifiedBy));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_report_voided_or_deleted_before_the_engines_turn_is_left_with_nothing_said_of_it(bool voided)
    {
        var (report, connection) = await ReportedAsync();
        await ImportAsync(connection, Second);
        if (voided)
        {
            await OpenAsync(report);
            await Send(new VoidIncidentCommand(report, "Duplicate report"));
        }
        else
            await Send(new SoftDeleteIncidentCommand(report));

        Assert.Equal(1, await MakeDraftsAsync());

        await LeftAsync(report, null);
    }

    [Fact]
    public async Task A_time_the_report_cannot_hold_waits_for_a_person()
    {
        var (report, connection) = await ReportedAsync();
        As(Officer);
        // It happened at 13:55, so it was not reported at 13:45.
        await SaveAsync(report, d => d, occurredOn: new DateTime(2026, 12, 20, 19, 55, 0, DateTimeKind.Utc));
        AsAdmin();
        await ImportAsync(connection, Second);

        await MakeDraftsAsync();

        await LeftAsync(report, InterfaceNoDraftReason.ValueNotValid);
    }

    [Theory]
    [InlineData(RecordRestrictions.Sealed)]
    [InlineData(RecordRestrictions.HeldForCourtOrder)]
    public async Task A_report_a_court_order_closed_or_deleted_is_left_with_nothing_said_of_it(RecordRestrictions order)
    {
        var (report, connection) = await ReportedAsync();
        await ImportAsync(connection, Second);
        await using (var db = CreateDb())
        {
            db.Add(new RestrictedRecord(report, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, order, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        await MakeDraftsAsync();
        await LeftAsync(report, null);

        await using (var db = CreateDb())
            await db.RestrictedRecords.IgnoreQueryFilters().ExecuteDeleteAsync();
        AsAdmin();
        await Send(new SoftDeleteIncidentCommand(report));
        await ImportAsync(connection, Second with { Seq = "3", Received = "12/20/2026 13:40" });
        await MakeDraftsAsync();
        Assert.Equal((true, Taken), ((await ReportAsync(report)).IsDeleted, (await ReportAsync(report)).ReportedOnUtc));
    }

    [Fact]
    public async Task What_waits_already_stays_until_dispatch_says_something_new_of_the_call()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, First);
        var report = await StartAsync(Officer, "26-0001");
        AsAdmin();
        await ImportAsync(connection, Second);
        await AcceptByItselfAsync(connection);
        Assert.Equal(0, await MakeDraftsAsync());
        // The same file again says nothing: each of its messages is a repeat.
        await ImportAsync(connection, Second);
        Assert.Equal(0, await MakeDraftsAsync());
        Assert.Equal(Taken, (await ReportAsync(report)).ReportedOnUtc);

        await ImportAsync(connection, Second with { Seq = "3" });
        Assert.Equal(1, await MakeDraftsAsync());
        Assert.Equal(Corrected, (await ReportAsync(report)).ReportedOnUtc);
    }

    [Fact]
    public async Task Turning_it_off_leaves_what_was_asked_for_to_a_person_with_nothing_said()
    {
        var (report, connection) = await ReportedAsync();
        await ImportAsync(connection, Second, Needed("26-0002") with { Badge = "412" });
        await AcceptByItselfAsync(connection, on: false);

        await MakeDraftsAsync();

        Assert.Equal((report, Taken), (Assert.Single(await ReportsAsync()).Id, Assert.Single(await ReportsAsync()).ReportedOnUtc));
        Assert.All(await StoredSuggestionsAsync(),
            s => Assert.Equal((InterfaceSuggestionStatus.Waiting, null, null), (s.Status, s.NoDraftReason, s.DraftDueUtc)));
    }

    [Theory]
    [InlineData("accepted by a person")]
    [InlineData("report saved")]
    [InlineData("report locked")]
    [InlineData("report submitted")]
    public async Task What_a_person_does_meanwhile_ends_the_engines_try(string meanwhile)
    {
        var (report, connection) = await ReportedAsync();
        await ImportAsync(connection, Second);
        var due = await StoredSuggestionAsync();

        await AsTheHost(async () =>
        {
            using var scope = Provider.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(JurisdictionId);
            await using var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            // What the engine read before the person's save: the context gives these copies back when it reads them again.
            await db.Incidents.IgnoreQueryFilters().SingleAsync(i => i.Id == report);
            if (meanwhile == "accepted by a person")
                await db.InterfaceSuggestions.IgnoreQueryFilters().SingleAsync(s => s.Id == due.Id);
            As(meanwhile == "accepted by a person" ? Supervisor : Officer);
            switch (meanwhile)
            {
                case "accepted by a person": await AcceptAsync(due.Id); break;
                case "report saved": await SaveAsync(report, d => d with { Description = "Now written." }); break;
                case "report locked": await Send(new AcquireIncidentLockCommand(report)); break;
                default: await SubmitAsync(report); break;
            }
            ActAs(Guid.Empty, Guid.Empty);
            using (SystemAccess.Begin())
            using (InterfaceEngineWork.Begin())
                await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => scope.ServiceProvider.GetRequiredService<CallChangeApplier>()
                    .ApplyAsync(db, due.Id, JurisdictionId, AgencyA, CancellationToken.None));
            return 0;
        });

        var after = await ReportAsync(report);
        if (meanwhile == "accepted by a person")
        {
            Assert.Equal((Corrected, Supervisor), (after.ReportedOnUtc, after.ModifiedBy));
            Assert.Equal(0, await MakeDraftsAsync());
            return;
        }
        Assert.Equal(Taken, after.ReportedOnUtc);
        // The next try reads it as it now stands.
        Time.Advance(InterfaceSuggestion.DraftTryWait);
        await MakeDraftsAsync();
        after = await ReportAsync(report);
        Assert.Equal(meanwhile == "report saved" ? Corrected : Taken, after.ReportedOnUtc);
        Assert.Equal(meanwhile switch
        {
            "report saved" => null,
            "report locked" => InterfaceNoDraftReason.ReportLocked,
            _ => InterfaceNoDraftReason.ReportInReview,
        }, (await StoredSuggestionAsync()).NoDraftReason);
        if (meanwhile == "report saved")
            Assert.Equal("Now written.", after.Description);
    }

    public static TheoryData<string> NotTheCorrection =>
    [
        "another report", "its description", "its place", "its status", "its lock", "approved", "in review", "closed", "deleted", "a new report",
        "accepted by a person", "source of a new report", "source of another report", "an officer on it", "copy of another report",
    ];

    /// <summary>What writing a correction changes passes the engine's save guard; one thing more, or on a report it may not touch, does not.</summary>
    [Theory]
    [MemberData(nameof(NotTheCorrection))]
    public async Task Beside_the_correction_the_engine_saves_nothing_of_a_record(string which)
    {
        var (id, connection) = await ReportedAsync();
        await ImportAsync(connection, Second);
        await MakeDraftsAsync();
        var other = Guid.NewGuid();
        await using var read = CreateDb();
        var source = await read.InterfaceRecordSources.IgnoreQueryFilters().AsNoTracking().SingleAsync();
        var officer = await read.OfficersOfRecord.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync();

        // As it was made: the guard lets all of it by.
        Assert.Null(await RefusedAsync(id, id));
        Assert.Null(await RefusedAsync(id, id, add: source));

        var (allowed, change, was, added) = which switch
        {
            "another report" => (other, null, null, null),
            "its description" => (id, i => i.Property(nameof(Incident.Description)).CurrentValue = "Written by the engine.", null, null),
            "its place" => (id, i => i.Property(nameof(Incident.LocationId)).CurrentValue = other, null, null),
            "its status" => (id, i => i.Property(nameof(Incident.Status)).CurrentValue = RecordStatus.Open, null, null),
            "its lock" => (id, i => i.Property(nameof(Incident.LockedByUserId)).CurrentValue = other, null, null),
            "approved" => (id, null, i => i.Property(nameof(Incident.ApprovedAtUtc)).OriginalValue = Taken, null),
            "in review" => (id, null, i => i.Property(nameof(Incident.ReviewStatus)).OriginalValue = ReviewStatuses.Pending, null),
            "closed" => (id, null, i => i.Property(nameof(Incident.Status)).OriginalValue = RecordStatus.Closed, null),
            "deleted" => (id, i => i.State = EntityState.Deleted, null, null),
            "a new report" => (id, i => i.State = EntityState.Added, null, null),
            "accepted by a person" => (id, null, null, With(source, nameof(InterfaceRecordSource.AcceptedByUserId), Supervisor)),
            "source of a new report" => (id, null, null, With(source, nameof(InterfaceRecordSource.MadeRecord), true)),
            "source of another report" => (id, null, null, With(source, nameof(InterfaceRecordSource.RecordId), other)),
            "an officer on it" => (id, null, null, new IncidentArrestLink(JurisdictionId, id, other, Officer)),
            _ => ((Guid, Action<EntityEntry<Incident>>?, Action<EntityEntry<Incident>>?, object?))
                (id, null, null, new IncidentFact { IncidentId = other, JurisdictionId = JurisdictionId, AgencyId = AgencyA }),
        };
        var refused = await RefusedAsync(id, allowed, change, was, added);
        Assert.Contains(added?.GetType().Name ?? nameof(Incident), refused, StringComparison.Ordinal);
    }

    /// <summary>
    /// What the engine's guard says of a save that corrects the report <paramref name="report"/>'s time, while a correction of <paramref name="allowed"/>
    /// is being made; null when it lets it by.
    /// </summary>
    private async Task<string?> RefusedAsync(
        Guid report, Guid allowed, Action<EntityEntry<Incident>>? change = null,
        Action<EntityEntry<Incident>>? was = null, object? add = null)
    {
        await using var db = CreateDb();
        var entry = db.Entry(await db.Incidents.IgnoreQueryFilters().SingleAsync(i => i.Id == report));
        entry.Property(nameof(Incident.ReportedOnUtc)).CurrentValue = Taken.AddMinutes(-1);
        change?.Invoke(entry);
        was?.Invoke(entry);
        if (add is not null)
            db.Entry(add).State = EntityState.Added;
        using (InterfaceEngineWork.Begin())
        using (InterfaceEngineWork.AllowChange(allowed))
        {
            try
            {
                InterfaceEngineSaveGuard.Apply(db.ChangeTracker);
                return null;
            }
            catch (InvalidOperationException refusal)
            {
                return refusal.Message;
            }
        }
    }

    private static T With<T>(T row, string property, object value) where T : class
    {
        var declared = typeof(T).GetProperty(property)!;
        declared.DeclaringType!.GetProperty(property)!.SetValue(row, value);
        return row;
    }

    [Fact]
    public async Task Who_may_turn_it_on_and_where()
    {
        var connection = await DispatchAsync();
        AsAdmin();
        var shown = await Send(new GetInterfaceConnectionQuery(connection.Id));
        Assert.Equal((true, false), (shown.CanAcceptAutomatically, shown.AcceptsAutomatically));

        // Matching its fields is not enough: it takes the permission that turns a connection on.
        ActWith(new HashSet<string>([Permissions.InterfaceRead, Permissions.InterfaceConfigure]));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SetAutomaticAcceptanceCommand(connection.Id, true, shown.Version)));
        AsAdmin();
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new SetAutomaticAcceptanceCommand(connection.Id, true, shown.Version - 1)));
        // One that brings no calls has nothing to accept.
        var loopback = await ConnectionAsync(InterfaceConnectionStatus.Test);
        AsAdmin();
        var other = await Send(new GetInterfaceConnectionQuery(loopback.Id));
        Assert.False(other.CanAcceptAutomatically);
        Assert.Equal("interface.connection.nothing-to-accept",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new SetAutomaticAcceptanceCommand(loopback.Id, true, other.Version)))).Code);

        // A second person is to put a change live: refused while it is live, and off is always possible.
        await SettingAsync(ConfigurationKeys.InterfaceSecondPersonActivates, "On");
        Assert.Equal("interface.second-person",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new SetAutomaticAcceptanceCommand(connection.Id, true, shown.Version)))).Code);
        await SettingAsync(ConfigurationKeys.InterfaceSecondPersonActivates, "Off");
        await AcceptByItselfAsync(connection);
        await SettingAsync(ConfigurationKeys.InterfaceSecondPersonActivates, "On");
        await AcceptByItselfAsync(connection, on: false);

        var history = await Send(new GetInterfaceConnectionHistoryQuery(connection.Id));
        Assert.Equal(["Set to leave incoming data to a person.", "Set to accept incoming data automatically."], history.Take(2).Select(h => h.Summary));
        await using var db = CreateDb();
        Assert.Equal(2, await db.AuditLogReadModels.IgnoreQueryFilters().CountAsync(a => a.AggregateId == connection.Id && a.Message.Contains("incoming data")));
    }
}
