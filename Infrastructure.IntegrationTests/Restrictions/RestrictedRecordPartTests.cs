using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.LinkArrestToIncident;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Incidents.Commands.CloseIncident;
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

    private async Task<Guid> ArrestOfAsync(Guid nameId)
    {
        // The time on the agency's clock two days ago, as the arrest screen sends it (no kind).
        var today = DateTime.UtcNow.Date;
        var arrestedAt = new DateTime(today.Year, today.Month, today.Day, 10, 0, 0, DateTimeKind.Unspecified).AddDays(-2);
        var number = await Send(new CreateArrestCommand(nameId, arrestedAt, [], "AR-" + Random.Shared.Next(100000, 999999)));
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

        // A reviewer who may merge names, does not qualify for juvenile records and took no part in either.
        ActAs(Reviewer, AgencyA);
        ActWith(new HashSet<string>(Officer) { Permissions.NameMerge });
        Assert.Null(await Send(new GetIncidentByIdQuery(incidentId)));
        Assert.Null(await Send(new GetArrestByIdQuery(arrestId)));

        var merged = await Send(new MergeNamesCommand(duplicate, juvenile, [], "Same person: fingerprints match"));

        // The reviewer is told of no link on a record they cannot see.
        Assert.Equal(0, merged.ReportLinksMoved);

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
