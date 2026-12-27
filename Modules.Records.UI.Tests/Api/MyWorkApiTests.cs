using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The home page's own work (<c>GET /api/v1/me/recent-work</c>, roadmap 2.2) over the real host: the signed-in user's
/// drafts, the reports returned to them and the other records they created or changed, also after a colleague changed
/// them later. Never a colleague's, and
/// never the agency's latest records in their place; each record type only for holders of its read permission, its module
/// switched on; restricted records as on the lists; and an audit row that names exactly the records returned. Each test
/// uses an agency of its own.
/// </summary>
public sealed class MyWorkApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string Route = "/api/v1/me/recent-work";

    [Fact]
    public async Task Lists_my_drafts_and_my_other_records_and_nothing_of_a_colleagues()
    {
        var agency = await NewAgencyAsync();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));

        var incidentDraft = await CreateIncidentAsync(officer, "Bicycle taken from a porch");
        var arrestee = await CreatePersonAsync(officer, $"Arrestee{Guid.NewGuid():N}");
        var arrestDraft = await CreateArrestAsync(officer, nameId: arrestee);
        var citationDraft = await CreateCitationAsync(officer, "Ran a red light");
        var opened = await CreateCompleteIncidentAsync(officer);
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{opened}/open"));

        Guid[] theirs =
        [
            await CreateIncidentAsync(colleague), await CreateCompleteIncidentAsync(colleague), await CreateArrestAsync(colleague),
            await CreateCitationAsync(colleague), await CreatePersonAsync(colleague),
        ];
        await JsonAsync(await colleague.PostAsync($"/api/v1/incidents/{theirs[1]}/open"));

        var work = await JsonAsync(await officer.GetAsync(Route));

        Assert.Equal(new[] { incidentDraft, arrestDraft, citationDraft }.Order(), Ids(work, "drafts").Order());
        Assert.Equal(3, work.GetProperty("draftCount").GetInt32());
        Assert.Equal(3, work.GetProperty("toFinishCount").GetInt32());
        // A record is in one section only: the drafts are not repeated as recent records.
        Assert.Equal(new[] { opened, arrestee }.Order(), Ids(work, "recent").Order());
        Assert.Empty(theirs.Intersect(Ids(work, "drafts").Concat(Ids(work, "recent"))));

        var incident = Row(work, "drafts", incidentDraft);
        Assert.Equal("Incident", incident.GetProperty("recordType").GetString());
        Assert.Equal("Bicycle taken from a porch", incident.GetProperty("description").GetString());
        Assert.Equal("Draft", incident.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, incident.GetProperty("review").ValueKind);
        Assert.Equal("Created", incident.GetProperty("activity").GetString());
        Assert.False(string.IsNullOrWhiteSpace(incident.GetProperty("identifier").GetString()));
        Assert.Equal("Arrest", Row(work, "drafts", arrestDraft).GetProperty("recordType").GetString());
        var citation = Row(work, "drafts", citationDraft);
        Assert.Equal("Citation", citation.GetProperty("recordType").GetString());
        // Not yet issued, in the citation screens' word.
        Assert.Equal("Pending", citation.GetProperty("status").GetString());
        Assert.Equal("Open", Row(work, "recent", opened).GetProperty("status").GetString());
        var name = Row(work, "recent", arrestee);
        Assert.Equal("Name", name.GetProperty("recordType").GetString());
        Assert.StartsWith("Arrestee", name.GetProperty("identifier").GetString());
        Assert.Equal(JsonValueKind.Null, name.GetProperty("status").ValueKind);

        // Nothing in the answer names who else touched anything.
        Assert.DoesNotContain("actedBy", work.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("userId", work.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_user_with_no_work_of_their_own_gets_empty_sections_never_the_agencys_latest_records()
    {
        var agency = await NewAgencyAsync();
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        await CreateIncidentAsync(colleague);
        await CreateArrestAsync(colleague);
        await CreateCitationAsync(colleague);
        var opened = await CreateCompleteIncidentAsync(colleague);
        await JsonAsync(await colleague.PostAsync($"/api/v1/incidents/{opened}/open"));

        var newcomer = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var client = await host.SignedInAsync(newcomer);
        var work = await JsonAsync(await client.GetAsync(Route));

        Assert.Empty(work.GetProperty("drafts").EnumerateArray());
        Assert.Empty(work.GetProperty("recent").EnumerateArray());
        Assert.Equal(0, work.GetProperty("draftCount").GetInt32());

        // Its audit row lists no records: the user was shown none.
        var row = Assert.Single(await host.AuditRowsForAsync(newcomer.UserId), r => r.RequestName == "GetMyRecentWorkQuery");
        Assert.Equal(AuditOutcomes.Succeeded, row.Outcome);
        Assert.Empty(await host.AuditSubjectsAsync(row.Id));
        Assert.Equal(Guid.Empty, row.AggregateId);
    }

    [Fact]
    public async Task Reports_returned_to_me_come_first_and_a_report_waiting_for_review_says_so()
    {
        // The product default: every incident report is reviewed.
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));

        var returned = await CreateCompleteIncidentAsync(officer, "Returned report");
        var reviewId = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{returned}/review/submit", new { })))
            .GetProperty("pendingReviewId").GetGuid();
        var pending = await CreateCompleteIncidentAsync(officer, "Waiting report");
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{pending}/review/submit", new { }));
        var draft = await CreateIncidentAsync(officer, "Untouched draft");
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{returned}/review/return",
            new { reviewId, comments = "Add the victim's statement." }));

        var work = await JsonAsync(await officer.GetAsync(Route));
        var drafts = work.GetProperty("drafts").EnumerateArray().ToList();

        Assert.Equal(3, work.GetProperty("draftCount").GetInt32());
        // The returned report has its own queue and the submitted one is with its reviewer: one draft is left to finish.
        Assert.Equal(1, work.GetProperty("toFinishCount").GetInt32());
        Assert.Equal(returned, drafts[0].GetProperty("recordId").GetGuid());
        Assert.Equal("Returned", drafts[0].GetProperty("review").GetString());
        // The officer created the report, then submitted it: the later of the two.
        Assert.Equal("Submitted", drafts[0].GetProperty("activity").GetString());
        Assert.Equal("Pending", Row(work, "drafts", pending).GetProperty("review").GetString());
        Assert.Equal(JsonValueKind.Null, Row(work, "drafts", draft).GetProperty("review").ValueKind);
        Assert.DoesNotContain(returned, Ids(work, "recent"));
        // The return's comments stay on the returned-to-me queue.
        Assert.DoesNotContain("victim's statement", work.GetRawText());
    }

    [Fact]
    public async Task A_returned_report_that_can_no_longer_be_resubmitted_is_not_waiting_on_anyone()
    {
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var id = await CreateCompleteIncidentAsync(officer);
        var reviewId = (await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/review/submit", new { })))
            .GetProperty("pendingReviewId").GetGuid();
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/review/return", new { reviewId, comments = "Redo it." }));

        // Closed after the agency stopped reviewing reports: it keeps its Returned review, but nobody can resubmit it.
        await host.SetIncidentStatusAsync(id, RecordStatus.Closed);
        await host.RebuildReadModelsAsync(agency);

        var work = await JsonAsync(await officer.GetAsync(Route));

        Assert.DoesNotContain(id, Ids(work, "drafts"));
        var row = Row(work, "recent", id);
        Assert.Equal("Closed", row.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("review").ValueKind);
    }

    [Fact]
    public async Task What_a_colleague_did_is_neither_shown_nor_used_to_order_my_rows()
    {
        var agency = await NewAgencyAsync();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var older = await CreateIncidentAsync(officer, "My older draft");
        var newer = await CreateIncidentAsync(officer, "My newer draft");
        var theirs = await CreateIncidentAsync(colleague, "Their draft");
        await SaveIncidentAsync(officer, theirs, "Their draft, corrected by me");

        var beforeTheColleague = DateTime.UtcNow;
        await SaveIncidentAsync(colleague, older, "My older draft, changed by a colleague");

        var work = await JsonAsync(await officer.GetAsync(Route));

        // Ordered by what the officer did: the colleague's later change does not bring the older draft to the top.
        Assert.Equal([newer, older], Ids(work, "drafts"));
        var mine = Row(work, "drafts", older);
        Assert.Equal("Created", mine.GetProperty("activity").GetString());
        Assert.True(Instant(mine) < beforeTheColleague, "The row shows the colleague's change time.");
        // A colleague's draft the officer changed is theirs to list as changed, among the other records.
        Assert.Equal([theirs], Ids(work, "recent"));
        Assert.Equal("Changed", Row(work, "recent", theirs).GetProperty("activity").GetString());

        // Once the colleague changes it after the officer, it stays the officer's, with the officer's change and its time.
        var officersChange = Instant(Row(work, "recent", theirs));
        var beforeTheirsAgain = DateTime.UtcNow;
        await SaveIncidentAsync(colleague, theirs, "Their draft, theirs again");
        var after = await JsonAsync(await officer.GetAsync(Route));
        Assert.Equal([theirs], Ids(after, "recent"));
        var kept = Row(after, "recent", theirs);
        Assert.Equal("Changed", kept.GetProperty("activity").GetString());
        Assert.Equal(officersChange, Instant(kept));
        Assert.True(Instant(kept) < beforeTheirsAgain, "The row shows the colleague's change time.");
        Assert.Equal("Their draft, theirs again", kept.GetProperty("description").GetString());
    }

    [Fact]
    public async Task A_record_I_changed_stays_mine_after_a_colleague_changes_it_for_each_record_type()
    {
        var agency = await NewAgencyAsync();
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(account);
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var incident = await CreateIncidentAsync(colleague, "Their incident");
        var arrestee = await CreatePersonAsync(colleague);
        var arrest = await CreateArrestAsync(colleague, nameId: arrestee);
        var citation = await CreateCitationAsync(colleague, "Their citation");
        var name = await CreatePersonAsync(colleague);

        // The officer changes each in turn: the incident first, the name last.
        await SaveIncidentAsync(officer, incident, "Their incident, changed by me");
        await SaveArrestAsync(officer, arrest, arrestee, "A-1");
        await SaveCitationAsync(officer, citation, "Their citation, changed by me");
        await SaveNameAsync(officer, name, "Changed by me");

        var beforeTheColleague = DateTime.UtcNow;
        await SaveNameAsync(colleague, name, "Theirs again");
        await SaveCitationAsync(colleague, citation, "Their citation, theirs again");
        await SaveArrestAsync(colleague, arrest, arrestee, "A-2");
        await SaveIncidentAsync(colleague, incident, "Their incident, theirs again");

        var work = await JsonAsync(await officer.GetAsync(Route));

        Assert.Empty(Ids(work, "drafts"));
        // Each is still the officer's, in the order the officer changed them, not the colleague's.
        Assert.Equal([name, citation, arrest, incident], Ids(work, "recent"));
        foreach (var row in work.GetProperty("recent").EnumerateArray())
        {
            Assert.Equal("Changed", row.GetProperty("activity").GetString());
            Assert.True(Instant(row) < beforeTheColleague, "The row shows the colleague's change time.");
        }

        // The audit row names exactly the records shown, in order.
        var audit = Assert.Single(await host.AuditRowsForAsync(account.UserId), r => r.RequestName == "GetMyRecentWorkQuery");
        Assert.Equal(4, audit.SubjectCount);
        Assert.Equal(Ids(work, "recent"), (await host.AuditSubjectsAsync(audit.Id)).Select(s => s.RecordId!.Value));
    }

    [Fact]
    public async Task A_record_I_only_read_or_locked_is_never_mine()
    {
        var agency = await NewAgencyAsync();
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(account);
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var records = new (string Route, Guid Id)[]
        {
            ("incidents", await CreateIncidentAsync(colleague)),
            ("arrests", await CreateArrestAsync(colleague)),
            ("citations", await CreateCitationAsync(colleague)),
            ("names", await CreatePersonAsync(colleague)),
        };

        foreach (var (route, id) in records)
        {
            await JsonAsync(await officer.GetAsync($"/api/v1/{route}/{id}"));
            Assert.Equal(HttpStatusCode.NoContent, (await officer.PostAsync($"/api/v1/{route}/{id}/lock")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await officer.DeleteAsync($"/api/v1/{route}/{id}/lock")).StatusCode);
        }

        var work = await JsonAsync(await officer.GetAsync(Route));
        Assert.Empty(Ids(work, "drafts"));
        Assert.Empty(Ids(work, "recent"));
        Assert.Empty(await host.UserRecordChangesAsync(account.UserId));
    }

    [Fact]
    public async Task A_record_I_changed_is_left_out_once_it_is_restricted_from_me_or_its_type_unreadable()
    {
        var agency = await NewAgencyAsync();
        var admin = await host.CreateUserAsync(RoleNames.Admin, agency);
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        using var colleague = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var hidden = await CreateIncidentAsync(colleague, "Restricted, my part taken away");
        var kept = await CreateIncidentAsync(colleague, "Restricted, my part kept");
        var arrestee = await CreatePersonAsync(colleague);
        var arrest = await CreateArrestAsync(colleague, nameId: arrestee);
        var citation = await CreateCitationAsync(colleague);
        await SaveIncidentAsync(officer, hidden, "Restricted, my part taken away");
        await SaveIncidentAsync(officer, kept, "Restricted, my part kept");
        await SaveArrestAsync(officer, arrest, arrestee, "A-1");
        await SaveCitationAsync(officer, citation, "Changed by me");
        await SaveIncidentAsync(colleague, hidden, "Restricted, my part taken away");
        await SaveIncidentAsync(colleague, kept, "Restricted, my part kept");
        await SaveArrestAsync(colleague, arrest, arrestee, "A-2");
        await SaveCitationAsync(colleague, citation, "Theirs again");

        // Changing a report made the officer one of its contributors, which keeps a restricted record theirs (D20); with
        // that taken away, it is not there for them, as on the lists. And an officer who may no longer read arrests is
        // shown none.
        await host.RestrictRecordAsync(hidden, RestrictableRecordTypes.Incident, agency, RecordRestrictions.Sensitive, removeGrants: true);
        await host.RestrictRecordAsync(kept, RestrictableRecordTypes.Incident, agency, RecordRestrictions.Sensitive, removeGrants: false);
        // arrest.write goes with it: a role holds it only with arrest.read (D34, 1.3 PR 6).
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            [.. RolePermissions.Legacy(RoleNames.Officer).Where(p => p is not (Permissions.ArrestRead or Permissions.ArrestWrite))]);

        var work = await JsonAsync(await officer.GetAsync(Route));

        Assert.Equal(new[] { kept, citation }.Order(), Ids(work, "recent").Order());
        Assert.DoesNotContain("taken away", work.GetRawText());
    }

    [Fact]
    public async Task A_report_returned_to_the_officer_who_only_submitted_it_is_theirs_too()
    {
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        using var author = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var submitterAccount = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var submitter = await host.SignedInAsync(submitterAccount);
        var supervisorAccount = await host.CreateUserAsync(RoleNames.Supervisor, agency);
        using var supervisor = await host.SignedInAsync(supervisorAccount);
        var id = await CreateCompleteIncidentAsync(author);
        var reviewId = (await JsonAsync(await submitter.PostAsync($"/api/v1/incidents/{id}/review/submit", new { })))
            .GetProperty("pendingReviewId").GetGuid();
        await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{id}/review/return", new { reviewId, comments = "Add the times." }));

        var submitted = Row(await JsonAsync(await submitter.GetAsync(Route)), "drafts", id);
        Assert.Equal("Returned", submitted.GetProperty("review").GetString());
        Assert.Equal("Submitted", submitted.GetProperty("activity").GetString());
        // A step of the review changes nothing the report says: neither the submitter nor the reviewer changed it.
        Assert.Empty(await host.UserRecordChangesAsync(submitterAccount.UserId));
        Assert.Empty(await host.UserRecordChangesAsync(supervisorAccount.UserId));
        // So the reviewer, though the return made them the report's last modifier, is not shown it as changed.
        Assert.DoesNotContain(id, Ids(await JsonAsync(await supervisor.GetAsync(Route)), "recent"));
        // Its author has it too, as the returned-to-me queue does.
        Assert.Equal("Returned", Row(await JsonAsync(await author.GetAsync(Route)), "drafts", id).GetProperty("review").GetString());
    }

    [Fact]
    public async Task Without_incident_read_or_name_read_neither_is_listed()
    {
        var agency = await NewAgencyAsync();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        Assert.Equal(HttpStatusCode.Created, (await officer.PostAsync("/api/v1/incidents", new { description = "Unread" })).StatusCode);
        var name = await officer.PostAsync("/api/v1/names", new { nameType = "Person", lastOrBusinessName = $"Unread{Guid.NewGuid():N}" });
        Assert.True(name.IsSuccessStatusCode, await name.Content.ReadAsStringAsync());
        var citation = await CreateCitationAsync(officer);
        // Then the agency takes the reads away, and the writes with them (D34, 1.3 PR 6: a write is held only with its read).
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            [.. RolePermissions.Legacy(RoleNames.Officer).Where(p => p is not (Permissions.IncidentRead or Permissions.IncidentWrite
                or Permissions.NameRead or Permissions.NameWrite))]);

        var work = await JsonAsync(await officer.GetAsync(Route));

        Assert.Equal([citation], Ids(work, "drafts"));
        Assert.Equal(1, work.GetProperty("draftCount").GetInt32());
        Assert.Empty(Ids(work, "recent"));
    }

    [Fact]
    public async Task A_deleted_draft_is_left_out_even_for_a_user_who_may_see_deleted_incidents()
    {
        var agency = await NewAgencyAsync();
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var kept = await CreateIncidentAsync(supervisor, "Kept");
        var deleted = await CreateIncidentAsync(supervisor, "Deleted");
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.DeleteAsync($"/api/v1/incidents/{deleted}")).StatusCode);

        var work = await JsonAsync(await supervisor.GetAsync(Route));

        Assert.Equal([kept], Ids(work, "drafts"));
        Assert.Equal(1, work.GetProperty("draftCount").GetInt32());
        Assert.DoesNotContain(deleted, Ids(work, "recent"));
    }

    [Fact]
    public async Task A_record_type_appears_only_to_holders_of_its_read_permission()
    {
        // The agency's officers wrote arrests and citations, then lost the right to read them (and so to write them: D34,
        // 1.3 PR 6).
        var agency = await NewAgencyAsync();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var incident = await CreateIncidentAsync(officer);
        var arrestee = await CreatePersonAsync(officer);
        var arrest = await CreateArrestAsync(officer, nameId: arrestee);
        var citation = await CreateCitationAsync(officer);
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            [.. RolePermissions.Legacy(RoleNames.Officer).Where(p => p is not (Permissions.ArrestRead or Permissions.ArrestWrite
                or Permissions.CitationRead or Permissions.CitationWrite))]);

        var work = await JsonAsync(await officer.GetAsync(Route));

        Assert.Equal([incident], Ids(work, "drafts"));
        Assert.Equal(1, work.GetProperty("draftCount").GetInt32());
        Assert.DoesNotContain(arrest, Ids(work, "drafts").Concat(Ids(work, "recent")));
        Assert.DoesNotContain(citation, Ids(work, "drafts").Concat(Ids(work, "recent")));
        // The name index is still theirs to read.
        Assert.Equal([arrestee], Ids(work, "recent"));
    }

    [Fact]
    public async Task A_switched_off_module_takes_its_records_out()
    {
        var agency = await NewAgencyAsync();
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var incident = await CreateIncidentAsync(officer);
        var arrest = await CreateArrestAsync(officer);

        var off = await admin.PutAsync($"/api/v1/modules/{ModuleCatalog.Arrests}", new { enabled = false, expectedVersion = 0 });
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);

        var work = await JsonAsync(await officer.GetAsync(Route));
        Assert.Equal([incident], Ids(work, "drafts"));
        Assert.DoesNotContain(arrest, Ids(work, "drafts"));
        Assert.Equal(1, work.GetProperty("draftCount").GetInt32());
    }

    [Fact]
    public async Task A_role_without_records_read_is_refused()
    {
        var agency = await NewAgencyAsync();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            [.. RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.RecordsRead)]);
        var officer = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var client = await host.SignedInAsync(officer);

        var refused = await Problem.ReadAsync(await client.GetAsync(Route), HttpStatusCode.Forbidden);

        Assert.Equal("forbidden", Problem.Code(refused));
        var row = Assert.Single(await host.AuditRowsForAsync(officer.UserId), r => r.RequestName == "GetMyRecentWorkQuery");
        Assert.Equal(AuditOutcomes.Denied, row.Outcome);
    }

    [Fact]
    public async Task A_restricted_record_is_left_out_unless_the_user_may_see_it()
    {
        var agency = await NewAgencyAsync();
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var hiddenDraft = await CreateIncidentAsync(officer, "Restricted, no part in it");
        var keptDraft = await CreateIncidentAsync(officer, "Restricted, author");
        var hiddenOpen = await CreateCompleteIncidentAsync(officer);
        await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{hiddenOpen}/open"));

        // An officer does not hold restricted.sensitive. The author's grant keeps a restricted record theirs (D20); one with no
        // grant, as a record the user never took part in, is not there for them, as on the lists.
        await host.RestrictRecordAsync(hiddenDraft, RestrictableRecordTypes.Incident, agency, RecordRestrictions.Sensitive, removeGrants: true);
        await host.RestrictRecordAsync(keptDraft, RestrictableRecordTypes.Incident, agency, RecordRestrictions.Sensitive, removeGrants: false);
        await host.RestrictRecordAsync(hiddenOpen, RestrictableRecordTypes.Incident, agency, RecordRestrictions.Sensitive, removeGrants: true);

        var work = await JsonAsync(await officer.GetAsync(Route));

        Assert.Equal([keptDraft], Ids(work, "drafts"));
        Assert.Equal(1, work.GetProperty("draftCount").GetInt32());
        Assert.DoesNotContain(hiddenOpen, Ids(work, "recent"));
        Assert.DoesNotContain("no part in it", work.GetRawText());
    }

    [Fact]
    public async Task Each_section_holds_at_most_ten_rows_across_record_types_and_the_audit_row_names_exactly_those_returned()
    {
        // Each record type is read ten at a time, so only rows of several types together reach a section's limit.
        var agency = await NewAgencyAsync();
        var account = await host.CreateUserAsync(RoleNames.Officer, agency);
        using var officer = await host.SignedInAsync(account);
        var incidentDrafts = new List<Guid>();
        var citationDrafts = new List<Guid>();
        for (var i = 0; i < 6; i++)
        {
            incidentDrafts.Add(await CreateIncidentAsync(officer, $"Draft {i}"));
            citationDrafts.Add(await CreateCitationAsync(officer, $"Citation {i}"));
        }
        var opened = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            var id = await CreateCompleteIncidentAsync(officer);
            await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{id}/open"));
            opened.Add(id);
        }
        var names = new List<Guid>();
        for (var i = 0; i < 8; i++)
            names.Add(await CreatePersonAsync(officer));

        var work = await JsonAsync(await officer.GetAsync(Route));
        var drafts = Ids(work, "drafts");
        var recent = Ids(work, "recent");

        Assert.Equal(10, drafts.Count);
        Assert.Equal(12, work.GetProperty("draftCount").GetInt32());
        Assert.Subset(incidentDrafts.Concat(citationDrafts).ToHashSet(), drafts.ToHashSet());
        // The newest of each kind are kept: the last citation and incident drafts made, all eight names.
        Assert.Contains(citationDrafts[^1], drafts);
        Assert.Contains(incidentDrafts[^1], drafts);
        Assert.Equal(10, recent.Count);
        Assert.Subset(opened.Concat(names).ToHashSet(), recent.ToHashSet());
        Assert.Superset(names.ToHashSet(), recent.ToHashSet());

        var row = Assert.Single(await host.AuditRowsForAsync(account.UserId), r => r.RequestName == "GetMyRecentWorkQuery");
        Assert.Equal("List", row.Category);
        Assert.Equal(AuditSources.Api, row.Source);
        Assert.Equal(AuditOutcomes.Succeeded, row.Outcome);
        Assert.Equal(20, row.SubjectCount);
        var subjects = await host.AuditSubjectsAsync(row.Id);
        Assert.Equal(drafts.Concat(recent), subjects.Select(s => s.RecordId!.Value));
        Assert.Equal(
            work.GetProperty("drafts").EnumerateArray().Concat(work.GetProperty("recent").EnumerateArray())
                .Select(r => r.GetProperty("recordType").GetString()),
            subjects.Select(s => s.RecordType));
    }

    [Fact]
    public async Task OpenApiDocument_DescribesTheRoute()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var paths = (await JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        Assert.True(paths.TryGetProperty(Route, out var operations), $"{Route} is not in the document.");
        var get = operations.GetProperty("get");
        Assert.False(string.IsNullOrWhiteSpace(get.GetProperty("summary").GetString()));
        // It takes nothing: whose work it is comes from the session.
        Assert.False(get.TryGetProperty("parameters", out var parameters) && parameters.GetArrayLength() > 0);
    }

    private static List<Guid> Ids(JsonElement work, string section) =>
        work.GetProperty(section).EnumerateArray().Select(r => r.GetProperty("recordId").GetGuid()).ToList();

    private static JsonElement Row(JsonElement work, string section, Guid id) =>
        Assert.Single(work.GetProperty(section).EnumerateArray(), r => r.GetProperty("recordId").GetGuid() == id);

    /// <summary>A row's activityAtUtc: a UTC instant written without a zone designator.</summary>
    private static DateTime Instant(JsonElement row) =>
        DateTime.SpecifyKind(DateTime.Parse(row.GetProperty("activityAtUtc").GetString()!, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc);

    /// <summary>Saves a draft incident's description as the page does: take its lock, save, release.</summary>
    private static async Task SaveIncidentAsync(ApiClient client, Guid id, string description)
    {
        var incidentNum = (await JsonAsync(await client.GetAsync($"/api/v1/incidents/{id}"))).GetProperty("details").GetProperty("incidentNum").GetString();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
        await JsonAsync(await client.SaveAsync($"/api/v1/incidents/{id}", new { incidentNum, description }));
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/incidents/{id}/lock")).StatusCode);
    }

    /// <summary>Saves a draft arrest's number as the page does: take its lock, save, release.</summary>
    private static async Task SaveArrestAsync(ApiClient client, Guid id, Guid nameId, string arrestNum)
    {
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
        await JsonAsync(await client.SaveAsync($"/api/v1/arrests/{id}", new { nameId, arrestedAt = "2026-11-20T14:30:00", arrestNum }));
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/arrests/{id}/lock")).StatusCode);
    }

    /// <summary>Saves a citation not yet issued, as the page does: take its lock, save, release.</summary>
    private static async Task SaveCitationAsync(ApiClient client, Guid id, string description)
    {
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/citations/{id}/lock")).StatusCode);
        await JsonAsync(await client.SaveAsync($"/api/v1/citations/{id}", new { issueDate = "2026-11-20T14:30:00", description }));
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/citations/{id}/lock")).StatusCode);
    }

    /// <summary>Saves a person's first name, as the page does: take its lock, save, release.</summary>
    private static async Task SaveNameAsync(ApiClient client, Guid id, string firstName)
    {
        var lastName = (await JsonAsync(await client.GetAsync($"/api/v1/names/{id}"))).GetProperty("lastOrBusinessName").GetString();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/names/{id}/lock")).StatusCode);
        await JsonAsync(await client.SaveAsync($"/api/v1/names/{id}", new { nameType = "Person", lastOrBusinessName = lastName, firstName }));
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/names/{id}/lock")).StatusCode);
    }

    private async Task<Guid> NewAgencyAsync()
    {
        // Reports open without review, so a test can open one directly.
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        return agency;
    }
}
