using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Fees;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Release;

/// <summary>
/// Issuing a release copy (roadmap 1.19, PR 3b, D19 to D21): separation, the checks made again with the issuer's
/// permissions, the output log row, the stored file and the request's entry, and what the drawn copy holds and never
/// holds. The renderer here writes the report model's text; the UI tests extract the text of a real PDF.
/// </summary>
public sealed partial class ReleaseCopyFlowTests
{
    /// <summary>Includes every element that can be included and has no decision yet (free text as reviewed).</summary>
    private async Task DecideAllAsync(Guid copyId, params (string Key, string Reason)[] withhold)
    {
        var copy = await WorkbenchAsync(copyId);
        var entries = copy.Sections.SelectMany(s => s.Elements)
            .Where(e => e.Protection is nameof(ReleaseProtection.None) or nameof(ReleaseProtection.Pseudonym))
            .Select(e => withhold.FirstOrDefault(w => w.Key == e.Key) is { Key: not null } w
                ? new ReleaseDecisionEntry(e.Key, ReleaseCopies.Withheld, w.Reason, null, false, null)
                : Include(e.Key, reviewed: e.IsFreeText))
            .ToList();
        await DecideAsync(copyId, entries);
    }

    /// <summary>Issues the copy at the version the issuer reads (#278).</summary>
    private async Task<IssuedReleaseCopyDto> IssueAsync(Guid copyId) =>
        await Send(new IssueReleaseCopyCommand(copyId, Guid.Parse((await WorkbenchAsync(copyId)).Version)));

    private async Task<string> IssuedTextAsync(Guid copyId)
    {
        var file = await Send(new GetReleaseCopyFileQuery(copyId));
        Assert.NotNull(file);
        Assert.Equal(ReleaseCopyFile.HashOf(file!.Content), file.Sha256);
        return Encoding.UTF8.GetString(file.Content);
    }

