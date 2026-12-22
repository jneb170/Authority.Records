using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Queries.GetNameMergePreview;
using Modules.Records.Application.Names.Organizations.GetOrganizationTypes;
using Modules.Records.Application.Names.Organizations.SaveOrganizationDetails;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// An organization's type and closed date (roadmap 1.13 PR 2, D2, D7, D18, D20) through the real pipeline: set on create and
/// by their own save under the record's lock and version, never touched by the details save, checked against the agency's
/// required fields only when asked, carried into the read model (and through a rebuild), the Names list's filters and a merge.
/// </summary>
public sealed class OrganizationDetailsFlowTests : MasterIndexHarness
{
    [Fact]
    public async Task A_type_given_on_create_and_a_closed_date_saved_later_reach_the_read_model_and_survive_a_rebuild()
    {
        var id = await CreateOrganizationAsync("Plano Senior High School", "school");
        var created = await Send(new GetNameByIdQuery(id));
        Assert.Equal((OrganizationTypes.School, (DateOnly?)null, (string?)null),
            (created!.OrganizationType, created.ClosedOn, created.SuggestedOrganizationType));

        var closed = new DateOnly(2025, 6, 30);
        await Send(Versioned(new SaveOrganizationDetailsCommand(id, OrganizationTypes.School, closed, null)));

        // Its change row is the name's, with the type's label and the dates before and after.
        await using (var db = CreateDb())
        {
            var row = Assert.Single(await db.AuditLogReadModels.AsNoTracking()
                .Where(a => a.AggregateId == id && a.ActionType == "OrganizationDetailsUpdated").ToListAsync());
            Assert.Equal(("Name", "Organization type School -> School; closed on none -> 2025-06-30."), (row.RecordType, row.Message));
        }

        void AssertSaved(NameDto? dto) =>
            Assert.Equal((OrganizationTypes.School, (DateOnly?)closed), (dto!.OrganizationType, dto.ClosedOn));
        AssertSaved(await Send(new GetNameByIdQuery(id)));
        await Send(new RebuildReadModelsCommand());
        AssertSaved(await Send(new GetNameByIdQuery(id)));
    }

    [Fact]
    public async Task A_business_with_no_type_shows_the_suggestion_and_a_person_never_does()
    {
        var bank = await CreateOrganizationAsync("Prairie Creek Community Bank", null);
        var person = await CreateNameAsync("Bank", "Police");

        Assert.Equal(OrganizationTypes.FinancialInstitution, (await Send(new GetNameByIdQuery(bank)))!.SuggestedOrganizationType);
        var dto = (await Send(new GetNameByIdQuery(person)))!;
        Assert.Equal(((string?)null, (string?)null), (dto.OrganizationType, dto.SuggestedOrganizationType));
    }

    [Fact]
    public async Task The_details_save_never_clears_the_type_or_the_closed_date()
    {
        var id = await CreateOrganizationAsync("Downtown Plano Video", OrganizationTypes.Business);
        await Send(Versioned(new SaveOrganizationDetailsCommand(id, OrganizationTypes.Business, new DateOnly(2025, 8, 31), null)));

        // The classic details save knows neither field.
        await Send(Versioned(new UpdateNameDetailsCommand(id, NameTypes.Business, "Downtown Plano Video Rentals", null, null,
            null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null,
            PrimaryPhone: "972-555-0190")));

        var dto = (await Send(new GetNameByIdQuery(id)))!;
        Assert.Equal(("DOWNTOWN PLANO VIDEO RENTALS", OrganizationTypes.Business, (DateOnly?)new DateOnly(2025, 8, 31)),
            (dto.LastOrBusinessName.ToUpperInvariant(), dto.OrganizationType, dto.ClosedOn));
    }

