using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Incidents.Review.Supplements;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Release;

/// <summary>
/// A supplement's review standing on a release copy (post-MVP item 3, PR 2): one still in its own review is labelled
/// "(not approved)" where the copy gives it, but listed by its plain label where the clerk withheld it, so the copy says
/// nothing about a record the requester does not get; and the label is not part of what a clerk's decision rests on, so a
/// supplement approved after the decisions leaves them standing.
/// </summary>
public sealed partial class ReleaseCopyFlowTests
{
    [Fact]
    public async Task A_supplement_in_review_is_labelled_so_only_where_the_copy_gives_it_and_its_approval_leaves_the_decisions_standing()
    {
        var report = await ReportAsync(("Complainanta", "Rhea", Adult, "ReportingParty"));
        await using (var db = CreateDb())
        {
            await db.AgencyConfigurations.Where(c => c.AgencyId == AgencyA && c.Key == ConfigurationKeys.ReportApprovalRequired).ExecuteDeleteAsync();
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.Supplement));
            await db.SaveChangesAsync();
        }
        var withheld = await SupplementAsync(report.IncidentId, "Informant contact", "Met the informant behind the store.");
        var approvedLater = await SupplementAsync(report.IncidentId, "Witness callback", "The witness confirmed the time.");
        var waiting = await SupplementAsync(report.IncidentId, "Store video", "Asked the manager to keep the video.");

        var copyId = await CopyAsync(report);
        var copy = await WorkbenchAsync(copyId);
        Assert.Equal(
            ["Supplement 1 (not approved)", "Supplement 2 (not approved)", "Supplement 3 (not approved)"],
            new[] { withheld, approvedLater, waiting }.Select(id => Element(copy, $"narrative.{id}").Label));
        await DecideAllAsync(copyId, ($"narrative.{withheld}", ReleaseReasons.TexasLawEnforcementInterference));

        // Approved after the clerk decided: its label changes, the decision on it stands, and the copy is issued.
        var reviewId = await Send(new SubmitSupplementForReviewCommand(report.IncidentId, approvedLater));
        ActAs(UserB, AgencyA);
        await Send(new ApproveSupplementCommand(report.IncidentId, approvedLater, reviewId));
        Assert.Equal("Supplement 2", Element(await WorkbenchAsync(copyId), $"narrative.{approvedLater}").Label);
        await IssueAsync(copyId);

        var text = await IssuedTextAsync(copyId);
        Assert.Contains("Supplement 3 (not approved)", text);
        Assert.Contains("Supplement 2", text);
        Assert.Contains("Supplement 1", text);
        Assert.DoesNotContain("Supplement 1 (not approved)", text);
        Assert.DoesNotContain("Supplement 2 (not approved)", text);
        Assert.DoesNotContain("informant", text);
    }

    private async Task<Guid> SupplementAsync(Guid incidentId, string title, string text)
    {
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, title, text, AsSupplement: true));
        await using var db = CreateDb();
        return await db.NarrativeLinks.AsNoTracking()
            .Where(l => l.OwnerId == incidentId && l.IsSupplement)
            .Join(db.Narratives.AsNoTracking().Where(n => n.Title == title), l => l.NarrativeId, n => n.Id, (l, n) => n.Id)
            .SingleAsync();
    }
}
