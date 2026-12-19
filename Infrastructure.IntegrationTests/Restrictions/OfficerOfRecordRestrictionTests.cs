using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Post-MVP item 1 against D21 (a grant is never a way to come to see a record): the reporting officer's grant must not open
/// a report the officer could not see. The juvenile restriction is decided after a save, from the people's ages on the
/// incident's date, so a save that moves that date and names a reporting officer checks the officer as if the report were
/// about to become a juvenile record. And what a writer types for an officer of another agency is scrubbed in the audit row.
/// </summary>
public sealed class OfficerOfRecordRestrictionTests : MasterIndexHarness
{
    private static readonly Guid Patrol = Guid.NewGuid();
    private static readonly Guid Sergeant = Guid.NewGuid();

    protected override void ConfigureServices(IServiceCollection services) =>
        services.AddSingleton<IUserDirectory>(new RoleMapDirectory(UserRoles, UserNames, UserAgencies, JurisdictionId));

    public OfficerOfRecordRestrictionTests()
    {
        foreach (var (user, role, name) in new[] { (UserA, RoleNames.Officer, "Ula Writer"), (Patrol, RoleNames.Officer, "Pat Rolman"), (Sergeant, RoleNames.Supervisor, "Sam Sergeant") })
        {
            UserRoles[user] = role;
            UserNames[user] = name;
            UserAgencies[user] = AgencyA;
        }
    }

    /// <summary>A report with an adult suspect who was a juvenile five years ago.</summary>
    private async Task<Incident> ReportWithYoungAdultSuspectAsync()
    {
        var incidentId = await CreateIncidentAsync();
        var nameId = await CreateNameAsync("YOUNG", "ADULT" + Guid.NewGuid().ToString("N")[..6], DateTime.UtcNow.Date.AddYears(-19).AddDays(-10));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        await Send(new AcquireIncidentLockCommand(incidentId)); // the page saves under the writer's lock
        await using var db = CreateDb();
        return await db.Incidents.AsNoTracking().IgnoreQueryFilters().SingleAsync(i => i.Id == incidentId);
    }

    private static DateTime FiveYearsAgo => DateTime.UtcNow.Date.AddYears(-5);