    [Fact]
    public async Task An_organization_with_a_type_cannot_become_a_person()
    {
        var id = await CreateOrganizationAsync("Grace Fellowship Church", OrganizationTypes.Religious);

        var error = await Assert.ThrowsAsync<DomainException>(() => Send(Versioned(new UpdateNameDetailsCommand(id, NameTypes.Person,
            "Fellowship", "Grace", null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null))));
        Assert.Equal("name.type.organization-detail", error.Code);
    }

    [Fact]
    public async Task The_save_is_refused_on_a_person_under_another_users_lock_and_over_a_newer_version()
    {
        var person = await CreateNameAsync("Reyes", "Anthony");
        var personError = await Assert.ThrowsAsync<DomainException>(() =>
            Send(Versioned(new SaveOrganizationDetailsCommand(person, OrganizationTypes.Business, null, null))));
        Assert.Equal("name.organization.person-only", personError.Code);

        var id = await CreateOrganizationAsync("Walgreens", OrganizationTypes.Business);
        var stale = Versioned(new SaveOrganizationDetailsCommand(id, OrganizationTypes.HealthCare, null, null));
        await Send(Versioned(new SaveOrganizationDetailsCommand(id, OrganizationTypes.Business, new DateOnly(2025, 1, 1), null)));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(stale));

        ActAs(UserB, AgencyA);
        await Send(new AcquireNameLockCommand(id));
        ActAs(UserA, AgencyA);
        await Assert.ThrowsAnyAsync<Exception>(() => Send(Versioned(new SaveOrganizationDetailsCommand(id, null, null, null))));

