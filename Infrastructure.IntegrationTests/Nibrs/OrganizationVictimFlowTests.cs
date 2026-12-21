using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// Roadmap 1.13 PR 6 (D17, D2): a business, financial institution, government, religious organization or other victim links
/// an organization of the name index, and nothing is read from it into the segment; an individual or officer victim keeps
/// linking persons only, and a society/public or unknown victim links nothing. A name linked to a segment keeps the kind the
/// segment takes. The link is not in the submission, so linking changes neither the NIBRS check nor the report.
/// </summary>
public sealed class OrganizationVictimFlowTests : MasterIndexHarness
{
    private static readonly DateTime Dob = new(1985, 3, 7);
    private static readonly DateOnly AcceptedOn = new(2026, 7, 1);

    private static IncidentOffenseDetails Shoplifting => new()
    {
        AttemptedCompleted = "C",
        OffenderSuspectedOfUsing = ["N"],
        BiasMotivations = ["88"],
        LocationType = "12",
    };

    private static HashSet<string> Holding(params string[] permissions) => [.. permissions];

    private async Task<Guid> ShopliftingAsync()
    {
        var incidentId = await CreateIncidentAsync(open: false);
        await Send(new SaveIncidentOffenseCommand(incidentId, null, "23C", Shoplifting));
        return incidentId;
    }

    private Task<Guid> OrganizationAsync(string name) => CreateNameAsync(name, null, nameType: NameTypes.Business);

    private Task<Guid> SaveVictimAsync(Guid incidentId, string type, Guid? nameId, Guid? victimId = null, string? sex = null) =>
        Send(new SaveIncidentVictimCommand(incidentId, victimId, new IncidentVictimDetails
        {
            VictimType = type,
            NameId = nameId,
            OffenseCodes = ["23C"],
            Sex = sex,
        }, OpenedNameId: null));

    private async Task<IncidentVictim> VictimAsync(Guid incidentId, Guid victimId)
    {
        await using var db = CreateDb();
        return (await db.Incidents.IgnoreQueryFilters([QueryFilterNames.Agency]).SingleAsync(i => i.Id == incidentId))
            .Victims.Single(v => v.Id == victimId);
    }

    private Task ChangeTypeAsync(Guid nameId, string toType, string last, string? first) =>
        Send(Versioned(new UpdateNameDetailsCommand(
            nameId, toType, last, first, null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, null, false, null)));

    [Fact]
    public async Task A_business_victim_links_an_organization_and_copies_nothing_into_the_segment()
    {
        var store = await OrganizationAsync("Walmart Neighborhood Market");
        var incidentId = await ShopliftingAsync();

        var victimId = await SaveVictimAsync(incidentId, "B", store);

        var victim = await VictimAsync(incidentId, victimId);
        Assert.Equal(store, victim.NameId);
        Assert.Equal((null, null, null, null, null), (victim.Age, victim.Sex, victim.Race, victim.Ethnicity, victim.ResidentStatus));

        // Shown, and listed among the organization's linked records, as a person victim is.
        var shown = Assert.Single((await Send(new GetIncidentNibrsQuery(incidentId))).Victims);
        Assert.Equal("Walmart Neighborhood Market", shown.NameDisplay);
        Assert.Contains(await Send(new GetNameLinksQuery(store)),
            l => l.RecordType == NameLinkRecordTypes.IncidentVictim && l.RecordId == victimId);

        // The same organization twice on the incident is refused, in an organization's words.
        var twice = await Assert.ThrowsAsync<DomainException>(() => SaveVictimAsync(incidentId, "B", store));
        Assert.Equal("nibrs.victim.duplicate-name", twice.Code);
        Assert.StartsWith("This organization is already a victim on this incident.", twice.Message);
    }

