using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Arrests;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Officers;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Post-MVP item 1, PR 2 over the real pipeline: an arrest names its arresting officer (its writer when created), its
/// transporting officer and its assisting officers. The arresting officer works on the arrest as its writer does (the
/// officer-of-record grant) and is a user who may write arrests and, on a restricted arrest, already qualifies for it (D21);
/// a save that could make the arrest a juvenile record (its date, arrestee or linked reports) names no other arresting
/// officer. The print names them all, and a new citation's issuing officer is the user creating it.
/// </summary>
public sealed class ArrestOfficerOfRecordTests : MasterIndexHarness
{
    private static readonly Guid Patrol = Guid.NewGuid();
    private static readonly Guid Sergeant = Guid.NewGuid();
    private static readonly Guid Analyst = Guid.NewGuid();

    protected override void ConfigureServices(IServiceCollection services) =>
        services.AddSingleton<IUserDirectory>(new RoleMapDirectory(UserRoles, UserNames, UserAgencies, JurisdictionId));

    public ArrestOfficerOfRecordTests()
    {
        foreach (var (user, role, name) in new[]
                 {
                     (UserA, RoleNames.Officer, "Ula Writer"), (Patrol, RoleNames.Officer, "Pat Rolman"),
                     (Sergeant, RoleNames.Supervisor, "Sam Sergeant"), (Analyst, RoleNames.Analyst, "Ann Analyst"),
                 })
        {
            UserRoles[user] = role;
            UserNames[user] = name;
            UserAgencies[user] = AgencyA;
        }
    }

