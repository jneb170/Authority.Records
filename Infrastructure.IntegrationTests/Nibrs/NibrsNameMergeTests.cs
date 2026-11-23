using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// NIBRS victims and offenders follow the Master Name Index: a merge moves their links to the
/// surviving name, an unmerge moves them back, a reviewer can relink one, and saving a victim or
/// offender with a retired name links the survivor.
/// </summary>
public sealed class NibrsNameMergeTests : MasterIndexHarness
{
    private static readonly DateTime Dob = new(1985, 3, 7);

    private static IncidentOffenseDetails Assault => new()
    {
        AttemptedCompleted = "C",
        OffenderSuspectedOfUsing = ["N"],
        BiasMotivations = ["88"],
        LocationType = "20",
        Weapons = [new NibrsWeapon("40")],
    };

    /// <summary>A draft incident with a 13B offense.</summary>
    private async Task<Guid> IncidentAsync()
    {
        var incidentId = await CreateIncidentAsync(open: false);
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "13B", Assault));
        return incidentId;
    }

    private Task<Guid> VictimAsync(Guid incidentId, Guid nameId) =>
        Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails
        {
            VictimType = NibrsCodes.VictimIndividual,
            NameId = nameId,
            OffenseCodes = ["13B"],
        }));

    private Task<Guid> OffenderAsync(Guid incidentId, Guid nameId) =>
        Send(new SaveIncidentOffenderCommand(incidentId, null, new IncidentOffenderDetails { NameId = nameId }));

    private async Task<(Guid? Victim, Guid? Offender)> LinksAsync(Guid victimId, Guid offenderId)
    {
        await using var db = CreateDb();
        var victim = await db.Incidents.AsNoTracking().SelectMany(i => i.Victims).Where(v => v.Id == victimId).Select(v => v.NameId).SingleAsync();
        var offender = await db.Incidents.AsNoTracking().SelectMany(i => i.Offenders).Where(o => o.Id == offenderId).Select(o => o.NameId).SingleAsync();
        return (victim, offender);
    }

    private async Task<long> NumberOf(Guid nameId)
    {
        await using var db = CreateDb();
        return await db.Names.Where(n => n.Id == nameId).Select(n => n.RecordNumber).SingleAsync();
    }

    private Task<MergeNamesResult> MergeAsync(Guid survivor, Guid retired) =>
        Send(new MergeNamesCommand(survivor, retired, [], "Same person: fingerprints match"));

    [Fact]
    public async Task Merge_moves_victims_and_offenders_to_the_survivor_and_unmerge_moves_them_back()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Karter", "Marcus", Dob);
        var other = await CreateNameAsync("Lopez", "Ana", new DateTime(1990, 1, 1));

        var robbery = await IncidentAsync();
        var victimId = await VictimAsync(robbery, retired);
        var assault = await IncidentAsync();
        var offenderId = await OffenderAsync(assault, retired);
        await VictimAsync(assault, other);

        var preview = await Send(new GetNameMergePreviewQuery(await NumberOf(survivor), await NumberOf(retired)));
        Assert.Equal(2, Assert.Single(new[] { preview!.First, preview.Second }, s => s.NameId == retired).NibrsPersons);

        var merged = await MergeAsync(survivor, retired);

        Assert.Equal(2, merged.ReportLinksMoved);
        Assert.Equal(0, merged.NibrsLinksLeft);
        Assert.Equal((survivor, survivor), await LinksAsync(victimId, offenderId));

        var links = await Send(new GetNameLinksQuery(survivor));
        Assert.Contains(links, l => l.RecordType == NameLinkRecordTypes.IncidentVictim && l.RecordId == victimId && l.Description.StartsWith("NIBRS victim 001"));
        Assert.Contains(links, l => l.RecordType == NameLinkRecordTypes.IncidentOffender && l.RecordId == offenderId && l.Description.StartsWith("NIBRS offender 01"));

        await using (var db = CreateDb())
        {
            var audit = await db.AuditLogReadModels.Where(a => a.AggregateId == robbery && a.ActionType == "NameLinkMoved").ToListAsync();
            Assert.Single(audit);
        }

        var unmerged = await Send(new UnmergeNameCommand(merged.MergeId, "Different people after all"));

        Assert.Equal(0, unmerged.ItemsKept);
        Assert.Equal((retired, retired), await LinksAsync(victimId, offenderId));
    }

    [Fact]
    public async Task Merge_leaves_a_victim_on_the_retired_name_when_the_incident_already_has_the_survivor()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Karter", "Marcus", Dob);

        var incidentId = await IncidentAsync();
        await VictimAsync(incidentId, survivor);
        var duplicate = await VictimAsync(incidentId, retired);
        var offenderId = await OffenderAsync(incidentId, retired);

        var merged = await MergeAsync(survivor, retired);

        Assert.Equal(1, merged.NibrsLinksLeft);
        Assert.Equal(1, merged.ReportLinksMoved);
        Assert.Equal((retired, survivor), await LinksAsync(duplicate, offenderId));
    }

    [Fact]
    public async Task Unmerge_keeps_an_offender_relinked_since_the_merge()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Karter", "Marcus", Dob);
        var third = await CreateNameAsync("Lopez", "Ana", new DateTime(1990, 1, 1));

        var incidentId = await IncidentAsync();
        var victimId = await VictimAsync(incidentId, third);
        var offenderId = await OffenderAsync(incidentId, retired);
        var merged = await MergeAsync(survivor, retired);
        var otherIncident = await IncidentAsync();
        var otherOffender = await OffenderAsync(otherIncident, survivor);

        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.IncidentOffender, offenderId, survivor, third, "Wrong person chosen"));
        var unmerged = await Send(new UnmergeNameCommand(merged.MergeId, "Different people after all"));

        Assert.Equal(1, unmerged.ItemsKept);
        Assert.Equal((third, third), await LinksAsync(victimId, offenderId));
        await using var db = CreateDb();
        Assert.Equal(survivor, await db.Incidents.AsNoTracking().SelectMany(i => i.Offenders).Where(o => o.Id == otherOffender).Select(o => o.NameId).SingleAsync());
    }

    [Fact]
    public async Task Relink_moves_a_victim_and_keeps_its_reported_descriptors()
    {
        var wrong = await CreateNameAsync("Carter", "Marcus", Dob);
        var right = await CreateNameAsync("Carter", "Mark", new DateTime(1990, 1, 1));

        var incidentId = await IncidentAsync();
        var victimId = await Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails
        {
            VictimType = NibrsCodes.VictimIndividual,
            NameId = wrong,
            OffenseCodes = ["13B"],
            Sex = "M",
        }));

        await Send(new RelinkNameRecordCommand(NameLinkRecordTypes.IncidentVictim, victimId, wrong, right, "Wrong Carter chosen"));

        await using var db = CreateDb();
        var victim = await db.Incidents.AsNoTracking().SelectMany(i => i.Victims).SingleAsync(v => v.Id == victimId);
        Assert.Equal(right, victim.NameId);
        Assert.Equal("M", victim.Sex);
    }

    [Fact]
    public async Task Relink_refuses_a_victim_when_the_incident_already_has_the_target()
    {
        var first = await CreateNameAsync("Carter", "Marcus", Dob);
        var second = await CreateNameAsync("Carter", "Mark", new DateTime(1990, 1, 1));

        var incidentId = await IncidentAsync();
        var victimId = await VictimAsync(incidentId, first);
        await VictimAsync(incidentId, second);

        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RelinkNameRecordCommand(NameLinkRecordTypes.IncidentVictim, victimId, first, second, "Wrong person")));
        Assert.Equal("name.link.duplicate", refused.Code);
    }

    [Fact]
    public async Task Saving_a_victim_or_offender_with_a_retired_name_links_the_survivor()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Karter", "Marcus", Dob);
        await MergeAsync(survivor, retired);

        var incidentId = await IncidentAsync();
        var victimId = await VictimAsync(incidentId, retired);
        var offenderId = await OffenderAsync(await IncidentAsync(), retired);

        Assert.Equal((survivor, survivor), await LinksAsync(victimId, offenderId));
    }
}