        Assert.Equal((OrganizationTypes.Business, (DateOnly?)new DateOnly(2025, 1, 1)), await StoredAsync(id));
    }

    [Fact]
    public async Task Required_fields_are_checked_on_create_only_when_asked_and_a_save_may_not_clear_a_required_type()
    {
        await SetAsync(ConfigurationKeys.OrganizationRequiredFields, "Type,Premises,Phone");

        // An older caller that does not ask is never refused.
        await CreateOrganizationAsync("Lone Star Credit Union", null, phone: null);

        var error = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(Organization("7-Eleven", null, phone: null) with { CheckOrganizationFields = true }));
        Assert.Equal(
            new[] { nameof(CreateNameCommand.OrganizationType), nameof(CreateNameCommand.PremisesLocationId), nameof(CreateNameCommand.PrimaryPhone) }
                .Order(StringComparer.Ordinal),
            error.Errors.Select(e => e.PropertyName).Order(StringComparer.Ordinal));

        var premises = await CreateLocationAsync("Spring Creek Pkwy", "Plano");
        var id = await CreateOrganizationAsync("7-Eleven", OrganizationTypes.Business, premises: premises, check: true);
        await using (var db = CreateDb())
            Assert.Equal(premises, (await db.Names.AsNoTracking().SingleAsync(n => n.Id == id)).PrimaryLocationId);

        // A save that clears a required type is refused when it asks; one that does not ask clears it.
        var clearing = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(Versioned(new SaveOrganizationDetailsCommand(id, null, null, null, CheckOrganizationFields: true))));
        Assert.Equal(nameof(SaveOrganizationDetailsCommand.OrganizationType), Assert.Single(clearing.Errors).PropertyName);
        Assert.Equal(OrganizationTypes.Business, (await StoredAsync(id)).Type);

        await SetAsync(ConfigurationKeys.OrganizationRequiredFields, "None");
        await Send(Versioned(new SaveOrganizationDetailsCommand(id, null, null, null, CheckOrganizationFields: true)));
        Assert.Null((await StoredAsync(id)).Type);
    }

    [Fact]
    public async Task Premises_must_be_a_location_of_the_jurisdiction()
    {
        var error = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(Organization("Walmart Neighborhood Market", OrganizationTypes.Business) with { PremisesLocationId = Guid.NewGuid() }));
        Assert.Equal(nameof(CreateNameCommand.PremisesLocationId), Assert.Single(error.Errors).PropertyName);
    }

    [Fact]
    public async Task The_Names_list_and_search_keep_a_type_or_the_organizations_with_none()
    {
        var school = await CreateOrganizationAsync("Plano Senior High School", OrganizationTypes.School);
        var bank = await CreateOrganizationAsync("Prairie Creek Community Bank", OrganizationTypes.FinancialInstitution);
        var untyped = await CreateOrganizationAsync("Lone Star Credit Union", null);
        var person = await CreateNameAsync("Reyes", "Anthony");

        async Task<Guid[]> PageAsync(NameSearchCriteria criteria) =>
            (await Send(new GetNamesPageQuery(criteria))).Items.Select(n => n.Id).Order().ToArray();
        async Task<Guid[]> SearchAsync(SearchNamesQuery query) =>
            (await Send(query)).Select(n => n.Id).Order().ToArray();

        Assert.Equal(new[] { school }, await PageAsync(new NameSearchCriteria(OrganizationType: "SCHOOL")));
        Assert.Equal(new[] { untyped }, await PageAsync(new NameSearchCriteria(OrganizationTypeNotRecorded: true)));
        Assert.Equal(new[] { bank }, await SearchAsync(new SearchNamesQuery(OrganizationType: OrganizationTypes.FinancialInstitution)));
        Assert.Equal(new[] { untyped }, await SearchAsync(new SearchNamesQuery(OrganizationTypeNotRecorded: true)));
        Assert.DoesNotContain(person, await PageAsync(new NameSearchCriteria(OrganizationTypeNotRecorded: true)));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => PageAsync(new NameSearchCriteria(OrganizationType: "Gang")));
    }

    [Fact]
    public async Task A_merge_takes_the_retired_organizations_type_and_closed_date_when_chosen()
    {
        var survivor = await CreateOrganizationAsync("Downtown Video", null);
        var retired = await CreateOrganizationAsync("Downtown Plano Video", OrganizationTypes.Business);
        await Send(Versioned(new SaveOrganizationDetailsCommand(retired, OrganizationTypes.Business, new DateOnly(2025, 8, 31), null)));

        await Send(new MergeNamesCommand(survivor, retired, [NameMergeFields.OrganizationTypeCode, NameMergeFields.ClosedOn], "Same store"));

        Assert.Equal((OrganizationTypes.Business, (DateOnly?)new DateOnly(2025, 8, 31)), await StoredAsync(survivor));
        var dto = (await Send(new GetNameByIdQuery(survivor)))!;
        Assert.Equal((OrganizationTypes.Business, (DateOnly?)new DateOnly(2025, 8, 31)), (dto.OrganizationType, dto.ClosedOn));
    }

    [Fact]
    public async Task A_person_never_shows_or_matches_an_organization_type_left_on_its_row()
    {
        // An older image can turn a typed organization into a person without clearing the column it does not know.
        var id = await CreateOrganizationAsync("Walgreens", OrganizationTypes.Business);
        await using (var db = CreateDb())
        {
            await db.Names.Where(n => n.Id == id).ExecuteUpdateAsync(u => u.SetProperty(n => n.NameType, NameTypes.Person));
            await db.NameReadModels.Where(n => n.Id == id).ExecuteUpdateAsync(u => u.SetProperty(n => n.NameType, NameTypes.Person));
        }

        var dto = (await Send(new GetNameByIdQuery(id)))!;
        Assert.Equal((NameTypes.Person, (string?)null, (DateOnly?)null), (dto.NameType, dto.OrganizationType, dto.ClosedOn));
        Assert.DoesNotContain(id, (await Send(new GetNamesPageQuery(new NameSearchCriteria(OrganizationType: OrganizationTypes.Business)))).Items.Select(n => n.Id));
    }

    [Fact]
    public async Task The_merge_preview_shows_the_types_by_label_and_only_between_two_organizations()
    {
        var survivor = await CreateOrganizationAsync("Downtown Video", OrganizationTypes.HealthCare);
        var retired = await CreateOrganizationAsync("Downtown Plano Video", OrganizationTypes.Business);
        await Send(Versioned(new SaveOrganizationDetailsCommand(retired, OrganizationTypes.Business, new DateOnly(2025, 8, 31), null)));

        var preview = (await Send(new GetNameMergePreviewQuery(await NumberOfAsync(survivor), await NumberOfAsync(retired))))!;
        var type = Assert.Single(preview.Fields, f => f.Key == NameMergeFields.OrganizationTypeCode);
        Assert.Equal(("Organization type", "Health care", "Business"), (type.Label, type.FirstDisplay, type.SecondDisplay));
        var closed = Assert.Single(preview.Fields, f => f.Key == NameMergeFields.ClosedOn);
        Assert.Equal((true, false), (closed.FirstIsEmpty, closed.SecondIsEmpty));

        // A person and an organization: neither field is offered.
        var person = await CreateNameAsync("Reyes", "Anthony");
        var mixed = (await Send(new GetNameMergePreviewQuery(await NumberOfAsync(person), await NumberOfAsync(retired))))!;
        Assert.DoesNotContain(mixed.Fields, f => f.Key is NameMergeFields.OrganizationTypeCode or NameMergeFields.ClosedOn);
    }

    [Fact]
    public async Task Premises_in_another_jurisdiction_are_refused()
    {
        var elsewhere = new LocationFactory().Create(Guid.NewGuid(), "Main St", "Dallas", streetNumber: "100");
        await using (var db = CreateDb())
        {
            db.Locations.Add(elsewhere);
            await db.SaveChangesAsync();
        }

        var error = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(Organization("Walmart Neighborhood Market", OrganizationTypes.Business) with { PremisesLocationId = elsewhere.Id }));
        Assert.Equal(nameof(CreateNameCommand.PremisesLocationId), Assert.Single(error.Errors).PropertyName);
    }

    [Fact]
    public async Task The_types_are_listed_with_their_labels()
    {
        var types = await Send(new GetOrganizationTypesQuery());
        Assert.Equal(OrganizationTypes.All, types.Select(t => t.Code));
        Assert.Contains(types, t => t.Code == OrganizationTypes.LawEnforcementAgency && t.Label == "Law enforcement agency");
    }

    private static CreateNameCommand Organization(string name, string? type, string? phone = "972-555-0100") => new(
        NameTypes.Business, name, null, null, null, null, null, null, null, null, null, null, null,
        null, null, null, null, null, false, null, PrimaryPhone: phone, OrganizationType: type);

    private async Task<Guid> CreateOrganizationAsync(
        string name, string? type, string? phone = "972-555-0100", Guid? premises = null, bool check = false)
    {
        var recordNumber = (await CreateNamePastDuplicateCheckAsync(
            Organization(name, type, phone) with { PremisesLocationId = premises, CheckOrganizationFields = check })).RecordNumber;
        await using var db = CreateDb();
        return await db.Names.Where(n => n.RecordNumber == recordNumber).Select(n => n.Id).SingleAsync();
    }

    private async Task<long> NumberOfAsync(Guid id)
    {
        await using var db = CreateDb();
        return await db.Names.Where(n => n.Id == id).Select(n => n.RecordNumber).SingleAsync();
    }

    private async Task<(string? Type, DateOnly? ClosedOn)> StoredAsync(Guid id)
    {
        await using var db = CreateDb();
        var name = await db.Names.AsNoTracking().SingleAsync(n => n.Id == id);
        return (name.OrganizationTypeCode, name.ClosedOn);
    }

    private async Task SetAsync(string key, string value)
    {
        await using var db = CreateDb();
        var existing = await db.AgencyConfigurations.SingleOrDefaultAsync(c => c.AgencyId == AgencyA && c.Key == key);
        if (existing is null)
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, key, value));
        else
            existing.Update(value);
        await db.SaveChangesAsync();
    }
}