    [Theory]
    [InlineData("F")]
    [InlineData("G")]
    [InlineData("R")]
    [InlineData("O")]
    public async Task Every_organization_type_of_victim_links_an_organization(string type)
    {
        var organization = await OrganizationAsync("Prairie Creek Community Bank");
        var incidentId = await ShopliftingAsync();

        var victimId = await SaveVictimAsync(incidentId, type, organization);

        Assert.Equal(organization, (await VictimAsync(incidentId, victimId)).NameId);
    }

    [Fact]
    public async Task Each_victim_type_refuses_a_name_of_the_other_kind_and_society_or_unknown_refuse_any()
    {
        var person = await CreateNameAsync("Carter", "Marcus", Dob);
        var store = await OrganizationAsync("Walmart Neighborhood Market");
        var incidentId = await ShopliftingAsync();

        var personAsBusiness = await Assert.ThrowsAsync<InvalidOperationException>(() => SaveVictimAsync(incidentId, "B", person));
        var storeAsIndividual = await Assert.ThrowsAsync<InvalidOperationException>(() => SaveVictimAsync(incidentId, "I", store));
        var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() => SaveVictimAsync(incidentId, "U", store));

        Assert.Equal(IncidentNibrsSupport.OrganizationVictimMessage, personAsBusiness.Message);
        Assert.Equal(IncidentNibrsSupport.PersonVictimMessage, storeAsIndividual.Message);
        Assert.Equal(IncidentNibrsSupport.VictimLinksNoNameMessage, unknown.Message);
        Assert.Empty((await Send(new GetIncidentNibrsQuery(incidentId))).Victims);
    }

    [Fact]
    public async Task A_change_of_type_that_keeps_the_link_is_refused_when_the_kinds_differ_whoever_saves()
    {
        var store = await OrganizationAsync("Walmart Neighborhood Market");
        var incidentId = await ShopliftingAsync();
        var victimId = await SaveVictimAsync(incidentId, "B", store);

        // To another organization type: kept.
        await SaveVictimAsync(incidentId, "O", store, victimId);
        // To an individual with the organization still linked: refused, also for a role that may not read names, whose save
        // keeps the stored link without reading it.
        await Assert.ThrowsAsync<InvalidOperationException>(() => SaveVictimAsync(incidentId, "I", store, victimId));
        ActWith(Holding(Permissions.IncidentRead, Permissions.IncidentWrite));
        var withoutNames = await Assert.ThrowsAsync<InvalidOperationException>(() => SaveVictimAsync(incidentId, "I", store, victimId));
        ActWith(null);

        Assert.Equal(IncidentNibrsSupport.PersonVictimMessage, withoutNames.Message);
        var victim = await VictimAsync(incidentId, victimId);
        Assert.Equal(("O", store), (victim.VictimType, victim.NameId));

        // Unlinked, it becomes an individual.
        await SaveVictimAsync(incidentId, "I", null, victimId, sex: "F");
        Assert.Equal(("I", (Guid?)null), ((await VictimAsync(incidentId, victimId)).VictimType, (await VictimAsync(incidentId, victimId)).NameId));
    }

    [Fact]
    public async Task An_organization_linked_as_a_victim_cannot_become_a_person_nor_a_linked_person_an_organization()
    {
        var store = await OrganizationAsync("Walmart Neighborhood Market");
        var victim = await CreateNameAsync("Carter", "Marcus", Dob);
        var offender = await CreateNameAsync("Foster", "Jessica", Dob);
        var incidentId = await ShopliftingAsync();
        var storeVictimId = await SaveVictimAsync(incidentId, "B", store);
        await SaveVictimAsync(incidentId, "I", victim);
        await Send(new SaveIncidentOffenderCommand(incidentId, null, new IncidentOffenderDetails { NameId = offender }));
        string number;
        await using (var db = CreateDb())
            number = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.IncidentNum).SingleAsync();

        var storeEx = await Assert.ThrowsAsync<DomainException>(() => ChangeTypeAsync(store, NameTypes.Person, "Market", "Walmart"));
        var victimEx = await Assert.ThrowsAsync<DomainException>(() => ChangeTypeAsync(victim, NameTypes.Business, "Carter Holdings", null));
        var offenderEx = await Assert.ThrowsAsync<DomainException>(() => ChangeTypeAsync(offender, NameTypes.Business, "Foster Ltd", null));

        Assert.All(new[] { storeEx, victimEx, offenderEx }, ex => Assert.Equal(NibrsNameLinkKinds.TypeChangeRefusedCode, ex.Code));
        // The caller may open the incident, so the refusal names it.
        Assert.All(new[] { storeEx, victimEx, offenderEx }, ex => Assert.Contains(number, ex.Message));
        await using (var db = CreateDb())
        {
            var types = await db.Names.Where(n => n.Id == store || n.Id == victim || n.Id == offender)
                .ToDictionaryAsync(n => n.Id, n => n.NameType);
            Assert.Equal((NameTypes.Business, NameTypes.Person, NameTypes.Person), (types[store], types[victim], types[offender]));
        }

        // Unlinked, the organization becomes a person.
        await SaveVictimAsync(incidentId, "B", null, storeVictimId);
        await ChangeTypeAsync(store, NameTypes.Person, "Market", "Walmart");
        await using (var db = CreateDb())
            Assert.Equal(NameTypes.Person, await db.Names.Where(n => n.Id == store).Select(n => n.NameType).SingleAsync());
    }

    [Fact]
    public async Task A_link_left_on_a_name_merged_into_it_counts_and_a_voided_incidents_link_does_not()
    {
        // The incident lists both stores; merging one into the other leaves its victim on the retired name, which becomes
        // the survivor on that victim's next save. With the survivor's own victim removed, that link still holds it.
        var survivor = await OrganizationAsync("Walmart Neighborhood Market");
        var retired = await OrganizationAsync("Wal-Mart Neighborhood Mkt");
        var incidentId = await ShopliftingAsync();
        var own = await SaveVictimAsync(incidentId, "B", survivor);
        var left = await SaveVictimAsync(incidentId, "B", retired);
        await Send(new MergeNamesCommand(survivor, retired, [], "The same store"));
        Assert.Equal(retired, (await VictimAsync(incidentId, left)).NameId);
        await Send(new RemoveIncidentVictimCommand(incidentId, own));

        var ex = await Assert.ThrowsAsync<DomainException>(() => ChangeTypeAsync(survivor, NameTypes.Person, "Market", "Walmart"));
        Assert.Equal(NibrsNameLinkKinds.TypeChangeRefusedCode, ex.Code);

        // A voided report is never sent and its links cannot be moved: it holds no one to a kind.
        var other = await OrganizationAsync("Prairie Creek Community Bank");
        var voided = await CreateIncidentAsync(open: true);
        await Send(new AcquireIncidentLockCommand(voided));
        await Send(new SaveIncidentOffenseCommand(voided, null, "23C", Shoplifting));
        await SaveVictimAsync(voided, "B", other);
        await Send(new VoidIncidentCommand(voided, "Duplicate report"));
        await ChangeTypeAsync(other, NameTypes.Person, "Bank", "Prairie");
        await using var db = CreateDb();
        Assert.Equal(NameTypes.Person, await db.Names.Where(n => n.Id == other).Select(n => n.NameType).SingleAsync());
    }

    [Fact]
    public async Task A_link_in_another_agencys_incident_refuses_the_change_without_naming_the_record()
    {
        var store = await OrganizationAsync("Walmart Neighborhood Market");
        ActAs(UserB, AgencyB);
        var theirs = await ShopliftingAsync();
        await SaveVictimAsync(theirs, "B", store);
        string number;
        await using (var db = CreateDb())
            number = await db.Incidents.Where(i => i.Id == theirs).Select(i => i.IncidentNum).SingleAsync();
        ActAs(UserA, AgencyA);

        var ex = await Assert.ThrowsAsync<DomainException>(() => ChangeTypeAsync(store, NameTypes.Person, "Market", "Walmart"));

        Assert.Equal(NibrsNameLinkKinds.TypeChangeRefusedCode, ex.Code);
        Assert.DoesNotContain(number, ex.Message);
        Assert.DoesNotContain("NIBRS", ex.Message);
    }

    [Fact]
    public async Task A_link_in_a_deleted_incident_or_one_the_caller_may_not_read_refuses_the_change_without_naming_it()
    {
        async Task<string> NumberOf(Guid incidentId)
        {
            await using var db = CreateDb();
            return await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).Select(i => i.IncidentNum).SingleAsync();
        }

        // A deleted report: restored, it would bring its link back.
        var person = await CreateNameAsync("Carter", "Marcus", Dob);
        var deleted = await ShopliftingAsync();
        await SaveVictimAsync(deleted, "I", person);
        await Send(new SoftDeleteIncidentCommand(deleted));
        var ex = await Assert.ThrowsAsync<DomainException>(() => ChangeTypeAsync(person, NameTypes.Business, "Carter Holdings", null));
        Assert.Equal(NibrsNameLinkKinds.TypeChangeRefusedCode, ex.Code);
        Assert.DoesNotContain(await NumberOf(deleted), ex.Message);
        Assert.DoesNotContain("NIBRS", ex.Message);

        // Another officer's report, which the caller's read of incidents (their own only) does not reach.
        var store = await OrganizationAsync("Corner Pharmacy");
        ActAs(UserB, AgencyA);
        var theirs = await ShopliftingAsync();
        await SaveVictimAsync(theirs, "B", store);
        ActAs(UserA, AgencyA);
        ActWith(Permissions.Agency.ToHashSet(), new Dictionary<string, PermissionScope> { [Permissions.IncidentRead] = PermissionScope.Own });
        var hidden = await Assert.ThrowsAsync<DomainException>(() => ChangeTypeAsync(store, NameTypes.Person, "Pharmacy", "Corner"));
        Assert.Equal(NibrsNameLinkKinds.TypeChangeRefusedCode, hidden.Code);
        Assert.DoesNotContain(await NumberOf(theirs), hidden.Message);
        Assert.DoesNotContain("NIBRS", hidden.Message);

        // Read agency-wide, the same report is named.
        ActWith(Permissions.Agency.ToHashSet());
        Assert.Contains(await NumberOf(theirs),
            (await Assert.ThrowsAsync<DomainException>(() => ChangeTypeAsync(store, NameTypes.Person, "Pharmacy", "Corner"))).Message);
    }

    [Fact]
    public async Task Linking_an_organization_changes_neither_the_check_nor_the_report_nor_an_accepted_status()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, "TX0000000"));
        var store = await OrganizationAsync("Walmart Neighborhood Market");
        var incidentId = await ShopliftingAsync();
        var victimId = await SaveVictimAsync(incidentId, "B", null);
        await Send(new SaveIncidentOffenderCommand(incidentId, null, new IncidentOffenderDetails()));
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            incident.UpdateDetails(incident.Details, new DateTime(2026, 6, 15, 22, 30, 0), new UserModificationContext(Acting.UserId));
            incident.Open(new UserModificationContext(Acting.UserId), new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
            await db.SaveChangesAsync();
        }
        await Send(new AcquireIncidentLockCommand(incidentId));

        var before = await Send(new GetIncidentNibrsQuery(incidentId));
        var fingerprint = before.ReportStatus!.CurrentFingerprint!;
        await Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Incident, incidentId, fingerprint, AcceptedOn, null));

        await SaveVictimAsync(incidentId, "B", store, victimId);

        var after = await Send(new GetIncidentNibrsQuery(incidentId));
        Assert.Equal(store, Assert.Single(after.Victims).Details.NameId);
        Assert.Equal(before.Findings.Select(f => (f.ErrorNumber, f.Message)), after.Findings.Select(f => (f.ErrorNumber, f.Message)));
        Assert.Equal(fingerprint, after.ReportStatus!.CurrentFingerprint);
        Assert.Equal(NibrsReportStatus.Accepted, after.ReportStatus.Status);
    }
}