    private static DateTime YearsAgo(int years) => DateTime.UtcNow.Date.AddYears(-years).AddDays(-10);
    private static DateTime Yesterday => DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-1).AddHours(14), DateTimeKind.Unspecified);

    private static OfficerChoice Arresting(Guid userId) => new(OfficerOfRecordRoles.Arresting, userId);
    private static OfficerChoice Transporting(Guid userId) => new(OfficerOfRecordRoles.Transporting, userId);
    private static OfficerChoice Assisting(Guid userId) => new(OfficerOfRecordRoles.Assisting, userId);

    /// <summary>An arrest of <paramref name="nameId"/> yesterday, by the current user, under their lock.</summary>
    private async Task<Arrest> ArrestAsync(Guid nameId)
    {
        var number = await Send(new CreateArrestCommand(nameId, Yesterday, [], NextIncidentNumber("AR-")));
        Arrest arrest;
        await using (var db = CreateDb())
            arrest = await db.Arrests.AsNoTracking().IgnoreQueryFilters().SingleAsync(a => a.RecordNumber == number);
        await Send(new AcquireArrestLockCommand(arrest.Id));
        return arrest;
    }

    private Task SaveAsync(
        Arrest arrest, IReadOnlyList<OfficerChoice>? officers, DateTime? arrestedAt = null, Guid? nameId = null,
        IReadOnlyCollection<Guid>? linkIncidents = null, NameSnapshotInput? atTimeOfName = null,
        IReadOnlyCollection<Guid>? unlinkIncidents = null, IReadOnlyList<ArrestChargeInput>? charges = null, Guid? primaryIncidentId = null) =>
        Send(Versioned(new SaveArrestPageCommand(arrest.Id, nameId ?? arrest.NameId!.Value, arrestedAt ?? arrest.ArrestedAt,
            arrest.ArrestTypeId, arrest.ArrestNum ?? string.Empty, PrimaryIncidentId: primaryIncidentId, IncidentIdsToAdd: linkIncidents, IncidentIdsToRemove: unlinkIncidents,
            AtTimeOfName: atTimeOfName, Officers: officers, Charges: charges)));

    private async Task<List<(Guid UserId, RecordAccessReason Reason)>> GrantsAsync(Guid arrestId)
    {
        await using var db = CreateDb();
        return (await db.RecordAccessGrants.AsNoTracking().IgnoreQueryFilters()
                .Where(g => g.RecordId == arrestId
                            && (g.Reason == RecordAccessReason.Author || g.Reason == RecordAccessReason.OfficerOfRecord))
                .Select(g => new { g.UserId, g.Reason }).ToListAsync())
            .Select(g => (g.UserId, g.Reason)).OrderBy(g => g.Reason).ThenBy(g => g.UserId).ToList();
    }

    private async Task<RecordRestrictions> FlagsAsync(Guid arrestId)
    {
        await using var db = CreateDb();
        return await db.RestrictedRecords.Where(r => r.RecordId == arrestId).Select(r => r.Flags).SingleOrDefaultAsync();
    }

    [Fact]
    public async Task A_new_arrest_names_its_writer_and_the_page_names_each_officer_in_their_part()
    {
        var arrest = await ArrestAsync(await CreateNameAsync("ADULT", "ALEX", YearsAgo(40)));

        var created = Assert.Single((await Send(new GetArrestByIdQuery(arrest.Id)))!.Officers);
        Assert.Equal((OfficerOfRecordRoles.Arresting, (Guid?)UserA, "Ula Writer"), (created.Role, created.UserId, created.Name));
        Assert.Equal([(UserA, RecordAccessReason.Author), (UserA, RecordAccessReason.OfficerOfRecord)], await GrantsAsync(arrest.Id));

        await SaveAsync(arrest, [Assisting(Sergeant), new(OfficerOfRecordRoles.Transporting, null, "Tom Trooper", "Texas DPS", "t-5"), Arresting(Patrol)]);

        var shown = (await Send(new GetArrestByIdQuery(arrest.Id)))!.Officers;
        Assert.Equal(["Arresting:Pat Rolman", "Transporting:Tom Trooper (#T-5), Texas DPS", "Assisting:Sam Sergeant"],
            shown.Select(o => $"{o.Role}:{OfficerOfRecord.Describe(o.Name, o.BadgeNumber, o.OtherAgency)}"));
        // The writer keeps their own grant; the arresting officer gets one; the others none.
        Assert.Equal([(UserA, RecordAccessReason.Author), (Patrol, RecordAccessReason.OfficerOfRecord)], await GrantsAsync(arrest.Id));
        // The list carries them too, for its "Officer" column.
        var listed = (await Send(new GetArrestsPageQuery(PageSize: 100))).Items.Single(a => a.Id == arrest.Id);
        Assert.Equal(Patrol, listed.Officers.Single(o => o.Role == OfficerOfRecordRoles.Arresting).UserId);

        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.AsNoTracking()
            .SingleAsync(a => a.AggregateId == arrest.Id && a.ActionType == "OfficersChanged");
        Assert.Equal("Officers of record changed: arresting officer Pat Rolman named; transporting officer Tom Trooper (#T-5), Texas DPS "
                     + "named; assisting officer Sam Sergeant named; arresting officer Ula Writer taken off.", audit.Message);
    }

    [Fact]
    public async Task The_arresting_officer_is_one_who_may_write_arrests_and_stays_named()
    {
        var arrest = await ArrestAsync(await CreateNameAsync("ADULT", "BLAIR", YearsAgo(35)));

        var cannot = await Assert.ThrowsAsync<DomainException>(() => SaveAsync(arrest, [Arresting(Analyst)]));
        Assert.Equal(("officers.arresting.cannot-act", "Ann Analyst cannot be the arresting officer: they may not work on this arrest."),
            (cannot.Code, cannot.Message));
        // An analyst may drive or assist; the arrest keeps an arresting officer.
        await SaveAsync(arrest, [Arresting(UserA), Transporting(Analyst)]);
        Assert.Equal("officers.arresting.required", (await Assert.ThrowsAsync<DomainException>(() => SaveAsync(arrest, [Transporting(Analyst)]))).Code);
        Assert.Equal("officers.repeated", (await Assert.ThrowsAsync<DomainException>(() =>
            SaveAsync(arrest, [Arresting(UserA), Transporting(Analyst), Assisting(Analyst)]))).Code);

        // The choices say who may arrest.
        var choices = await Send(new GetArrestOfficerChoicesQuery());
        Assert.False(choices.Single(c => c.UserId == Analyst).CanReport);
        Assert.True(choices.Single(c => c.UserId == Patrol).CanReport);
    }

    [Fact]
    public async Task A_save_that_may_make_the_arrest_juvenile_names_no_other_arresting_officer_whoever_they_are()
    {
        var arrest = await ArrestAsync(await CreateNameAsync("YOUNG", "ADULT", YearsAgo(19)));
        Assert.Equal(RecordRestrictions.None, await FlagsAsync(arrest.Id));
        var fiveYearsAgo = DateTime.SpecifyKind(YearsAgo(5).AddDays(20).AddHours(14), DateTimeKind.Unspecified);
        var juvenile = await CreateNameAsync("YOUNG", "JUVENILE", YearsAgo(15));
        var report = await CreateIncidentAsync();
        var youngerCopy = new NameSnapshotInput(NameTypes.Person, "YOUNG", "ADULT", DateOfBirth: YearsAgo(15));
        Guid charge;
        await using (var db = CreateDb())
        {
            var burglary = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "BURGLARY OF BUILDING", "Burglary", "A", "Property", "220",
                OffenseLevel.StateJailFelony, false, "PC", "30.02(c)(1)", "22990004");
            db.Charges.Add(burglary);
            await db.SaveChangesAsync();
            charge = burglary.Id;
        }

        // Moving the date, choosing another arrestee, linking a report, changing the copy's date of birth or dating a charge, and naming
        // another arresting officer in one save: refused alike for an officer who lacks the juvenile category and a
        // supervisor who holds it. Nothing saved.
        foreach (var officer in new[] { Patrol, Sergeant })
        {
            foreach (var save in new Func<Task>[]
                     {
                         () => SaveAsync(arrest, [Arresting(officer)], arrestedAt: fiveYearsAgo),
                         () => SaveAsync(arrest, [Arresting(officer)], nameId: juvenile),
                         () => SaveAsync(arrest, [Arresting(officer)], linkIncidents: [report]),
                         () => SaveAsync(arrest, [Arresting(officer)], atTimeOfName: youngerCopy),
                         () => SaveAsync(arrest, [Arresting(officer)], charges: [new(charge, OffenseDate: DateOnly.FromDateTime(fiveYearsAgo))]),
                     })
            {
                var refused = await Assert.ThrowsAsync<DomainException>(save);
                Assert.Equal("officers.arresting.date-changed", refused.Code);
                Assert.DoesNotContain("juvenile", refused.Message, StringComparison.OrdinalIgnoreCase);
            }
            Assert.Equal(RecordRestrictions.None, await FlagsAsync(arrest.Id));
        }

        // The writer may keep themselves in that save, and a driver may be named in it; the arrest becomes Juvenile.
        await SaveAsync(arrest, [Arresting(UserA), Transporting(Patrol)], arrestedAt: fiveYearsAgo);
        Assert.Equal(RecordRestrictions.Juvenile, await FlagsAsync(arrest.Id));

        // Once it is Juvenile, an officer who lacks the category is refused as one who may not work on it; a supervisor who
        // holds it is named, and gets the grant.
        arrest = await StoredAsync(arrest.Id);
        Assert.Equal("officers.arresting.cannot-act", (await Assert.ThrowsAsync<DomainException>(() =>
            SaveAsync(arrest, [Arresting(Patrol)]))).Code);
        await SaveAsync(arrest, [Arresting(Sergeant)]);
        Assert.Contains((Sergeant, RecordAccessReason.OfficerOfRecord), await GrantsAsync(arrest.Id));
    }

    [Fact]
    public async Task An_arrest_with_no_copy_of_its_arrestee_yet_names_its_officers_and_gets_the_copy()
    {
        // An older or imported arrest: no copy of the arrestee. The save makes one from the same name, whose date of birth
        // the juvenile rule reads already, so naming another arresting officer in it is no juvenile change.
        var arrest = await ArrestAsync(await CreateNameAsync("ADULT", "ELLIS", YearsAgo(30)));
        await using (var db = CreateDb())
            await db.ArrestNameSnapshots.IgnoreQueryFilters().Where(s => s.ArrestId == arrest.Id).ExecuteDeleteAsync();

        await SaveAsync(await StoredAsync(arrest.Id), [Arresting(Patrol)]);

        Assert.Contains((Patrol, RecordAccessReason.OfficerOfRecord), await GrantsAsync(arrest.Id));
        await using (var db = CreateDb())
            Assert.True(await db.ArrestNameSnapshots.IgnoreQueryFilters().AnyAsync(s => s.ArrestId == arrest.Id));
    }

    [Fact]
    public async Task A_first_copy_typed_by_a_user_who_may_not_read_the_name_counts_as_a_change_whatever_it_holds()
    {
        // Compared with the name's own date of birth, the answer would tell a user without name.read whether they guessed it.
        var arrest = await ArrestAsync(await CreateNameAsync("ADULT", "GRAY", YearsAgo(30)));
        await using (var db = CreateDb())
            await db.ArrestNameSnapshots.IgnoreQueryFilters().Where(s => s.ArrestId == arrest.Id).ExecuteDeleteAsync();
        var sameAsTheName = new NameSnapshotInput(NameTypes.Person, "ADULT", "GRAY", DateOfBirth: YearsAgo(30));

        ActWith(RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.NameRead).ToHashSet(StringComparer.Ordinal));
        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            SaveAsync(arrest, [Arresting(Patrol)], atTimeOfName: sameAsTheName));
        Assert.Equal("officers.arresting.date-changed", refused.Code);

        // The same save by a user who may read the name: its date of birth is the name's, so no change.
        ActWith(null);
        await SaveAsync(arrest, [Arresting(Patrol)], atTimeOfName: sameAsTheName);
        Assert.Contains((Patrol, RecordAccessReason.OfficerOfRecord), await GrantsAsync(arrest.Id));
    }

    [Fact]
    public async Task Taking_a_report_off_the_arrest_names_no_other_arresting_officer_in_the_same_save()
    {
        var arrest = await ArrestAsync(await CreateNameAsync("ADULT", "HALE", YearsAgo(30)));
        var report = await CreateIncidentAsync();
        await SaveAsync(arrest, null, linkIncidents: [report]);

        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            SaveAsync(arrest, [Arresting(Patrol)], unlinkIncidents: [report]));
        Assert.Equal("officers.arresting.date-changed", refused.Code);
        Assert.DoesNotContain(await GrantsAsync(arrest.Id), g => g.UserId == Patrol);
    }

    /// <summary>
    /// Whether or not the save changes a link: it may keep the arrest on a primary incident hidden from the user by a new one (roadmap 1.27),
    /// and an answer for that alone would tell them of it.
    /// </summary>
    [Fact]
    public async Task Choosing_another_primary_report_names_no_other_arresting_officer_in_the_same_save()
    {
        var arrest = await ArrestAsync(await CreateNameAsync("ADULT", "IVES", YearsAgo(30)));
        var report = await CreateIncidentAsync();
        await SaveAsync(arrest, null, linkIncidents: [report]);

        var refused = await Assert.ThrowsAsync<DomainException>(() => SaveAsync(arrest, [Arresting(Patrol)], primaryIncidentId: report));
        Assert.Equal("officers.arresting.date-changed", refused.Code);
        Assert.DoesNotContain(await GrantsAsync(arrest.Id), g => g.UserId == Patrol);

        await SaveAsync(arrest, null, primaryIncidentId: report);
        await SaveAsync(arrest, [Arresting(Patrol)], primaryIncidentId: report);
        Assert.Contains((Patrol, RecordAccessReason.OfficerOfRecord), await GrantsAsync(arrest.Id));
    }

    [Fact]
    public async Task The_rebuild_gives_the_arresting_officer_their_grant_back_and_takes_a_stale_one_away()
    {
        var arrest = await ArrestAsync(await CreateNameAsync("ADULT", "FINN", YearsAgo(30)));
        await SaveAsync(arrest, [Arresting(Patrol), Transporting(Sergeant)]);
        await using (var db = CreateDb())
        {
            // The arresting officer's grant lost, and one left behind for someone no longer named.
            db.Set<RecordAccessGrant>().RemoveRange(await db.Set<RecordAccessGrant>().IgnoreQueryFilters()
                .Where(g => g.RecordId == arrest.Id && g.Reason == RecordAccessReason.OfficerOfRecord).ToListAsync());
            db.Set<RecordAccessGrant>().Add(new RecordAccessGrant(JurisdictionId, AgencyA, RestrictableRecordTypes.Arrest, arrest.Id, Analyst,
                RecordAccessReason.OfficerOfRecord, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        var acting = Acting;
        ActAs(Guid.Empty, Guid.Empty);
        await using (var db = CreateDb())
            await new Shared.Infrastructure.Persistence.RecordRestrictionMaintenance(db).RecomputeAsync(null, CancellationToken.None);
        ActAs(acting.UserId, acting.AgencyId);

        // The driver holds none; the arresting officer's is back, the stale one gone.
        Assert.Equal([(UserA, RecordAccessReason.Author), (Patrol, RecordAccessReason.OfficerOfRecord)], await GrantsAsync(arrest.Id));
    }

    [Fact]
    public async Task Naming_an_officer_never_opens_a_restricted_arrest_to_them()
    {
        var arrest = await ArrestAsync(await CreateNameAsync("ADULT", "CASEY", YearsAgo(30)));
        // A supervisor restricts it; its writer still works on it.
        ActInRole(RoleNames.Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, arrest.Id, RestrictionCategories.Sensitive, "Officer-involved shooting."));
        ActWith(null);
        arrest = await StoredAsync(arrest.Id);

        var refused = await Assert.ThrowsAsync<DomainException>(() => SaveAsync(arrest, [Arresting(Patrol)]));
        Assert.Equal("officers.arresting.cannot-act", refused.Code);
        Assert.DoesNotContain("restrict", refused.Message, StringComparison.OrdinalIgnoreCase);

        // As the driver they are named, and the arrest stays closed to them.
        await SaveAsync(arrest, [Arresting(UserA), Transporting(Patrol)]);
        Assert.DoesNotContain(await GrantsAsync(arrest.Id), g => g.UserId == Patrol);
    }

    [Fact]
    public async Task The_print_names_the_arresting_transporting_and_assisting_officers()
    {
        var arrest = await ArrestAsync(await CreateNameAsync("ADULT", "DREW", YearsAgo(30)));
        await SaveAsync(arrest, [Arresting(Patrol), Transporting(Patrol), Assisting(Sergeant),
            new(OfficerOfRecordRoles.Assisting, null, "Tom Trooper", "Texas DPS", "T-5")]);

        var front = Assert.IsType<ReportFields>((await Send(new PrintArrestReportCommand(arrest.Id))).Sections
            .Single(s => s.Code == PrintSections.Front).Blocks[0]).Fields.ToDictionary(f => f.Label, f => f.Value);

        Assert.Equal("Pat Rolman", front["Arresting officer"]);
        Assert.Equal("Pat Rolman", front["Transporting officer"]);
        Assert.Equal("Sam Sergeant; Tom Trooper (#T-5), Texas DPS", front["Assisting officers"]);
        Assert.Equal("Ula Writer", front["Entered by"]);
    }

    [Fact]
    public async Task An_arrest_from_before_officers_were_named_prints_that_none_is()
    {
        var arrest = await ArrestAsync(await CreateNameAsync("ADULT", "EMERY", YearsAgo(30)));
        await using (var db = CreateDb())
            await db.OfficersOfRecord.Where(o => o.OwnerId == arrest.Id).ExecuteDeleteAsync();

        var front = Assert.IsType<ReportFields>((await Send(new PrintArrestReportCommand(arrest.Id))).Sections
            .Single(s => s.Code == PrintSections.Front).Blocks[0]).Fields.ToDictionary(f => f.Label, f => f.Value);

        Assert.Equal("Not named", front["Arresting officer"]);
        Assert.False(front.ContainsKey("Transporting officer"));
        Assert.False(front.ContainsKey("Assisting officers"));
    }

    [Fact]
    public async Task A_new_citations_issuing_officer_is_the_user_creating_it_with_their_badge()
    {
        await using (var db = CreateDb())
        {
            var personnel = Personnel.Create(JurisdictionId, AgencyA, UserA);
            personnel.SetBadgeNumber("b-12", "Ula Writer");
            db.Personnel.Add(personnel);
            await db.SaveChangesAsync();
        }

        var number = await Send(new CreateCitationCommand("Speeding", Yesterday, []));

        await using (var db = CreateDb())
        {
            var citationId = await db.Citations.IgnoreQueryFilters().Where(c => c.RecordNumber == number).Select(c => c.Id).SingleAsync();
            var profile = await db.CitationOfficerProfiles.IgnoreQueryFilters().SingleAsync(p => p.CitationId == citationId);
            Assert.Equal(("Ula Writer", "B-12", (string?)null, (string?)null), (profile.OfficerName, profile.BadgeOrIdentifier, profile.Title, profile.UnitNumber));
        }

        // An account with no name yet gives the citation no officer to print, rather than its email or "Unnamed user".
        UserNames.Remove(UserA);
        var unnamed = await Send(new CreateCitationCommand("Speeding again", Yesterday, []));
        await using (var db = CreateDb())
        {
            var citationId = await db.Citations.IgnoreQueryFilters().Where(c => c.RecordNumber == unnamed).Select(c => c.Id).SingleAsync();
            Assert.False(await db.CitationOfficerProfiles.IgnoreQueryFilters().AnyAsync(p => p.CitationId == citationId));
        }
    }

    private async Task<Arrest> StoredAsync(Guid arrestId)
    {
        await using var db = CreateDb();
        return await db.Arrests.AsNoTracking().IgnoreQueryFilters().SingleAsync(a => a.Id == arrestId);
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
