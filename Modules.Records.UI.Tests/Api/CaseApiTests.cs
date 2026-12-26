using System.Text;
using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Cases through the HTTP API (roadmap 1.25 slice D): the routes send the requests the case page sends, so the
/// investigator-or-supervisor rules, the agency's approval setting and the permissions are the server's. A case is
/// addressed by its own id and follows its incident; a task, an activity entry and a filing by theirs.
/// </summary>
public sealed class CaseApiTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private sealed record OpenedCase(Guid IncidentId, long IncidentRecordNumber, Guid CaseId);

    /// <summary>
    /// An open incident of <paramref name="supervisor"/>'s agency and its case: opening the report opens its case under
    /// the agency's default intake, and opening the case by hand then answers that case.
    /// </summary>
    private static async Task<OpenedCase> OpenCaseAsync(ApiClient supervisor, string description = "Burglary of a building")
    {
        var incidentId = await CreateCompleteIncidentAsync(supervisor, description);
        var opened = await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{incidentId}/open"));
        var recordNumber = opened.GetProperty("recordNumber").GetInt64();
        var detail = await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{incidentId}/case"), HttpStatusCode.Created);
        return new OpenedCase(incidentId, recordNumber, detail.GetProperty("summary").GetProperty("id").GetGuid());
    }

    /// <summary>A new agency whose reports open without review, as the two test agencies' do.</summary>
    private async Task<Guid> NewAgencyAsync()
    {
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.None);
        return agency;
    }

    /// <summary>An activity or task type of the agency's list, under a value no other test uses.</summary>
    private async Task<string> ActivityTypeAsync(Guid agency, string label = "Canvass")
    {
        var code = $"T{Guid.NewGuid():N}"[..12];
        await host.AddPicklistItemAsync(agency, PicklistTypes.CaseActivityType, code, label);
        return code;
    }

    private static string Status(JsonElement detail) => detail.GetProperty("summary").GetProperty("status").GetString()!;

    [Fact]
    public async Task ACase_CanBePinned_AndDropsOutOfThePinnedList_WhenItsIncidentIsRestrictedFromTheUser()
    {
        var agency = await NewAgencyAsync();
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        using var investigator = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Investigator, agency));
        var opened = await OpenCaseAsync(supervisor);
        var route = $"/api/v1/me/pins/Case/{opened.CaseId}";

        Assert.Equal(HttpStatusCode.NoContent, (await investigator.PutAsync(route, new { })).StatusCode);
        var pinned = Assert.Single((await JsonAsync(await investigator.GetAsync("/api/v1/me/pins"))).GetProperty("items").EnumerateArray());
        Assert.Equal(opened.CaseId, pinned.GetProperty("recordId").GetGuid());
        Assert.Equal("Case", pinned.GetProperty("recordType").GetString());

        // A case follows its incident's restrictions: with the incident restricted from them, the pin is gone from their list.
        await host.RestrictRecordAsync(opened.IncidentId, RestrictableRecordTypes.Incident, agency, RecordRestrictions.Sensitive, removeGrants: true);
        Assert.Empty((await JsonAsync(await investigator.GetAsync("/api/v1/me/pins"))).GetProperty("items").EnumerateArray());
        await Problem.ReadAsync(await investigator.GetAsync(route), HttpStatusCode.NotFound);
        await Problem.ReadAsync(await investigator.PutAsync(route, new { }), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ACase_IsOpenedAssignedAndWorked_ThroughItsOwnId()
    {
        var investigatorAccount = await host.CreateUserAsync(RoleNames.Investigator);
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        using var investigator = await host.SignedInAsync(investigatorAccount);
        var opened = await OpenCaseAsync(supervisor);
        var caseUrl = $"/api/v1/cases/{opened.CaseId}";

        // Opening again answers the case the incident already has.
        var again = await JsonAsync(await supervisor.PostAsync($"/api/v1/incidents/{opened.IncidentId}/case"), HttpStatusCode.Created);
        Assert.Equal(opened.CaseId, again.GetProperty("summary").GetProperty("id").GetGuid());
        Assert.Equal(nameof(CaseStatus.Unassigned), Status(again));

        // The case by its incident's record number is the case by its id.
        var byIncident = await JsonAsync(await supervisor.GetAsync($"/api/v1/incidents/by-number/{opened.IncidentRecordNumber}/case"));
        Assert.Equal(opened.CaseId, byIncident.GetProperty("summary").GetProperty("id").GetGuid());
        Assert.Equal(byIncident.GetProperty("summary").GetRawText(), (await JsonAsync(await supervisor.GetAsync(caseUrl))).GetProperty("summary").GetRawText());

        // The unassigned queue lists it, by name; the counts count it.
        var queue = await JsonAsync(await supervisor.GetAsync("/api/v1/cases?queue=1&pageSize=200"));
        Assert.Contains(queue.GetProperty("items").EnumerateArray(), c => c.GetProperty("id").GetGuid() == opened.CaseId);
        Assert.True((await JsonAsync(await supervisor.GetAsync("/api/v1/cases/counts"))).GetProperty("unassigned").GetInt32() >= 1);

        // A supervisor assigns it; the investigator works it.
        var assigned = await JsonAsync(await supervisor.PostAsync($"{caseUrl}/assign",
            new { investigatorUserId = investigatorAccount.UserId, reason = "Burglary unit" }));
        Assert.Equal((nameof(CaseStatus.Active), investigatorAccount.UserId),
            (Status(assigned), assigned.GetProperty("summary").GetProperty("primaryInvestigatorUserId").GetGuid()));
        Assert.Contains((await JsonAsync(await investigator.GetAsync("/api/v1/cases?queue=0"))).GetProperty("items").EnumerateArray(),
            c => c.GetProperty("id").GetGuid() == opened.CaseId);

        Assert.Equal(nameof(CaseStatus.PendingLab), Status(await JsonAsync(await investigator.PostAsync($"{caseUrl}/status",
            new { status = "PendingLab", reason = "Prints sent to DPS" }))));
        // A status travels by name; a number, or a status with its own route, is refused.
        await Problem.ReadAsync(await investigator.PostAsync($"{caseUrl}/status", new { status = 1 }), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await investigator.PostAsync($"{caseUrl}/status", new { status = "Closed" }), HttpStatusCode.BadRequest);

        // The activity log: an entry logged, then struck (kept, marked struck).
        var type = await ActivityTypeAsync(ApiTestHost.AgencyA);
        var entry = (await JsonAsync(await investigator.PostAsync($"{caseUrl}/activity", new
        {
            typeCode = type,
            performedAt = DateTimeOffset.UtcNow.AddHours(-2),
            summary = "Knocked on six doors.",
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await investigator.PostAsync($"/api/v1/case-activities/{entry}/strike", new { reason = "Wrong case" })).StatusCode);
        var activity = Assert.Single((await JsonAsync(await investigator.GetAsync(caseUrl))).GetProperty("activities").EnumerateArray(),
            a => a.GetProperty("id").GetGuid() == entry);
        Assert.True(activity.GetProperty("isStruck").GetBoolean());

        // Tasks: assigned, changed, listed as the assignee's, completed (an activity entry), another cancelled.
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var task = (await JsonAsync(await supervisor.PostAsync($"{caseUrl}/tasks", new
        {
            typeCode = type, instructions = "Canvass the block.", assigneeUserId = investigatorAccount.UserId, dueOn = today.AddDays(7),
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PutAsync($"/api/v1/case-tasks/{task}",
            new { assigneeUserId = investigatorAccount.UserId, dueOn = today.AddDays(10) })).StatusCode);
        Assert.Contains((await JsonAsync(await investigator.GetAsync("/api/v1/cases/my-tasks"))).EnumerateArray(),
            t => t.GetProperty("task").GetProperty("id").GetGuid() == task);
        var completedEntry = (await JsonAsync(await investigator.PostAsync($"/api/v1/case-tasks/{task}/complete", new
        {
            performedAt = DateTimeOffset.UtcNow.AddMinutes(-30), summary = "Canvass done; one witness.",
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var other = (await JsonAsync(await supervisor.PostAsync($"{caseUrl}/tasks", new
        {
            typeCode = type, instructions = "Pawn check.", assigneeUserId = investigatorAccount.UserId, dueOn = today.AddDays(3),
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"/api/v1/case-tasks/{other}/cancel", new { reason = "Not needed" })).StatusCode);
        var worked = await JsonAsync(await investigator.GetAsync(caseUrl));
        Assert.Contains(worked.GetProperty("activities").EnumerateArray(), a => a.GetProperty("id").GetGuid() == completedEntry);
        Assert.Equal(["Done", "Cancelled"], worked.GetProperty("tasks").EnumerateArray()
            .Where(t => t.GetProperty("id").GetGuid() == task || t.GetProperty("id").GetGuid() == other)
            .OrderBy(t => t.GetProperty("id").GetGuid() == task ? 0 : 1)
            .Select(t => t.GetProperty("status").GetString()));

        // Solvability factors.
        var assessed = await JsonAsync(await investigator.PostAsync($"{caseUrl}/solvability",
            new { presentFactors = new[] { SolvabilityFactors.WitnessExists, SolvabilityFactors.SuspectNamed } }));
        Assert.Equal(2, assessed.GetProperty("solvability").GetProperty("current").GetProperty("factors").GetArrayLength());

        // The agency's default asks a supervisor to approve: the investigator cannot suspend in one step, and asks.
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(await investigator.PostAsync($"{caseUrl}/suspend",
            new { suspensionReason = CaseDispositions.LeadsExhausted, reason = "Canvass negative." }), HttpStatusCode.Forbidden)));
        var asked = await JsonAsync(await investigator.PostAsync($"{caseUrl}/request-suspension",
            new { suspensionReason = CaseDispositions.LeadsExhausted, reason = "Canvass negative." }));
        static Guid Pending(JsonElement detail) => detail.GetProperty("approval").GetProperty("pending").GetProperty("id").GetGuid();
        var first = Pending(asked);
        var returned = await JsonAsync(await supervisor.PostAsync($"{caseUrl}/return-closure", new { requestId = first, note = "Check the pawn logs first." }));
        Assert.Equal(JsonValueKind.Null, returned.GetProperty("approval").GetProperty("pending").ValueKind);

        // A decision names the request it decides (the conductor's ruling): the supervisor reads a closure request, the
        // investigator withdraws it and asks for a suspension instead, and approving what was read is refused, not
        // turned into an approval of a request the supervisor never saw.
        var read = Pending(await JsonAsync(await investigator.PostAsync($"{caseUrl}/request-closure",
            new { disposition = CaseDispositions.Unfounded, reason = "Victim recanted." })));
        var withdrawn = await JsonAsync(await investigator.PostAsync($"{caseUrl}/withdraw-closure-request"));
        Assert.Equal(JsonValueKind.Null, withdrawn.GetProperty("approval").GetProperty("pending").ValueKind);
        var askedAgain = Pending(await JsonAsync(await investigator.PostAsync($"{caseUrl}/request-suspension",
            new { suspensionReason = CaseDispositions.LeadsExhausted, reason = "Pawn logs negative too." })));
        foreach (var step in new[] { "approve-closure", "return-closure" })
            Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(
                await supervisor.PostAsync($"{caseUrl}/{step}", new { requestId = read, note = "Agreed." }), HttpStatusCode.Conflict)));
        Assert.Equal("validation", Problem.Code(await Problem.ReadAsync(
            await supervisor.PostAsync($"{caseUrl}/approve-closure", new { note = "Agreed." }), HttpStatusCode.BadRequest)));
        var stillWaiting = await JsonAsync(await supervisor.GetAsync(caseUrl));
        Assert.Equal(askedAgain, Pending(stillWaiting));
        Assert.NotEqual(nameof(CaseStatus.Suspended), Status(stillWaiting));
        Assert.Equal(nameof(CaseStatus.Suspended), Status(await JsonAsync(await supervisor.PostAsync($"{caseUrl}/approve-closure",
            new { requestId = askedAgain, note = "Agreed." }))));
        // Once decided, it is no longer waiting: deciding it again is refused the same way.
        Assert.Equal("concurrency", Problem.Code(await Problem.ReadAsync(
            await supervisor.PostAsync($"{caseUrl}/approve-closure", new { requestId = askedAgain }), HttpStatusCode.Conflict)));

        // A supervisor reopens it, suspends it in one step, reopens it and returns it to the queue.
        Assert.Equal(nameof(CaseStatus.Active), Status(await JsonAsync(await supervisor.PostAsync($"{caseUrl}/reopen", new { reason = "New lead" }))));
        Assert.Equal(nameof(CaseStatus.Suspended), Status(await JsonAsync(await supervisor.PostAsync($"{caseUrl}/suspend",
            new { suspensionReason = CaseDispositions.SuspectUnidentified, reason = "Lead went nowhere." }))));
        await JsonAsync(await supervisor.PostAsync($"{caseUrl}/reopen", new { reason = "Second lead" }));
        Assert.Equal(nameof(CaseStatus.Unassigned), Status(await JsonAsync(await supervisor.PostAsync($"{caseUrl}/unassign", new { reason = "Investigator on leave" }))));

        // The caseload, the assignees.
        Assert.Equal(HttpStatusCode.OK, (await supervisor.GetAsync("/api/v1/cases/caseload")).StatusCode);
        Assert.Contains((await JsonAsync(await supervisor.GetAsync("/api/v1/cases/assignees"))).EnumerateArray(),
            a => a.GetProperty("userId").GetGuid() == investigatorAccount.UserId);

        // Screening: a new case screened out, with the reason.
        var fresh = await OpenCaseAsync(supervisor, "Theft of a bicycle");
        var screened = await JsonAsync(await supervisor.PostAsync($"/api/v1/cases/{fresh.CaseId}/screen-out", new
        {
            declineReason = CaseScreening.NoSolvabilityFactors, explanation = "No witness, no video.",
        }));
        Assert.Equal(CaseScreening.Declined, screened.GetProperty("screening").GetProperty("decision").GetString());

        // Another screened in, straight to the investigator; a third closed by a supervisor in one step.
        var screenedIn = await JsonAsync(await supervisor.PostAsync($"/api/v1/cases/{(await OpenCaseAsync(supervisor, "Theft from a vehicle")).CaseId}/screen-in",
            new { investigatorUserId = investigatorAccount.UserId, reason = "Plate on video" }));
        Assert.Equal((CaseScreening.Accepted, investigatorAccount.UserId),
            (screenedIn.GetProperty("screening").GetProperty("decision").GetString(), screenedIn.GetProperty("summary").GetProperty("primaryInvestigatorUserId").GetGuid()));
        var closed = await JsonAsync(await supervisor.PostAsync($"/api/v1/cases/{(await OpenCaseAsync(supervisor, "Criminal mischief")).CaseId}/close",
            new { disposition = CaseDispositions.Unfounded, reason = "Damage predates the report." }));
        Assert.Equal((nameof(CaseStatus.Closed), CaseDispositions.Unfounded),
            (Status(closed), closed.GetProperty("summary").GetProperty("disposition").GetString()));
    }

    [Fact]
    public async Task AFiling_IsStartedFiledDisclosedAndDecided_AndItsPacketExported()
    {
        var investigatorAccount = await host.CreateUserAsync(RoleNames.Investigator);
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        using var investigator = await host.SignedInAsync(investigatorAccount);
        var opened = await OpenCaseAsync(supervisor);
        var caseUrl = $"/api/v1/cases/{opened.CaseId}";
        await JsonAsync(await supervisor.PostAsync($"{caseUrl}/assign", new { investigatorUserId = investigatorAccount.UserId }));

        var defendant = await CreatePersonAsync(investigator, $"Doyle{Guid.NewGuid():N}"[..14]);
        var arrest = await CreateArrestAsync(investigator, defendant, opened.IncidentId);
        var office = await host.AddPicklistItemAsync(ApiTestHost.AgencyA, PicklistTypes.ProsecutorOffice, $"DA{Guid.NewGuid():N}"[..10], "District Attorney");
        var charge = await host.AddChargeAsync(ApiTestHost.AgencyA, "Burglary of a building");

        var form = await JsonAsync(await investigator.GetAsync($"{caseUrl}/filings"));
        Assert.Contains(form.GetProperty("defendants").EnumerateArray(), d => d.GetProperty("nameId").GetGuid() == defendant);
        Assert.Contains(form.GetProperty("arrests").EnumerateArray(), a => a.GetProperty("arrestId").GetGuid() == arrest);

        var filing = (await JsonAsync(await investigator.PostAsync($"{caseUrl}/filings", new
        {
            defendantNameId = defendant, arrestId = arrest, prosecutorOfficeId = office, custodyStatus = CaseFilings.InCustody,
            charges = new[] { new { chargeId = charge, counts = 1 } },
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var filingUrl = $"/api/v1/filings/{filing}";
        Assert.Equal(HttpStatusCode.NoContent, (await investigator.PutAsync(filingUrl, new
        {
            defendantNameId = defendant, arrestId = arrest, prosecutorOfficeId = office, custodyStatus = CaseFilings.OnBond,
            charges = new[] { new { chargeId = charge, counts = 2 } },
        })).StatusCode);

        // A draft's packet is a preview; filing sends the first disclosure, a later one the rest.
        var preview = await JsonAsync(await investigator.PostAsync($"{filingUrl}/packet", new { }));
        Assert.True(preview.GetProperty("isPreview").GetBoolean());
        var previewPdf = await investigator.PostAsync($"{filingUrl}/packet/pdf");
        Assert.True(previewPdf.StatusCode == HttpStatusCode.OK, await previewPdf.Content.ReadAsStringAsync());
        Assert.EndsWith("-draft-preview.pdf", previewPdf.Content.Headers.ContentDisposition?.FileNameStar ?? previewPdf.Content.Headers.ContentDisposition?.FileName);
        Assert.Equal(1, (await JsonAsync(await investigator.PostAsync($"{filingUrl}/file",
            new { method = CaseFilings.Email, certified = true }))).GetProperty("disclosureNumber").GetInt32());
        var sent = await JsonAsync(await investigator.PostAsync($"{filingUrl}/packet", new { disclosureNumber = 1 }));
        Assert.False(sent.GetProperty("isPreview").GetBoolean());

        // The packet as a PDF (1.7): the same export, each logged on the filing, an attachment never cached; the
        // antiforgery token is needed, as for every print.
        var exported = await host.FilingExportCountAsync(filing);
        var pdf = await investigator.PostAsync($"{filingUrl}/packet/pdf", new { disclosureNumber = 1 });
        Assert.True(pdf.StatusCode == HttpStatusCode.OK, await pdf.Content.ReadAsStringAsync());
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", pdf.Content.Headers.ContentDisposition?.DispositionType);
        Assert.EndsWith("-filing-1-disclosure-1.pdf", pdf.Content.Headers.ContentDisposition?.FileNameStar ?? pdf.Content.Headers.ContentDisposition?.FileName);
        Assert.Contains("no-store", pdf.Headers.CacheControl?.ToString() ?? "");
        Assert.Equal("%PDF", Encoding.ASCII.GetString(await pdf.Content.ReadAsByteArrayAsync(), 0, 4));
        Assert.Equal(exported + 1, await host.FilingExportCountAsync(filing));
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(
            await investigator.SendAsync(HttpMethod.Post, $"{filingUrl}/packet/pdf", null, withToken: false), HttpStatusCode.BadRequest)));
        // Another investigator may not print this case's packet; a disclosure never sent is refused. Neither is logged.
        using var otherInvestigator = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Investigator));
        Assert.Equal("forbidden", Problem.Code(await Problem.ReadAsync(
            await otherInvestigator.PostAsync($"{filingUrl}/packet/pdf", new { disclosureNumber = 1 }), HttpStatusCode.Forbidden)));
        await Problem.ReadAsync(await investigator.PostAsync($"{filingUrl}/packet/pdf", new { disclosureNumber = 99 }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(exported + 1, await host.FilingExportCountAsync(filing));
        Assert.Equal("District Attorney", sent.GetProperty("prosecutorOffice").GetString());
        Assert.DoesNotContain("socialSecurityNumber", sent.GetRawText(), StringComparison.OrdinalIgnoreCase);

        await JsonAsync(await investigator.PostAsync($"{caseUrl}/activity", new
        {
            typeCode = await ActivityTypeAsync(ApiTestHost.AgencyA), performedAt = DateTimeOffset.UtcNow.AddMinutes(-5), summary = "Lab report received.",
        }), HttpStatusCode.Created);
        Assert.Equal(2, (await JsonAsync(await investigator.PostAsync($"{filingUrl}/disclose", new { certified = true }))).GetProperty("disclosureNumber").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent, (await investigator.PostAsync($"{filingUrl}/case-number", new { prosecutorCaseNumber = "CR-26-0412" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await investigator.PostAsync($"{filingUrl}/decision", new
        {
            decision = CaseFilings.Accepted, prosecutorCaseNumber = "CR-26-0412",
        })).StatusCode);
        var decided = Assert.Single((await JsonAsync(await investigator.GetAsync($"{caseUrl}/filings"))).GetProperty("filings").EnumerateArray(),
            f => f.GetProperty("id").GetGuid() == filing);
        Assert.Equal((CaseFilings.Accepted, "CR-26-0412"), (decided.GetProperty("status").GetString(), decided.GetProperty("prosecutorCaseNumber").GetString()));

        // A second draft is discarded.
        var second = (await JsonAsync(await investigator.PostAsync($"{caseUrl}/filings", new
        {
            defendantNameId = defendant, prosecutorOfficeId = office, custodyStatus = CaseFilings.OnBond,
            charges = new[] { new { chargeId = charge } },
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await investigator.DeleteAsync($"/api/v1/filings/{second}")).StatusCode);
        Assert.Equal(CaseFilings.Discarded, (await JsonAsync(await investigator.GetAsync($"{caseUrl}/filings"))).GetProperty("filings").EnumerateArray()
            .Single(f => f.GetProperty("id").GetGuid() == second).GetProperty("status").GetString());
    }

    [Fact]
    public async Task AnotherAgencysCase_IsNotFound_OnEveryRoute_WithNothingOfItInTheAnswer()
    {
        var investigatorAccount = await host.CreateUserAsync(RoleNames.Investigator);
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        using var investigator = await host.SignedInAsync(investigatorAccount);
        using var otherAgency = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, ApiTestHost.AgencyB));
        var opened = await OpenCaseAsync(supervisor);
        var id = opened.CaseId;
        await JsonAsync(await supervisor.PostAsync($"/api/v1/cases/{id}/assign", new { investigatorUserId = investigatorAccount.UserId }));
        var type = await ActivityTypeAsync(ApiTestHost.AgencyA);
        var entry = (await JsonAsync(await investigator.PostAsync($"/api/v1/cases/{id}/activity",
            new { typeCode = type, performedAt = DateTimeOffset.UtcNow.AddHours(-1), summary = "Canvass." }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var task = (await JsonAsync(await supervisor.PostAsync($"/api/v1/cases/{id}/tasks", new
        {
            typeCode = type, instructions = "Pawn check.", assigneeUserId = investigatorAccount.UserId, dueOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3),
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var defendant = await CreatePersonAsync(investigator);
        await CreateArrestAsync(investigator, defendant, opened.IncidentId);
        var office = await host.AddPicklistItemAsync(ApiTestHost.AgencyA, PicklistTypes.ProsecutorOffice, $"DA{Guid.NewGuid():N}"[..10], "District Attorney");
        var charge = await host.AddChargeAsync(ApiTestHost.AgencyA);
        var filing = (await JsonAsync(await investigator.PostAsync($"/api/v1/cases/{id}/filings", new
        {
            defendantNameId = defendant, prosecutorOfficeId = office, custodyStatus = CaseFilings.OnBond, charges = new[] { new { chargeId = charge } },
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var reason = new { reason = "Records review" };
        foreach (var response in new[]
        {
            await otherAgency.GetAsync($"/api/v1/cases/{id}"),
            await otherAgency.GetAsync($"/api/v1/incidents/by-number/{opened.IncidentRecordNumber}/case"),
            await otherAgency.PostAsync($"/api/v1/incidents/{opened.IncidentId}/case"),
            await otherAgency.GetAsync($"/api/v1/cases/{id}/filings"),
            await otherAgency.PostAsync($"/api/v1/cases/{id}/assign", new { investigatorUserId = investigatorAccount.UserId }),
            await otherAgency.PostAsync($"/api/v1/cases/{id}/unassign", reason),
            await otherAgency.PostAsync($"/api/v1/cases/{id}/status", new { status = "PendingLab" }),
            await otherAgency.PostAsync($"/api/v1/cases/{id}/suspend", new { suspensionReason = CaseDispositions.LeadsExhausted, reason = "x" }),
            await otherAgency.PostAsync($"/api/v1/cases/{id}/request-suspension", new { suspensionReason = CaseDispositions.LeadsExhausted, reason = "x" }),
            await otherAgency.PostAsync($"/api/v1/cases/{id}/close", new { disposition = CaseDispositions.Unfounded, reason = "x" }),
            await otherAgency.PostAsync($"/api/v1/cases/{id}/request-closure", new { disposition = CaseDispositions.Unfounded, reason = "x" }),
            await otherAgency.PostAsync($"/api/v1/cases/{id}/approve-closure", new { requestId = Guid.NewGuid(), note = "x" }),
            await otherAgency.PostAsync($"/api/v1/cases/{id}/return-closure", new { requestId = Guid.NewGuid(), note = "x" }),
            await otherAgency.PostAsync($"/api/v1/cases/{id}/withdraw-closure-request"),
            await otherAgency.PostAsync($"/api/v1/cases/{id}/reopen", reason),
            await otherAgency.PostAsync($"/api/v1/cases/{id}/screen-in", new { unitId = (Guid?)null }),
            await otherAgency.PostAsync($"/api/v1/cases/{id}/screen-out", new { declineReason = CaseScreening.NoSolvabilityFactors, explanation = "x" }),
            await otherAgency.PostAsync($"/api/v1/cases/{id}/solvability", new { presentFactors = new[] { SolvabilityFactors.WitnessExists } }),
            await otherAgency.PostAsync($"/api/v1/cases/{id}/activity", new { typeCode = type, performedAt = DateTimeOffset.UtcNow, summary = "x" }),
            await otherAgency.PostAsync($"/api/v1/cases/{id}/tasks", new { typeCode = type, instructions = "x", assigneeUserId = investigatorAccount.UserId, dueOn = today }),
            await otherAgency.PostAsync($"/api/v1/cases/{id}/filings", new
            {
                defendantNameId = defendant, prosecutorOfficeId = office, custodyStatus = CaseFilings.OnBond, charges = new[] { new { chargeId = charge } },
            }),
            await otherAgency.PutAsync($"/api/v1/case-tasks/{task}", new { assigneeUserId = investigatorAccount.UserId, dueOn = today }),
            await otherAgency.PostAsync($"/api/v1/case-tasks/{task}/complete", new { performedAt = DateTimeOffset.UtcNow, summary = "x" }),
            await otherAgency.PostAsync($"/api/v1/case-tasks/{task}/cancel", reason),
            await otherAgency.PostAsync($"/api/v1/case-activities/{entry}/strike", reason),
            await otherAgency.PutAsync($"/api/v1/filings/{filing}", new
            {
                defendantNameId = defendant, prosecutorOfficeId = office, custodyStatus = CaseFilings.OnBond, charges = new[] { new { chargeId = charge } },
            }),
            await otherAgency.PostAsync($"/api/v1/filings/{filing}/file", new { method = CaseFilings.Email, certified = true }),
            await otherAgency.PostAsync($"/api/v1/filings/{filing}/disclose", new { certified = true }),
            await otherAgency.PostAsync($"/api/v1/filings/{filing}/decision", new { decision = CaseFilings.Accepted }),
            await otherAgency.PostAsync($"/api/v1/filings/{filing}/case-number", new { prosecutorCaseNumber = "x" }),
            await otherAgency.PostAsync($"/api/v1/filings/{filing}/packet", new { }),
            await otherAgency.PostAsync($"/api/v1/filings/{filing}/packet/pdf", new { }),
            await otherAgency.DeleteAsync($"/api/v1/filings/{filing}"),
        })
        {
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri}: {(int)response.StatusCode}: {text}");
            Assert.DoesNotContain(id.ToString(), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(opened.IncidentRecordNumber.ToString(), Problem.WithoutTrace(text));
        }

        // Nothing of it in their queues, counts or task lists; and the case was not touched.
        foreach (var queue in new[] { 2, 1, 7, 0 })
            Assert.DoesNotContain(id.ToString(), await (await otherAgency.GetAsync($"/api/v1/cases?queue={queue}&pageSize=200")).Content.ReadAsStringAsync(),
                StringComparison.OrdinalIgnoreCase);
        var after = await JsonAsync(await supervisor.GetAsync($"/api/v1/cases/{id}"));
        Assert.Equal(nameof(CaseStatus.Active), Status(after));
        Assert.Equal(CaseFilings.Draft, Assert.Single((await JsonAsync(await supervisor.GetAsync($"/api/v1/cases/{id}/filings"))).GetProperty("filings").EnumerateArray()).GetProperty("status").GetString());
    }

    [Fact]
    public async Task ARoleWithoutTheCasePermissions_IsRefused_AndOnlyTheCasesInvestigatorOrASupervisorWorksIt()
    {
        var agency = Guid.NewGuid();
        await host.KeepRolesOnLegacyBasisAsync(agency); // an agency from before the default role set (1.3 PR 6)
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p is not (Permissions.CaseRead or Permissions.CaseWork)).ToArray());
        using var limited = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer, agency));
        var investigatorAccount = await host.CreateUserAsync(RoleNames.Investigator);
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        using var otherInvestigator = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Investigator));
        var opened = await OpenCaseAsync(supervisor);
        await JsonAsync(await supervisor.PostAsync($"/api/v1/cases/{opened.CaseId}/assign", new { investigatorUserId = investigatorAccount.UserId }));

        foreach (var response in new[]
        {
            await limited.GetAsync("/api/v1/cases"),
            await limited.PostAsync("/api/v1/cases/search", new { search = "Burglary" }),
            await limited.GetAsync("/api/v1/cases/counts"),
            await limited.GetAsync("/api/v1/cases/my-tasks"),
            await limited.GetAsync("/api/v1/cases/assignees"),
            await limited.GetAsync($"/api/v1/cases/{opened.CaseId}"),
            await limited.GetAsync($"/api/v1/cases/{opened.CaseId}/filings"),
            await limited.GetAsync($"/api/v1/incidents/by-number/{opened.IncidentRecordNumber}/case"),
            // case.work: every step and item an investigator works, refused before any record is looked up (so an id
            // that names nothing is enough).
            await limited.PostAsync($"/api/v1/cases/{opened.CaseId}/status", new { status = "PendingLab" }),
            await limited.PostAsync($"/api/v1/cases/{opened.CaseId}/suspend", new { reason = "x" }),
            await limited.PostAsync($"/api/v1/cases/{opened.CaseId}/request-suspension", new { reason = "x" }),
            await limited.PostAsync($"/api/v1/cases/{opened.CaseId}/close", new { }),
            await limited.PostAsync($"/api/v1/cases/{opened.CaseId}/request-closure", new { }),
            await limited.PostAsync($"/api/v1/cases/{opened.CaseId}/withdraw-closure-request", new { }),
            await limited.PostAsync($"/api/v1/cases/{opened.CaseId}/solvability", new { }),
            await limited.PostAsync($"/api/v1/cases/{opened.CaseId}/activity", new { }),
            await limited.PostAsync($"/api/v1/cases/{opened.CaseId}/tasks", new { }),
            await limited.PostAsync($"/api/v1/cases/{opened.CaseId}/filings", new { }),
            await limited.PutAsync($"/api/v1/case-tasks/{Guid.NewGuid()}", new { }),
            await limited.PostAsync($"/api/v1/case-tasks/{Guid.NewGuid()}/complete", new { }),
            await limited.PostAsync($"/api/v1/case-tasks/{Guid.NewGuid()}/cancel", new { }),
            await limited.PostAsync($"/api/v1/case-activities/{Guid.NewGuid()}/strike", new { }),
            await limited.PutAsync($"/api/v1/filings/{Guid.NewGuid()}", new { }),
            await limited.DeleteAsync($"/api/v1/filings/{Guid.NewGuid()}"),
            await limited.PostAsync($"/api/v1/filings/{Guid.NewGuid()}/file", new { }),
            await limited.PostAsync($"/api/v1/filings/{Guid.NewGuid()}/disclose", new { }),
            await limited.PostAsync($"/api/v1/filings/{Guid.NewGuid()}/decision", new { }),
            await limited.PostAsync($"/api/v1/filings/{Guid.NewGuid()}/case-number", new { }),
            await limited.PostAsync($"/api/v1/filings/{Guid.NewGuid()}/packet", new { }),
            await limited.PostAsync($"/api/v1/filings/{Guid.NewGuid()}/packet/pdf", new { }),
            // case.supervise only: an officer may not open, assign, reopen or read the caseload.
            await officer.PostAsync($"/api/v1/incidents/{opened.IncidentId}/case"),
            await officer.GetAsync("/api/v1/cases/caseload"),
            await officer.PostAsync($"/api/v1/cases/{opened.CaseId}/assign", new { investigatorUserId = investigatorAccount.UserId }),
            await officer.PostAsync($"/api/v1/cases/{opened.CaseId}/unassign", new { reason = "x" }),
            await officer.PostAsync($"/api/v1/cases/{opened.CaseId}/approve-closure", new { requestId = Guid.NewGuid(), note = "x" }),
            await officer.PostAsync($"/api/v1/cases/{opened.CaseId}/screen-out", new { declineReason = CaseScreening.NoSolvabilityFactors, explanation = "x" }),
            await officer.PostAsync($"/api/v1/cases/{opened.CaseId}/screen-in", new { }),
            await officer.PostAsync($"/api/v1/cases/{opened.CaseId}/reopen", new { }),
            await officer.PostAsync($"/api/v1/cases/{opened.CaseId}/return-closure", new { requestId = Guid.NewGuid(), note = "x" }),
            // Working the case is for its investigator or a supervisor.
            await otherInvestigator.PostAsync($"/api/v1/cases/{opened.CaseId}/activity",
                new { typeCode = await ActivityTypeAsync(ApiTestHost.AgencyA), performedAt = DateTimeOffset.UtcNow, summary = "Not my case" }),
            await otherInvestigator.PostAsync($"/api/v1/cases/{opened.CaseId}/status", new { status = "PendingLab" }),
        })
        {
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri}: {(int)response.StatusCode}: {text}");
            Assert.Equal("forbidden", JsonDocument.Parse(text).RootElement.GetProperty("code").GetString());
        }

        Assert.Equal(nameof(CaseStatus.Active), Status(await JsonAsync(await supervisor.GetAsync($"/api/v1/cases/{opened.CaseId}"))));
    }

    [Fact]
    public async Task WhatACaseKnowsOfArrestsAndNames_IsWithheld_FromAReaderWhoCannotReadThem()
    {
        // The rule book (after #248): a record type the caller cannot read is withheld as null, never shown as none.
        var agency = await NewAgencyAsync();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor,
            RolePermissions.For(RoleNames.Supervisor).Where(p => p is not (Permissions.ArrestRead or Permissions.NameRead)).ToArray());
        // An investigator role edited to lack only name.read: the arrest stays visible to it, so a refusal of the
        // defendant below is the name rule's, not the arrest's.
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Investigator,
            RolePermissions.For(RoleNames.Investigator).Where(p => p != Permissions.NameRead).ToArray());
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var blind = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var investigatorAccount = await host.CreateUserAsync(RoleNames.Investigator, agency);
        using var namesBlind = await host.SignedInAsync(investigatorAccount);
        var opened = await OpenCaseAsync(admin);
        await JsonAsync(await admin.PostAsync($"/api/v1/cases/{opened.CaseId}/assign", new { investigatorUserId = investigatorAccount.UserId }));
        var defendant = await CreatePersonAsync(admin);
        await CreateArrestAsync(admin, defendant, opened.IncidentId);
        var caseUrl = $"/api/v1/cases/{opened.CaseId}";

        Assert.True((await JsonAsync(await admin.GetAsync(caseUrl))).GetProperty("incidentHasLinkedArrest").GetBoolean());
        Assert.Equal(JsonValueKind.Number, (await JsonAsync(await admin.GetAsync("/api/v1/cases/counts"))).GetProperty("toFileInCustodyOverdue").ValueKind);
        var form = await JsonAsync(await admin.GetAsync($"{caseUrl}/filings"));
        Assert.Equal((JsonValueKind.Array, JsonValueKind.Array), (form.GetProperty("arrests").ValueKind, form.GetProperty("defendants").ValueKind));

        Assert.Equal(JsonValueKind.Null, (await JsonAsync(await blind.GetAsync(caseUrl))).GetProperty("incidentHasLinkedArrest").ValueKind);
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(await blind.GetAsync("/api/v1/cases/counts"))).GetProperty("toFileInCustodyOverdue").ValueKind);
        var blindForm = await JsonAsync(await blind.GetAsync($"{caseUrl}/filings"));
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (blindForm.GetProperty("arrests").ValueKind, blindForm.GetProperty("defendants").ValueKind));
        // The arrest is shown to the investigator who reads arrests, but not its arrestee from the name index.
        var namesBlindArrest = (await JsonAsync(await namesBlind.GetAsync($"{caseUrl}/filings"))).GetProperty("arrests")[0];
        Assert.Equal((JsonValueKind.Null, defendant), (namesBlindArrest.GetProperty("name").ValueKind, namesBlindArrest.GetProperty("nameId").GetGuid()));
        Assert.Equal(JsonValueKind.String, form.GetProperty("arrests")[0].GetProperty("name").ValueKind);

        // Naming a defendant needs name.read, as the form's list of them does; the same filing by a reader of names starts.
        var office = await host.AddPicklistItemAsync(agency, PicklistTypes.ProsecutorOffice, $"DA{Guid.NewGuid():N}"[..10], "District Attorney");
        var filing = new
        {
            defendantNameId = defendant, prosecutorOfficeId = office, custodyStatus = CaseFilings.OnBond,
            charges = new[] { new { chargeId = await host.AddChargeAsync(agency) } },
        };
        await Problem.ReadAsync(await namesBlind.PostAsync($"{caseUrl}/filings", filing), HttpStatusCode.UnprocessableEntity);
        var filingId = (await JsonAsync(await admin.PostAsync($"{caseUrl}/filings", filing), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        // The filing names its defendant to a reader of names only, and its packet is not built for a reader who cannot
        // read all it carries.
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(await namesBlind.GetAsync($"{caseUrl}/filings"))).GetProperty("filings")[0]
            .GetProperty("defendantName").ValueKind);
        Assert.Equal(JsonValueKind.String, (await JsonAsync(await admin.GetAsync($"{caseUrl}/filings"))).GetProperty("filings")[0]
            .GetProperty("defendantName").ValueKind);
        await Problem.ReadAsync(await namesBlind.PostAsync($"/api/v1/filings/{filingId}/packet", new { }), HttpStatusCode.UnprocessableEntity);
        await Problem.ReadAsync(await namesBlind.PostAsync($"/api/v1/filings/{filingId}/packet/pdf", new { }), HttpStatusCode.UnprocessableEntity);
        Assert.True((await JsonAsync(await admin.PostAsync($"/api/v1/filings/{filingId}/packet", new { }))).GetProperty("isPreview").GetBoolean());
    }

    [Fact]
    public async Task TheFilingPacket_IsNotBuilt_ForAnInvestigatorWhoCannotReadNarratives()
    {
        // The packet carries every narrative on the incident in full, so an investigator role edited to lack only
        // records.read (the narrative queries' permission) is refused its preview, its filing and its disclosure.
        var agency = await NewAgencyAsync();
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Investigator,
            RolePermissions.For(RoleNames.Investigator).Where(p => p != Permissions.RecordsRead).ToArray());
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        var investigatorAccount = await host.CreateUserAsync(RoleNames.Investigator, agency);
        using var narrativesBlind = await host.SignedInAsync(investigatorAccount);
        var opened = await OpenCaseAsync(admin);
        await JsonAsync(await admin.PostAsync($"/api/v1/cases/{opened.CaseId}/assign", new { investigatorUserId = investigatorAccount.UserId }));
        var defendant = await CreatePersonAsync(admin);
        await CreateArrestAsync(admin, defendant, opened.IncidentId);
        var office = await host.AddPicklistItemAsync(agency, PicklistTypes.ProsecutorOffice, $"DA{Guid.NewGuid():N}"[..10], "District Attorney");
        var filingId = (await JsonAsync(await narrativesBlind.PostAsync($"/api/v1/cases/{opened.CaseId}/filings", new
        {
            defendantNameId = defendant, prosecutorOfficeId = office, custodyStatus = CaseFilings.OnBond,
            charges = new[] { new { chargeId = await host.AddChargeAsync(agency) } },
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

        foreach (var response in new[]
        {
            await narrativesBlind.PostAsync($"/api/v1/filings/{filingId}/packet", new { }),
            await narrativesBlind.PostAsync($"/api/v1/filings/{filingId}/packet/pdf", new { }),
            await narrativesBlind.PostAsync($"/api/v1/filings/{filingId}/file", new { method = CaseFilings.Email, certified = true }),
        })
        {
            var problem = await Problem.ReadAsync(response, HttpStatusCode.UnprocessableEntity);
            Assert.Contains("narratives", problem.GetProperty("detail").GetString());
        }

        Assert.True((await JsonAsync(await admin.PostAsync($"/api/v1/filings/{filingId}/packet", new { }))).GetProperty("isPreview").GetBoolean());

        // Filed by a reader of narratives, then something new to disclose: the disclosure is refused to this one too.
        await JsonAsync(await admin.PostAsync($"/api/v1/filings/{filingId}/file", new { method = CaseFilings.Email, certified = true }));
        var type = await ActivityTypeAsync(agency);
        await JsonAsync(await admin.PostAsync($"/api/v1/cases/{opened.CaseId}/activity",
            new { typeCode = type, performedAt = DateTimeOffset.UtcNow.AddMinutes(-5), summary = "Lab report received." }), HttpStatusCode.Created);
        Assert.Contains("narratives", (await Problem.ReadAsync(await narrativesBlind.PostAsync($"/api/v1/filings/{filingId}/disclose",
            new { certified = true }), HttpStatusCode.UnprocessableEntity)).GetProperty("detail").GetString());

        // Nor may it link a supplement, even one on the case's own incident, to an entry or a completed task.
        var supplement = (await JsonAsync(await admin.PostAsync($"/api/v1/incidents/{opened.IncidentId}/narratives",
            new { title = "Supplement", content = "Follow-up." }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var task = (await JsonAsync(await admin.PostAsync($"/api/v1/cases/{opened.CaseId}/tasks", new
        {
            typeCode = type, instructions = "Canvass the block.", assigneeUserId = investigatorAccount.UserId,
            dueOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7),
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        foreach (var response in new[]
        {
            await narrativesBlind.PostAsync($"/api/v1/cases/{opened.CaseId}/activity",
                new { typeCode = type, performedAt = DateTimeOffset.UtcNow.AddMinutes(-5), summary = "Wrote it up.", narrativeId = supplement }),
            await narrativesBlind.PostAsync($"/api/v1/case-tasks/{task}/complete",
                new { performedAt = DateTimeOffset.UtcNow.AddMinutes(-5), summary = "Done.", narrativeId = supplement }),
        })
            await Problem.ReadAsync(response, HttpStatusCode.UnprocessableEntity);
        await JsonAsync(await narrativesBlind.PostAsync($"/api/v1/case-tasks/{task}/complete",
            new { performedAt = DateTimeOffset.UtcNow.AddMinutes(-5), summary = "Done." }), HttpStatusCode.Created);
    }

    [Fact]
    public async Task AnExceptionalClearanceTheValidatorsRefuse_IsNamedByTheFieldsTheReactCloseFormPlacesItOn()
    {
        // The React Close step puts each refusal on its field by the name it arrives under (classic retirement B17,
        // serverFields in web/src/features/cases/CaseSteps.tsx): the clearance's own property names, and
        // ExceptionalClearance when none is sent. Close and request-closure share the rules (CaseClearanceValidation).
        var agency = await NewAgencyAsync();
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var opened = await OpenCaseAsync(supervisor);

        foreach (var route in new[] { "close", "request-closure" })
        {
            var refused = await JsonAsync(await supervisor.PostAsync($"/api/v1/cases/{opened.CaseId}/{route}", new
            {
                disposition = CaseDispositions.ClearedExceptionally,
                reason = "The victim declined to prosecute.",
                exceptionalClearance = new { code = "Z", date = "0001-01-01", conditionsConfirmed = false },
            }), HttpStatusCode.BadRequest);
            Assert.Equal(["Code", "ConditionsConfirmed", "Date"],
                refused.GetProperty("errors").EnumerateObject().Select(e => e.Name).Order(StringComparer.Ordinal));

            var missing = await JsonAsync(await supervisor.PostAsync($"/api/v1/cases/{opened.CaseId}/{route}", new
            {
                disposition = CaseDispositions.ClearedExceptionally,
                reason = "The victim declined to prosecute.",
            }), HttpStatusCode.BadRequest);
            Assert.Equal(["ExceptionalClearance"], missing.GetProperty("errors").EnumerateObject().Select(e => e.Name));
        }
        Assert.Equal(nameof(CaseStatus.Unassigned), Status(await JsonAsync(await supervisor.GetAsync($"/api/v1/cases/{opened.CaseId}"))));
    }

    [Fact]
    public async Task OpeningACase_NeedsTheIncidentToBeVisible()
    {
        // An agency that opens cases by hand, and a supervisor role edited to not read incidents.
        var agency = await NewAgencyAsync();
        await host.SetAgencySettingAsync(agency, ConfigurationKeys.CaseIntakeMode, CaseIntakeModes.Manual);
        await host.SetAgencyRolePermissionsAsync(agency, RoleNames.Supervisor,
            RolePermissions.Legacy(RoleNames.Supervisor).Where(p => p != Permissions.IncidentRead).ToArray());
        using var admin = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Admin, agency));
        using var incidentBlind = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var incident = await CreateCompleteIncidentAsync(admin);
        var number = (await JsonAsync(await admin.PostAsync($"/api/v1/incidents/{incident}/open"))).GetProperty("recordNumber").GetInt64();
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/v1/incidents/by-number/{number}/case")).StatusCode);

        Assert.Equal("not-found", Problem.Code(await Problem.ReadAsync(await incidentBlind.PostAsync($"/api/v1/incidents/{incident}/case"), HttpStatusCode.NotFound)));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/v1/incidents/by-number/{number}/case")).StatusCode);

        // A supervisor who can read the incident opens it; the case waits in the unassigned queue.
        var opened = await JsonAsync(await admin.PostAsync($"/api/v1/incidents/{incident}/case"), HttpStatusCode.Created);
        Assert.Equal(nameof(CaseStatus.Unassigned), Status(opened));
    }

    [Fact]
    public async Task TheQueues_ArePagedInTheirOrder_AndTheSearchTravelsInTheBody()
    {
        var agency = await NewAgencyAsync();
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var marker = $"Q{Guid.NewGuid():N}"[..12];
        var opened = new List<Guid>();
        for (var i = 0; i < 3; i++)
            opened.Add((await OpenCaseAsync(supervisor, $"{marker} case {i}")).CaseId);

        // The unassigned queue is the oldest first, one case a page, and a page past the last reads the last.
        var pages = new List<Guid>();
        for (var page = 1; page <= 3; page++)
        {
            var one = await JsonAsync(await supervisor.GetAsync($"/api/v1/cases?queue=1&page={page}&pageSize=1"));
            Assert.Equal((3, page), (one.GetProperty("totalCount").GetInt32(), one.GetProperty("pageNumber").GetInt32()));
            pages.Add(Assert.Single(one.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        }
        Assert.Equal(opened, pages);
        Assert.Equal(3, (await JsonAsync(await supervisor.GetAsync("/api/v1/cases?queue=1&page=9&pageSize=1"))).GetProperty("pageNumber").GetInt32());

        // The search is in the body, with the queue by number, as the cases export takes it.
        var found = await JsonAsync(await supervisor.PostAsync("/api/v1/cases/search", new { queue = 1, search = $"{marker} case 1" }));
        Assert.Equal(opened[1], Assert.Single(found.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal("antiforgery", Problem.Code(await Problem.ReadAsync(
            await supervisor.SendAsync(HttpMethod.Post, "/api/v1/cases/search", new { search = marker }, withToken: false), HttpStatusCode.BadRequest)));

        // An unknown queue, in the query or the body, or too large a page is refused.
        await Problem.ReadAsync(await supervisor.GetAsync("/api/v1/cases?queue=99"), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await supervisor.PostAsync("/api/v1/cases/search", new { queue = 99 }), HttpStatusCode.BadRequest);
        await Problem.ReadAsync(await supervisor.GetAsync($"/api/v1/cases?pageSize={Modules.Records.Application.Common.Paging.ListPaging.MaxPageSize + 1}"),
            HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task TheSearch_PutsTheCaseWhoseIncidentNumberItIsFirst()
    {
        // The All queue is the latest first: without the rank, the oldest case would be last behind newer ones that
        // only mention its number, off a picker's first page of ten.
        var agency = await NewAgencyAsync();
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agency));
        var first = await OpenCaseAsync(supervisor, "Burglary of a habitation");
        var number = (await JsonAsync(await supervisor.GetAsync($"/api/v1/cases/{first.CaseId}"))).GetProperty("summary").GetProperty("incidentNum").GetString()!;
        for (var i = 0; i < 11; i++)
            await OpenCaseAsync(supervisor, $"Follow-up to {number}, part {i}");

        var found = await JsonAsync(await supervisor.PostAsync("/api/v1/cases/search", new { queue = 7, search = number, pageSize = 10 }));
        Assert.Equal(12, found.GetProperty("totalCount").GetInt32());
        Assert.Equal(first.CaseId, found.GetProperty("items")[0].GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task OpenApiDocument_DescribesTheCaseRoutes_AndTheStatusByName()
    {
        using var supervisor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor));
        var document = await JsonAsync(await supervisor.GetAsync("/api/v1/openapi.json"));
        var paths = document.GetProperty("paths");
        foreach (var path in new[]
        {
            "/api/v1/cases", "/api/v1/cases/search", "/api/v1/cases/counts", "/api/v1/cases/caseload", "/api/v1/cases/assignees",
            "/api/v1/cases/my-tasks", "/api/v1/cases/{caseId}", "/api/v1/cases/{caseId}/assign", "/api/v1/cases/{caseId}/close",
            "/api/v1/cases/{caseId}/request-closure", "/api/v1/cases/{caseId}/activity", "/api/v1/cases/{caseId}/tasks",
            "/api/v1/cases/{caseId}/filings", "/api/v1/case-tasks/{taskId}", "/api/v1/case-tasks/{taskId}/complete",
            "/api/v1/case-activities/{activityId}/strike", "/api/v1/filings/{filingId}", "/api/v1/filings/{filingId}/packet",
            "/api/v1/filings/{filingId}/packet/pdf", "/api/v1/filings/{filingId}/packet/bundle",
            "/api/v1/incidents/by-number/{recordNumber}/case", "/api/v1/incidents/{id}/case",
        })
            Assert.True(paths.TryGetProperty(path, out _), path);

        var schemas = document.GetProperty("components").GetProperty("schemas");
        Assert.Contains("PendingLab", schemas.GetProperty("CaseStatus").GetProperty("enum").EnumerateArray().Select(e => e.ToString()));
    }
}
