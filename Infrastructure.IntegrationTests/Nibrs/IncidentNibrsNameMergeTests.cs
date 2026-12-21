using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// A name merge moves the incident NIBRS victims and offenders linked to the retired name, in
/// every agency, and an unmerge moves them back. A segment stays when the incident already lists
/// the survivor as a victim, or as an offender.
/// </summary>
public sealed class IncidentNibrsNameMergeTests : MasterIndexHarness
{
    private static readonly DateTime Dob = new(1985, 3, 7);

    private static IncidentOffenseDetails Assault => new()
    {
        AttemptedCompleted = "C",
        OffenderSuspectedOfUsing = ["A"],
        BiasMotivations = ["88"],
        LocationType = "20",
        Weapons = [new NibrsWeapon("40")],
    };

    /// <summary>A draft incident of the acting agency with a 13B offense.</summary>
    private async Task<Guid> IncidentWithOffenseAsync()
    {
        var incidentId = await CreateIncidentAsync(open: false);
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "13B", Assault));
        return incidentId;
    }

    private Task<Guid> AddVictimAsync(Guid incidentId, Guid nameId) =>
        Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails
        {
            VictimType = "I",
            NameId = nameId,
            OffenseCodes = ["13B"],
        }));

    private Task<Guid> AddOffenderAsync(Guid incidentId, Guid nameId) =>
        Send(new SaveIncidentOffenderCommand(incidentId, null, new IncidentOffenderDetails { NameId = nameId }));

    private Task<MergeNamesResult> MergeAsync(Guid survivor, Guid retired) =>
        Send(new MergeNamesCommand(survivor, retired, [], "Same person: fingerprints match"));

    private async Task<(Guid? Victim, Guid? Offender)> NameIdsAsync(Guid incidentId, Guid victimId, Guid offenderId)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.IgnoreQueryFilters([QueryFilterNames.Agency]).SingleAsync(i => i.Id == incidentId);
        return (incident.Victims.SingleOrDefault(v => v.Id == victimId)?.NameId,
                incident.Offenders.SingleOrDefault(o => o.Id == offenderId)?.NameId);
    }

    [Fact]
    public async Task Merge_moves_victims_and_offenders_in_every_agency_and_unmerge_moves_them_back()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Karter", "Marcus", Dob);

        var ours = await IncidentWithOffenseAsync();
        var ourVictim = await AddVictimAsync(ours, retired);
        var ourOffender = await AddOffenderAsync(ours, retired);

        ActAs(UserB, AgencyB);
        var theirs = await IncidentWithOffenseAsync();
        var theirVictim = await AddVictimAsync(theirs, retired);
        ActAs(UserA, AgencyA);

        var merged = await MergeAsync(survivor, retired);

        // All three move; agency B's victim is not counted for agency A's reviewer (roadmap 1.3, D35).
        Assert.Equal(2, merged.ReportLinksMoved);
        Assert.Equal(0, merged.InvolvementsLeft);
        Assert.Equal((survivor, survivor), await NameIdsAsync(ours, ourVictim, ourOffender));
        Assert.Equal(survivor, (await NameIdsAsync(theirs, theirVictim, Guid.Empty)).Victim);

        await using (var db = CreateDb())
        {
            var events = await db.OutboxMessages
                .Where(m => m.Type.Contains(nameof(NameLinkMovedDomainEvent)))
                .Select(m => m.Content)
                .ToListAsync();
            Assert.Contains(events, c => c.Contains(NameLinkRecordTypes.IncidentVictim) && c.Contains(theirVictim.ToString()));
            Assert.Contains(events, c => c.Contains(NameLinkRecordTypes.IncidentOffender) && c.Contains(ourOffender.ToString()));
        }

        var unmerged = await Send(new UnmergeNameCommand(merged.MergeId, "Different people after all"));

        Assert.Equal(0, unmerged.ItemsKept);
        Assert.Equal(2, unmerged.ItemsMovedBack); // agency B's victim moves back too, uncounted for agency A (D35)
        Assert.Equal((retired, retired), await NameIdsAsync(ours, ourVictim, ourOffender));
        Assert.Equal(retired, (await NameIdsAsync(theirs, theirVictim, Guid.Empty)).Victim);
    }

    [Fact]
    public async Task Merging_two_organizations_moves_a_business_victim_and_unmerge_moves_it_back()
    {
        // Roadmap 1.13 PR 6, D17: the merge's move works on the link, whatever kind of name it is.
        var survivor = await CreateNameAsync("Walmart Neighborhood Market", null, nameType: NameTypes.Business);
        var retired = await CreateNameAsync("Wal-Mart Neighborhood Mkt", null, nameType: NameTypes.Business);

        var incidentId = await CreateIncidentAsync(open: false);
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "23C", new IncidentOffenseDetails
        {
            AttemptedCompleted = "C", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"], LocationType = "12",
        }));
        var victimId = await Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails
        {
            VictimType = "B", NameId = retired, OffenseCodes = ["23C"],
        }));

        var merged = await MergeAsync(survivor, retired);

        Assert.Equal(1, merged.ReportLinksMoved);
        Assert.Equal(survivor, (await NameIdsAsync(incidentId, victimId, Guid.Empty)).Victim);

        await Send(new UnmergeNameCommand(merged.MergeId, "Two different stores"));

        Assert.Equal(retired, (await NameIdsAsync(incidentId, victimId, Guid.Empty)).Victim);

        // Both stores on the incident: the merge leaves one victim on the retired store, flagged as the same organization.
        var both = await Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails
        {
            VictimType = "B", NameId = survivor, OffenseCodes = ["23C"],
        }));
        await MergeAsync(survivor, retired);
        var finding = Assert.Single((await Send(new GetIncidentNibrsQuery(incidentId))).Findings, f => f.ErrorNumber == string.Empty);
        Assert.Equal((Guid?)victimId, finding.ItemId);
        Assert.Contains($"is the same organization", finding.Message);
        Assert.Contains("link it to the right organization", finding.Message);
        Assert.Equal(survivor, (await NameIdsAsync(incidentId, both, Guid.Empty)).Victim);
    }

    [Fact]
    public async Task Merge_leaves_a_victim_when_the_incident_already_lists_the_survivor_as_a_victim()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Carter", "Marcus", Dob);
        var incident = await IncidentWithOffenseAsync();
        await AddVictimAsync(incident, survivor);
        var leftVictim = await AddVictimAsync(incident, retired);
        var movedOffender = await AddOffenderAsync(incident, retired);

        var result = await MergeAsync(survivor, retired);

        Assert.Equal(1, result.ReportLinksMoved);
        Assert.Equal(1, result.InvolvementsLeft);
        Assert.Equal((retired, survivor), await NameIdsAsync(incident, leftVictim, movedOffender));
    }

    [Fact]
    public async Task Unmerge_keeps_a_segment_that_was_relinked_or_removed_since_the_merge()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Karter", "Marcus", Dob);
        var someoneElse = await CreateNameAsync("Jones", "Alan", Dob);
        var incident = await IncidentWithOffenseAsync();
        var victim = await AddVictimAsync(incident, retired);
        var offender = await AddOffenderAsync(incident, retired);

        var merged = await MergeAsync(survivor, retired);
        await Send(new SaveIncidentVictimCommand(incident, victim, new IncidentVictimDetails
        {
            VictimType = "I",
            NameId = someoneElse,
            OffenseCodes = ["13B"],
        }));
        await Send(new RemoveIncidentOffenderCommand(incident, offender));

        var unmerged = await Send(new UnmergeNameCommand(merged.MergeId, "Different people after all"));

        Assert.Equal(2, unmerged.ItemsKept);
        Assert.Equal(someoneElse, (await NameIdsAsync(incident, victim, offender)).Victim);
    }

    [Fact]
    public async Task Merge_does_not_name_another_agencys_incident_that_is_open_for_editing()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Karter", "Marcus", Dob);

        ActAs(UserB, AgencyB);
        var theirs = await IncidentWithOffenseAsync();
        await AddVictimAsync(theirs, retired);
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == theirs);
            incident.AcquireLock(new UserModificationContext(UserB), TimeSpan.FromMinutes(10));
            await db.SaveChangesAsync();
        }
        ActAs(UserA, AgencyA);

        var ex = await Assert.ThrowsAsync<DomainException>(() => MergeAsync(survivor, retired));

        Assert.Equal("record.locked", ex.Code);
        Assert.Contains("another agency", ex.Message);
        await using var check = CreateDb();
        var unchanged = await check.Incidents.IgnoreQueryFilters([QueryFilterNames.Agency]).SingleAsync(i => i.Id == theirs);
        Assert.Equal(retired, Assert.Single(unchanged.Victims).NameId);
    }

    [Fact]
    public async Task Preview_counts_the_agencys_victims_and_offenders()
    {
        var first = await CreateNameAsync("Carter", "Marcus", Dob);
        var second = await CreateNameAsync("Karter", "Marcus", Dob);
        var incident = await IncidentWithOffenseAsync();
        await AddVictimAsync(incident, second);
        await AddOffenderAsync(incident, second);

        ActAs(UserB, AgencyB);
        await AddVictimAsync(await IncidentWithOffenseAsync(), second);
        ActAs(UserA, AgencyA);

        long firstNumber, secondNumber;
        await using (var db = CreateDb())
        {
            firstNumber = await db.Names.Where(n => n.Id == first).Select(n => n.RecordNumber).SingleAsync();
            secondNumber = await db.Names.Where(n => n.Id == second).Select(n => n.RecordNumber).SingleAsync();
        }

        var preview = await Send(new GetNameMergePreviewQuery(firstNumber, secondNumber));

        Assert.NotNull(preview);
        Assert.Equal(0, preview!.First.NibrsSegments);
        Assert.Equal(2, preview.Second.NibrsSegments); // another agency's victim is not counted
    }

    [Fact]
    public async Task A_save_from_a_form_opened_before_the_merge_links_the_survivor_not_the_retired_name()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Karter", "Marcus", Dob);
        var incident = await IncidentWithOffenseAsync(); // a draft: edited without a lock
        var victim = await AddVictimAsync(incident, retired);
        var offender = await AddOffenderAsync(incident, retired);

        await MergeAsync(survivor, retired);

        // The officer's forms still hold the retired name.
        await Send(new SaveIncidentVictimCommand(incident, victim, new IncidentVictimDetails
        {
            VictimType = "I",
            NameId = retired,
            OffenseCodes = ["13B"],
            Age = "40",
        }));
        await Send(new SaveIncidentOffenderCommand(incident, offender, new IncidentOffenderDetails { NameId = retired }));

        Assert.Equal((survivor, survivor), await NameIdsAsync(incident, victim, offender));
    }

    [Fact]
    public async Task A_segment_left_on_the_retired_name_is_flagged_as_the_same_person()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Carter", "Marcus", Dob);
        var incident = await IncidentWithOffenseAsync();
        await AddVictimAsync(incident, survivor);
        var left = await AddVictimAsync(incident, retired);
        Assert.DoesNotContain((await Send(new GetIncidentNibrsQuery(incident))).Findings, f => f.ErrorNumber == string.Empty);

        await MergeAsync(survivor, retired);

        var finding = Assert.Single((await Send(new GetIncidentNibrsQuery(incident))).Findings, f => f.ErrorNumber == string.Empty);
        Assert.Equal((NibrsFindingSeverity.Warning, (Guid?)left, "Victim 002"), (finding.Severity, finding.ItemId, finding.ItemLabel));
        Assert.Contains("Victim 001 is the same person", finding.Message);

        // Saving it again resolves the retired name, so the duplicate is refused rather than kept.
        var ex = await Assert.ThrowsAsync<DomainException>(() => AddVictimAsync(incident, retired));
        Assert.Equal("nibrs.victim.duplicate-name", ex.Code);
    }
}
