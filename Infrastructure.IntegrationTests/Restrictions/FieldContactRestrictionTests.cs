using System.Text.Json;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Organization.Commands;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;
using Modules.Records.Domain.FieldContacts;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Roadmap 1.17 PR 3 (D17, D18): a field contact is restrictable as a report is. A contact about a juvenile is Juvenile from
/// the save that makes it so; a person may mark one Sensitive or Internal; a unit's default and a source record's restrictions
/// reach it in its creating save. Whoever does not qualify cannot open, list, count or search it, and is not told it exists.
/// Sight is asked of the query filter (the aggregate) and of <c>WhereVisibleTo</c> (the read model), which must agree; what
/// the requests show is <c>FieldContactReadTests</c>'. Runs the real pipeline on in-memory SQLite.
/// </summary>
public sealed class FieldContactRestrictionTests : MasterIndexHarness
{
    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid Supervisor = Guid.NewGuid();
    private static readonly Guid Commander = Guid.NewGuid();
    private static readonly Guid Partner = Guid.NewGuid();

    private readonly Organizations _organization = new();

    protected override void ConfigureServices(IServiceCollection services) =>
        services.AddSingleton<IUserOrganization>(_organization);

    private void As(Guid user, string role)
    {
        ActAs(user, AgencyA);
        ActWith(RolePermissions.For(role));
    }

    private static DateTime YearsAgo(int years) => DateTime.UtcNow.Date.AddYears(-years).AddDays(-10);

    private async Task<Name> NameAsync(DateTime? dateOfBirth)
    {
        var id = await CreateNameAsync("YOUNG", "SAM" + Guid.NewGuid().ToString("N")[..6], dateOfBirth);
        await using var db = CreateDb();
        return await db.Names.IgnoreQueryFilters().AsNoTracking().SingleAsync(n => n.Id == id);
    }

    /// <summary>A contact <paramref name="author"/> records, as an officer.</summary>
    private async Task<FieldContact> ContactAsync(Guid author, params FieldContactPersonInput[] persons)
    {
        var place = await CreateLocationAsync("Main " + Guid.NewGuid().ToString("N")[..6]);
        As(author, RoleNames.Officer);
        var contact = TestFieldContacts.New(JurisdictionId, AgencyA, place, author, persons);
        await using var db = CreateDb();
        db.FieldContacts.Add(contact);
        await db.SaveChangesAsync();
        return contact;
    }

    /// <summary>A contact by UserA with an adult who is not identified: nothing on it restricts it.</summary>
    private Task<FieldContact> OpenContactAsync() => ContactAsync(UserA, TestFieldContacts.Unidentified(30, 40));

    /// <summary>Whether <paramref name="user"/> sees the contact: opening it, listing it and counting it must agree.</summary>
    private async Task<bool> SeesAsync(Guid contactId, Guid user, string role)
    {
        As(user, role);
        return await SeesAsync(contactId);
    }

    private async Task<bool> SeesAsync(Guid contactId)
    {
        await using var db = CreateDb();
        var opened = await db.FieldContacts.AnyAsync(c => c.Id == contactId);
        Assert.Equal(opened, await db.FieldContacts.WhereVisibleTo(db.Access).AnyAsync(c => c.Id == contactId));
        Assert.Equal(opened, await db.FieldContactReadModels.WhereVisibleTo(db.Access).AnyAsync(c => c.Id == contactId));
        Assert.Equal(opened, await db.FieldContactReadModels.WhereVisibleTo(db.Access).CountAsync(c => c.Id == contactId) == 1);
        // Its people are read only through it.
        Assert.Equal(opened, await db.FieldContacts.SelectMany(c => c.Persons).AnyAsync(p => p.FieldContactId == contactId));
        return opened;
    }

    private async Task<RecordRestrictions> FlagsAsync(Guid contactId)
    {
        await using var db = CreateDb();
        return (await db.RestrictedRecords.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(r => r.RecordId == contactId))?.Flags
            ?? RecordRestrictions.None;
    }

