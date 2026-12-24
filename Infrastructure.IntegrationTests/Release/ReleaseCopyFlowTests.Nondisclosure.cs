using System.Text.Json;
using Authority.Records.Testing;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Release;

/// <summary>
/// A release copy of a report under an order of nondisclosure (roadmap 1.20 PR 6; 3.3 D15, D26): the person the order names, their
/// arrests and their details in the text are withheld whatever the clerk decides, the copy does not say that there is an order
/// unless the agency chose so, and what no rule covers makes no copy.
/// </summary>
public sealed partial class ReleaseCopyFlowTests
{
    private async Task<Guid> NameOfAsync(Guid involvementId)
    {
        await using var db = CreateDb();
        return await db.NameInvolvements.Where(x => x.Id == involvementId).Select(x => x.NameId).SingleAsync();
    }

    private static List<ReleaseCopyElementDto> Of(ReleaseCopyDto copy, string prefix) =>
        copy.Sections.SelectMany(s => s.Elements).Where(e => e.Key.StartsWith(prefix, StringComparison.Ordinal)).ToList();

    private static void AssertWithheldWhole(IReadOnlyCollection<ReleaseCopyElementDto> elements, int count)
    {
        Assert.Equal(count, elements.Count);
        Assert.All(elements, e => Assert.Equal((nameof(ReleaseProtection.Withheld), (string?)null), (e.Protection, e.Value)));
    }

    /// <summary>A complainant, a suspect whom the order names, and the suspect's arrest; the report is under the order.</summary>
    private async Task<(Report Report, Guid ArrestId)> RestrictedReportAsync(string number = "AR-26-ND1")
    {
        var born = new DateTime(1979, 3, 4);
        var report = await ReportAsync(("Petitionerson", "Dale", born, "Suspect"), ("Complainanta", "Rhea", Adult, "ReportingParty"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Original",
            "Rhea Complainanta saw Dale Petitionerson, born 03/04/1979, run."));
        var arrestId = await ArrestAsync(report, born, number, "Petitionerson", "Dale");
        await using (var db = CreateDb())
        {
            // The arrest is of the same person as the suspect.
            var suspect = await NameOfAsync(report.People[0]);
            var arrest = await db.Arrests.SingleAsync(a => a.Id == arrestId);
            db.Entry(arrest).Property(nameof(Arrest.NameId)).CurrentValue = suspect;
            await db.SaveChangesAsync();
        }
        await RestrictFromPublicAsync(CourtOrders.IncidentRecord, report.IncidentId, await NameOfAsync(report.People[0]));
        return (report, arrestId);
    }

    [Fact]
    public async Task The_person_an_order_names_their_arrest_and_their_details_are_withheld_whatever_the_clerk_decides()
    {
        var (report, arrestId) = await RestrictedReportAsync();
        var copyId = await CopyAsync(report);

        var copy = await WorkbenchAsync(copyId);

        AssertWithheldWhole(Of(copy, $"person.{report.People[0]}."), 5);
        AssertWithheldWhole(Of(copy, $"arrest.{arrestId}."), 4);
        // Numbered after everybody who can be on the copy, so that no number is missing from it.
        Assert.Equal("Person 1", Element(copy, $"person.{report.People[1]}.role").Label);
        Assert.Equal("Person 2", Element(copy, $"person.{report.People[0]}.role").Label);
        Assert.Equal("Complainanta, Rhea", Element(copy, $"person.{report.People[1]}.name").Value);
        var narrative = Assert.Single(Of(copy, "narrative."));
        var withheld = narrative.MandatorySpans.Select(s => narrative.Value!.Substring(s.Start, s.Length)).ToList();
        Assert.Equal(["Dale Petitionerson", "03/04/1979"], withheld);
        foreach (var key in new[] { $"person.{report.People[0]}.role", $"arrest.{arrestId}.charges" })
            Assert.Equal("release.protected", (await Assert.ThrowsAsync<DomainException>(() => DecideAsync(copyId, [Include(key)]))).Code);
    }

