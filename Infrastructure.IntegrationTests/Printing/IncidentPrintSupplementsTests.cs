using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Incidents.Review.Supplements;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Picklists.Queries.GetPicklistItems;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// Post-MVP item 3, PR 2 (<c>Documents/specs/supplements-from-the-incident.md</c>): since anyone the agency's
/// SupplementWriting admits writes supplements, on approved and closed reports, the incident print labels each one as a
/// supplement with its writer, its date and where it stands in its own review, and a release copy marks one still waiting
/// for approval, so an unreviewed supplement never reads as part of the approved report.
/// </summary>
public sealed class IncidentPrintSupplementsTests : MasterIndexHarness
{
    private static readonly Guid Reviewer = Guid.NewGuid();

    /// <summary>Writes a supplement on the incident as the current actor; its narrative id.</summary>
    private async Task<Guid> WriteSupplementAsync(Guid incidentId, string title)
    {
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, title, $"{title} text.", AsSupplement: true));
        await using var db = CreateDb();
        return await db.NarrativeLinks.AsNoTracking()
            .Where(l => l.OwnerId == incidentId && l.IsSupplement)
            .Join(db.Narratives.AsNoTracking().Where(n => n.Title == title), l => l.NarrativeId, n => n.Id, (l, n) => n.Id)
            .SingleAsync();
    }

    private async Task SetReviewedTypesAsync(string types)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.RemoveRange(db.AgencyConfigurations.Where(c => c.AgencyId == AgencyA && c.Key == ConfigurationKeys.ReportApprovalRequired));
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.ReportApprovalRequired, types));
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// An open report with four supplements by <see cref="MasterIndexHarness.UserA"/>: approved by <see cref="Reviewer"/>,
    /// waiting for review, returned, and not submitted; then one written once the agency stopped reviewing supplements.
    /// </summary>
    private async Task<Guid> ReportWithSupplementsAsync()
    {
        UserNames[UserA] = "Pat Writer";
        UserNames[Reviewer] = "Sam Reviewer";
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-SUPPRINT"));
        // The product's default, which this harness turns off: incident reports and their supplements are reviewed.
        await SetReviewedTypesAsync(ReportApprovalTypes.Default);

        var approved = await WriteSupplementAsync(incidentId, "Backup officer statement");
        var approvedReview = await Send(new SubmitSupplementForReviewCommand(incidentId, approved));
        var waiting = await WriteSupplementAsync(incidentId, "Witness callback");
        await Send(new SubmitSupplementForReviewCommand(incidentId, waiting));
        var returned = await WriteSupplementAsync(incidentId, "Lab result");
        var returnedReview = await Send(new SubmitSupplementForReviewCommand(incidentId, returned));
        await WriteSupplementAsync(incidentId, "Mailed statement");

        ActAs(Reviewer, AgencyA);
        await Send(new ApproveSupplementCommand(incidentId, approved, approvedReview));
        await Send(new ReturnSupplementCommand(incidentId, returned, returnedReview, "Add the lab case number."));

        ActAs(UserA, AgencyA);
        await SetReviewedTypesAsync(ReportApprovalTypes.Incident);
        await WriteSupplementAsync(incidentId, "Records note");
        return incidentId;
    }

    [Fact]
    public async Task Each_supplement_is_printed_with_its_writer_its_date_and_where_it_stands_in_review()
    {
        var incidentId = await ReportWithSupplementsAsync();

        var report = await Send(new PrintIncidentReportCommand(incidentId, Sections: [PrintSections.Narratives]));

        var texts = report.Sections.Single(s => s.Code == PrintSections.Narratives).Blocks.OfType<ReportText>()
            .ToDictionary(t => t.Heading, t => t.Meta!);
        Assert.Equal(5, texts.Count);
        Assert.All(texts, t => Assert.StartsWith("Written by Pat Writer, ", t.Value));
        Assert.Matches("^Written by Pat Writer, .+; approved by Sam Reviewer, .+$", texts["Supplement: Backup officer statement"]);
        Assert.EndsWith("; waiting for supervisor review, not approved", texts["Supplement: Witness callback"]);
        Assert.EndsWith("; returned by the reviewer, not approved", texts["Supplement: Lab result"]);
        Assert.EndsWith("; not submitted for supervisor review, not approved", texts["Supplement: Mailed statement"]);
        // Written while the agency reviewed no supplements: no review to speak of.
        Assert.DoesNotContain(";", texts["Supplement: Records note"]);
    }

    [Fact]
    public async Task A_release_copy_marks_each_supplement_still_waiting_for_approval()
    {
        var incidentId = await ReportWithSupplementsAsync();

        using var scope = Provider.CreateScope();
        var build = await scope.ServiceProvider.GetRequiredService<IncidentReleaseBuilder>().BuildAsync(incidentId, CancellationToken.None);

        var labels = build.Elements.Where(e => e.Key.StartsWith("narrative.", StringComparison.Ordinal))
            .Select(e => (e.Label, Title: e.Value!.Split('\n')[0])).ToList();
        Assert.Equal(
            [
                ("Supplement 1", "Backup officer statement"),
                ("Supplement 2 (not approved)", "Witness callback"),
                ("Supplement 3 (not approved)", "Lab result"),
                ("Supplement 4 (not approved)", "Mailed statement"),
                ("Supplement 5", "Records note"),
            ],
            labels);
    }

    /// <summary>
    /// Post-MVP item 12: on the print the kind takes the place of the word "Narrative", after "Supplement" for a supplement, and a
    /// narrative with no kind is headed as it always was. A release copy numbers the narratives as before and names no kind.
    /// </summary>
    [Fact]
    public async Task A_print_heads_each_narrative_with_its_kind_and_a_release_copy_stays_as_it_was()
    {
        var kinds = (await Send(new GetPicklistItemsQuery(PicklistTypes.NarrativeKind))).ToDictionary(i => i.Value, i => i.Id);
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-KINDPRINT"));
        await SetReviewedTypesAsync(ReportApprovalTypes.Incident);
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Initial report", "Text.", KindId: kinds[NarrativeKinds.Report]));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Canvass", "Text."));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Callback", "Text.", AsSupplement: true, KindId: kinds[NarrativeKinds.FollowUp]));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Records note", "Text.", AsSupplement: true));

        var report = await Send(new PrintIncidentReportCommand(incidentId, Sections: [PrintSections.Narratives]));

        Assert.Equal(
            ["Report: Initial report", "Narrative: Canvass", "Supplement, Follow-up: Callback", "Supplement: Records note"],
            report.Sections.Single(s => s.Code == PrintSections.Narratives).Blocks.OfType<ReportText>().Select(t => t.Heading));

        using var scope = Provider.CreateScope();
        var build = await scope.ServiceProvider.GetRequiredService<IncidentReleaseBuilder>().BuildAsync(incidentId, CancellationToken.None);
        var narratives = build.Elements.Where(e => e.Key.StartsWith("narrative.", StringComparison.Ordinal)).ToList();
        Assert.Equal(["Narrative 1", "Narrative 2", "Supplement 1", "Supplement 2"], narratives.Select(e => e.Label));
        Assert.Equal(["Initial report", "Canvass", "Callback", "Records note"], narratives.Select(e => e.Value!.Split('\n')[0]));
        Assert.All(narratives, e => Assert.DoesNotContain("Follow-up", e.Label + e.Value));

        // The same report with no kind on any narrative gives the same copy, element for element.
        await using (var db = CreateDb())
        {
            await db.Narratives.ExecuteUpdateAsync(u => u.SetProperty(n => n.KindId, (Guid?)null));
            await db.NarrativeReadModels.ExecuteUpdateAsync(u => u.SetProperty(n => n.KindId, (Guid?)null));
        }
        using var again = Provider.CreateScope();
        var without = await again.ServiceProvider.GetRequiredService<IncidentReleaseBuilder>().BuildAsync(incidentId, CancellationToken.None);
        Assert.Equal(
            build.Elements.Select(e => (e.Key, e.Section, e.Label, e.Value)),
            without.Elements.Select(e => (e.Key, e.Section, e.Label, e.Value)));
    }
}
