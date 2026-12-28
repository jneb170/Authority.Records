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

    [Fact]
    public async Task The_backfill_computes_restrictions_and_grants_with_no_tenant_as_at_start_up()
    {
        // A database from before restrictions: a juvenile's report, with no restriction and no grant stored.
        var (incidentId, _) = await IncidentWithAsync("Suspect", YearsAgo(14));
        await using var seed = CreateDb();
        await seed.Set<Modules.Records.Domain.Entities.RestrictedRecord>().ExecuteDeleteAsync();
        await seed.Set<Modules.Records.Domain.Entities.RecordAccessGrant>().ExecuteDeleteAsync();

        // At start-up nobody is signed in, so the tenant provider has no jurisdiction to give (HttpTenantProvider throws),
        // and a query that still applies the Jurisdiction filter fails.
        var options = new DbContextOptionsBuilder<Infrastructure.IntegrationTests.TestInfrastructure.SqliteTestAppDbContext>()
            .UseSqlite(seed.Database.GetDbConnection())
            .Options;
        await using var db = new Infrastructure.IntegrationTests.TestInfrastructure.SqliteTestAppDbContext(options, new NoTenant(), new NoDispatch());

        await new Shared.Infrastructure.Persistence.RecordRestrictionMaintenance(db).RecomputeAsync(null, CancellationToken.None);

        Assert.True(await db.Set<Modules.Records.Domain.Entities.RestrictedRecord>().AnyAsync(r => r.RecordId == incidentId));
        Assert.True(await db.Set<Modules.Records.Domain.Entities.RecordAccessGrant>()
            .AnyAsync(g => g.RecordId == incidentId && g.UserId == UserA && g.Reason == RecordAccessReason.Author));
    }

    /// <summary>
    /// One pass over records of two agencies takes each agency's own age and roles (roadmap 3.11, PR 3), and the state of
    /// each: a 17-year-old is an adult to the Texas agency, a juvenile to the Nevada one, which stores no age of its own, and
    /// the Texas agency also restricts a juvenile witness's report.
    /// </summary>
    [Fact]
    public async Task Each_agencys_reports_follow_its_own_age_and_roles_in_one_pass_with_no_tenant()
    {
        await using (var settings = CreateDb())
        {
            settings.AgencyConfigurations.AddRange(
                new Modules.Records.Domain.Entities.AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.AgencyState, "TX"),
                new Modules.Records.Domain.Entities.AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.JuvenileRestrictionRoles, "Suspect,Witness"),
                new Modules.Records.Domain.Entities.AgencyConfiguration(JurisdictionId, AgencyB, ConfigurationKeys.AgencyState, "NV"));
            await settings.SaveChangesAsync();
        }
        var (texasSuspect, _) = await IncidentWithAsync("Suspect", YearsAgo(17));
        var (texasWitness, _) = await IncidentWithAsync("Witness", YearsAgo(16));
        ActAs(UserB, AgencyB);
        var (nevadaSuspect, _) = await IncidentWithAsync("Suspect", YearsAgo(17));
        var (nevadaWitness, _) = await IncidentWithAsync("Witness", YearsAgo(16));
        await using var seed = CreateDb();
        Guid[] reports = [texasSuspect, texasWitness, nevadaSuspect, nevadaWitness];
        async Task<IEnumerable<Guid>> RestrictedAsync() =>
            (await seed.Set<Modules.Records.Domain.Entities.RestrictedRecord>().AsNoTracking().Where(r => reports.Contains(r.RecordId)).ToListAsync())
                .Where(r => r.Flags == RecordRestrictions.Juvenile).Select(r => r.RecordId).Order();

        // As each report was saved, and again in one pass over all four from nothing.
        Assert.Equal(new[] { texasWitness, nevadaSuspect }.Order(), await RestrictedAsync());
        await seed.Set<Modules.Records.Domain.Entities.RestrictedRecord>().ExecuteDeleteAsync();
        var options = new DbContextOptionsBuilder<Infrastructure.IntegrationTests.TestInfrastructure.SqliteTestAppDbContext>()
            .UseSqlite(seed.Database.GetDbConnection())
            .Options;
        await using var db = new Infrastructure.IntegrationTests.TestInfrastructure.SqliteTestAppDbContext(options, new NoTenant(), new NoDispatch());
        await new Shared.Infrastructure.Persistence.RecordRestrictionMaintenance(db).RecomputeAsync(null, CancellationToken.None);

        Assert.Equal(new[] { texasWitness, nevadaSuspect }.Order(), await RestrictedAsync());
    }

    [Fact]
    public async Task The_backfill_runs_while_a_record_from_before_restrictions_is_not_stamped_and_then_no_more()
    {
        // A juvenile's report from before restrictions (nothing stored for it), in a database where later saves have
        // already written grants: an earlier backfill failed, say.
        var (old, _) = await IncidentWithAsync("Suspect", YearsAgo(14));
        await IncidentWithAsync("Witness", YearsAgo(40));
        await using (var db = CreateDb())
        {
            await db.Set<Modules.Records.Domain.Entities.RestrictedRecord>().Where(r => r.RecordId == old).ExecuteDeleteAsync();
            await db.Set<Modules.Records.Domain.Entities.RecordAccessGrant>().Where(g => g.RecordId == old).ExecuteDeleteAsync();
            Assert.True(await db.RecordAccessGrants.AnyAsync());
        }
        var log = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        await Shared.Infrastructure.Persistence.RecordRestrictionBackfill.RunAsync(Provider, log);

        await using (var db = CreateDb())
        {
            Assert.True(await db.RestrictedRecords.AnyAsync(r => r.RecordId == old));
            Assert.True(await db.RecordAccessGrants.AnyAsync(g => g.RecordId == old && g.Reason == RecordAccessReason.Author));

            // Everything is stamped now: a second run changes nothing, so a restriction lifted by hand stays lifted.
            await db.Set<Modules.Records.Domain.Entities.RestrictedRecord>().Where(r => r.RecordId == old).ExecuteDeleteAsync();
        }
        await Shared.Infrastructure.Persistence.RecordRestrictionBackfill.RunAsync(Provider, log);
        await using (var db = CreateDb())
            Assert.False(await db.RestrictedRecords.AnyAsync(r => r.RecordId == old));
    }

    [Fact]
    public async Task Work_with_no_user_to_ask_for_reads_in_system_mode_and_is_denied_outside_it()
    {
        var (restricted, _) = await IncidentWithAsync("Suspect", YearsAgo(14));
        var (open, _) = await IncidentWithAsync("Witness", YearsAgo(40));

        // As in the outbox processor, a hosted service: a jurisdiction, no signed-in user, and a user context that throws
        // when asked (the Blazor one does outside a circuit). The filter's inputs are all read before every query.
        await using var seed = CreateDb();
        var options = new DbContextOptionsBuilder<Infrastructure.IntegrationTests.TestInfrastructure.SqliteTestAppDbContext>()
            .UseSqlite(seed.Database.GetDbConnection())
            .Options;
        await using var db = new Infrastructure.IntegrationTests.TestInfrastructure.SqliteTestAppDbContext(
            options, new JurisdictionOnly(JurisdictionId), new NoDispatch(), recordAccess: new NoUserToAsk());

        // System mode never asks for the user: a projection the outbox delivers reads every record.
        using (SystemAccess.Begin())
            Assert.True(await db.Incidents.AnyAsync(i => i.Id == restricted));

        // Outside it, work with no user is denied restricted records (D19), and does not fail.
        Assert.True(await db.Incidents.AnyAsync(i => i.Id == open));
        Assert.False(await db.Incidents.AnyAsync(i => i.Id == restricted));
    }

    private sealed class JurisdictionOnly(Guid jurisdictionId) : Modules.Records.Domain.Abstractions.ITenantProvider
    {
        public Guid GetJurisdictionId() => jurisdictionId;
        public Guid GetAgencyId() => throw new InvalidOperationException("Missing required claim: agency");
        public Guid GetUserId() => throw new InvalidOperationException("Missing required claim: user");
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class NoUserToAsk : IRecordAccessContext
    {
        public RecordAccess Current => throw new InvalidOperationException(
            "Do not call GetAuthenticationStateAsync outside of the DI scope for a Razor component.");
    }

    private sealed class NoTenant : Modules.Records.Domain.Abstractions.ITenantProvider
    {
        public Guid GetJurisdictionId() => throw new InvalidOperationException("Missing required claim: jurisdiction");
        public Guid GetAgencyId() => throw new InvalidOperationException("Missing required claim: agency");
        public Guid GetUserId() => throw new InvalidOperationException("Missing required claim: user");
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class NoDispatch : Modules.Records.Domain.DomainEvents.IDomainEventDispatcher
    {
        public Task DispatchAsync(Modules.Records.Domain.DomainEvents.IDomainEvent domainEvent, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task DispatchAsync(
            IEnumerable<Modules.Records.Domain.DomainEvents.IDomainEvent> domainEvents, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