    [Fact]
    public async Task A_copy_whose_charge_is_unpaid_warns_and_can_be_issued_all_the_same()
    {
        var report = await ReportAsync();
        var copyId = await CopyAsync(report);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ReleaseFeeRates, ReleaseFeeRules.Texas.StateRates.ToString()));
        var charge = await Send(new StartReleaseFeeStatementCommand(report.RequestId, ReleaseFeeStatements.FinalCharge, [new(ReleaseFees.StandardPage, 390)]));
        async Task<string?> WarnedAsync() => (await WorkbenchAsync(copyId)).Warnings.SingleOrDefault(w => w.Contains("final charge"));
        Assert.Null(await WarnedAsync()); // nobody was told a charge yet

        async Task<ReleaseRequestDto> RequestAsync() => (await Send(new GetReleaseRequestQuery(report.RequestId)))!;
        var day = (await RequestAsync()).ReceivedOn; // the agency's today, or the day before around midnight
        await Send(new TellReleaseFeeCommand(report.RequestId, charge.Id, Guid.Parse(charge.Version), day, ReleaseLetters.Email));
        Assert.StartsWith("$39.00 of the final charge on this request is not paid.", await WarnedAsync());

        await Send(new RecordReleasePaymentCommand(report.RequestId, ReleasePayments.Payment, null, 9_00, day, ReleasePayments.Cash, Guid.Parse((await RequestAsync()).Version)));
        Assert.StartsWith("$30.00 of", await WarnedAsync());
        await DecideAllAsync(copyId);
        ActAs(UserB, AgencyA);
        await IssueAsync(copyId);
        Assert.Null(await WarnedAsync()); // it is out: nothing left to hold back
    }

    [Fact]
    public async Task A_copy_is_issued_by_another_user_once_every_item_is_decided_and_is_stored_as_issued()
    {
        UserNames[UserA] = "Preparer Pat";
        UserNames[UserB] = "Issuer Ivy";
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"), ("Childvictim", "Ada", YearsAgo(9), "Victim"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Original", "Rhea Complainanta called about Ada Childvictim."));
        var copyId = await CopyAsync(report);

        // D19: the preparer may not issue it; another user may not issue it while anything is undecided.
        Assert.Equal("release.separation", (await Assert.ThrowsAsync<DomainException>(() =>
            IssueAsync(copyId))).Code);
        ActAs(UserB, AgencyA);
        Assert.Equal("release.undecided", (await Assert.ThrowsAsync<DomainException>(() =>
            IssueAsync(copyId))).Code);

        ActAs(UserA, AgencyA);
        await DecideAllAsync(copyId);
        ActAs(UserB, AgencyA);
        var issued = await IssueAsync(copyId);

        await using (var db = CreateDb())
        {
            var output = await db.RecordOutputs.SingleAsync(o => o.Kind == RecordOutputs.Release);
            Assert.Equal((RecordOutputs.IncidentRelease, RecordOutputs.Completed, issued.OutputNumber), (output.OutputType, output.Outcome, output.DisplayNumber));
            Assert.Equal(report.IncidentId, output.SubjectId);
            Assert.StartsWith("Request R-", output.Recipient);
            Assert.Equal((issued.Included, issued.Withheld), (output.RowCount, output.WithheldCount));
            var copy = await db.ReleaseCopies.SingleAsync(c => c.Id == copyId);
            Assert.Equal((ReleaseCopies.Issued, output.Id, issued.Sha256), (copy.Status, copy.OutputId, copy.ContentSha256));
            Assert.Equal(issued.Sha256, (await db.ReleaseCopyFiles.SingleAsync(f => f.CopyId == copyId)).Sha256);
        }

        // D17, D18: the child is one line, never named or pointed at; the agency, not the issuer, printed it (the
        // preparer here also wrote the report, so their name is the reporting officer, a basic element).
        var text = await IssuedTextAsync(copyId);
        Assert.Contains("Public release copy.", text);
        Assert.Contains("Complainanta", text);
        Assert.Contains("Information confidential by law was withheld (Gov't Code 552.101).", text);
        Assert.Contains("[Withheld: Gov't Code 552.101]", text);
        Assert.Contains("Reporting officer: Preparer Pat", text);
        // The child's role prints (it does not identify them); none of their withheld items is listed by label.
        foreach (var never in new[] { "Childvictim", "Ada ", "Issuer Ivy", "Person 2, " })
            Assert.DoesNotContain(never, text);

        var request = await Send(new GetReleaseRequestQuery(report.RequestId));
        Assert.Contains(request!.Entries, e => e.Kind == ReleaseRequests.CopyIssued && e.Note!.Contains(issued.OutputNumber));
        Assert.Contains(request.Copies!, c => c.Id == copyId && c.Status == ReleaseCopies.Issued);
        Assert.Equal("release.copy.not-draft", (await Assert.ThrowsAsync<DomainException>(() =>
            IssueAsync(copyId))).Code);
    }

    /// <summary>
    /// Roadmap 1.12: an address the clerk had to read, because it has a word of a child's name in it, stands on the copy where every other
    /// address does. Set apart from them, it would point at the word.
    /// </summary>
    [Fact]
    public async Task An_address_with_a_word_of_a_protected_persons_name_is_printed_where_every_other_address_is()
    {
        var report = await ReportAsync(("Littlewren", "Austin", YearsAgo(10), "Victim"), ("Complainanta", "Rhea", Adult, "Witness"),
            ("Bystandersen", "Odd", Adult, "Witness"));
        await using (var db = CreateDb())
        {
            foreach (var (person, address) in new[] { (1, "12 Littlewren Ln, Dallas, TX 75201"), (2, "14 Marigold Ct, c/o Austin Littlewren, Dallas, TX 75201") })
                db.Entry((await db.NameInvolvements.SingleAsync(x => x.Id == report.People[person])).Snapshot!)
                    .Property(nameof(ReportPersonSnapshot.Address)).CurrentValue = address;
            await db.SaveChangesAsync();
        }
        var copyId = await CopyAsync(report);
        await DecideAllAsync(copyId);
        ActAs(UserB, AgencyA);
        await IssueAsync(copyId);

        // A field is a line of its label and its value; a text has its label on a line of its own.
        var text = await IssuedTextAsync(copyId);
        Assert.Contains("address and phone: 12 Littlewren Ln, Dallas, TX 75201", text);
        Assert.Contains("address and phone: 14 Marigold Ct, c/o [Withheld: Gov't Code 552.101], Dallas, TX 75201", text);
    }

    [Fact]
    public async Task A_copy_whose_record_changed_since_it_was_decided_is_not_issued()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var copyId = await CopyAsync(report);
        await DecideAllAsync(copyId);

        await OccurredAsync(report.IncidentId, DateTime.UtcNow.AddDays(-9));
        await Send(new RebuildReadModelsCommand()); // the incident query reads its projection
        ActAs(UserB, AgencyA);
        Assert.Equal("release.changed", (await Assert.ThrowsAsync<DomainException>(() =>
            IssueAsync(copyId))).Code);
    }

    [Fact]
    public async Task The_preparer_may_issue_when_the_agency_allows_it_and_a_ruling_is_then_needed_before_closing_as_withheld_in_part()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ReleaseIssueSeparation, ReleaseRequests.PreparerMayIssue));
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var copyId = await CopyAsync(report);
        await DecideAllAsync(copyId, ("incident.description", ReleaseReasons.TexasLawEnforcementInterference));
        await IssueAsync(copyId);
        Assert.Contains("[Withheld: Gov't Code 552.108(a)(1)]", await IssuedTextAsync(copyId));

        // D8: withholding under 552.108 needs an Attorney General decision, so closing as released in part waits for it.
        var request = await Send(new GetReleaseRequestQuery(report.RequestId));
        Assert.Contains("552.301(b)", request!.RulingNeeded);
        Assert.Equal("release.ruling.needed", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CloseReleaseRequestCommand(report.RequestId, null, ReleaseRequests.ReleasedInPart, "Description withheld.")))).Code);
        // Asked for on the day the request was received (the agency's date, whatever the hour in UTC).
        await Send(new RecordReleaseRequestStepCommand(report.RequestId, null, ReleaseRequests.RulingRequestedEntry,
            request.ReceivedOn, null));
        Assert.Null((await Send(new GetReleaseRequestQuery(report.RequestId)))!.RulingNeeded);
        await Send(new CloseReleaseRequestCommand(report.RequestId, null, ReleaseRequests.ReleasedInPart, "Description withheld."));
    }

    [Fact]
    public async Task An_issued_copy_outside_Texas_cites_no_Texas_law()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ReleaseIssueSeparation, ReleaseRequests.PreparerMayIssue));
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"), ("Childvictim", "Ada", YearsAgo(9), "Victim"));
        var copyId = await CopyAsync(report);
        await DecideAllAsync(copyId, ("incident.description", ReleaseReasons.Privacy));
        await IssueAsync(copyId);

        var text = await IssuedTextAsync(copyId);
        Assert.Contains("Information confidential by law was withheld.", text);
        foreach (var never in new[] { "Gov't Code", "552.", "Texas", "Childvictim" })
            Assert.DoesNotContain(never, text);

        // No ruling step outside Texas (D8): the request closes as released in part with no warning.
        Assert.Null((await Send(new GetReleaseRequestQuery(report.RequestId)))!.RulingNeeded);
        await Send(new CloseReleaseRequestCommand(report.RequestId, null, ReleaseRequests.ReleasedInPart, "Description withheld."));
    }

    [Fact]
    public async Task A_withheld_incident_number_is_not_in_the_copys_label_and_the_file_needs_each_included_sections_permission()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ReleaseIssueSeparation, ReleaseRequests.PreparerMayIssue));
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var number = Element(await WorkbenchAsync(await CopyAsync(report)), "incident.number").Value!;
        var copyId = await CopyAsync(report);
        await DecideAllAsync(copyId, ("incident.number", ReleaseReasons.TexasLawEnforcementInterference));
        await IssueAsync(copyId);

        Assert.DoesNotContain(number, await IssuedTextAsync(copyId));

        // The copy includes the people: a reader of requests without records.read does not get the file.
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RecordsRead])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetReleaseCopyFileQuery(copyId)));
    }

    [Fact]
    public async Task A_victims_unknown_age_asks_whether_they_were_a_child_under_its_own_key()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"), ("Ageless", "Sky", null, "Victim"));
        var name = Element(await WorkbenchAsync(await CopyAsync(report)), $"person.{report.People[1]}.name");
        Assert.Equal(nameof(ReleaseProtection.NeedsAgeConfirmation), name.Protection);
        Assert.Equal($"person.{report.People[1]}.child", name.ConfirmationKey);
    }

    [Fact]
    public async Task A_part_withheld_under_an_exception_that_needs_a_ruling_is_listed_even_beside_a_protected_name()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ReleaseIssueSeparation, ReleaseRequests.PreparerMayIssue));
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"), ("Childvictim", "Ada", YearsAgo(9), "Victim"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Original", "Ada Childvictim told officers where the stash is."));
        var copyId = await CopyAsync(report);
        var narrative = (await WorkbenchAsync(copyId)).Sections.Single(x => x.Title == IncidentReleaseBuilder.Narratives).Elements.Single();
        var nameEnd = narrative.Value!.IndexOf("Childvictim", StringComparison.Ordinal) + "Childvictim".Length;
        var rest = narrative.Value.IndexOf(" told officers where the stash is", StringComparison.Ordinal);
        Assert.Equal(nameEnd, rest); // the clerk's part starts where the protected name ends

        await DecideAllAsync(copyId);
        await DecideAsync(copyId, [new ReleaseDecisionEntry(narrative.Key, ReleaseCopies.Included, null, null, true,
            [new ReleaseSpanInput(rest, " told officers where the stash is".Length, ReleaseReasons.TexasLawEnforcementInterference)])]);
        await IssueAsync(copyId);

        var text = await IssuedTextAsync(copyId);
        Assert.Contains("Gov't Code 552.108(a)(1)", text);
        Assert.DoesNotContain("stash", text);
        Assert.DoesNotContain("Childvictim", text);
        Assert.NotNull((await Send(new GetReleaseRequestQuery(report.RequestId)))!.RulingNeeded);
    }

    [Fact]
    public async Task A_copy_is_not_issued_once_its_request_no_longer_names_the_incident()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ReleaseIssueSeparation, ReleaseRequests.PreparerMayIssue));
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var copyId = await CopyAsync(report);
        await DecideAllAsync(copyId);
        var request = (await Send(new GetReleaseRequestQuery(report.RequestId)))!;
        await Send(new UpdateReleaseRequestCommand(request.Id, null, request.RequesterName, request.RequesterOrganization, request.RequesterContact,
            request.RequesterKind, request.ReceivedVia, "Another report.", request.ReceivedAtUtc, IncidentIds: []));

        Assert.Equal("release.not-requested", (await Assert.ThrowsAsync<DomainException>(() =>
            IssueAsync(copyId))).Code);
    }

    [Fact]
    public async Task An_issue_whose_audit_row_was_not_written_is_not_handed_over_until_issuing_again_confirms_it()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ReleaseIssueSeparation, ReleaseRequests.PreparerMayIssue));
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var copyId = await CopyAsync(report);
        await DecideAllAsync(copyId);
        var issued = await IssueAsync(copyId);

        // As if the request's access row had failed after the save: the output was never confirmed (#330).
        await using (var db = CreateDb())
        {
            var output = await db.RecordOutputs.SingleAsync(o => o.Kind == RecordOutputs.Release);
            db.Entry(output).Property(nameof(RecordOutput.Outcome)).CurrentValue = RecordOutputs.Prepared;
            await db.SaveChangesAsync();
        }
        Assert.Equal("release.unconfirmed", (await Assert.ThrowsAsync<DomainException>(() => Send(new GetReleaseCopyFileQuery(copyId)))).Code);

        var again = await IssueAsync(copyId);
        Assert.Equal((issued.OutputNumber, issued.Sha256), (again.OutputNumber, again.Sha256));
        await using (var db = CreateDb())
        {
            Assert.Equal(RecordOutputs.Completed, (await db.RecordOutputs.SingleAsync(o => o.Kind == RecordOutputs.Release)).Outcome);
            Assert.Equal(1, await db.ReleaseCopyFiles.CountAsync(f => f.CopyId == copyId));
        }
        Assert.Contains("Complainanta", await IssuedTextAsync(copyId));
    }

    /// <summary>
    /// An arrest that somebody restricted as sensitive is the clerk's to decide (D12), so a clerk who cannot open it cannot decide it, and the copy
    /// must not go out without a word of it: whoever can open it prepares and issues the copy, as for any part that somebody cannot read.
    /// </summary>
    [Fact]
    public async Task An_arrest_that_the_issuer_cannot_open_is_not_left_off_the_copy_without_a_word()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var arrestId = await ArrestAsync(report, Adult, "AR-26-SN1", "Heronwick", "Ada");
        var opened = await ArrestAsync(report, Adult, "AR-26-SN2", "Bystandera", "Kim");
        await MarkAsync(RestrictableRecordTypes.Arrest, arrestId, RecordRestrictions.Sensitive);
        var copyId = await CopyAsync(report);
        await DecideAllAsync(copyId);
        Assert.DoesNotContain((await WorkbenchAsync(copyId)).Sections.SelectMany(s => s.Elements), e => e.Protection == nameof(ReleaseProtection.Unreadable));

        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedSensitive])));
        ActAs(UserB, AgencyA);
        var copy = await WorkbenchAsync(copyId);
        Assert.Empty(Of(copy, $"arrest.{arrestId}."));
        Assert.NotEmpty(Of(copy, $"arrest.{opened}."));
        Assert.Equal(nameof(ReleaseProtection.Unreadable), Element(copy, ReleaseCopies.ArrestsSection).Protection);
        var shown = JsonSerializer.Serialize(copy);
        Assert.DoesNotContain(arrestId.ToString(), shown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Heronwick", shown, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("release.unreadable", (await Assert.ThrowsAsync<DomainException>(() => IssueAsync(copyId))).Code);

        ActWith(Clerk);
        await IssueAsync(copyId);
        Assert.Contains("Heronwick", await IssuedTextAsync(copyId));
    }
}
