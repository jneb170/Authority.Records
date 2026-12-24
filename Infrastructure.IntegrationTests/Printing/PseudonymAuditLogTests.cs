using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.ReleaseArrestLock;
using Modules.Records.Application.Arrests.Commands.TakeOverArrestLock;
using Modules.Records.Application.Arrests.Review;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;
using Modules.Records.Application.Incidents.Commands.UpdateIncidentDetails;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Search;
using Modules.Records.Domain.Common;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// Victim pseudonyms in the audit log (roadmap 1.27 PR 3; the owner's ruling of 7 December 2026 on #569, question 1): a row
/// tied to an incident with a pseudonym in force keeps who did what to which record, and its message and payload, which
/// hold the victim's true name as written, are withheld from a reader without <c>records.pseudonym</c> covering the
/// incident and left out of their text search, as a restricted record's rows are.
/// </summary>
public sealed class PseudonymAuditLogTests : MasterIndexHarness
{
    private static readonly DateTime Adult = new(1980, 6, 1);
    private const string Surname = "Pseudovictim";

    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();

    public PseudonymAuditLogTests() => ActWith(Holder);

    private sealed record Report(Guid IncidentId, long RecordNumber, Guid VictimNameId, Guid ArrestId, Guid PseudonymId);

    /// <summary>
    /// An incident whose description, narrative title and linked arrest's narrative title name the victim (Alma Pseudovictim), who has
    /// the pseudonym "A.B." in force, all written by a holder of <c>records.pseudonym</c>, so the change rows carry the
    /// true name as written.
    /// </summary>
    private async Task<Report> ReportAsync()
    {
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-PAL"));
        var victim = await CreateNameAsync(Surname, "Alma", Adult);
        var suspect = await CreateNameAsync("Suspectson", "Dale", Adult);
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, suspect,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        var pseudonymId = await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));

        var incident = (await Send(new GetIncidentByIdQuery(incidentId)))!;
        await Send(new AcquireIncidentLockCommand(incidentId));
        await Send(new UpdateIncidentDetailsCommand(incidentId,
            incident.Details with { Description = "Alma Pseudovictim reported that Dale Suspectson followed her." },
            incident.LocationId, incident.OccurredOn));
        await Send(new ReleaseIncidentLockCommand(incidentId));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Statement of Alma Pseudovictim", "She called at noon."));

        var recordNumber = await RecordNumberAsync(incidentId);
        await Send(new CreateArrestCommand(suspect, DateTime.UtcNow.Date.AddDays(-1).AddHours(9), [recordNumber], "AR-26-PAL1"));
        Guid arrestId;
        await using (var db = CreateDb())
            arrestId = await db.Arrests.Where(a => a.NameId == suspect).Select(a => a.Id).SingleAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrestId, "Suspectson followed Pseudovictim home", "Arrested at home."));
        return new Report(incidentId, recordNumber, victim, arrestId, pseudonymId);
    }

    private async Task<long> RecordNumberAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
    }

    private async Task<IReadOnlyList<AuditLogEntryDto>> RowsAsync(string? text = null) =>
        (await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(SearchText: text, FromUtc: DateTime.UtcNow.AddDays(-15), ToUtc: DateTime.UtcNow.AddDays(15), PageSize: 200)))).Items;

    private static bool ShowsTrueName(AuditLogEntryDto row) =>
        row.Message.Contains(Surname, StringComparison.OrdinalIgnoreCase) || row.Payload.Contains(Surname, StringComparison.OrdinalIgnoreCase);

    /// <summary>Each of <paramref name="rows"/> (read in full by a holder) is not found by the reader acting now by its message.</summary>
    private async Task NeverFoundByTheirMessageAsync(IReadOnlyList<AuditLogEntryDto> rows)
    {
        Assert.NotEmpty(rows);
        foreach (var row in rows)
            Assert.DoesNotContain(await RowsAsync(row.Message), r => r.Id == row.Id);
    }

    /// <summary>The rows a holder reads that name the victim, other than the name record's own (<see cref="ProtectedNameAuditLogTests"/>).</summary>
    private async Task<IReadOnlyList<AuditLogEntryDto>> NamingRowsAsync()
    {
        var (_, _, held) = Acting;
        ActWith(Holder);
        var rows = (await RowsAsync()).Where(r => ShowsTrueName(r) && r.RecordType != "Name").ToList();
        ActWith(held);
        return rows;
    }

    [Fact]
    public async Task A_reader_without_the_permission_sees_who_did_what_but_not_the_text_of_rows_tied_to_the_incident()
    {
        var report = await ReportAsync();
        var naming = await NamingRowsAsync();
        // The incident's description, its people and narrative, and the linked arrest's narrative.
        Assert.Contains(naming, r => r.AggregateId == report.IncidentId);
        Assert.Contains(naming, r => r.RecordType == "Narrative" && r.Payload.Contains("followed Pseudovictim home"));
        Assert.All(naming, r => Assert.False(r.VictimPseudonymWithheld));

        ActInRole(RoleNames.Command); // reads the audit log, does not hold records.pseudonym
        var rows = (await RowsAsync()).ToDictionary(r => r.Id);
        foreach (var row in naming)
        {
            var shown = rows[row.Id];
            Assert.True(shown.VictimPseudonymWithheld, $"{row.RecordType} {row.ActionType}");
            Assert.Equal(AuditLogPseudonyms.WithheldMessage, shown.Message);
            Assert.Equal(string.Empty, shown.Payload);
            Assert.False(shown.RecordRestricted);
            // Who did what to which record stays.
            Assert.Equal(row.ActionType, shown.ActionType);
            Assert.Equal(row.UserId, shown.UserId);
            Assert.Equal(row.RecordNumber, shown.RecordNumber);
            Assert.Equal(row.NavigationUrl, shown.NavigationUrl);
        }
        // No row shows the true name, the name record's own included.
        Assert.DoesNotContain(rows.Values, ShowsTrueName);

        // A search never finds a withheld row by its text: by its own message, the one text searched since roadmap 1.4 PR 6b2
        // (the true name, in the payloads, was searched before).
        await NeverFoundByTheirMessageAsync(naming);
    }

    [Fact]
    public async Task A_holders_search_that_showed_the_victims_true_name_keeps_the_typed_name_from_every_reader_of_the_log()
    {
        // Roadmap 1.14, D16: the search box and the Names list, by the victim's true name, as a holder, who is shown it.
        await ReportAsync();
        await Send(new SearchAllQuery("Alma Pseudovictim"));
        await Send(new GetNamesPageQuery(new NameSearchCriteria(NameContains: "Alma Pseudovictim")));

        // Read by a holder: each row is there, and holds the typed name only as its token.
        var searches = (await RowsAsync()).Where(r => r.EventType is nameof(SearchAllQuery) or nameof(GetNamesPageQuery)).ToList();
        Assert.Equal(2, searches.Count);
        Assert.All(searches, r => Assert.False(ShowsTrueName(r), r.Payload));

        // Command reads the audit log and does not hold records.pseudonym: the rows name neither the victim nor what was
        // typed, and no search of the log by the typed name finds them.
        ActInRole(RoleNames.Command);
        var rows = (await RowsAsync()).ToDictionary(r => r.Id);
        Assert.All(searches, r => Assert.False(ShowsTrueName(rows[r.Id])));
        foreach (var text in new[] { Surname, "Alma Pseudovictim" })
            Assert.DoesNotContain(await RowsAsync(text), r => searches.Any(s => s.Id == r.Id));
    }

    /// <summary>
    /// The arrest's own rows keep their text (the rulings of 7 December), but for why an approved report was changed or its lock taken over,
    /// which its screens show under the incident's pseudonyms since the owner's ruling of 24 December. What a reviewer wrote is on no row, a
    /// refused attempt's included, so those read as before.
    /// </summary>
    [Fact]
    public async Task Why_an_arrest_report_was_changed_is_withheld_as_its_screens_hide_it()
    {
        var report = await ReportAsync();
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == report.ArrestId).ExecuteUpdateAsync(u => u
                .SetProperty(a => a.Status, RecordStatus.Open).SetProperty(a => a.ReviewStatus, ReviewStatuses.Approved));
        await Send(new StartArrestAmendmentCommand(report.ArrestId, "Alma Pseudovictim called with a correction."));
        ActAs(UserB, AgencyA);
        ActInRole(RoleNames.Supervisor, Holder);
        await Send(new TakeOverArrestLockCommand(report.ArrestId, "Alma Pseudovictim is waiting."));
        await Send(new ReleaseArrestLockCommand(report.ArrestId));
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new ReturnArrestReportCommand(report.ArrestId, Guid.NewGuid(), "Ask Alma Pseudovictim.")));
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new ApproveArrestReportCommand(report.ArrestId, Guid.NewGuid(), "Alma Pseudovictim was asked.")));
        ActAs(UserA, AgencyA);

        var typed = (await RowsAsync()).Where(r => r.AggregateId == report.ArrestId && AuditLogPseudonyms.ArrestReviewRows.Contains(r.EventType)).ToList();
        // The amendment, the takeover and the amendment it opened.
        Assert.Equal(3, typed.Count);
        Assert.All(typed, r => Assert.True(ShowsTrueName(r), r.EventType));
        ActInRole(RoleNames.Command);
        var rows = (await RowsAsync()).ToDictionary(r => r.Id);
        Assert.All(typed, r => Assert.True(rows[r.Id].VictimPseudonymWithheld, r.EventType));
        Assert.DoesNotContain(rows.Values, ShowsTrueName);
        await NeverFoundByTheirMessageAsync(typed);
        // The rest of the arrest's own rows read in full, the refused decisions' among them.
        foreach (var refused in new[] { nameof(ReturnArrestReportCommand), nameof(ApproveArrestReportCommand) })
            Assert.False(Assert.Single(rows.Values, r => r.AggregateId == report.ArrestId && r.EventType == refused).VictimPseudonymWithheld, refused);
        Assert.Contains(rows.Values, r => r.AggregateId == report.ArrestId && !r.VictimPseudonymWithheld && r.RecordType == "Arrest");
    }

    [Fact]
    public async Task A_holder_reads_the_rows_in_full_and_finds_them_by_their_message()
    {
        var report = await ReportAsync();
        var naming = await NamingRowsAsync();

        ActInRole(RoleNames.Admin); // holds records.pseudonym by default
        var rows = (await RowsAsync()).ToDictionary(r => r.Id);
        Assert.All(naming, r => Assert.True(ShowsTrueName(rows[r.Id])));
        Assert.DoesNotContain(rows.Values, r => r.VictimPseudonymWithheld);
        var incidentRow = naming.First(r => r.AggregateId == report.IncidentId);
        Assert.Contains(await RowsAsync(incidentRow.Message), r => r.Id == incidentRow.Id);
    }

    [Fact]
    public async Task A_grant_narrowed_to_the_readers_own_records_does_not_cover_someone_elses_incident()
    {
        await ReportAsync();
        var naming = await NamingRowsAsync();

        ActWith(Holder, new Dictionary<string, PermissionScope> { [Permissions.RecordsPseudonym] = PermissionScope.Own });
        ActAs(UserB, AgencyA);
        var rows = (await RowsAsync()).ToDictionary(r => r.Id);
        Assert.All(naming, r => Assert.True(rows[r.Id].VictimPseudonymWithheld));
        await NeverFoundByTheirMessageAsync(naming);
    }

    [Fact]
    public async Task Once_the_pseudonym_is_withdrawn_the_rows_read_in_full_and_another_report_naming_the_person_is_never_withheld()
    {
        var report = await ReportAsync();
        // Another report naming the same person, with no pseudonym: its rows are not tied to the protected incident.
        var other = await CreateIncidentAsync(number: NextIncidentNumber("26-PAO"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, other, "Neighbour Alma Pseudovictim saw nothing", "Canvass."));
        var naming = await NamingRowsAsync();

        ActWith(NonHolder);
        var before = (await RowsAsync()).ToDictionary(r => r.Id);
        Assert.Contains(before.Values, r => r.Payload.Contains("Neighbour Alma Pseudovictim") && !r.VictimPseudonymWithheld);
        var neighbour = before.Values.First(r => r.Payload.Contains("Neighbour Alma Pseudovictim"));
        Assert.Contains(await RowsAsync(neighbour.Message), r => r.Id == neighbour.Id);

        ActWith(Holder);
        await Send(new WithdrawVictimPseudonymCommand(report.PseudonymId, null, "Recorded in error."));
        ActWith(NonHolder);
        var after = (await RowsAsync()).ToDictionary(r => r.Id);
        Assert.All(naming, r => Assert.True(ShowsTrueName(after[r.Id]), $"{r.RecordType} {r.ActionType}"));
        Assert.DoesNotContain(after.Values, r => r.VictimPseudonymWithheld);
    }

    [Fact]
    public async Task An_agency_whose_screens_show_true_names_keeps_its_rows_in_full()
    {
        // Outside Texas the screens show pseudonyms only where the agency turns them on (off by default): the log follows.
        // The pseudonym was recorded while the agency was in Texas, whose law it rests on.
        await ReportAsync();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        var naming = await NamingRowsAsync();
        Assert.NotEmpty(naming);

        ActInRole(RoleNames.Command);
        var rows = (await RowsAsync()).ToDictionary(r => r.Id);
        Assert.All(naming, r => Assert.True(ShowsTrueName(rows[r.Id]), $"{r.RecordType} {r.ActionType}"));
        Assert.DoesNotContain(rows.Values, r => r.VictimPseudonymWithheld);
        Assert.Contains(await RowsAsync(naming[0].Message), r => r.Id == naming[0].Id);

        // Turned on, the rows are withheld as in Texas.
        ActWith(Holder);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.PseudonymOnScreens, PseudonymScreens.On));
        ActInRole(RoleNames.Command);
        rows = (await RowsAsync()).ToDictionary(r => r.Id);
        Assert.All(naming, r => Assert.True(rows[r.Id].VictimPseudonymWithheld, $"{r.RecordType} {r.ActionType}"));
    }

    /// <summary>
    /// The viewer of every jurisdiction goes by each agency's own settings. Read as the settings of an agency of the
    /// reader's jurisdiction they would be unknown, and so Texas's: always on.
    /// </summary>
    [Fact]
    public async Task A_reader_of_another_jurisdiction_goes_by_the_agencys_own_setting()
    {
        await ReportAsync();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        Assert.False(await MayHideAsync());

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.PseudonymOnScreens, PseudonymScreens.On));
        Assert.True(await MayHideAsync());

        async Task<bool> MayHideAsync()
        {
            using var scope = Provider.CreateScope();
            await using var db = new SqliteTestAppDbContext(
                scope.ServiceProvider.GetRequiredService<DbContextOptions<SqliteTestAppDbContext>>(),
                new TestTenantProvider(Guid.NewGuid()), new TestDomainEventDispatcher());
            return (await AuditLogPseudonyms.ForAsync(db, ((IApplicationDbContext)db).Access, user: null, jurisdictionId: null, ownAgency: true, CancellationToken.None)).MayHide;
        }
    }

    [Fact]
    public async Task The_super_users_viewer_with_no_agency_withholds_the_same_rows()
    {
        await ReportAsync();
        var naming = await NamingRowsAsync();

        ActInRole(RoleNames.Super);
        ActAs(UserB, Guid.Empty);
        var rows = (await Send(new GetSuperAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)))).Items.ToDictionary(r => r.Id);
        Assert.All(naming, r => Assert.True(rows[r.Id].VictimPseudonymWithheld || rows[r.Id].RecordRestricted,
            $"{r.RecordType} {r.ActionType}"));
        Assert.DoesNotContain(rows.Values, ShowsTrueName);
    }
}
