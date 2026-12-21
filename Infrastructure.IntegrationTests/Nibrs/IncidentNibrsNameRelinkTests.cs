using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// A reviewer sees the agency's NIBRS victims and offenders in a name's Linked Records and can
/// move one to another person when the wrong person was chosen. A victim or offender form opened
/// before the move can't quietly put the wrong person back.
/// </summary>
public sealed class IncidentNibrsNameRelinkTests : MasterIndexHarness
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

    private async Task<Guid> IncidentWithOffenseAsync()
    {
        var incidentId = await CreateIncidentAsync(open: false);
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "13B", Assault));
        return incidentId;
    }

    private Task<Guid> AddVictimAsync(Guid incidentId, Guid nameId, string? sex = null) =>
        Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails
        {
            VictimType = "I",
            NameId = nameId,
            OffenseCodes = ["13B"],
            Sex = sex,
        }));

    private Task<Guid> AddOffenderAsync(Guid incidentId, Guid nameId) =>
        Send(new SaveIncidentOffenderCommand(incidentId, null, new IncidentOffenderDetails { NameId = nameId }));

    private Task<RelinkNameRecordResult> RelinkAsync(string recordType, Guid recordId, Guid from, Guid to) =>
        Send(new RelinkNameRecordCommand(recordType, recordId, from, to, "Wrong person chosen"));

    private async Task<(Guid? Victim, Guid? Offender)> NameIdsAsync(Guid incidentId, Guid victimId, Guid offenderId)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.IgnoreQueryFilters([QueryFilterNames.Agency]).SingleAsync(i => i.Id == incidentId);
        return (incident.Victims.SingleOrDefault(v => v.Id == victimId)?.NameId,
                incident.Offenders.SingleOrDefault(o => o.Id == offenderId)?.NameId);
    }

    [Fact]
    public async Task Linked_records_list_victims_and_offenders_and_a_relink_moves_one_keeping_what_the_officer_entered()
    {
        var wrong = await CreateNameAsync("Carter", "Marcus", Dob);
        var right = await CreateNameAsync("Carter", "Mark", new DateTime(1990, 1, 1));

        var incidentId = await IncidentWithOffenseAsync();
        var victimId = await AddVictimAsync(incidentId, wrong, sex: "M");
        var offenderId = await AddOffenderAsync(incidentId, wrong);

        var links = await Send(new GetNameLinksQuery(wrong));
        Assert.Contains(links, l => l.RecordType == NameLinkRecordTypes.IncidentVictim && l.RecordId == victimId
                                    && l.Description.StartsWith("NIBRS victim 001 on incident"));
        Assert.Contains(links, l => l.RecordType == NameLinkRecordTypes.IncidentOffender && l.RecordId == offenderId
                                    && l.Description.StartsWith("NIBRS offender 01 on incident"));

        var result = await RelinkAsync(NameLinkRecordTypes.IncidentVictim, victimId, wrong, right);

        Assert.Equal((right, wrong), await NameIdsAsync(incidentId, victimId, offenderId));
        Assert.Contains(await Send(new GetNameLinksQuery(right)), l => l.RecordId == victimId);
        Assert.DoesNotContain(await Send(new GetNameLinksQuery(wrong)), l => l.RecordId == victimId);

        await using var db = CreateDb();
        Assert.Equal(right, await db.Names.Where(n => n.RecordNumber == result.ToRecordNumber).Select(n => n.Id).SingleAsync());
        var victim = (await db.Incidents.SingleAsync(i => i.Id == incidentId)).Victims.Single(v => v.Id == victimId);
        Assert.Equal("M", victim.Sex);
        Assert.Single(await db.AuditLogReadModels
            .Where(a => a.AggregateId == incidentId && a.ActionType == "NameLinkMoved")
            .ToListAsync());
    }

    [Fact]
    public async Task Relink_refuses_a_victim_or_offender_when_the_incident_already_has_the_target_there()
    {
        var first = await CreateNameAsync("Carter", "Marcus", Dob);
        var second = await CreateNameAsync("Carter", "Mark", new DateTime(1990, 1, 1));

        var incidentId = await IncidentWithOffenseAsync();
        var victimId = await AddVictimAsync(incidentId, first);
        await AddVictimAsync(incidentId, second);
        var offenderId = await AddOffenderAsync(incidentId, first);
        await AddOffenderAsync(incidentId, second);

        var victimEx = await Assert.ThrowsAsync<DomainException>(() =>
            RelinkAsync(NameLinkRecordTypes.IncidentVictim, victimId, first, second));
        var offenderEx = await Assert.ThrowsAsync<DomainException>(() =>
            RelinkAsync(NameLinkRecordTypes.IncidentOffender, offenderId, first, second));

        Assert.Equal(("name.link.duplicate", "name.link.duplicate"), (victimEx.Code, offenderEx.Code));
        Assert.Equal((first, first), await NameIdsAsync(incidentId, victimId, offenderId));
    }

    [Fact]
    public async Task Relink_does_not_reach_another_agencys_victim()
    {
        var wrong = await CreateNameAsync("Carter", "Marcus", Dob);
        var right = await CreateNameAsync("Carter", "Mark", new DateTime(1990, 1, 1));

        ActAs(UserB, AgencyB);
        var theirs = await IncidentWithOffenseAsync();
        var theirVictim = await AddVictimAsync(theirs, wrong);
        ActAs(UserA, AgencyA);

        Assert.DoesNotContain(await Send(new GetNameLinksQuery(wrong)), l => l.RecordId == theirVictim);
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            RelinkAsync(NameLinkRecordTypes.IncidentVictim, theirVictim, wrong, right));
        Assert.Equal("name.link.not-found", ex.Code);
    }

    [Fact]
    public async Task Unmerge_keeps_an_offender_relinked_since_the_merge()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Karter", "Marcus", Dob);
        var third = await CreateNameAsync("Lopez", "Ana", new DateTime(1990, 1, 1));

        var incidentId = await IncidentWithOffenseAsync();
        var victimId = await AddVictimAsync(incidentId, retired);
        var offenderId = await AddOffenderAsync(incidentId, retired);
        var merged = await Send(new MergeNamesCommand(survivor, retired, [], "Same person: fingerprints match"));
        Assert.Equal((survivor, survivor), await NameIdsAsync(incidentId, victimId, offenderId));

        await RelinkAsync(NameLinkRecordTypes.IncidentOffender, offenderId, survivor, third);
        var unmerged = await Send(new UnmergeNameCommand(merged.MergeId, "Different people after all"));

        Assert.Equal(1, unmerged.ItemsKept);
        Assert.Equal((retired, third), await NameIdsAsync(incidentId, victimId, offenderId));
    }

    [Fact]
    public async Task Relink_refuses_to_link_a_victim_or_offender_to_a_business()
    {
        var person = await CreateNameAsync("Carter", "Marcus", Dob);
        var business = await CreateNameAsync("Acme Corp", null, nameType: NameTypes.Business);

        var incidentId = await IncidentWithOffenseAsync();
        var victimId = await AddVictimAsync(incidentId, person);
        var offenderId = await AddOffenderAsync(incidentId, person);

        var victimEx = await Assert.ThrowsAsync<DomainException>(() =>
            RelinkAsync(NameLinkRecordTypes.IncidentVictim, victimId, person, business));
        var offenderEx = await Assert.ThrowsAsync<DomainException>(() =>
            RelinkAsync(NameLinkRecordTypes.IncidentOffender, offenderId, person, business));

        Assert.Equal(("name.link.person", "name.link.person"), (victimEx.Code, offenderEx.Code));
        Assert.Equal((person, person), await NameIdsAsync(incidentId, victimId, offenderId));
    }

    [Fact]
    public async Task Relink_moves_an_organization_victim_to_another_organization_reading_nothing_and_refuses_a_person()
    {
        // Roadmap 1.13 PR 6, D17.
        var wrong = await CreateNameAsync("Walmart Supercenter", null, nameType: NameTypes.Business);
        var right = await CreateNameAsync("Walmart Neighborhood Market", null, nameType: NameTypes.Business);
        var person = await CreateNameAsync("Carter", "Marcus", Dob);

        var incidentId = await IncidentWithOffenseAsync();
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "23C", new IncidentOffenseDetails
        {
            AttemptedCompleted = "C", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"], LocationType = "12",
        }));
        var victimId = await Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails
        {
            VictimType = "B", NameId = wrong, OffenseCodes = ["23C"],
        }));

        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            RelinkAsync(NameLinkRecordTypes.IncidentVictim, victimId, wrong, person));
        Assert.Equal("name.link.organization", refused.Code);
        Assert.Equal(wrong, (await NameIdsAsync(incidentId, victimId, Guid.Empty)).Victim);

        await RelinkAsync(NameLinkRecordTypes.IncidentVictim, victimId, wrong, right);

        Assert.Equal(right, (await NameIdsAsync(incidentId, victimId, Guid.Empty)).Victim);
        await using (var db = CreateDb())
        {
            var victim = (await db.Incidents.SingleAsync(i => i.Id == incidentId)).Victims.Single(v => v.Id == victimId);
            Assert.Equal((null, null, null, null), (victim.Age, victim.Sex, victim.Race, victim.Ethnicity));
        }

        // Onto an organization the incident already lists: refused, in an organization's words.
        var other = await CreateNameAsync("Target", null, nameType: NameTypes.Business);
        await Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails { VictimType = "B", NameId = other, OffenseCodes = ["23C"] }));
        var twice = await Assert.ThrowsAsync<DomainException>(() => RelinkAsync(NameLinkRecordTypes.IncidentVictim, victimId, right, other));
        Assert.Equal(("name.link.duplicate", "That organization is already a victim on this incident."), (twice.Code, twice.Message));

        // A person victim is not moved to an organization.
        var personVictim = await Send(new SaveIncidentVictimCommand(incidentId, null, new IncidentVictimDetails
        {
            VictimType = "I", NameId = person, OffenseCodes = ["23C"],
        }));
        var toOrganization = await Assert.ThrowsAsync<DomainException>(() =>
            RelinkAsync(NameLinkRecordTypes.IncidentVictim, personVictim, person, wrong));
        Assert.Equal("name.link.person", toOrganization.Code);
        Assert.Equal(person, (await NameIdsAsync(incidentId, personVictim, Guid.Empty)).Victim);
    }

    [Fact]
    public async Task A_victim_or_offender_form_opened_before_a_relink_is_refused_on_save()
    {
        var wrong = await CreateNameAsync("Carter", "Marcus", Dob);
        var right = await CreateNameAsync("Carter", "Mark", new DateTime(1990, 1, 1));

        // A draft incident: officers edit it without a lock, so the relink goes through.
        var incidentId = await IncidentWithOffenseAsync();
        var victimId = await AddVictimAsync(incidentId, wrong);
        var offenderId = await AddOffenderAsync(incidentId, wrong);
        var openVictimForm = new IncidentVictimDetails { VictimType = "I", NameId = wrong, OffenseCodes = ["13B"], Sex = "M" };
        var openOffenderForm = new IncidentOffenderDetails { NameId = wrong, Sex = "M" };

        await RelinkAsync(NameLinkRecordTypes.IncidentVictim, victimId, wrong, right);
        await RelinkAsync(NameLinkRecordTypes.IncidentOffender, offenderId, wrong, right);

        var victimEx = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new SaveIncidentVictimCommand(incidentId, victimId, openVictimForm, OpenedNameId: wrong)));
        var offenderEx = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new SaveIncidentOffenderCommand(incidentId, offenderId, openOffenderForm, OpenedNameId: wrong)));

        Assert.Equal(("nibrs.name.changed", "nibrs.name.changed"), (victimEx.Code, offenderEx.Code));
        Assert.Equal((right, right), await NameIdsAsync(incidentId, victimId, offenderId));

        // A form opened after the relink saves as usual.
        await Send(new SaveIncidentVictimCommand(incidentId, victimId, openVictimForm with { NameId = right }, OpenedNameId: right));
        Assert.Equal((right, right), await NameIdsAsync(incidentId, victimId, offenderId));
    }

    [Fact]
    public async Task A_form_opened_before_a_merge_still_saves_and_an_officer_can_change_the_link_themselves()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Karter", "Marcus", Dob);
        var other = await CreateNameAsync("Lopez", "Ana", new DateTime(1990, 1, 1));

        var incidentId = await IncidentWithOffenseAsync();
        var victimId = await AddVictimAsync(incidentId, retired);
        var offenderId = await AddOffenderAsync(incidentId, retired);
        var openVictimForm = new IncidentVictimDetails { VictimType = "I", NameId = retired, OffenseCodes = ["13B"] };

        await Send(new MergeNamesCommand(survivor, retired, [], "Same person: fingerprints match"));

        // The form carries the retired name; it resolves to the survivor now stored.
        await Send(new SaveIncidentVictimCommand(incidentId, victimId, openVictimForm, OpenedNameId: retired));
        // The officer picks another person on a form opened after the merge.
        await Send(new SaveIncidentOffenderCommand(incidentId, offenderId, new IncidentOffenderDetails { NameId = other }, OpenedNameId: survivor));

        Assert.Equal((survivor, other), await NameIdsAsync(incidentId, victimId, offenderId));
    }

    [Fact]
    public async Task Relink_refuses_a_victim_when_another_victim_is_the_target_under_a_retired_number()
    {
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Karter", "Marcus", Dob);
        var x = await CreateNameAsync("Lopez", "Ana", new DateTime(1990, 1, 1));
        var y = await CreateNameAsync("Nguyen", "Bao", new DateTime(1992, 2, 2));

        var incidentId = await IncidentWithOffenseAsync();
        var onRetired = await AddVictimAsync(incidentId, retired);
        var onSurvivor = await AddVictimAsync(incidentId, survivor);
        var onX = await AddVictimAsync(incidentId, x);

        // The incident already lists the survivor, so the merge leaves the first victim on the retired number.
        await Send(new MergeNamesCommand(survivor, retired, [], "Same person: fingerprints match"));
        Assert.Equal((retired, (Guid?)null), await NameIdsAsync(incidentId, onRetired, Guid.Empty));
        await RelinkAsync(NameLinkRecordTypes.IncidentVictim, onSurvivor, survivor, y);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            RelinkAsync(NameLinkRecordTypes.IncidentVictim, onX, x, survivor));

        Assert.Equal("name.link.duplicate", ex.Code);
        Assert.Equal((retired, (Guid?)null), await NameIdsAsync(incidentId, onRetired, Guid.Empty));
        Assert.Equal((x, (Guid?)null), await NameIdsAsync(incidentId, onX, Guid.Empty));
    }
}