    [Fact]
    public async Task A_basic_information_copy_withholds_the_restricted_arrest()
    {
        var (report, arrestId) = await RestrictedReportAsync();

        var copy = await WorkbenchAsync(await CopyAsync(report, ReleaseCopies.BasicInformation));

        AssertWithheldWhole(Of(copy, $"arrest.{arrestId}."), 4);
        Assert.Empty(Of(copy, $"person.{report.People[0]}."));
        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(copy), ["Petitionerson"]);
    }

    /// <summary>D26: the printed citation is the agency's choice; that a decision must be asked for is not.</summary>
    [Theory]
    [InlineData(NondisclosureReleaseCitations.Shared)]
    [InlineData(NondisclosureReleaseCitations.Specific)]
    public async Task What_the_issued_copy_says_of_the_order_is_the_agencys_choice(string citation)
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NondisclosureReleaseCitation, citation));
        var (report, arrestId) = await RestrictedReportAsync();
        var copyId = await CopyAsync(report);
        await DecideAllAsync(copyId);
        var decided = await WorkbenchAsync(copyId);
        Assert.Equal(0, decided.Undecided);
        var specific = citation == NondisclosureReleaseCitations.Specific;
        // The screen composes its preview from these: the shared line's code, or the order's own.
        Assert.All([.. Of(decided, $"person.{report.People[0]}."), .. Of(decided, $"arrest.{arrestId}.")], e =>
            Assert.Equal((specific ? ReleaseReasons.TexasNondisclosure : decided.ProtectedReasonCode, false), (e.ReasonCode, e.ProtectionPending)));

        ActAs(UserB, AgencyA);
        await IssueAsync(copyId);

        var text = await IssuedTextAsync(copyId);
        foreach (var never in new[] { "Petitionerson", "03/04/1979", "AR-26-ND1", "nondisclosure", "court order" })
            Assert.DoesNotContain(never, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Complainanta", text);
        Assert.Equal(specific, text.Contains("552.142", StringComparison.Ordinal));
        Assert.Equal(!specific, text.Contains("Information confidential by law was withheld (Gov't Code 552.101).", StringComparison.Ordinal));
        Assert.Equal(!specific, !text.Contains("Person 2", StringComparison.Ordinal) && !text.Contains("Arrest 1", StringComparison.Ordinal));
        await using var db = CreateDb();
        var copy = await db.ReleaseCopies.SingleAsync(c => c.Id == copyId);
        Assert.True(copy.WithholdsUnderRuling);
        Assert.All(copy.Decisions.Where(d => d.ElementKey.StartsWith("arrest.", StringComparison.Ordinal)), d => Assert.Equal(ReleaseReasons.TexasNondisclosure, d.ReasonCode));
    }

    /// <summary>The arrest is under the order and the report is not (it was not on the order): the arrested person is still named nowhere.</summary>
    [Fact]
    public async Task A_restricted_arrest_takes_its_person_off_the_copy_of_a_report_that_is_not_restricted()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Original", "Lee Arrestedson hid, then Kai Otherton ran."));
        var restricted = await ArrestAsync(report, Adult, "AR-26-ND2");
        var other = await ArrestAsync(report, Adult, "AR-26-ND3", "Otherton", "Kai");
        await RestrictFromPublicAsync(CourtOrders.ArrestRecord, restricted);

        var copy = await WorkbenchAsync(await CopyAsync(report));

        AssertWithheldWhole(Of(copy, $"arrest.{restricted}."), 4);
        Assert.Equal(("Arrest 1, person", "Otherton, Kai"), (Element(copy, $"arrest.{other}.person").Label, Element(copy, $"arrest.{other}.person").Value));
        var narrative = Assert.Single(Of(copy, "narrative."));
        Assert.Equal(["Lee Arrestedson"], narrative.MandatorySpans.Select(s => narrative.Value!.Substring(s.Start, s.Length)));
    }

    /// <summary>
    /// The person of the restricted arrest is on the report under another name record that nobody merged, and on an arrest that points
    /// at no name record: both are them, by their name. Somebody whose date of birth differs is somebody else.
    /// </summary>
    [Fact]
    public async Task The_person_an_order_is_about_is_withheld_under_another_name_record_too()
    {
        var report = await ReportAsync(("ARRESTEDSON", "Lee", null, "ReportingParty"), ("Arrestedson", "Lee", YearsAgo(70), "ReportingParty"));
        var restricted = await ArrestAsync(report, Adult, "AR-26-ND6");
        var unnamed = await ArrestAsync(report, Adult, "AR-26-ND7");
        await using (var db = CreateDb())
        {
            db.Entry(await db.Arrests.SingleAsync(a => a.Id == unnamed)).Property(nameof(Arrest.NameId)).CurrentValue = null;
            await db.SaveChangesAsync();
        }
        await RestrictFromPublicAsync(CourtOrders.ArrestRecord, restricted);

        var copy = await WorkbenchAsync(await CopyAsync(report));

        AssertWithheldWhole(Of(copy, $"person.{report.People[0]}."), 5);
        AssertWithheldWhole(Of(copy, $"arrest.{restricted}."), 4);
        AssertWithheldWhole(Of(copy, $"arrest.{unnamed}."), 4);
        Assert.NotEqual(nameof(ReleaseProtection.Withheld), Element(copy, $"person.{report.People[1]}.role").Protection);
    }

    /// <summary>The address the arrest copied is the person's as much as the one on their name record is.</summary>
    [Fact]
    public async Task The_address_a_restricted_arrest_copied_is_withheld_from_the_text()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Original", "They ran to 4418 Larkspur Ln and hid."));
        var arrestId = await ArrestAsync(report, Adult, "AR-26-ND8");
        await using (var db = CreateDb())
        {
            var snapshot = await db.ArrestNameSnapshots.SingleAsync(s => s.ArrestId == arrestId);
            db.Entry(snapshot).Property(nameof(ArrestNameSnapshot.PrimaryLocationAddress)).CurrentValue = "4418 Larkspur Ln, Austin, TX";
            await db.SaveChangesAsync();
        }
        await RestrictFromPublicAsync(CourtOrders.ArrestRecord, arrestId);

        var narrative = Assert.Single(Of(await WorkbenchAsync(await CopyAsync(report)), "narrative."));

        Assert.Equal(["4418 Larkspur Ln"], narrative.MandatorySpans.Select(s => narrative.Value!.Substring(s.Start, s.Length)));
    }

    /// <summary>
    /// D25: the age of an arrested person waits on an arrest that the preparer may not know of. They are told that somebody they cannot
    /// read about needs it, as for any record they cannot open, and cannot answer for them.
    /// </summary>
    [Fact]
    public async Task A_preparer_who_may_not_see_such_records_is_not_asked_for_an_age_on_one()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NondisclosureAccess, NondisclosureAccesses.PermissionOnly));
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var arrestId = await ArrestAsync(report, null, "AR-26-ND9");
        await RestrictFromPublicAsync(CourtOrders.ArrestRecord, arrestId);
        var copyId = await CopyAsync(report);
        var asked = Assert.Single((await WorkbenchAsync(copyId)).RequiredConfirmations);
        Assert.StartsWith($"arrest.{arrestId}.", asked.Key);

        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedNondisclosure])));
        var copy = await WorkbenchAsync(copyId);

        Assert.Equal("unreadable", Assert.Single(copy.RequiredConfirmations).Key);
        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(copy), [arrestId.ToString()]);
        Assert.Equal("release.confirmation", (await Assert.ThrowsAsync<DomainException>(() =>
            DecideAsync(copyId, [], [new(ReleaseCopies.AgeConfirmation, asked.Key)]))).Code);

        // Somebody who may see the arrest answers for it.
        ActWith(Clerk);
        await DecideAsync(copyId, [], [new(ReleaseCopies.AgeConfirmation, asked.Key)]);
        Assert.True(Assert.Single((await WorkbenchAsync(copyId)).RequiredConfirmations).Confirmed);
    }

    /// <summary>
    /// An order that no longer covers a record (it was lifted): what was withheld under it is to be decided again, so that the copy
    /// never cites the order's law for a record that is public.
    /// </summary>
    [Fact]
    public async Task What_was_withheld_under_an_order_that_is_gone_is_decided_again()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NondisclosureReleaseCitation, NondisclosureReleaseCitations.Specific));
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var arrestId = await ArrestAsync(report, Adult, "AR-26-ND10");
        await RestrictFromPublicAsync(CourtOrders.ArrestRecord, arrestId);
        var copyId = await CopyAsync(report);
        await DecideAllAsync(copyId);
        Assert.Equal(0, (await WorkbenchAsync(copyId)).Undecided);
        await using (var db = CreateDb())
            await db.RestrictedRecords.Where(r => r.RecordId == arrestId).ExecuteDeleteAsync();

        var copy = await WorkbenchAsync(copyId);

        Assert.Equal(4, copy.Undecided);
        Assert.All(Of(copy, $"arrest.{arrestId}."), e => Assert.Equal((null, null), (e.Decision, e.ReasonCode)));
        ActAs(UserB, AgencyA);
        Assert.Equal("release.changed", (await Assert.ThrowsAsync<DomainException>(() => IssueAsync(copyId))).Code);
    }

    [Fact]
    public async Task A_restricted_citation_takes_its_person_out_of_the_text()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Original", "Ray Citedson was cited."));
        var cited = await CreateNameAsync("Citedson", "Ray", Adult);
        Guid citationId;
        await using (var db = CreateDb())
        {
            var citation = new Citation(JurisdictionId, AgencyA, "Speeding", DateTime.UtcNow.Date.AddDays(-3), "CT-26-ND1");
            citation.UpdateDetails("Speeding", DateTime.UtcNow.Date.AddDays(-3), null, "CT-26-ND1", cited, new UserModificationContext(UserA));
            db.Citations.Add(citation);
            db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, report.IncidentId, citation.Id, UserA));
            await db.SaveChangesAsync();
            citationId = citation.Id;
        }
        await RestrictFromPublicAsync(CourtOrders.CitationRecord, citationId);

        var narrative = Assert.Single(Of(await WorkbenchAsync(await CopyAsync(report)), "narrative."));

        Assert.Equal(["Ray Citedson"], narrative.MandatorySpans.Select(s => narrative.Value!.Substring(s.Start, s.Length)));
    }

    /// <summary>A business is withheld by its whole name: "house" and "harbor" say nothing of Harbor House, and the clerk could not leave them in.</summary>
    [Fact]
    public async Task The_words_of_a_businesss_name_stay_in_the_text()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Original",
            "Harbor House was cited. A man ran from the house to the harbor."));
        var cited = await CreateNameAsync("Harbor House", null, nameType: NameTypes.Business);
        Guid citationId;
        await using (var db = CreateDb())
        {
            var citation = new Citation(JurisdictionId, AgencyA, "Open late", DateTime.UtcNow.Date.AddDays(-3), "CT-26-ND2");
            citation.UpdateDetails("Open late", DateTime.UtcNow.Date.AddDays(-3), null, "CT-26-ND2", cited, new UserModificationContext(UserA));
            db.Citations.Add(citation);
            db.IncidentCitationLinks.Add(new IncidentCitationLink(JurisdictionId, report.IncidentId, citation.Id, UserA));
            await db.SaveChangesAsync();
            citationId = citation.Id;
        }
        await RestrictFromPublicAsync(CourtOrders.CitationRecord, citationId);

        Assert.Equal(["Harbor House"], WithheldIn(Assert.Single(Of(await WorkbenchAsync(await CopyAsync(report)), "narrative."))));
    }

    /// <summary>Their pseudonym would say that the person withheld is the victim of another entry, so the copy gives neither.</summary>
    [Fact]
    public async Task An_order_is_stronger_than_a_pseudonym()
    {
        var report = await ReportAsync(("Petitionerson", "Dale", Adult, "Victim"));
        await Send(new RecordVictimPseudonymCommand(report.People[0], "Jordan Pine", VictimPseudonyms.FamilyViolence, null, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-3))));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Original", "Dale Petitionerson called."));
        await RestrictFromPublicAsync(CourtOrders.IncidentRecord, report.IncidentId, await NameOfAsync(report.People[0]));

        var copy = await WorkbenchAsync(await CopyAsync(report));

        AssertWithheldWhole(Of(copy, $"person.{report.People[0]}."), 5);
        Assert.Null(Assert.Single(Assert.Single(Of(copy, "narrative.")).MandatorySpans).Replacement);
        Assert.DoesNotContain("Jordan Pine", JsonSerializer.Serialize(copy));
    }

    [Fact]
    public async Task A_line_on_the_case_names_the_person_too_and_a_merge_does_not_lose_them()
    {
        var report = await ReportAsync(("Petitionerson", "Dale", Adult, "Suspect"), ("Complainanta", "Rhea", Adult, "ReportingParty"));
        var suspect = await NameOfAsync(report.People[0]);
        var caseId = await Send(new Modules.Records.Application.Cases.Commands.OpenCase.OpenCaseCommand(report.IncidentId));
        var earlier = await CreateNameAsync("Petitionerson", "D", Adult);
        await using (var db = CreateDb())
        {
            var merged = await db.Names.SingleAsync(n => n.Id == earlier);
            db.Entry(merged).Property(nameof(Name.MergedIntoNameId)).CurrentValue = suspect;
            db.Add(new RestrictedRecord(report.IncidentId, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, RecordRestrictions.Nondisclosed, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        await RestrictFromPublicAsync(CourtOrders.CaseRecord, caseId, earlier);

        AssertWithheldWhole(Of(await WorkbenchAsync(await CopyAsync(report)), $"person.{report.People[0]}."), 5);
    }

    [Theory]
    [InlineData(RecordRestrictions.Nondisclosed, ReleaseRefusals.Nondisclosed)] // no carried-out order says whom to withhold
    [InlineData(RecordRestrictions.Sealed, ReleaseRefusals.Restricted)]
    [InlineData((RecordRestrictions)(1 << 20), ReleaseRefusals.Restricted)] // a mark no rule knows
    public async Task A_report_whose_mark_no_copy_can_answer_for_is_not_released(RecordRestrictions restriction, string code)
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var draft = await CopyAsync(report);
        await MarkAsync(RestrictableRecordTypes.Incident, report.IncidentId, restriction);

        Assert.Equal(code, (await Assert.ThrowsAsync<DomainException>(() => CopyAsync(report))).Code);
        var shown = await WorkbenchAsync(draft);
        Assert.Equal((code, ReleaseRefusals.Message(code)), (shown.Refusal, shown.RefusalText));
    }

    /// <summary>An arrest under an order says whom that order is about, not whom the report's own mark is.</summary>
    [Fact]
    public async Task A_restricted_arrest_does_not_answer_for_the_mark_of_its_report()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        await RestrictFromPublicAsync(CourtOrders.ArrestRecord, await ArrestAsync(report, Adult, "AR-26-ND11"));
        await MarkAsync(RestrictableRecordTypes.Incident, report.IncidentId, RecordRestrictions.Nondisclosed);

        Assert.Equal(ReleaseRefusals.Nondisclosed, (await Assert.ThrowsAsync<DomainException>(() => CopyAsync(report))).Code);
    }

    /// <summary>
    /// The order names somebody the report no longer has (the report's own entry was put on another name record since, say): whom the
    /// copy would show in their place is not known, so there is none. A line on the case alone can be about somebody the report never
    /// had, and stops nothing while the report's own line is answered.
    /// </summary>
    [Fact]
    public async Task A_report_that_no_longer_has_the_person_the_order_names_is_not_released()
    {
        var report = await ReportAsync(("Petitionerson", "Dale", Adult, "Suspect"), ("Complainanta", "Rhea", Adult, "ReportingParty"));
        var caseId = await Send(new Modules.Records.Application.Cases.Commands.OpenCase.OpenCaseCommand(report.IncidentId));
        await RestrictFromPublicAsync(CourtOrders.IncidentRecord, report.IncidentId, await NameOfAsync(report.People[0]));
        await RestrictFromPublicAsync(CourtOrders.CaseRecord, caseId, await CreateNameAsync("Caseonly", "Sam", Adult));
        var copyId = await CopyAsync(report);
        Assert.Null((await WorkbenchAsync(copyId)).Refusal);

        await RestrictFromPublicAsync(CourtOrders.IncidentRecord, report.IncidentId, await CreateNameAsync("Elsewhere", "Pat", Adult));

        Assert.Equal(ReleaseRefusals.Nondisclosed, (await WorkbenchAsync(copyId)).Refusal);
        Assert.Equal(ReleaseRefusals.Nondisclosed, (await Assert.ThrowsAsync<DomainException>(() => CopyAsync(report))).Code);
    }

    [Fact]
    public async Task A_sealed_arrest_refuses_a_copy_of_its_report_in_words_that_do_not_name_it()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        await MarkAsync(RestrictableRecordTypes.Arrest, await ArrestAsync(report, Adult, "AR-26-ND4"), RecordRestrictions.Sealed);

        var error = await Assert.ThrowsAsync<DomainException>(() => CopyAsync(report));

        Assert.Equal(ReleaseRefusals.Restricted, error.Code);
        Assert.DoesNotContain("seal", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("arrest", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Roadmap 1.20 (3.3 D25): a copy issued before an arrest on it was sealed is kept as it left, and is the custodian of records' alone from then on,
    /// whether it printed the arrest or said that something of it was withheld. To anybody else it is a copy that does not exist.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_copy_issued_before_an_arrest_on_it_was_sealed_is_the_custodians_alone(bool withheld)
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var before = await CopyAsync(report);
        await DecideAllAsync(before);
        ActAs(UserB, AgencyA);
        await IssueAsync(before);
        ActAs(UserA, AgencyA);
        var arrestId = await ArrestAsync(report, Adult, "AR-26-ND5", last: "Sealedson");
        var copyId = await CopyAsync(report);
        await DecideAllAsync(copyId, withheld
            ? [.. Of(await WorkbenchAsync(copyId), $"arrest.{arrestId}.").Select(e => (e.Key, ReleaseReasons.TexasLawEnforcementInterference))]
            : []);
        ActAs(UserB, AgencyA);
        await IssueAsync(copyId);
        var draft = await CopyAsync(report);
        var left = await IssuedTextAsync(copyId);
        Assert.Equal(!withheld, left.Contains("Sealedson", StringComparison.OrdinalIgnoreCase));
        async Task<Guid[]> CopiesAsync() => [.. (await Send(new GetReleaseRequestQuery(report.RequestId)))!.Copies!.Select(c => c.Id)];
        Assert.Equal([before, copyId, draft], await CopiesAsync());
        async Task<int> IssuesNotedAsync() =>
            (await Send(new GetReleaseRequestQuery(report.RequestId)))!.Entries.Count(e => e.Kind == ReleaseRequests.CopyIssued);
        Assert.Equal(2, await IssuesNotedAsync());

        await SealAsync(RestrictableRecordTypes.Arrest, arrestId);
        ActWith(Permissions.Agency.Except([Permissions.RestrictedSealed]).ToHashSet());
        Assert.Equal([before, draft], await CopiesAsync());
        Assert.Equal(1, await IssuesNotedAsync());
        Assert.Null(await Send(new GetReleaseCopyQuery(copyId)));
        // The draft has no part for the arrest, not even one that cannot be read, and no copy can be made of the report (D26).
        var open = await WorkbenchAsync(draft);
        Assert.Equal(ReleaseRefusals.Restricted, open.Refusal);
        Assert.DoesNotContain(open.Sections.SelectMany(s => s.Elements), e => e.Key.StartsWith("arrest", StringComparison.Ordinal));
        foreach (var refused in new Func<Task>[]
                 {
                     () => Send(new GetReleaseCopyFileQuery(copyId)),
                     () => Send(new IssueReleaseCopyCommand(copyId, Guid.NewGuid())),
                     () => Send(new DiscardReleaseCopyCommand(copyId, null, "Entered in error")),
                 })
            Assert.Equal(CopyNotFound, (await Assert.ThrowsAsync<InvalidOperationException>(refused)).Message);
        // One that left before the arrest was made says nothing of it.
        Assert.DoesNotContain("Sealedson", await IssuedTextAsync(before), StringComparison.OrdinalIgnoreCase);

        // The custodian of records has it, as it left.
        ActWith(Permissions.All.ToHashSet());
        Assert.Equal([before, copyId, draft], await CopiesAsync());
        Assert.Equal(2, await IssuesNotedAsync());
        Assert.Equal(left, await IssuedTextAsync(copyId));

        // With the seal lifted it is everybody's again, and a new copy can start from it.
        await SealAsync(RestrictableRecordTypes.Arrest, arrestId, sealedNow: false);
        ActWith(Permissions.Agency.Except([Permissions.RestrictedSealed]).ToHashSet());
        Assert.Equal(left, await IssuedTextAsync(copyId));
        await Send(new CreateReleaseCopyCommand(report.RequestId, report.IncidentId, ReleaseCopies.Report, copyId));
    }

    [Fact]
    public async Task A_draft_asks_no_age_of_a_person_on_a_sealed_arrest()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var arrestId = await ArrestAsync(report, null, "AR-26-ND6");
        var copyId = await CopyAsync(report);
        ActWith(Permissions.Agency.Except([Permissions.RestrictedSealed]).ToHashSet());
        Assert.Contains((await WorkbenchAsync(copyId)).RequiredConfirmations, c => c.Key.Contains(arrestId.ToString(), StringComparison.Ordinal));

        await SealAsync(RestrictableRecordTypes.Arrest, arrestId);
        var open = await WorkbenchAsync(copyId);
        Assert.Equal((ReleaseRefusals.Restricted, "unreadable"), (open.Refusal, Assert.Single(open.RequiredConfirmations).Key));
        Assert.DoesNotContain(open.Sections.SelectMany(s => s.Elements), e => e.Key.StartsWith("arrest", StringComparison.Ordinal));
    }

    /// <summary>
    /// An arrest under an order of nondisclosure that the clerk cannot open is said to be withheld, without saying what it is. Once it is sealed as well
    /// nothing is said: to them there is no such arrest.
    /// </summary>
    [Fact]
    public async Task A_draft_does_not_say_that_the_law_withholds_an_arrest_that_is_sealed_too()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var arrestId = await ArrestAsync(report, Adult, "AR-26-ND7");
        var copyId = await CopyAsync(report);
        await MarkAsync(RestrictableRecordTypes.Arrest, arrestId, RecordRestrictions.Nondisclosed | RecordRestrictions.Sensitive);
        ActWith(Permissions.Agency.Except([Permissions.RestrictedSealed, Permissions.RestrictedSensitive]).ToHashSet());
        ActAs(UserB, AgencyA); // not who wrote the arrest
        Assert.True((await WorkbenchAsync(copyId)).WithholdsUnseen);

        await MarkAsync(RestrictableRecordTypes.Arrest, arrestId, RecordRestrictions.Sealed);
        var open = await WorkbenchAsync(copyId);
        Assert.Equal((ReleaseRefusals.Restricted, false), (open.Refusal, open.WithholdsUnseen));
        Assert.DoesNotContain(open.Sections.SelectMany(s => s.Elements), e => e.Key.StartsWith("arrest", StringComparison.Ordinal));
    }

    private const string CopyNotFound = "Copy record not found.";

    private async Task MarkAsync(string recordType, Guid recordId, RecordRestrictions restriction)
    {
        await using var db = CreateDb();
        if (await db.RestrictedRecords.SingleOrDefaultAsync(r => r.RecordId == recordId) is { } mark)
            mark.Set(mark.Flags | restriction, DateTime.UtcNow);
        else
            db.Add(new RestrictedRecord(recordId, JurisdictionId, AgencyA, recordType, restriction, DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// D25: a clerk who cannot open the restricted arrest, whether the agency keeps such records to a permission or something else keeps
    /// this one from them, is not told that it is under an order: the workbench of its report withholds the person in the words it uses of
    /// any protected person.
    /// </summary>
    [Theory]
    [InlineData(NondisclosureReleaseCitations.Shared, NondisclosureAccesses.PermissionOnly, Permissions.RestrictedNondisclosure)]
    [InlineData(NondisclosureReleaseCitations.Specific, NondisclosureAccesses.PermissionOnly, Permissions.RestrictedNondisclosure)]
    [InlineData(NondisclosureReleaseCitations.Shared, NondisclosureAccesses.AllReaders, Permissions.RestrictedSensitive)]
    [InlineData(NondisclosureReleaseCitations.Specific, NondisclosureAccesses.AllReaders, Permissions.RestrictedSensitive)]
    [InlineData(NondisclosureReleaseCitations.Specific, NondisclosureAccesses.AllReaders, Permissions.ArrestRead)]
    public async Task A_preparer_who_may_not_see_such_records_is_not_told_of_the_order(string citation, string setting, string without)
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NondisclosureReleaseCitation, citation));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NondisclosureAccess, setting));
        var report = await ReportAsync(("Arrestedson", "Lee", Adult, "Suspect"), ("Complainanta", "Rhea", Adult, "ReportingParty"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, report.IncidentId, "Original", "Lee Arrestedson hid."));
        var arrestId = await ArrestAsync(report, Adult, "AR-26-ND5");
        await using (var db = CreateDb())
        {
            var arrest = await db.Arrests.SingleAsync(a => a.Id == arrestId);
            db.Entry(arrest).Property(nameof(Arrest.NameId)).CurrentValue = await NameOfAsync(report.People[0]);
            await db.SaveChangesAsync();
        }
        if (without == Permissions.RestrictedSensitive)
            await MarkAsync(RestrictableRecordTypes.Arrest, arrestId, RecordRestrictions.Sensitive);
        await RestrictFromPublicAsync(CourtOrders.ArrestRecord, arrestId);
        ActWith(new HashSet<string>(Clerk.Except([without])));
        ActAs(UserB, AgencyA); // not who wrote the arrest

        var copyId = await CopyAsync(report);
        if (without != Permissions.ArrestRead) // a part they cannot read cannot be decided
            await DecideAllAsync(copyId);
        var copy = await WorkbenchAsync(copyId);

        AssertWithheldWhole(Of(copy, $"person.{report.People[0]}."), 5);
        Assert.Empty(Of(copy, "arrest."));
        var shown = JsonSerializer.Serialize(copy);
        foreach (var never in new[] { "order", "disclos", "552.142", ReleaseReasons.Nondisclosure, arrestId.ToString() })
            Assert.DoesNotContain(never, shown, StringComparison.OrdinalIgnoreCase);
        var narrative = Assert.Single(Of(copy, "narrative."));
        Assert.Equal(["Lee Arrestedson"], narrative.MandatorySpans.Select(s => narrative.Value!.Substring(s.Start, s.Length)));

        // Somebody who may see the arrest is told why.
        ActWith(Clerk);
        Assert.Contains("court order", Element(await WorkbenchAsync(copyId), $"person.{report.People[0]}.name").ProtectionNote);
    }

    /// <summary>
    /// Whoever issues the copy may not be able to open the restricted arrest that its preparer decided on. The requester is told all the same
    /// that something was withheld, and the agency that it must ask for a decision; the issuer is told of nothing else (D25).
    /// </summary>
    [Theory]
    [InlineData(ReleaseCopies.Report, NondisclosureAccesses.PermissionOnly, Permissions.RestrictedNondisclosure)]
    [InlineData(ReleaseCopies.BasicInformation, NondisclosureAccesses.AllReaders, Permissions.RestrictedSensitive)]
    public async Task A_copy_says_that_something_was_withheld_when_its_issuer_cannot_open_the_arrest(string kind, string setting, string without)
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NondisclosureReleaseCitation, NondisclosureReleaseCitations.Specific));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NondisclosureAccess, setting));
        // The arrested person is on no entry of the report, so nothing but the arrest is withheld.
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var arrestId = await ArrestAsync(report, Adult, "AR-26-ND20");
        if (without == Permissions.RestrictedSensitive)
            await MarkAsync(RestrictableRecordTypes.Arrest, arrestId, RecordRestrictions.Sensitive);
        await RestrictFromPublicAsync(CourtOrders.ArrestRecord, arrestId);
        var copyId = await CopyAsync(report, kind);
        await DecideAllAsync(copyId);
        var prepared = await WorkbenchAsync(copyId);
        Assert.False(prepared.WithholdsUnseen);
        AssertWithheldWhole(Of(prepared, "arrest."), 4);

        ActWith(new HashSet<string>(Clerk.Except([without])));
        ActAs(UserB, AgencyA);
        var copy = await WorkbenchAsync(copyId);
        Assert.Empty(Of(copy, "arrest."));
        Assert.True(copy.WithholdsUnseen);
        Assert.Contains(GetReleaseCopyHandler.UnseenNotice, copy.Warnings);
        var shown = JsonSerializer.Serialize(copy);
        foreach (var never in new[] { "court order", "disclos", "552.142", arrestId.ToString() })
            Assert.DoesNotContain(never, shown, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(1, (await IssueAsync(copyId)).Withheld);

        var text = await IssuedTextAsync(copyId);
        Assert.Contains("Information confidential by law was withheld (Gov't Code 552.101).", text);
        foreach (var never in new[] { "Nothing was withheld", "552.142", "Arrestedson" })
            Assert.DoesNotContain(never, text, StringComparison.OrdinalIgnoreCase);
        await using var db = CreateDb();
        Assert.True((await db.ReleaseCopies.SingleAsync(c => c.Id == copyId)).WithholdsUnderRuling);
    }

    /// <summary>An arrest that was made on the report and taken off it since is no part of a copy: with it under an order, nothing of the report is withheld.</summary>
    [Fact]
    public async Task A_copy_withholds_nothing_for_a_restricted_arrest_that_was_taken_off_the_report()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        var arrestId = await ArrestAsync(report, Adult, "AR-26-ND23");
        await using (var db = CreateDb())
            await db.Arrests.Where(a => a.Id == arrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.PrimaryIncidentId, report.IncidentId));
        await Send(new UnlinkArrestFromIncidentCommand(arrestId, report.IncidentId));
        await RestrictFromPublicAsync(CourtOrders.ArrestRecord, arrestId);
        var copyId = await CopyAsync(report);
        await DecideAllAsync(copyId);
        Assert.False((await WorkbenchAsync(copyId)).WithholdsUnseen);

        ActAs(UserB, AgencyA);
        Assert.Equal(0, (await IssueAsync(copyId)).Withheld);

        Assert.Contains("Nothing was withheld from this copy.", await IssuedTextAsync(copyId));
        await using var read = CreateDb();
        Assert.False((await read.ReleaseCopies.SingleAsync(c => c.Id == copyId)).WithholdsUnderRuling);
    }

    /// <summary>
    /// The arrest is on a second report, which the order does not name. It is still the arrest that the first report's copy withholds, so
    /// the second report's does too, with its person; somebody else's arrest on both reports is as public as it was.
    /// </summary>
    [Fact]
    public async Task An_arrest_on_a_report_under_an_order_is_withheld_on_the_copy_of_every_report_it_is_on()
    {
        var (first, theirs) = await RestrictedReportAsync("AR-26-ND21");
        var another = await ArrestAsync(first, Adult, "AR-26-ND22", "Bystandera", "Kim");
        var second = await ReportAsync(("Complainantb", "Noor", Adult, "ReportingParty"));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, second.IncidentId, "Original", "Dale Petitionerson and Kim Bystandera were there."));
        await using (var db = CreateDb())
        {
            foreach (var arrestId in new[] { theirs, another })
                db.Add(new IncidentArrestLink(JurisdictionId, second.IncidentId, arrestId, UserA));
            await db.SaveChangesAsync();
        }

        var copyId = await CopyAsync(second);
        var copy = await WorkbenchAsync(copyId);

        AssertWithheldWhole(Of(copy, $"arrest.{theirs}."), 4);
        Assert.Equal("Bystandera, Kim", Element(copy, $"arrest.{another}.person").Value);
        var narrative = Assert.Single(Of(copy, "narrative."));
        Assert.Equal(["Dale Petitionerson"], narrative.MandatorySpans.Select(s => narrative.Value!.Substring(s.Start, s.Length)));
        Assert.Contains("court order", Element(copy, $"arrest.{theirs}.person").ProtectionNote);

        // A preparer who can open the arrest and not the report under the order is told nothing of it (D25).
        await MarkAsync(RestrictableRecordTypes.Incident, first.IncidentId, RecordRestrictions.Sensitive);
        ActWith(new HashSet<string>(Clerk.Except([Permissions.RestrictedSensitive])));
        ActAs(UserB, AgencyA);
        copy = await WorkbenchAsync(copyId);
        AssertWithheldWhole(Of(copy, $"arrest.{theirs}."), 4);
        Assert.DoesNotContain("court order", JsonSerializer.Serialize(copy), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Withheld for another reason before the order came: the copy is not issued until the order's own is recorded.</summary>
    [Fact]
    public async Task A_copy_decided_before_the_order_is_decided_again()
    {
        var report = await ReportAsync(("Petitionerson", "Dale", YearsAgo(9), "Victim"));
        var copyId = await CopyAsync(report);
        await DecideAllAsync(copyId);
        await RestrictFromPublicAsync(CourtOrders.IncidentRecord, report.IncidentId, await NameOfAsync(report.People[0]));

        var name = Element(await WorkbenchAsync(copyId), $"person.{report.People[0]}.name");
        Assert.Equal((nameof(ReleaseProtection.Withheld), true), (name.Protection, name.ProtectionPending));
        ActAs(UserB, AgencyA);
        Assert.StartsWith("release.", (await Assert.ThrowsAsync<DomainException>(() => IssueAsync(copyId))).Code);
    }
}
