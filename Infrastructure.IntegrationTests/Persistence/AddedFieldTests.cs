using FluentValidation;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Configurations.AddedFields;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Persistence;

/// <summary>
/// The fields an agency adds to its reports (roadmap 4.11 PR 1), through the real pipeline and the real <c>AppDbContext</c>: whose they
/// are, the name no two share, the limits, the roles one can be about, the order, and what a deletion takes with it.
/// </summary>
public sealed class AddedFieldTests : MasterIndexHarness
{
    private const string Reporter = "ReportingParty";

    public AddedFieldTests()
    {
        SwitchOn(AgencyA);
        SwitchOn(AgencyB);
        ActAs(UserA, AgencyA);
    }

    private void SwitchOn(Guid agencyId)
    {
        using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, agencyId, ConfigurationKeys.AddedFieldsEnabled, AddedFieldsAvailability.On));
        db.SaveChanges();
    }

    private static SaveAddedFieldCommand Field(string name, AddedFieldKind kind = AddedFieldKind.IpAddress, string? about = null) =>
        new(null, AddedFieldLimits.IncidentRecordType, name, null, kind, about, false, false, false, true);

    private static SaveAddedFieldCommand Changing(AddedFieldDto field) =>
        new(field.Id, field.RecordType, field.Name, field.Help, field.Kind, field.AboutRole, field.Locked, field.Restricted, field.Required, field.Prints,
            Edition: field.Edition);

    private async Task<AddedFieldDto> AddAsync(string name, string? about = null) => await Send(Field(name, about: about));

    private async Task<string[]> NamesAsync() => (await Send(new GetAddedFieldsQuery())).Fields.Select(f => f.Name).ToArray();

    private static async Task<string> RefusedAsync(string property, Func<Task> act)
    {
        var failure = Assert.Single((await Assert.ThrowsAsync<ValidationException>(act)).Errors);
        Assert.Equal(property, failure.PropertyName);
        return failure.ErrorMessage;
    }

    [Fact]
    public async Task A_field_is_added_switched_off_read_back_and_switched_on_with_no_release()
    {
        var added = await Send(new SaveAddedFieldCommand(
            null, "Incident", " Reporter's IP address ", " Where it was sent from. ", AddedFieldKind.IpAddress, null, true, true, false, false));

        Assert.False(added.IsActive);
        var stored = Assert.Single((await Send(new GetAddedFieldsQuery())).Fields);
        Assert.Equal(added, stored);
        Assert.Equal(("Reporter's IP address", "Where it was sent from.", AddedFieldKind.IpAddress), (stored.Name, stored.Help, stored.Kind));
        Assert.Equal((true, true, false, false), (stored.Locked, stored.Restricted, stored.Required, stored.Prints));

        var on = await Send(new SetAddedFieldActiveCommand(added.Id, true, added.Edition));
        Assert.True(on.IsActive);
        // A change leaves it on.
        Assert.True((await Send(Changing(on) with { Help = "Another line" })).IsActive);
    }

    [Fact]
    public async Task Another_agencys_field_is_not_there_and_its_name_is_free()
    {
        var theirs = await AddAsync("Portal report");
        ActAs(UserB, AgencyB);

        Assert.Empty(await NamesAsync());
        foreach (var act in new Func<Task>[]
                 {
                     () => Send(Changing(theirs) with { Name = "Taken over" }),
                     () => Send(new SetAddedFieldActiveCommand(theirs.Id, true, theirs.Edition)),
                     () => Send(new DeleteAddedFieldCommand(theirs.Id, theirs.Edition)),
                 })
            Assert.Contains("not found", (await Assert.ThrowsAsync<InvalidOperationException>(act)).Message);
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new SetAddedFieldOrderCommand([theirs.Id])));

        await AddAsync("Portal report");
        ActAs(UserA, AgencyA);
        Assert.Equal(theirs, Assert.Single((await Send(new GetAddedFieldsQuery())).Fields));
        // The wordings are held to their agency too, by a filter of their own.
        await using var db = CreateDb();
        Assert.Equal(theirs.Id, (await db.AddedFieldVersions.SingleAsync()).AddedFieldId);
        Assert.Equal(2, await db.AddedFieldVersions.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task Where_they_are_not_switched_on_every_request_is_refused()
    {
        await using (var db = CreateDb())
            await db.AgencyConfigurations.IgnoreQueryFilters().Where(c => c.Key == ConfigurationKeys.AddedFieldsEnabled).ExecuteDeleteAsync();

        foreach (var act in new Func<Task>[]
                 {
                     () => Send(new GetAddedFieldsQuery()),
                     () => AddAsync("Portal report"),
                     () => Send(new SetAddedFieldActiveCommand(Guid.NewGuid(), true, 1)),
                     () => Send(new SetAddedFieldOrderCommand([Guid.NewGuid()])),
                     () => Send(new DeleteAddedFieldCommand(Guid.NewGuid(), 1)),
                     () => Send(new CheckAddedFieldValueQuery(AddedFieldKind.Number, "1")),
                 })
            Assert.Equal(AddedFieldsAvailability.UnavailableCode, (await Assert.ThrowsAsync<DomainException>(act)).Code);
    }

    [Fact]
    public async Task A_name_is_taken_whatever_its_case_and_spacing_and_by_a_field_that_is_off_and_free_once_that_is_deleted()
    {
        var first = await AddAsync("Portal report");
        var second = await AddAsync("Portal page");

        await RefusedAsync("Name", () => AddAsync(" PORTAL  Report"));
        await RefusedAsync("Name", () => Send(Changing(second) with { Name = "portal report" }));
        // Its own name, spelt otherwise, is its own.
        first = await Send(Changing(first) with { Name = "Portal Report" });
        Assert.Equal("Portal Report", first.Name);

        await Send(new DeleteAddedFieldCommand(first.Id, first.Edition));
        Assert.Equal(["Portal page"], await NamesAsync());
        await using (var db = CreateDb())
            Assert.Equal((1, 1), (await db.AddedFields.IgnoreQueryFilters().CountAsync(), await db.AddedFieldVersions.IgnoreQueryFilters().CountAsync()));
        await AddAsync("Portal report");
    }

    [Fact]
    public async Task A_name_the_report_has_itself_is_pointed_out_until_it_is_confirmed_and_not_asked_again()
    {
        var refused = await Assert.ThrowsAsync<DomainException>(() => AddAsync("Case number"));
        Assert.Equal(SaveAddedFieldHandler.BuiltInNameCode, refused.Code);
        Assert.Contains("\"Incident number\", under Report numbers", refused.Message);
        Assert.Empty(await NamesAsync());

        var added = await Send(Field("Case number") with { ConfirmBuiltInName = true });
        await Send(Changing(added) with { Help = "The county's own" });

        var other = await AddAsync("Portal report");
        await Assert.ThrowsAsync<DomainException>(() => Send(Changing(other) with { Name = "Plate number" }));
    }

    [Fact]
    public async Task A_field_can_be_about_a_role_the_agency_has_switched_on_and_keeps_it_when_that_is_switched_off()
    {
        // The list the page offers is there on first use, before anybody opened the picklist.
        var offered = await Send(new GetAddedFieldsQuery());
        Assert.Contains(offered.Roles, r => r.Code == Reporter);
        var field = await AddAsync("Reporter's IP address", Reporter);
        Assert.Equal((Reporter, true), (field.AboutRole, field.AboutRoleActive));
        Assert.Equal(offered.Roles.Single(r => r.Code == Reporter).Name, field.AboutRoleName);

        await RefusedAsync("AboutRole", () => AddAsync("Another", "NoSuchRole"));
        await using (var db = CreateDb())
        {
            db.PicklistItems.Add(new PicklistItem(JurisdictionId, AgencyB, PicklistTypes.NameInvolvementRole, "OnlyInB", "Only in B", 1));
            var role = await db.PicklistItems.SingleAsync(p => p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.NameInvolvementRole && p.Value == Reporter);
            role.UpdateLabel("Caller");
            role.Deactivate();
            await db.SaveChangesAsync();
        }
        await RefusedAsync("AboutRole", () => AddAsync("Another", "OnlyInB"));
        await RefusedAsync("AboutRole", () => AddAsync("Another", Reporter));

        var changed = await Send(Changing(field) with { Help = "Still about them" });
        Assert.Equal((Reporter, "Caller", false), (changed.AboutRole, changed.AboutRoleName, changed.AboutRoleActive));
        Assert.DoesNotContain((await Send(new GetAddedFieldsQuery())).Roles, r => r.Code == Reporter);
        // Taken off, it is not given back.
        var event_ = await Send(Changing(changed) with { AboutRole = null });
        await RefusedAsync("AboutRole", () => Send(Changing(event_) with { AboutRole = Reporter }));
    }

    [Fact]
    public async Task An_agency_has_forty_switched_on_and_two_hundred_in_all()
    {
        await using (var db = CreateDb())
        {
            for (var i = 1; i < AddedFieldLimits.MaxPerAgency; i++)
            {
                var field = AddedField.Create(JurisdictionId, AgencyA, $"Field {i}", null, new AddedFieldRules(AddedFieldKind.Number), i, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
                field.SetActive(i < AddedFieldLimits.MaxActive);
                field.ClearDomainEvents();
                db.AddedFields.Add(field);
            }
            await db.SaveChangesAsync();
        }

        var last = await AddAsync("The last one");
        Assert.Contains("200", await RefusedAsync("Name", () => AddAsync("One too many")));

        last = await Send(new SetAddedFieldActiveCommand(last.Id, true, last.Edition));
        var off = (await Send(new GetAddedFieldsQuery())).Fields.First(f => !f.IsActive);
        Assert.Contains("40", await RefusedAsync("IsActive", () => Send(new SetAddedFieldActiveCommand(off.Id, true, off.Edition))));
        // One that is on already is not one more.
        Assert.True((await Send(new SetAddedFieldActiveCommand(last.Id, true, last.Edition))).IsActive);

        // Another agency's are not counted with them.
        ActAs(UserB, AgencyB);
        await AddAsync("Theirs");
    }

    [Fact]
    public async Task The_order_is_theirs_to_choose_and_a_list_out_of_date_is_refused()
    {
        var (a, b, c) = (await AddAsync("A field"), await AddAsync("B field"), await AddAsync("C field"));
        Assert.Equal(["A field", "B field", "C field"], await NamesAsync());

        var ordered = await Send(new SetAddedFieldOrderCommand([c.Id, a.Id, b.Id]));
        Assert.Equal(["C field", "A field", "B field"], ordered.Fields.Select(f => f.Name));
        Assert.Equal(["C field", "A field", "B field"], await NamesAsync());
        // A field that only made room was not changed: somebody who has it open can still save.
        await Send(Changing(a) with { Help = "Typed meanwhile" });

        await AddAsync("D field");
        Assert.Equal(["C field", "A field", "B field", "D field"], await NamesAsync());
        var refused = await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new SetAddedFieldOrderCommand([a.Id, b.Id, c.Id])));
        Assert.Contains("added or deleted", refused.Message);
    }

    [Fact]
    public async Task A_change_from_an_older_copy_is_refused()
    {
        var first = await AddAsync("Portal report");
        await Send(Changing(first) with { Locked = true });

        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(Changing(first) with { Help = "Mine" }));
        // What is switched on is what was looked at.
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new SetAddedFieldActiveCommand(first.Id, true, first.Edition)));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new DeleteAddedFieldCommand(first.Id, first.Edition)));
        Assert.True(Assert.Single((await Send(new GetAddedFieldsQuery())).Fields).Locked);
    }

    [Fact]
    public async Task What_is_tried_in_a_preview_is_checked_and_kept_nowhere()
    {
        Assert.Equal(new("2001:db8::1", null), await Send(new CheckAddedFieldValueQuery(AddedFieldKind.IpAddress, "2001:DB8:0::1")));
        Assert.Equal(new(null, null), await Send(new CheckAddedFieldValueQuery(AddedFieldKind.IpAddress, " ")));
        var refused = await Send(new CheckAddedFieldValueQuery(AddedFieldKind.IpAddress, "10.1"));
        Assert.Null(refused.Stored);
        Assert.NotNull(refused.Problem);
        await using var db = CreateDb();
        Assert.Empty(await db.AddedFields.IgnoreQueryFilters().ToListAsync());
    }
}
