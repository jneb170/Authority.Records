using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.3, D12 to D21: a report with a juvenile subject is computed Juvenile in the save that makes it so, and from
/// then on only those who qualify see it: a holder of <c>restricted.juvenile</c>, or a user who took part in it. Anyone
/// else gets "not found" everywhere. Runs the real pipeline on in-memory SQLite.
/// </summary>
public sealed class JuvenileRestrictionTests : MasterIndexHarness
{
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);
    private static readonly IReadOnlySet<string> Supervisor = RolePermissions.For(RoleNames.Supervisor);

    private static readonly Guid OtherOfficer = Guid.NewGuid();

    private async Task<(Guid IncidentId, long RecordNumber)> IncidentWithAsync(string role, DateTime? dateOfBirth)
    {
        var incidentId = await CreateIncidentAsync();
        var nameId = await CreateNameAsync("YOUNG", "SAM" + Guid.NewGuid().ToString("N")[..6], dateOfBirth);
        var roleId = await RoleAsync(PicklistTypes.NameInvolvementRole, role);
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, roleId));
        await using var db = CreateDb();
        return (incidentId, await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync());
    }

    private static DateTime YearsAgo(int years) => DateTime.UtcNow.Date.AddYears(-years).AddDays(-10);

    [Fact]
    public async Task A_report_with_a_juvenile_suspect_is_seen_only_by_qualified_users_and_those_who_took_part()
    {
        var (incidentId, number) = await IncidentWithAsync("Suspect", YearsAgo(14));

        await using (var db = CreateDb())
        {
            var row = await db.RestrictedRecords.SingleAsync(r => r.RecordId == incidentId);
            Assert.Equal(RecordRestrictions.Juvenile, row.Flags);
        }

        // An officer who took no part: not found, everywhere.
        ActAs(OtherOfficer, AgencyA);
        ActWith(Officer);
        Assert.Null(await Send(new GetIncidentByIdQuery(incidentId)));
        Assert.Null(await Send(new GetIncidentByRecordNumberQuery(number)));
        Assert.DoesNotContain((await Send(new GetIncidentsPageQuery())).Page.Items, i => i.Id == incidentId);
        Assert.Empty((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId))).People);

        // A supervisor (restricted.juvenile) sees it without taking part.
        ActWith(Supervisor);
        Assert.NotNull(await Send(new GetIncidentByIdQuery(incidentId)));
        Assert.Contains((await Send(new GetIncidentsPageQuery())).Page.Items, i => i.Id == incidentId);

        // The officer who wrote it keeps it, as its author and a contributor.
        ActAs(UserA, AgencyA);
        ActWith(Officer);
        Assert.NotNull(await Send(new GetIncidentByIdQuery(incidentId)));
        Assert.Single((await Send(new GetReportPersonsQuery(InvolvementOwnerTypes.Incident, incidentId))).People);
    }

    [Theory]
    [InlineData("Victim", 14, false)]
    [InlineData("Witness", 9, false)]
    [InlineData("Suspect", 30, false)]
    [InlineData("Suspect", 16, true)]
    [InlineData("Arrestee", 12, true)]
    [InlineData("Runaway", 15, true)]
    public async Task Only_a_juvenile_in_a_restricting_role_restricts_the_report(string role, int age, bool restricted)
    {
        var (incidentId, _) = await IncidentWithAsync(role, YearsAgo(age));

        ActAs(OtherOfficer, AgencyA);
        ActWith(Officer);
        Assert.Equal(restricted, await Send(new GetIncidentByIdQuery(incidentId)) is null);
    }

    [Fact]
    public async Task A_suspect_of_unknown_age_does_not_restrict_the_report()
    {
        var (incidentId, _) = await IncidentWithAsync("Suspect", null);

        ActAs(OtherOfficer, AgencyA);
        ActWith(Officer);
        Assert.NotNull(await Send(new GetIncidentByIdQuery(incidentId)));
    }

    [Fact]
    public async Task A_rebuild_by_an_administrator_who_does_not_qualify_keeps_the_restriction_and_the_read_model()
    {
        var (incidentId, _) = await IncidentWithAsync("Suspect", YearsAgo(13));

        // The rebuild runs in system mode: it rebuilds what its caller may not see.
        ActAs(OtherOfficer, AgencyA);
        ActWith(new HashSet<string> { Permissions.AdminMaintenance });
        await Send(new RebuildReadModelsCommand());

        ActWith(Supervisor);
        Assert.Contains((await Send(new GetIncidentsPageQuery())).Page.Items, i => i.Id == incidentId);
        ActAs(OtherOfficer, AgencyA);
        ActWith(Officer);
        Assert.DoesNotContain((await Send(new GetIncidentsPageQuery())).Page.Items, i => i.Id == incidentId);
    }

    [Fact]
    public async Task The_rebuild_restores_a_restriction_a_save_missed()
    {
        var (incidentId, _) = await IncidentWithAsync("Suspect", YearsAgo(12));
        await using (var db = CreateDb())
            await db.Set<Modules.Records.Domain.Entities.RestrictedRecord>().Where(r => r.RecordId == incidentId).ExecuteDeleteAsync();

        await Send(new RebuildReadModelsCommand());

        await using (var db = CreateDb())
            Assert.True(await db.RestrictedRecords.AnyAsync(r => r.RecordId == incidentId));
        ActAs(OtherOfficer, AgencyA);
        ActWith(Officer);
        Assert.Null(await Send(new GetIncidentByIdQuery(incidentId)));
    }

    [Fact]
    public async Task A_context_with_no_user_sees_no_restricted_record()
    {
        var (incidentId, _) = await IncidentWithAsync("Suspect", YearsAgo(12));

        ActAs(Guid.Empty, AgencyA);
        ActWith(Officer);
        Assert.Null(await Send(new GetIncidentByIdQuery(incidentId)));
        await using var db = CreateDb();
        Assert.False(await db.Incidents.AnyAsync(i => i.Id == incidentId));
        using (SystemAccess.Begin())
            Assert.True(await db.Incidents.AnyAsync(i => i.Id == incidentId));
        Assert.False(await db.Incidents.AnyAsync(i => i.Id == incidentId));
    }

    [Fact]
    public async Task Turning_juvenile_on_is_audited()
    {
        var (incidentId, _) = await IncidentWithAsync("Suspect", YearsAgo(15));

        await using var db = CreateDb();
        var row = await db.AuditLogReadModels.SingleAsync(a => a.AggregateId == incidentId && a.ActionType == "RecordRestrictionApplied");
        Assert.Equal(AgencyA, row.AgencyId);
    }
}
