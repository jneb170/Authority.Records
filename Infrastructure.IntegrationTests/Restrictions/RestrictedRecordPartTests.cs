using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.LinkArrestToIncident;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.CloseIncident;
using Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainInvariants.IncidentClose;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.3, D17, D21 and D36: work that reaches a restricted record the user cannot see. A name merge still moves
/// the person's links on it, and gives the reviewer no access to it; a contributor grant is only for a record its user
/// could see; and a linked record hidden by a restriction still blocks an incident's close, without being named.
/// </summary>
public sealed class RestrictedRecordPartTests : MasterIndexHarness
{
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);
    private static readonly IReadOnlySet<string> Supervisor = RolePermissions.For(RoleNames.Supervisor);
    private static readonly Guid Reviewer = Guid.NewGuid();

    private static DateTime YearsAgo(int years) => DateTime.UtcNow.Date.AddYears(-years).AddDays(-10);

    private async Task<Guid> ArrestOfAsync(Guid nameId, Guid? primaryIncidentId = null)
    {
        // The time on the agency's clock two days ago, as the arrest screen sends it (no kind).
        var today = DateTime.UtcNow.Date;
        var arrestedAt = new DateTime(today.Year, today.Month, today.Day, 10, 0, 0, DateTimeKind.Unspecified).AddDays(-2);
        var number = await Send(new CreateArrestCommand(nameId, arrestedAt, [], NextIncidentNumber("AR-"), primaryIncidentId));
        await using var db = CreateDb();
        return await db.Arrests.IgnoreQueryFilters().Where(a => a.RecordNumber == number).Select(a => a.Id).SingleAsync();
    }

    private async Task<bool> HasGrantAsync(Guid userId, Guid recordId)
    {
        await using var db = CreateDb();
        return await db.RecordAccessGrants.AnyAsync(g => g.UserId == userId && g.RecordId == recordId);
    }

    [Fact]
    public async Task A_name_merge_moves_the_links_on_a_restricted_record_and_gives_the_reviewer_no_access_to_it()
    {
        // An officer reports a juvenile suspect and arrests them: both records are Juvenile.
        ActWith(Officer);
        var born = YearsAgo(14);
        var juvenile = await CreateNameAsync("YOUNG", "ALEX", born);
        var duplicate = await CreateNameAsync("YOUNG", "ALEX", born);
        var incidentId = await CreateIncidentAsync();
        var suspect = await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, juvenile, suspect));
        var arrestId = await ArrestOfAsync(juvenile);
        await using (var db = CreateDb())
            Assert.Equal(2, await db.RestrictedRecords.CountAsync(r => r.RecordId == incidentId || r.RecordId == arrestId));
        // The juvenile is also a witness on an unrestricted report, so their name is not only a juvenile subject and stays in
        // the index for the reviewer (D15); a name that is only one they could not find to merge.
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, await CreateIncidentAsync(), juvenile,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));

        // A reviewer who may merge names, does not qualify for juvenile records and took no part in either.
        ActAs(Reviewer, AgencyA);
        ActWith(new HashSet<string>(Officer) { Permissions.NameMerge });
        Assert.Null(await Send(new GetIncidentByIdQuery(incidentId)));
        Assert.Null(await Send(new GetArrestByIdQuery(arrestId)));

        var merged = await Send(new MergeNamesCommand(duplicate, juvenile, [], "Same person: fingerprints match"));

        // The reviewer is told of no link on a record they cannot see: only the witness place on the report they can.
        Assert.Equal(1, merged.ReportLinksMoved);

        // Every link moved all the same: a link left on the retired name would split the person's history.
        await using (var db = CreateDb())
        {
            Assert.Equal(duplicate, await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == arrestId).Select(a => a.NameId).SingleAsync());
            Assert.True(await db.NameInvolvements.IgnoreQueryFilters()
                .AnyAsync(i => i.OwnerId == incidentId && i.NameId == duplicate && !i.IsDeleted));
            Assert.False(await db.NameInvolvements.IgnoreQueryFilters()
                .AnyAsync(i => i.OwnerId == incidentId && i.NameId == juvenile && !i.IsDeleted));
        }

        // Taking part in a record one cannot see opens nothing: no grant, and both records stay not found.
        Assert.False(await HasGrantAsync(Reviewer, incidentId));
        Assert.False(await HasGrantAsync(Reviewer, arrestId));
        Assert.Null(await Send(new GetIncidentByIdQuery(incidentId)));
        Assert.Null(await Send(new GetArrestByIdQuery(arrestId)));

        // Undone by the same reviewer: the links go back, and still nothing opens.
        await Send(new UnmergeNameCommand(merged.MergeId, "Different people after all"));
        await using (var db = CreateDb())
            Assert.Equal(juvenile, await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == arrestId).Select(a => a.NameId).SingleAsync());
        Assert.False(await HasGrantAsync(Reviewer, incidentId));
        Assert.False(await HasGrantAsync(Reviewer, arrestId));
        Assert.Null(await Send(new GetArrestByIdQuery(arrestId)));

        // The officer who wrote them keeps them.
        ActAs(UserA, AgencyA);
        ActWith(Officer);
        Assert.NotNull(await Send(new GetIncidentByIdQuery(incidentId)));
        Assert.NotNull(await Send(new GetArrestByIdQuery(arrestId)));
    }

    [Fact]
    public async Task A_user_who_changes_a_record_they_can_see_keeps_it_when_it_becomes_juvenile()
    {
        // UserA's report, with no juvenile on it yet: every officer sees it.
        ActWith(Officer);
        var incidentId = await CreateIncidentAsync();

        // Another officer adds the suspect, a juvenile: their own change restricts the report, and they keep it (D21).
        ActAs(Reviewer, AgencyA);
        var juvenile = await CreateNameAsync("YOUNG", "RILEY", YearsAgo(15));
        var suspect = await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, juvenile, suspect));

        Assert.True(await HasGrantAsync(Reviewer, incidentId));
        Assert.NotNull(await Send(new GetIncidentByIdQuery(incidentId)));

        // A third officer, who took no part, does not.
        ActAs(UserB, AgencyA);
        Assert.Null(await Send(new GetIncidentByIdQuery(incidentId)));
    }

    [Fact]
    public async Task Opening_a_record_for_editing_is_not_taking_part_in_it()
    {
        // UserA's report, with no juvenile on it yet.
        ActWith(Officer);
        var incidentId = await CreateIncidentAsync();

        // Another officer presses Modify and leaves, changing nothing: taking and releasing the lock writes no grant.
        ActAs(Reviewer, AgencyA);
        await Send(new AcquireIncidentLockCommand(incidentId));
        await Send(new ReleaseIncidentLockCommand(incidentId));
        Assert.False(await HasGrantAsync(Reviewer, incidentId));

        // The author's own change restricts the report: the officer who only opened it does not keep it (D20).
        ActAs(UserA, AgencyA);
        var juvenile = await CreateNameAsync("YOUNG", "DREW", YearsAgo(15));
        var suspect = await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, juvenile, suspect));
        Assert.NotNull(await Send(new GetIncidentByIdQuery(incidentId)));

        ActAs(Reviewer, AgencyA);
        Assert.Null(await Send(new GetIncidentByIdQuery(incidentId)));
    }

    [Fact]
    public async Task An_arrest_neither_shows_nor_lets_go_of_a_primary_incident_hidden_by_a_restriction()
    {
        // UserA's report, and UserA's arrest of an adult on it: the report is the arrest's primary incident.
        ActWith(Officer);
        var incidentId = await CreateIncidentAsync();
        var arrestId = await ArrestOfAsync(await CreateNameAsync("ELDER", "ALEX", YearsAgo(40)), incidentId);
        var otherIncidentId = await CreateIncidentAsync();
        await Send(new LinkArrestToIncidentCommand(arrestId, otherIncidentId));

        // A juvenile suspect restricts both reports. The arrest, of an adult, stays open to every officer.
        var juvenile = await CreateNameAsync("YOUNG", "PAT", YearsAgo(15));
        var suspect = await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, juvenile, suspect));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, otherIncidentId, juvenile, suspect));
        Assert.Equal(incidentId, (await Send(new GetArrestByIdQuery(arrestId)))!.PrimaryIncidentId);

        // Another officer reads the arrest and is told of no primary incident: neither its number nor its id (D17).
        ActAs(Reviewer, AgencyA);
        Assert.Null(await Send(new GetIncidentByIdQuery(incidentId)));
        var arrest = await Send(new GetArrestByIdQuery(arrestId));
        Assert.NotNull(arrest);
        Assert.Null(arrest.PrimaryIncidentId);
        Assert.Null(arrest.PrimaryIncidentRecordNumber);

        // Their save sends none, as the page shows them: the arrest keeps its primary incident and its link.
        await Send(new AcquireArrestLockCommand(arrestId));
        await Send(Versioned(new SaveArrestPageCommand(arrestId, arrest.NameId!.Value, arrest.ArrestedAt, arrest.ArrestTypeId, arrest.ArrestNum)));

        // Asking to unlink either hidden incident, the primary one included, is refused as an incident not found, as one
        // that does not exist is: the answer does not say which ids the arrest is linked to.
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(Versioned(new SaveArrestPageCommand(
            arrestId, arrest.NameId!.Value, arrest.ArrestedAt, arrest.ArrestTypeId, arrest.ArrestNum, IncidentIdsToRemove: [otherIncidentId]))));
        Assert.Equal("One or more linked incidents were not found.", refused.Message);
        var primaryRefused = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(Versioned(new SaveArrestPageCommand(
            arrestId, arrest.NameId!.Value, arrest.ArrestedAt, arrest.ArrestTypeId, arrest.ArrestNum, IncidentIdsToRemove: [incidentId]))));
        Assert.Equal(refused.Message, primaryRefused.Message);

        // Naming the hidden primary incident as the primary is a new choice, answered as a made-up id is.
        var named = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(Versioned(new SaveArrestPageCommand(
            arrestId, arrest.NameId!.Value, arrest.ArrestedAt, arrest.ArrestTypeId, arrest.ArrestNum, PrimaryIncidentId: incidentId))));
        var madeUp = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(Versioned(new SaveArrestPageCommand(
            arrestId, arrest.NameId!.Value, arrest.ArrestedAt, arrest.ArrestTypeId, arrest.ArrestNum, PrimaryIncidentId: Guid.NewGuid()))));
        Assert.Equal(madeUp.Message, named.Message);
        var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(Versioned(new SaveArrestPageCommand(
            arrestId, arrest.NameId!.Value, arrest.ArrestedAt, arrest.ArrestTypeId, arrest.ArrestNum, IncidentIdsToRemove: [Guid.NewGuid()]))));
        Assert.Equal(refused.Message, unknown.Message);

        await using (var db = CreateDb())
        {
            Assert.Equal(incidentId, await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == arrestId).Select(a => a.PrimaryIncidentId).SingleAsync());
            Assert.Equal(2, await db.IncidentArrestLinks.IgnoreQueryFilters().CountAsync(l => l.ArrestId == arrestId));
        }
        Assert.False(await HasGrantAsync(Reviewer, incidentId));

        // The report's author still sees it on the arrest.
        ActAs(UserA, AgencyA);
        Assert.Equal(incidentId, (await Send(new GetArrestByIdQuery(arrestId)))!.PrimaryIncidentId);
    }

    [Fact]
    public async Task A_user_who_may_see_a_deleted_primary_incident_can_still_save_the_arrest_and_unlink_the_incident()
    {
        // A draft report with an arrest on it is deleted. Its deleter may see it deleted (D30), so the arrest still shows
        // them its primary incident, and their page sends its id back with every save.
        ActWith(new HashSet<string>(Officer) { Permissions.IncidentDelete });
        var incidentId = await CreateIncidentAsync(open: false);
        var otherIncidentId = await CreateIncidentAsync(open: false);
        var arrestId = await ArrestOfAsync(await CreateNameAsync("ELDER", "JO", YearsAgo(40)), incidentId);
        await Send(new LinkArrestToIncidentCommand(arrestId, otherIncidentId));
        await Send(new SoftDeleteIncidentCommand(incidentId));
        await Send(new SoftDeleteIncidentCommand(otherIncidentId));

        var arrest = await Send(new GetArrestByIdQuery(arrestId));
        Assert.Equal(incidentId, arrest!.PrimaryIncidentId);

        // The save is not refused because the unchanged primary incident is deleted.
        await Send(new AcquireArrestLockCommand(arrestId));
        await Send(Versioned(new SaveArrestPageCommand(
            arrestId, arrest.NameId!.Value, arrest.ArrestedAt, arrest.ArrestTypeId, "AR-CHANGED", PrimaryIncidentId: incidentId)));

        // The page lists the other deleted incident for them with its unlink, and the unlink is done.
        await Send(Versioned(new SaveArrestPageCommand(
            arrestId, arrest.NameId!.Value, arrest.ArrestedAt, arrest.ArrestTypeId, "AR-CHANGED", PrimaryIncidentId: incidentId,
            IncidentIdsToRemove: [otherIncidentId])));

        await using var db = CreateDb();
        var saved = await db.Arrests.IgnoreQueryFilters().SingleAsync(a => a.Id == arrestId);
        Assert.Equal(("AR-CHANGED", incidentId), (saved.ArrestNum, saved.PrimaryIncidentId!.Value));
        Assert.Equal([incidentId], await db.IncidentArrestLinks.IgnoreQueryFilters().Where(l => l.ArrestId == arrestId).Select(l => l.IncidentId).ToListAsync());
    }

    [Fact]
    public async Task A_linked_arrest_hidden_by_a_restriction_still_blocks_the_close_and_is_not_named()
    {
        // UserA's report. A supervisor arrests a juvenile on it; the arrest is the supervisor's.
        ActWith(Officer);
        var incidentId = await CreateIncidentAsync();
        ActAs(UserB, AgencyA);
        ActWith(Supervisor);
        var arrestId = await ArrestOfAsync(await CreateNameAsync("YOUNG", "SAM", YearsAgo(15)));
        await Send(new LinkArrestToIncidentCommand(arrestId, incidentId));

        // The report became Juvenile through its arrestee. Its author keeps it, and took no part in the arrest.
        ActAs(UserA, AgencyA);
        ActWith(Officer);
        Assert.NotNull(await Send(new GetIncidentByIdQuery(incidentId)));
        Assert.Null(await Send(new GetArrestByIdQuery(arrestId)));

        // The draft arrest still blocks the close, as it does for someone who can see it, but it is not named or counted.
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new CloseIncidentCommand(incidentId)));
        Assert.Equal(WithheldLinkedRecords.Code, refused.Code);
        Assert.DoesNotContain("arrest", refused.Message, StringComparison.OrdinalIgnoreCase);

        // The supervisor, who can see it, is told what it is.
        ActAs(UserB, AgencyA);
        ActWith(Supervisor);
        var named = await Assert.ThrowsAsync<DomainException>(() => Send(new CloseIncidentCommand(incidentId)));
        Assert.NotEqual(WithheldLinkedRecords.Code, named.Code);
        Assert.Contains("arrest", named.Message, StringComparison.OrdinalIgnoreCase);
    }
}
