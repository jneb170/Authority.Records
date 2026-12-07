using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;
using Modules.Records.Application.Narratives.Queries.GetNarrativeById;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Printing;

/// <summary>
/// A pseudonym's withdrawal moves the versions of the report and its narratives (roadmap 1.27 PR 3; the owner's ruling of
/// 7 December 2026 on #569, question 3): a form a user without <c>records.pseudonym</c> loaded while it was in force holds
/// text screened by it, and once withdrawn, a save of that copy is refused as stale rather than replacing the record's text.
/// </summary>
public sealed class PseudonymWithdrawalTests : MasterIndexHarness
{
    private static readonly DateTime Adult = new(1980, 6, 1);
    private const string Described = "Zeta: Alma Pseudovictim reported that Dale Suspectson followed her; call 512-555-0147.";
    private const string Written = "Alma Pseudovictim said Dale Suspectson followed her.";

    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Permissions.Agency.Where(p => p != Permissions.RecordsPseudonym).ToHashSet();

    public PseudonymWithdrawalTests() => ActWith(Holder);

    private sealed record Report(Guid IncidentId, Guid PseudonymId, Guid NarrativeId, Guid ArrestNarrativeId);

    private async Task<Report> ReportAsync()
    {
        var incidentId = await CreateIncidentAsync(number: $"26-PWD{Random.Shared.Next(10000, 99999)}");
        var victim = await CreateNameAsync("Pseudovictim", "Alma", Adult, phone: "512-555-0147");
        var suspect = await CreateNameAsync("Suspectson", "Dale", Adult);
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, suspect,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        var pseudonymId = await Send(new RecordVictimPseudonymCommand(involvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Statement of Pseudovictim", Written));

        long recordNumber;
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            db.Entry(incident).Property(nameof(Incident.Description)).CurrentValue = Described;
            db.Entry(incident).Property(nameof(Incident.OccurredOn)).CurrentValue = DateTime.UtcNow.AddDays(-5);
            await db.SaveChangesAsync();
            recordNumber = incident.RecordNumber;
        }
        await Send(new RebuildReadModelsCommand());
        // A dual arrest of the victim linked to the report: its narrative is shown under the report's pseudonyms.
        await Send(new CreateArrestCommand(suspect, DateTime.UtcNow.Date.AddDays(-1).AddHours(9), [recordNumber], "AR-26-PWD1"));
        Guid arrestId;
        await using (var db = CreateDb())
            arrestId = await db.Arrests.Where(a => a.NameId == suspect).Select(a => a.Id).SingleAsync();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrestId, "Arrest", Written));

        await using (var db = CreateDb())
        {
            var narratives = await db.NarrativeLinks.Where(l => l.OwnerId == incidentId || l.OwnerId == arrestId)
                .Select(l => new { l.OwnerId, l.NarrativeId }).ToListAsync();
            return new Report(incidentId, pseudonymId,
                narratives.Single(n => n.OwnerId == incidentId).NarrativeId, narratives.Single(n => n.OwnerId == arrestId).NarrativeId);
        }
    }

    private async Task<string> StoredDescriptionAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.Description).SingleAsync();
    }

    private async Task<string> StoredNarrativeAsync(Guid narrativeId)
    {
        await using var db = CreateDb();
        return await db.Narratives.Where(n => n.Id == narrativeId).Select(n => n.Content).SingleAsync();
    }

    /// <summary>A holder withdraws the pseudonym; the harness then acts as before.</summary>
    private async Task WithdrawAsync(Report report)
    {
        var (_, _, held) = Acting;
        ActWith(Holder);
        await Send(new WithdrawVictimPseudonymCommand(report.PseudonymId, null, "Recorded in error."));
        ActWith(held);
    }

    [Fact]
    public async Task A_screened_description_loaded_before_the_withdrawal_is_refused_as_stale()
    {
        var report = await ReportAsync();
        ActWith(NonHolder);
        var shown = (await Send(new GetIncidentByIdQuery(report.IncidentId)))!;
        Assert.True(shown.DescriptionWithheld);
        await Send(new AcquireIncidentLockCommand(report.IncidentId));

        await WithdrawAsync(report);

        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new SaveIncidentPageCommand(
            report.IncidentId, shown.Details, shown.LocationId, shown.OccurredOn, ExpectedVersion: shown.Version)));
        await Send(new ReleaseIncidentLockCommand(report.IncidentId));
        Assert.Equal(Described, await StoredDescriptionAsync(report.IncidentId));

        // Read again, the record shows its text in full and saves as usual.
        var reread = (await Send(new GetIncidentByIdQuery(report.IncidentId)))!;
        Assert.Equal(Described, reread.Details.Description);
        Assert.NotEqual(shown.Version, reread.Version);
        await Send(new AcquireIncidentLockCommand(report.IncidentId));
        await Send(new SaveIncidentPageCommand(report.IncidentId, reread.Details, reread.LocationId, reread.OccurredOn,
            ExpectedVersion: reread.Version));
        await Send(new ReleaseIncidentLockCommand(report.IncidentId));
        Assert.Equal(Described, await StoredDescriptionAsync(report.IncidentId));
    }

    [Fact]
    public async Task A_screened_narrative_on_the_report_or_a_linked_arrest_loaded_before_the_withdrawal_is_refused_as_stale()
    {
        var report = await ReportAsync();
        ActWith(NonHolder);
        var onReport = (await Send(new GetNarrativeByIdQuery(report.NarrativeId)))!;
        var onArrest = (await Send(new GetNarrativeByIdQuery(report.ArrestNarrativeId)))!;
        Assert.True(onReport.TextWithheld);
        Assert.True(onArrest.TextWithheld);
        await Send(new AcquireNarrativeLockCommand(report.NarrativeId));
        await Send(new AcquireNarrativeLockCommand(report.ArrestNarrativeId));

        await WithdrawAsync(report);

        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new UpdateNarrativeContentCommand(
            report.NarrativeId, onReport.Title, onReport.Content, onReport.Version)));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new UpdateNarrativeContentCommand(
            report.ArrestNarrativeId, onArrest.Title, onArrest.Content, onArrest.Version)));
        Assert.Equal(Written, await StoredNarrativeAsync(report.NarrativeId));
        Assert.Equal(Written, await StoredNarrativeAsync(report.ArrestNarrativeId));
    }

    [Fact]
    public async Task A_pseudonym_is_withdrawn_from_a_report_waiting_for_review_without_its_user_becoming_an_author()
    {
        var report = await ReportAsync();
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == report.IncidentId)
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.ReviewStatus, ReviewStatuses.Pending));
        ActAs(UserB, AgencyA);

        await WithdrawAsync(report);

        await using var check = CreateDb();
        Assert.NotNull((await check.VictimPseudonyms.SingleAsync(p => p.Id == report.PseudonymId)).WithdrawnAtUtc);
        Assert.False(await check.IncidentContributors.AnyAsync(c => c.IncidentId == report.IncidentId && c.UserId == UserB));
    }
}