    private async Task<RecordRestrictions> FlagsAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.RestrictedRecords.Where(r => r.RecordId == incidentId).Select(r => r.Flags).SingleOrDefaultAsync();
    }

    private async Task<bool> HasOfficerGrantAsync(Guid incidentId, Guid userId)
    {
        await using var db = CreateDb();
        return await db.RecordAccessGrants.AnyAsync(g => g.RecordId == incidentId && g.UserId == userId && g.Reason == RecordAccessReason.OfficerOfRecord);
    }

    [Fact]
    public async Task A_save_that_moves_the_date_names_no_other_reporting_officer_whoever_they_are()
    {
        var incident = await ReportWithYoungAdultSuspectAsync();
        Assert.Equal(RecordRestrictions.None, await FlagsAsync(incident.Id));

        // Moving the date and naming another reporting officer in one save: refused alike for an officer who lacks the
        // juvenile category and a supervisor who holds it, so the refusal says nothing of either's access. Nothing saved.
        foreach (var officer in new[] { Patrol, Sergeant })
        {
            var refused = await Assert.ThrowsAsync<DomainException>(() => Send(Versioned(new SaveIncidentPageCommand(incident.Id, incident.Details,
                OccurredOn: FiveYearsAgo, Officers: [new(OfficerOfRecordRoles.Reporting, officer)]))));
            Assert.Equal("officers.reporting.date-changed", refused.Code);
            Assert.DoesNotContain("juvenile", refused.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(RecordRestrictions.None, await FlagsAsync(incident.Id));
            Assert.False(await HasOfficerGrantAsync(incident.Id, officer));
        }

        // The writer may keep themselves in that save; the report becomes Juvenile.
        await Send(Versioned(new SaveIncidentPageCommand(incident.Id, incident.Details, OccurredOn: FiveYearsAgo,
            Officers: [new(OfficerOfRecordRoles.Reporting, UserA)])));
        Assert.Equal(RecordRestrictions.Juvenile, await FlagsAsync(incident.Id));

        // Once it is Juvenile, an officer who lacks the category is refused as one who may not work on it, saying nothing of
        // why; a supervisor who holds it is named.
        var after = await Assert.ThrowsAsync<DomainException>(() => Send(Versioned(new SaveIncidentPageCommand(incident.Id, incident.Details,
            OccurredOn: FiveYearsAgo, Officers: [new(OfficerOfRecordRoles.Reporting, Patrol)]))));
        Assert.Equal("officers.reporting.cannot-act", after.Code);
        Assert.False(await HasOfficerGrantAsync(incident.Id, Patrol));
        await Send(Versioned(new SaveIncidentPageCommand(incident.Id, incident.Details, OccurredOn: FiveYearsAgo,
            Officers: [new(OfficerOfRecordRoles.Reporting, Sergeant)])));
        Assert.True(await HasOfficerGrantAsync(incident.Id, Sergeant));
    }

    [Fact]
    public async Task A_save_that_keeps_the_date_names_an_officer_of_an_unrestricted_report()
    {
        var incident = await ReportWithYoungAdultSuspectAsync();

        await Send(Versioned(new SaveIncidentPageCommand(incident.Id, incident.Details, OccurredOn: incident.OccurredOn,
            Officers: [new(OfficerOfRecordRoles.Reporting, Patrol)])));

        Assert.True(await HasOfficerGrantAsync(incident.Id, Patrol));
    }

    [Fact]
    public async Task A_new_time_on_the_same_day_is_no_new_date_and_names_the_officer()
    {
        var incident = await ReportWithYoungAdultSuspectAsync();
        var occurred = new DateTime(DateTime.UtcNow.Date.AddDays(-10).Ticks + TimeSpan.FromHours(15).Ticks, DateTimeKind.Utc);
        await Send(Versioned(new SaveIncidentPageCommand(incident.Id, incident.Details, OccurredOn: occurred)));

        // Some seconds later on the same day (the form sends the time back at its own precision): no age can change.
        await Send(Versioned(new SaveIncidentPageCommand(incident.Id, incident.Details, OccurredOn: occurred.AddSeconds(40),
            Officers: [new(OfficerOfRecordRoles.Reporting, Patrol)])));

        Assert.True(await HasOfficerGrantAsync(incident.Id, Patrol));
    }

    [Fact]
    public async Task What_a_writer_types_for_an_officer_of_another_agency_is_scrubbed_in_the_audit_row()
    {
        var incident = await ReportWithYoungAdultSuspectAsync();

        await Send(Versioned(new SaveIncidentPageCommand(incident.Id, incident.Details, OccurredOn: incident.OccurredOn,
            Officers: [new(OfficerOfRecordRoles.Reporting, UserA), new(OfficerOfRecordRoles.Assisting, null, "Tom 123-45-6789", "Texas DPS")])));

        await using var db = CreateDb();
        var row = await db.AuditLogReadModels.AsNoTracking().SingleAsync(a => a.AggregateId == incident.Id && a.ActionType == "OfficersChanged");
        Assert.Contains("assisting officer Tom ", row.Message);
        Authority.Records.Testing.IdentifierLeakAssert.NotInText(row.Message, Authority.Records.Testing.IdentifierLeakAssert.SsnFragments("123-45-6789"));
        Authority.Records.Testing.IdentifierLeakAssert.NotInJson(row.Payload ?? "{}", Authority.Records.Testing.IdentifierLeakAssert.SsnFragments("123-45-6789"));
    }

    /// <summary>The agency's users, each with the role and name the test gives them.</summary>
    private sealed class RoleMapDirectory(
        IReadOnlyDictionary<Guid, string> roles, IReadOnlyDictionary<Guid, string> names, IReadOnlyDictionary<Guid, Guid> agencies,
        Guid jurisdictionId) : IUserDirectory
    {
        public Task<IReadOnlyList<AgencyUserDto>> GetAgencyUsersAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AgencyUserDto>>(agencies.Where(a => a.Value == agencyId)
                .Select(a => new AgencyUserDto(a.Key, names.GetValueOrDefault(a.Key, "User"), null, true, [roles.GetValueOrDefault(a.Key, "")],
                    JurisdictionId: jurisdictionId))
                .ToList());

        public Task<bool> BelongsToAgencyAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(agencies.TryGetValue(userId, out var agency) && agency == agencyId);
    }
}