    private async Task SetAsync(string key, string value)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, key, value));
        await db.SaveChangesAsync();
    }

    // ── Juvenile (D15) ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_contact_with_a_sixteen_year_old_is_seen_only_by_qualified_users_and_its_author()
    {
        var child = await NameAsync(YearsAgo(16));
        var contact = await ContactAsync(UserA, TestFieldContacts.Named(child, UserA));

        Assert.Equal(RecordRestrictions.Juvenile, await FlagsAsync(contact.Id));
        await using (var db = CreateDb())
            Assert.Equal(RestrictableRecordTypes.FieldContact, (await db.RestrictedRecords.SingleAsync(r => r.RecordId == contact.Id)).RecordType);

        Assert.False(await SeesAsync(contact.Id, Officer, RoleNames.Officer));
        Assert.True(await SeesAsync(contact.Id, Supervisor, RoleNames.Supervisor)); // restricted.juvenile
        Assert.True(await SeesAsync(contact.Id, UserA, RoleNames.Officer)); // the author

        // No user, or none who can be asked for: denied, and read in system mode only.
        ActAs(Guid.Empty, AgencyA);
        Assert.False(await SeesAsync(contact.Id));
        await using (var db = CreateDb())
        using (SystemAccess.Begin())
            Assert.True(await db.FieldContacts.AnyAsync(c => c.Id == contact.Id));

        // The change has its row, in the contact's agency.
        await using (var db = CreateDb())
        {
            var row = await db.AuditLogReadModels.IgnoreQueryFilters()
                .SingleAsync(a => a.AggregateId == contact.Id && a.ActionType == "RecordRestrictionApplied");
            Assert.Equal((AgencyA, "FieldContact"), (row.AgencyId!.Value, row.RecordType));
        }
    }

    [Theory]
    [InlineData(FieldContactPersonRole.Contacted, 16, true)]
    [InlineData(FieldContactPersonRole.Driver, 16, true)]
    [InlineData(FieldContactPersonRole.Passenger, 15, true)]
    [InlineData(FieldContactPersonRole.Companion, 12, true)]
    [InlineData(FieldContactPersonRole.Contacted, 17, false)] // an adult for criminal conduct in Texas
    public async Task A_child_in_any_role_restricts_the_contact_by_default(FieldContactPersonRole role, int age, bool restricted)
    {
        var name = await NameAsync(YearsAgo(age));
        var known = await ContactAsync(UserA, TestFieldContacts.Named(name, UserA, role));
        // Someone nobody has identified, by the high end of the officer's estimate.
        var estimated = await ContactAsync(UserA, TestFieldContacts.Unidentified(age - 2, age, role));

        Assert.Equal(!restricted, await SeesAsync(known.Id, Officer, RoleNames.Officer));
        Assert.Equal(!restricted, await SeesAsync(estimated.Id, Officer, RoleNames.Officer));
    }

    [Fact]
    public async Task An_agency_may_leave_passengers_and_companions_out_and_never_the_persons_the_contact_is_about()
    {
        await SetAsync(ConfigurationKeys.FieldContactJuvenileRestrictionRoles, nameof(FieldContactPersonRole.Contacted));

        var companion = await ContactAsync(UserA, TestFieldContacts.Unidentified(30, 40), TestFieldContacts.Unidentified(12, 14, FieldContactPersonRole.Companion));
        var contacted = await ContactAsync(UserA, TestFieldContacts.Unidentified(12, 14));
        // Below the floor as stored (a row written by hand): the persons the contact is about restrict it all the same.
        var driver = await ContactAsync(UserA, TestFieldContacts.Unidentified(14, 16, FieldContactPersonRole.Driver));

        Assert.True(await SeesAsync(companion.Id, Officer, RoleNames.Officer));
        Assert.False(await SeesAsync(contacted.Id, Officer, RoleNames.Officer));
        Assert.False(await SeesAsync(driver.Id, Officer, RoleNames.Officer));
    }

    [Fact]
    public async Task A_person_of_unknown_age_does_not_restrict_the_contact()
    {
        var name = await NameAsync(null);
        var contact = await ContactAsync(UserA, TestFieldContacts.Named(name, UserA), TestFieldContacts.Unidentified(null, null));

        Assert.True(await SeesAsync(contact.Id, Officer, RoleNames.Officer));
    }

    [Fact]
    public async Task The_childs_name_is_hidden_with_the_contact_and_the_adult_drivers_is_not()
    {
        var child = await NameAsync(YearsAgo(15));
        var driver = await NameAsync(YearsAgo(40));
        var contact = await ContactAsync(UserA,
            TestFieldContacts.Named(driver, UserA, FieldContactPersonRole.Driver),
            TestFieldContacts.Named(child, UserA, FieldContactPersonRole.Passenger));

        async Task<(bool Child, bool Driver)> NamesSeenAsync()
        {
            await using var db = CreateDb();
            async Task<bool> Sees(Guid id)
            {
                var opened = await db.Names.AnyAsync(n => n.Id == id);
                Assert.Equal(opened, await db.NameReadModels.WhereVisibleTo(db.Access).AnyAsync(n => n.Id == id));
                return opened;
            }
            return (await Sees(child.Id), await Sees(driver.Id));
        }

        // The child is known only as a juvenile's record names them (D15): the name goes with the contact.
        Assert.False(await SeesAsync(contact.Id, Officer, RoleNames.Officer));
        Assert.Equal((false, true), await NamesSeenAsync());
        Assert.True(await SeesAsync(contact.Id, Supervisor, RoleNames.Supervisor));
        Assert.Equal((true, true), await NamesSeenAsync());
        Assert.True(await SeesAsync(contact.Id, UserA, RoleNames.Officer));
        Assert.Equal((true, true), await NamesSeenAsync());

        // A second contact names them in a part that restricts nobody, and brings the name into the open; the first, where the
        // child drove, stays hidden.
        var second = await NameAsync(YearsAgo(16));
        var drove = await ContactAsync(UserA, TestFieldContacts.Named(second, UserA, FieldContactPersonRole.Driver));
        await SetAsync(ConfigurationKeys.FieldContactJuvenileRestrictionRoles, "Contacted,Driver");
        As(Officer, RoleNames.Officer);
        await using (var db = CreateDb())
            Assert.False(await db.Names.AnyAsync(n => n.Id == second.Id));
        await ContactAsync(UserA, TestFieldContacts.Unidentified(30, 40), TestFieldContacts.Named(second, UserA, FieldContactPersonRole.Companion));
        Assert.False(await SeesAsync(drove.Id, Officer, RoleNames.Officer));
        await using (var db = CreateDb())
            Assert.True(await db.Names.AnyAsync(n => n.Id == second.Id));

        // The setting reached the contacts already there: a passenger no longer restricts the first one.
        Assert.True(await SeesAsync(contact.Id, Officer, RoleNames.Officer));
        Assert.Equal((true, true), await NamesSeenAsync());
    }

    [Fact]
    public async Task A_corrected_date_of_birth_restricts_the_contact_in_the_same_save_and_a_correction_back_opens_it()
    {
        var name = await NameAsync(YearsAgo(30));
        var contact = await ContactAsync(UserA, TestFieldContacts.Named(name, UserA));
        Assert.True(await SeesAsync(contact.Id, Officer, RoleNames.Officer));

        // The name record's date of birth.
        async Task CorrectNameAsync(DateTime birth)
        {
            As(UserA, RoleNames.Officer);
            await using var db = CreateDb();
            var stored = await db.Names.SingleAsync(n => n.Id == name.Id);
            db.Entry(stored).Property(n => n.DateOfBirth).CurrentValue = birth;
            await db.SaveChangesAsync();
        }
        await CorrectNameAsync(YearsAgo(15));
        Assert.False(await SeesAsync(contact.Id, Officer, RoleNames.Officer));
        await CorrectNameAsync(YearsAgo(30));
        Assert.True(await SeesAsync(contact.Id, Officer, RoleNames.Officer));

        // The contact's own copy of it, whose row is the person line's, not the contact's.
        As(UserA, RoleNames.Officer);
        await using (var db = CreateDb())
        {
            var stored = await db.FieldContacts.SingleAsync(c => c.Id == contact.Id);
            var copy = db.Entry(stored.Persons.Single()).Reference(p => p.Snapshot).TargetEntry!;
            copy.Property(nameof(ReportPersonSnapshot.DateOfBirth)).CurrentValue = YearsAgo(14);
            await db.SaveChangesAsync();
        }
        Assert.Equal(RecordRestrictions.Juvenile, await FlagsAsync(contact.Id));
        Assert.False(await SeesAsync(contact.Id, Officer, RoleNames.Officer));
    }

    [Fact]
    public async Task The_age_is_counted_on_the_day_at_the_place_not_the_day_in_UTC()
    {
        // Seventeen the day after an evening contact, whose UTC date is already the birthday.
        var evening = DateTime.UtcNow.Date.AddDays(-20).AddHours(22);
        var name = await NameAsync(evening.Date.AddDays(1).AddYears(-17));
        var place = await CreateLocationAsync();
        As(UserA, RoleNames.Officer);
        var contact = TestFieldContacts.New(JurisdictionId, AgencyA, place, UserA, evening, TestFieldContacts.Named(name, UserA));
        await using (var db = CreateDb())
        {
            db.FieldContacts.Add(contact);
            await db.SaveChangesAsync();
        }

        Assert.False(await SeesAsync(contact.Id, Officer, RoleNames.Officer));
    }

    [Fact]
    public async Task A_deleted_contact_keeps_its_restriction_and_a_rebuild_restores_what_a_save_missed()
    {
        var contact = await ContactAsync(UserA, TestFieldContacts.Unidentified(12, 14));
        var open = await OpenContactAsync();
        As(UserA, RoleNames.Officer);
        await using (var db = CreateDb())
        {
            foreach (var id in new[] { contact.Id, open.Id })
                (await db.FieldContacts.SingleAsync(c => c.Id == id)).SoftDelete(UserA, "Entered twice");
            await db.SaveChangesAsync();
        }
        Assert.Equal(RecordRestrictions.Juvenile, await FlagsAsync(contact.Id));

        // A supervisor sees deleted contacts (fieldcontact.delete); a records clerk, who holds restricted.juvenile, does not.
        async Task<List<Guid>> ListedAsync(Guid user, string role)
        {
            As(user, role);
            await using var db = CreateDb();
            return await db.FieldContactReadModels.WhereVisibleTo(db.Access).Select(c => c.Id).ToListAsync();
        }
        Assert.Equal(new[] { contact.Id, open.Id }.Order(), (await ListedAsync(Supervisor, RoleNames.Supervisor)).Order());
        Assert.Empty(await ListedAsync(Commander, RoleNames.Records));

        await using (var db = CreateDb())
            await db.Set<RestrictedRecord>().Where(r => r.RecordId == contact.Id).ExecuteDeleteAsync();
        ActWith(new HashSet<string> { Permissions.AdminMaintenance });
        await Send(new RebuildReadModelsCommand());
        Assert.Equal(RecordRestrictions.Juvenile, await FlagsAsync(contact.Id));
    }

    // ── Sensitive and Internal, by a person ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Sensitive_and_Internal_hide_a_contact_except_from_their_holders_its_author_and_its_list()
    {
        var contact = await OpenContactAsync();
        Assert.True(await SeesAsync(contact.Id, Officer, RoleNames.Officer));

        As(Supervisor, RoleNames.Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.FieldContact, contact.Id, RestrictionCategories.Sensitive, "An informant."));

        Assert.False(await SeesAsync(contact.Id, Officer, RoleNames.Officer));
        Assert.False(await SeesAsync(contact.Id, Officer, RoleNames.Records)); // restricted.juvenile only
        Assert.True(await SeesAsync(contact.Id, UserA, RoleNames.Officer));
        Assert.True(await SeesAsync(contact.Id, Commander, RoleNames.Command));

        // Listed by a holder, and shown to them with what it carries.
        (UserAgencies[Supervisor], UserAgencies[Partner]) = (AgencyA, AgencyA);
        As(Supervisor, RoleNames.Supervisor);
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.FieldContact, contact.Id, [Supervisor, Partner], []));
        var shown = await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.FieldContact, contact.Id));
        Assert.NotNull(shown);
        Assert.Equal((RestrictableRecordTypes.FieldContact, true), (shown.RecordType, shown.RecordNumber >= 70000));
        Assert.Equal([RestrictionCategories.Sensitive], shown.Categories);
        Assert.True(await SeesAsync(contact.Id, Partner, RoleNames.Officer));

        // Who cannot see it can do nothing with it, in the words of a contact that does not exist.
        As(Officer, RoleNames.Officer);
        ActWith(RolePermissions.For(RoleNames.Officer).Append(Permissions.RecordRestrict).ToHashSet(StringComparer.Ordinal));
        Assert.Null(await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.FieldContact, contact.Id)));
        async Task<string> RefusalAsync(Guid id) => (await Assert.ThrowsAnyAsync<Exception>(() => Send(new LiftRecordRestrictionCommand(
            RestrictableRecordTypes.FieldContact, id, RestrictionCategories.Sensitive, "Out of curiosity.")))).Message;
        Assert.Equal(await RefusalAsync(Guid.NewGuid()), await RefusalAsync(contact.Id));

        As(Supervisor, RoleNames.Supervisor);
        await Send(new LiftRecordRestrictionCommand(RestrictableRecordTypes.FieldContact, contact.Id, RestrictionCategories.Sensitive, "No longer needed."));
        Assert.True(await SeesAsync(contact.Id, Officer, RoleNames.Officer));

        // Internal, by a holder of it; another supervisor, who holds only Juvenile and Sensitive, is told nothing.
        As(Supervisor, RoleNames.Supervisor);
        ActWith(RolePermissions.For(RoleNames.Supervisor).Append(Permissions.RestrictedInternal).ToHashSet(StringComparer.Ordinal));
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.FieldContact, contact.Id, RestrictionCategories.Internal, "An officer is the subject."));
        Assert.False(await SeesAsync(contact.Id, Guid.NewGuid(), RoleNames.Supervisor));
        Assert.True(await SeesAsync(contact.Id, UserA, RoleNames.Officer));
    }

    [Fact]
    public async Task Marking_a_contact_releases_the_lock_of_a_holder_who_may_no_longer_see_it()
    {
        UserRoles[Officer] = RoleNames.Officer;
        var contact = await OpenContactAsync();
        As(Officer, RoleNames.Officer);
        await using (var db = CreateDb())
        {
            (await db.FieldContacts.SingleAsync(c => c.Id == contact.Id)).AcquireLock(new UserModificationContext(Officer), TimeSpan.FromMinutes(30));
            await db.SaveChangesAsync();
        }

        As(Supervisor, RoleNames.Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.FieldContact, contact.Id, RestrictionCategories.Sensitive, "An informant."));

        await using (var db = CreateDb())
        {
            Assert.Null((await db.FieldContacts.IgnoreQueryFilters().SingleAsync(c => c.Id == contact.Id)).LockedByUserId);
            var row = await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.AggregateId == contact.Id && a.EventType == "RecordLockReleased");
            Assert.Contains("field contact", row.Message, StringComparison.OrdinalIgnoreCase);
        }
        // Opening it for editing was no part in it.
        Assert.False(await SeesAsync(contact.Id, Officer, RoleNames.Officer));
    }

    [Fact]
    public async Task An_officer_named_on_the_contact_sees_it_by_that_part_and_one_present_does_not()
    {
        var contact = await ContactAsync(UserA, TestFieldContacts.Unidentified(12, 14));
        var owner = OfficerOwner.Of(contact);
        As(UserA, RoleNames.Officer);
        await using (var db = CreateDb())
        {
            db.OfficersOfRecord.Add(OfficerOfRecord.ForUser(owner, OfficerOfRecordRoles.Reporting, Partner, "Partner Officer", "118", 0, UserA, DateTime.UtcNow));
            db.OfficersOfRecord.Add(OfficerOfRecord.ForUser(owner, OfficerOfRecordRoles.Assisting, Officer, "Other Officer", "204", 1, UserA, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        Assert.True(await SeesAsync(contact.Id, Partner, RoleNames.Officer));
        Assert.False(await SeesAsync(contact.Id, Officer, RoleNames.Officer));
        await using (var db = CreateDb())
            Assert.Equal((RestrictableRecordTypes.FieldContact, RecordAccessReason.OfficerOfRecord), await db.RecordAccessGrants
                .Where(g => g.RecordId == contact.Id && g.UserId == Partner).Select(g => new ValueTuple<string, RecordAccessReason>(g.RecordType, g.Reason)).SingleAsync());
    }

    // ── A unit's default, a move to another unit, and a source record's restrictions (A9) ───────────────────────

    private async Task<(Guid Vice, Guid Patrol)> UnitsAsync(RecordRestrictions? viceDefault = null)
    {
        await using var db = CreateDb();
        var vice = OrgUnit.Create(JurisdictionId, AgencyA, "Vice", "VICE", OrgUnitKind.Unit, null, null);
        var patrol = OrgUnit.Create(JurisdictionId, AgencyA, "Patrol", "PAT", OrgUnitKind.Division, null, null);
        db.OrgUnits.AddRange(vice, patrol);
        await db.SaveChangesAsync();
        _organization.Assign(UserA, vice.Id);
        _organization.Assign(Partner, vice.Id);
        _organization.Assign(Officer, patrol.Id);
        if (viceDefault is { } category)
        {
            As(Supervisor, RoleNames.Supervisor);
            await Send(new SetUnitDefaultRestrictionCommand(vice.Id, category.ToString(), "Informants are named."));
        }
        return (vice.Id, patrol.Id);
    }

    [Fact]
    public async Task A_contact_of_a_unit_whose_records_are_Sensitive_carries_it_with_the_unit_on_its_list()
    {
        var (vice, _) = await UnitsAsync(RecordRestrictions.Sensitive);
        var contact = await OpenContactAsync();

        Assert.True(await SeesAsync(contact.Id, Partner, RoleNames.Officer)); // a member of the unit
        Assert.False(await SeesAsync(contact.Id, Officer, RoleNames.Officer));
        Assert.True(await SeesAsync(contact.Id, Commander, RoleNames.Command));

        await using var db = CreateDb();
        Assert.Equal(vice, (await db.FieldContacts.IgnoreQueryFilters().SingleAsync(c => c.Id == contact.Id)).OwningUnitId);
        var listed = await db.RecordAccessListEntries.SingleAsync(e => e.RecordId == contact.Id);
        Assert.Equal((RestrictableRecordTypes.FieldContact, vice, (int)RecordRestrictions.Sensitive), (listed.RecordType, listed.UnitId!.Value, listed.LimitedTo!.Value));
        Assert.Contains("field contact", (await db.AuditLogReadModels.IgnoreQueryFilters()
            .SingleAsync(a => a.AggregateId == contact.Id && a.EventType == "RecordRestrictionApplied")).Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_contact_is_moved_to_another_unit_by_who_routes_records_and_writes_contacts()
    {
        var (vice, patrol) = await UnitsAsync();
        var contact = await OpenContactAsync();

        As(Supervisor, RoleNames.Supervisor);
        await Send(new SetRecordOwningUnitCommand(RestrictableRecordTypes.FieldContact, contact.Id, patrol));
        await using (var db = CreateDb())
        {
            Assert.Equal(patrol, (await db.FieldContacts.SingleAsync(c => c.Id == contact.Id)).OwningUnitId);
            Assert.Equal(patrol, (await db.FieldContactReadModels.SingleAsync(c => c.Id == contact.Id)).OwningUnitId);
        }

        // Without the contact's write; and a contact the user cannot see is not found.
        ActWith(RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.FieldContactWrite).ToHashSet(StringComparer.Ordinal));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SetRecordOwningUnitCommand(RestrictableRecordTypes.FieldContact, contact.Id, vice)));
        var juvenile = await ContactAsync(UserA, TestFieldContacts.Unidentified(12, 14));
        As(Officer, RoleNames.Officer);
        ActWith(RolePermissions.For(RoleNames.Officer).Append(Permissions.RecordsRoute).ToHashSet(StringComparer.Ordinal));
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => Send(new SetRecordOwningUnitCommand(RestrictableRecordTypes.FieldContact, juvenile.Id, vice)));
        Assert.Contains("not found", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A citation by UserA, marked by the supervisor with <paramref name="categories"/>.</summary>
    private async Task<Guid> CitationAsync(params string[] categories)
    {
        As(UserA, RoleNames.Officer);
        var number = NextIncidentNumber("CT-");
        await Send(TestCitation(number));
        Guid id;
        await using (var db = CreateDb())
            id = await db.Citations.Where(c => c.CitationNum == number).Select(c => c.Id).SingleAsync();
        foreach (var category in categories)
        {
            As(Supervisor, RoleNames.Supervisor);
            ActWith(RolePermissions.For(RoleNames.Supervisor).Append(Permissions.RestrictedInternal).ToHashSet(StringComparer.Ordinal));
            await Send(new RestrictRecordCommand(RestrictableRecordTypes.Citation, id, category, "The driver is an informant."));
        }
        return id;
    }

    private static CreateCitationCommand TestCitation(string number) =>
        new("Speeding", DateTime.UtcNow.Date.AddDays(-3).AddHours(10), [], number);

    /// <summary>The contact PR 5's "record stop data" will make from <paramref name="citationId"/>, in one save with the copy.</summary>
    private Task<FieldContact> MadeFromAsync(Guid citationId, Guid author, params FieldContactPersonInput[] persons) =>
        MadeFromWithAsync(citationId, author, RolePermissions.For(RoleNames.Officer), persons);

    private async Task<FieldContact> MadeFromWithAsync(
        Guid citationId, Guid author, IReadOnlySet<string> permissions, params FieldContactPersonInput[] persons)
    {
        if (persons.Length == 0)
            persons = [TestFieldContacts.Unidentified(30, 40, FieldContactPersonRole.Driver)];
        var place = await CreateLocationAsync("Elm " + Guid.NewGuid().ToString("N")[..6]);
        ActAs(author, AgencyA);
        ActWith(permissions);
        var contact = TestFieldContacts.New(JurisdictionId, AgencyA, place, author, persons);
        await using var db = CreateDb();
        db.FieldContacts.Add(contact);
        await RestrictionCopy.AddToAsync(db, RestrictableRecordTypes.Citation, citationId, contact, author, CancellationToken.None);
        await db.SaveChangesAsync();
        return contact;
    }

    [Fact]
    public async Task A_contact_made_from_a_restricted_citation_carries_its_restrictions_and_access_list_from_the_first_save()
    {
        (UserAgencies[Supervisor], UserAgencies[Partner]) = (AgencyA, AgencyA);
        var citation = await CitationAsync(RestrictionCategories.Sensitive);
        As(Supervisor, RoleNames.Supervisor);
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Citation, citation, [Supervisor, Partner], []));

        var contact = await MadeFromAsync(citation, UserA);

        Assert.Equal(RecordRestrictions.Sensitive, await FlagsAsync(contact.Id));
        Assert.True(await SeesAsync(contact.Id, UserA, RoleNames.Officer));
        Assert.True(await SeesAsync(contact.Id, Partner, RoleNames.Officer)); // on the citation's list
        Assert.True(await SeesAsync(contact.Id, Commander, RoleNames.Command));
        Assert.False(await SeesAsync(contact.Id, Officer, RoleNames.Officer));

        await using var db = CreateDb();
        var entry = await db.RecordRestrictionLedger.SingleAsync(r => r.RecordId == contact.Id);
        // The decision stays the supervisor's; the row is the officer's, and neither names the citation or its reason.
        Assert.Equal((RecordRestrictions.Sensitive, Supervisor, RestrictableRecordTypes.FieldContact), (entry.Flag, entry.AppliedBy, entry.RecordType));
        Assert.StartsWith("Copied from the citation", entry.Reason);
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.AggregateId == contact.Id && (a.EventType == "RecordRestrictionApplied" || a.EventType == "RecordAccessListChanged")).ToListAsync();
        Assert.Equal(["RecordAccessListChanged", "RecordRestrictionApplied"], rows.Select(r => r.EventType).Order(StringComparer.Ordinal));
        Assert.All(rows, r => Assert.Equal((UserA, "FieldContact"), (r.UserId!.Value, r.RecordType)));
        Assert.DoesNotContain("informant", string.Concat(rows.Select(r => r.Message + r.Payload)));

        // Later changes are not mirrored either way.
        As(Supervisor, RoleNames.Supervisor);
        await Send(new LiftRecordRestrictionCommand(RestrictableRecordTypes.Citation, citation, RestrictionCategories.Sensitive, "No longer needed."));
        Assert.Equal(RecordRestrictions.Sensitive, await FlagsAsync(contact.Id));
    }

    [Fact]
    public async Task A_copied_list_lets_its_people_past_what_the_citation_carried_and_not_past_a_juvenile_on_the_contact()
    {
        foreach (var user in new[] { Supervisor, Commander, Partner, Officer })
            UserAgencies[user] = AgencyA;
        var (vice, _) = await UnitsAsync();
        _organization.Assign(Officer, vice);
        var citation = await CitationAsync(RestrictionCategories.Sensitive);
        As(Supervisor, RoleNames.Supervisor);
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Citation, citation, [Supervisor, Commander], [vice]));

        async Task<(bool User, bool Unit)> ListedSeeAsync(Guid contactId) =>
            (await SeesAsync(contactId, Commander, RoleNames.Officer), await SeesAsync(contactId, Officer, RoleNames.Officer));

        // The people the citation was opened to see the contact while it carries what the citation did.
        Assert.Equal((true, true), await ListedSeeAsync((await MadeFromAsync(citation, UserA)).Id));

        // The passenger is a child: nobody opened that to them.
        var passenger = await NameAsync(YearsAgo(15));
        var contact = await MadeFromAsync(citation, UserA, TestFieldContacts.Unidentified(30, 40, FieldContactPersonRole.Driver),
            TestFieldContacts.Named(passenger, UserA, FieldContactPersonRole.Passenger));
        Assert.Equal(RecordRestrictions.Sensitive | RecordRestrictions.Juvenile, await FlagsAsync(contact.Id));
        Assert.Equal((false, false), await ListedSeeAsync(contact.Id));
        Assert.True(await SeesAsync(contact.Id, UserA, RoleNames.Officer)); // the author

        As(Supervisor, RoleNames.Supervisor);
        var shown = await Send(new GetRecordRestrictionsQuery(RestrictableRecordTypes.FieldContact, contact.Id));
        Assert.All(shown!.Users, u => Assert.Equal(["Sensitive"], u.LimitedTo));
        Assert.Equal(["Sensitive"], Assert.Single(shown.Units).LimitedTo);

        // Nor when a passenger taken for an adult turns out to be a child, until the date of birth is put right.
        var companion = await NameAsync(YearsAgo(30));
        var corrected = await MadeFromAsync(citation, UserA, TestFieldContacts.Named(companion, UserA, FieldContactPersonRole.Passenger));
        async Task BornAsync(DateTime birth)
        {
            As(UserA, RoleNames.Officer);
            await using var db = CreateDb();
            var stored = await db.Names.SingleAsync(n => n.Id == companion.Id);
            db.Entry(stored).Property(n => n.DateOfBirth).CurrentValue = birth;
            await db.SaveChangesAsync();
        }
        Assert.Equal((true, true), await ListedSeeAsync(corrected.Id));
        await BornAsync(YearsAgo(15));
        Assert.Equal((false, false), await ListedSeeAsync(corrected.Id));
        await BornAsync(YearsAgo(30));
        Assert.Equal((true, true), await ListedSeeAsync(corrected.Id));

        // The rebuild restores the same grants.
        ActWith(new HashSet<string> { Permissions.AdminMaintenance });
        await Send(new RebuildReadModelsCommand());
        Assert.Equal((false, false), await ListedSeeAsync(contact.Id));
        Assert.Equal((true, true), await ListedSeeAsync(corrected.Id));

        // Someone who holds what it carries now decides about the contact itself: listed again by them, the user sees it all.
        As(Supervisor, RoleNames.Supervisor);
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.FieldContact, contact.Id, [Supervisor], []));
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.FieldContact, contact.Id, [Supervisor, Commander], []));
        Assert.Equal((true, false), await ListedSeeAsync(contact.Id));
    }

    [Fact]
    public async Task A_supervisor_on_a_copied_list_who_marks_the_contact_Internal_keeps_sight_of_it()
    {
        (UserAgencies[Supervisor], UserAgencies[Partner]) = (AgencyA, AgencyA);
        var citation = await CitationAsync(RestrictionCategories.Sensitive);
        As(Supervisor, RoleNames.Supervisor);
        await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Citation, citation, [Supervisor, Partner], []));
        var contact = await MadeFromAsync(citation, UserA);

        // restricted.internal is not a supervisor's: only their place on the list shows them the contact afterwards.
        Assert.DoesNotContain(Permissions.RestrictedInternal, RolePermissions.For(RoleNames.Supervisor));
        As(Supervisor, RoleNames.Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.FieldContact, contact.Id, RestrictionCategories.Internal, "Names an officer."));

        Assert.True(await SeesAsync(contact.Id, Supervisor, RoleNames.Supervisor));
        Assert.False(await SeesAsync(contact.Id, Partner, RoleNames.Officer)); // listed for Sensitive only

        // The list's rows: one for the copy, and one that says the supervisor's place on it was widened, not that they were added.
        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters()
            .Where(a => a.AggregateId == contact.Id && a.EventType == "RecordAccessListChanged").ToListAsync();
        Assert.Equal(2, rows.Count);
        var widened = JsonDocument.Parse(Assert.Single(rows, r => r.UserId == Supervisor).Payload).RootElement;
        Assert.False(widened.TryGetProperty("usersAdded", out _));
        Assert.Equal((Supervisor, "Sensitive", "Sensitive,Internal"), (widened.GetProperty("listedUserId").GetGuid(),
            string.Join(',', widened.GetProperty("limitedToBefore").EnumerateArray()), string.Join(',', widened.GetProperty("limitedToNow").EnumerateArray())));
    }

    [Fact]
    public async Task A_contact_made_from_an_open_citation_is_open_and_a_hidden_or_sealed_source_makes_none()
    {
        var open = await CitationAsync();
        Assert.True(await SeesAsync((await MadeFromAsync(open, UserA)).Id, Officer, RoleNames.Officer));

        var hidden = await CitationAsync(RestrictionCategories.Internal);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => MadeFromAsync(hidden, Officer));
        Assert.Contains("not found", refused.Message);

        var sealedCitation = await CitationAsync(RestrictionCategories.Sensitive);
        await using (var db = CreateDb())
            await db.Set<RestrictedRecord>().Where(r => r.RecordId == sealedCitation)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Restrictions, (int)(RecordRestrictions.Sensitive | RecordRestrictions.Sealed)));
        // The author sees it still, whatever it carries short of a seal; a sealed one is not there for them (3.3 D18), and the
        // custodian of records, who sees it, cannot copy it either.
        Assert.Contains("not found", (await Assert.ThrowsAsync<InvalidOperationException>(() => MadeFromAsync(sealedCitation, UserA))).Message);
        Assert.Equal("record.sealed", (await Assert.ThrowsAsync<DomainException>(() =>
            MadeFromWithAsync(sealedCitation, UserA, Permissions.All.ToHashSet()))).Code);

        // Under an order of nondisclosure it is open to every reader in the agency, and a copy of it would not be under the order.
        var nondisclosed = await CitationAsync();
        await RestrictFromPublicAsync(CourtOrders.CitationRecord, nondisclosed);
        Assert.Equal("record.nondisclosed", (await Assert.ThrowsAsync<DomainException>(() => MadeFromAsync(nondisclosed, UserA))).Code);
        await using (var db = CreateDb())
            Assert.Equal(1, await db.FieldContacts.IgnoreQueryFilters().CountAsync());
    }

    [Theory]
    [InlineData(RestrictionCategories.Sensitive)]
    [InlineData(RestrictionCategories.Internal)]
    public async Task A_copied_restriction_and_the_units_default_meet_in_one_save(string onTheCitation)
    {
        var citation = await CitationAsync(onTheCitation);
        var (vice, _) = await UnitsAsync(RecordRestrictions.Sensitive);

        var contact = await MadeFromAsync(citation, UserA);

        var expected = RecordRestrictions.Sensitive | Enum.Parse<RecordRestrictions>(onTheCitation);
        Assert.Equal(expected, await FlagsAsync(contact.Id));
        await using (var db = CreateDb())
        {
            var ledger = await db.RecordRestrictionLedger.Where(r => r.RecordId == contact.Id).ToListAsync();
            Assert.Equal(ledger.Count, ledger.Select(r => r.Flag).Distinct().Count());
            // The unit is let past its own default only, and not at all where the copied list decides the category.
            var unit = await db.RecordAccessListEntries.SingleOrDefaultAsync(e => e.RecordId == contact.Id && e.UnitId == vice);
            Assert.Equal(onTheCitation == RestrictionCategories.Internal ? (int)RecordRestrictions.Sensitive : null, unit?.LimitedTo);
        }
        Assert.False(await SeesAsync(contact.Id, Partner, RoleNames.Officer));
        Assert.True(await SeesAsync(contact.Id, UserA, RoleNames.Officer));
    }

    // ── The audit trail ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Opening_a_restricted_contact_writes_its_own_row_and_a_refused_attempt_another()
    {
        var contact = await ContactAsync(UserA, TestFieldContacts.Unidentified(12, 14));
        long number;
        await using (var db = CreateDb())
            number = await db.FieldContacts.IgnoreQueryFilters().Where(c => c.Id == contact.Id).Select(c => c.RecordNumber).SingleAsync();

        As(Supervisor, RoleNames.Supervisor);
        Assert.Equal(contact.Id, (await Send(new GetFieldContactByRecordNumberQuery(number)))!.Id);
        As(Officer, RoleNames.Officer);
        Assert.Null(await Send(new GetFieldContactByRecordNumberQuery(number)));
        await DrainRefusalChecksAsync();

        await using (var db = CreateDb())
        {
            var opened = await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.EventType == IRestrictedRecordAccessLog.Opened);
            Assert.Equal((contact.Id, number, "FieldContact", Supervisor), (opened.AggregateId, opened.RecordNumber!.Value, opened.RecordType, opened.UserId!.Value));
            Assert.Contains($"field contact {number}", opened.Message);
            Assert.Contains(Permissions.RestrictedJuvenile, JsonDocument.Parse(opened.Payload).RootElement.GetRawText());
            var refused = await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.EventType == IRestrictedRecordAccessLog.Refused);
            Assert.Equal((contact.Id, Officer), (refused.AggregateId, refused.UserId!.Value));
            Assert.Contains($"field contact {number}", refused.Message);
        }
    }

    [Fact]
    public async Task The_audit_viewer_withholds_a_restricted_contacts_rows_text_and_a_deleted_ones_number()
    {
        var restricted = await ContactAsync(UserA, TestFieldContacts.Unidentified(12, 14));
        var deleted = await OpenContactAsync();
        long deletedNumber;
        As(UserA, RoleNames.Officer);
        await using (var db = CreateDb())
        {
            var stored = await db.FieldContacts.SingleAsync(c => c.Id == deleted.Id);
            stored.SoftDelete(UserA, "Entered twice");
            await db.SaveChangesAsync();
            deletedNumber = stored.RecordNumber;
        }

        // A reader of the trail and of contacts who holds neither restricted.juvenile nor fieldcontact.delete.
        void AsReader(string with)
        {
            ActAs(Commander, AgencyA);
            ActWith(RolePermissions.For(RoleNames.Auditor).Concat(RolePermissions.For(with)).ToHashSet(StringComparer.Ordinal));
        }
        AsReader(RoleNames.Officer);
        var log = await Send(new GetJurisdictionAuditLogsQuery(new AuditLogSearchRequest(RecordType: "FieldContact", PageSize: 100)));
        var ofRestricted = log.Items.Where(i => i.AggregateId == restricted.Id).ToList();
        Assert.NotEmpty(ofRestricted);
        Assert.All(ofRestricted, i => Assert.True(i.RecordRestricted));
        Assert.All(ofRestricted, i => Assert.Empty(i.Payload));
        var ofDeleted = log.Items.Where(i => i.AggregateId == deleted.Id).ToList();
        Assert.NotEmpty(ofDeleted);
        Assert.All(ofDeleted, i => Assert.Null(i.RecordNumber));
        Assert.DoesNotContain("Entered twice", string.Concat(ofDeleted.Select(i => i.Message + i.Payload)));

        // Its number finds nothing for them, and its rows for a reader who may see deleted contacts.
        var search = new AuditLogSearchRequest(RecordNumber: deletedNumber, SubjectRecordType: "FieldContact", PageSize: 100);
        Assert.Empty((await Send(new GetJurisdictionAuditLogsQuery(search))).Items);
        AsReader(RoleNames.Supervisor);
        var found = (await Send(new GetJurisdictionAuditLogsQuery(search))).Items;
        Assert.Contains(found, i => i.AggregateId == deleted.Id && i.RecordNumber == deletedNumber && i.Payload.Contains("Entered twice"));
        Assert.All(found, i => Assert.Equal($"/app/field-contacts/by-number/{deletedNumber}", i.NavigationUrl));
    }

    [Fact]
    public async Task A_text_search_of_the_trail_reaches_every_row_until_a_contact_the_reader_may_not_see_is_deleted()
    {
        var contact = await OpenContactAsync();
        await using (var db = CreateDb())
        {
            for (var i = 0; i <= AuditLogQueryExecutor.SearchCheckLimit; i++)
                db.AuditLogReadModels.Add(AuditLogReadModel.Create(Guid.NewGuid(), Guid.NewGuid(), "Probe", AuditLogSeverities.Information,
                    new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc).AddMinutes(i), JurisdictionId, Guid.NewGuid(), 0, "Probe", "Probe", null, "quayside", "{}",
                    agencyId: AgencyA));
            await db.SaveChangesAsync();
        }

        // Every restriction and every deleted incident is theirs to see; deleted field contacts are not.
        var search = new AuditLogSearchRequest(SearchText: "quayside", PageSize: 10,
            FromUtc: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), ToUtc: new DateTime(2026, 1, 20, 0, 0, 0, DateTimeKind.Utc));
        async Task<int> FoundAsync()
        {
            ActAs(Commander, AgencyA);
            ActWith(RolePermissions.For(RoleNames.Auditor).Concat(RolePermissions.For(RoleNames.Command))
                .Concat([Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive, Permissions.RestrictedInternal, Permissions.IncidentDelete])
                .Except([Permissions.FieldContactDelete]).ToHashSet(StringComparer.Ordinal));
            return (await Send(new GetJurisdictionAuditLogsQuery(search))).TotalCount;
        }
        Assert.Equal(AuditLogQueryExecutor.SearchCheckLimit + 1, await FoundAsync());

        // Nor can they open a record held for a court order (roadmap 1.20, D29), which is the same once there is one.
        var held = Guid.NewGuid();
        await HoldForCourtOrderAsync(CourtOrders.CaseRecord, held);
        Assert.Equal(AuditLogQueryExecutor.SearchCheckLimit, await FoundAsync());
        await using (var db = CreateDb())
            await db.Set<RestrictedRecord>().Where(r => r.RecordId == held).ExecuteDeleteAsync();
        Assert.Equal(AuditLogQueryExecutor.SearchCheckLimit + 1, await FoundAsync());

        As(UserA, RoleNames.Officer);
        await using (var db = CreateDb())
        {
            (await db.FieldContacts.SingleAsync(c => c.Id == contact.Id)).SoftDelete(UserA, "Entered twice");
            await db.SaveChangesAsync();
        }
        Assert.Equal(AuditLogQueryExecutor.SearchCheckLimit, await FoundAsync());
    }

    [Fact]
    public async Task A_lock_taken_over_is_told_of_a_field_contact_in_words()
    {
        var contact = await OpenContactAsync();
        As(Supervisor, RoleNames.Supervisor);
        await using (var db = CreateDb())
        {
            var stored = await db.FieldContacts.SingleAsync(c => c.Id == contact.Id);
            stored.AcquireLock(new UserModificationContext(UserA), TimeSpan.FromMinutes(10));
            stored.TakeOverLock(new UserModificationContext(Supervisor, canOverrideLocks: true), "Shift ended.", TimeSpan.FromMinutes(10));
            await db.SaveChangesAsync();
        }

        await using var read = CreateDb();
        var messages = await read.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.AggregateId == contact.Id)
            .Select(a => a.Message).ToListAsync();
        Assert.Contains(messages, m => m.StartsWith("Field contact lock taken over from ", StringComparison.Ordinal));
        Assert.DoesNotContain(messages, m => m.Contains("fieldcontact", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Who is assigned where today: a primary unit, which new records are stamped with, and the units it covers.</summary>
    private sealed class Organizations : IUserOrganization
    {
        private readonly Dictionary<Guid, Guid> _primary = [];

        public void Assign(Guid userId, Guid unitId) => _primary[userId] = unitId;

        public UserOrganization For(Guid agencyId, Guid userId) => For(agencyId, userId, TodayIn(agencyId));

        public UserOrganization For(Guid agencyId, Guid userId, DateOnly on)
        {
            if (!_primary.TryGetValue(userId, out var unit))
                return UserOrganization.Unassigned(agencyId, userId, on);
            var set = new HashSet<Guid> { unit };
            return new UserOrganization(agencyId, userId, on, unit, set, new HashSet<Guid>(), set, new HashSet<Guid>(), set, set);
        }

        public DateOnly TodayIn(Guid agencyId) => DateOnly.FromDateTime(DateTime.UtcNow);

        public FieldContactCutoffs FieldContactCutoffs(Guid agencyId) => Modules.Records.Domain.FieldContacts.FieldContactCutoffs.Never;

        public bool NondisclosureByPermissionOnly(Guid agencyId) => false; // the setting's default

        public void Invalidate(Guid agencyId) { }
    }
}
