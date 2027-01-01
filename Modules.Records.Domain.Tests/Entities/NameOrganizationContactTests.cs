using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// An organization's contacts (roadmap 1.13, D11 to D14): organization-only, never the organization itself, one row per name
/// and role, roles limited by the organization's type, review, and what a name merge and its undoing do with them.
/// </summary>
public sealed class NameOrganizationContactTests
{
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly IModificationContext Context = new Ctx(UserId);
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(15);
    private static readonly DateOnly Today = new(2026, 12, 20);

    private static Name Person(string last = "Ybarra", string first = "Marisol") =>
        new(JurisdictionId, AgencyId, NameTypes.Person, last, first, null,
            null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null);

    private static Name Organization(string name = "Walgreens", string? type = OrganizationTypes.Business)
    {
        var organization = new Name(JurisdictionId, AgencyId, NameTypes.Business, name, null, null,
            null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null);
        if (type is not null)
            organization.SetOrganizationDetails(type, null, Today, Context);
        return organization;
    }

    private static NameOrganizationContact Add(
        Name organization, Guid contactNameId, string role, DateTime? from = null, DateTime? to = null, string? phone = null) =>
        organization.AddOrganizationContact(contactNameId, role, from, to, phone, AgencyId, null, TestCalendar.Utc, Context);

    private static NameMerge Merge(Name survivor, Name retired, params string[] fieldsFromRetired) =>
        survivor.Merge(retired, fieldsFromRetired, "Same store", null, null, TestCalendar.Utc, Context, Timeout);

    // ── The row ─────────────────────────────────────────────────────────────

    [Fact]
    public void AddOrganizationContact_RecordsTheRow_WithTheRecordingAgency()
    {
        var organization = Organization();
        var person = Guid.NewGuid();

        var row = Add(organization, person, OrganizationContactRoles.KeyHolder, new DateTime(2021, 3, 1), null, " 972-555-0191 ");

        Assert.Same(row, Assert.Single(organization.OrganizationContacts));
        Assert.Equal(person, row.ContactNameId);
        Assert.Equal(OrganizationContactRoles.KeyHolder, row.RoleCode);
        Assert.Equal("972-555-0191", row.Phone);
        Assert.Equal(AgencyId, row.RecordedByAgencyId);
        Assert.Null(row.ReviewedOn);
        Assert.Contains(organization.DomainEvents, e => e is NameProfileItemAddedDomainEvent added
                                                       && added.Kind == NameProfileItemKinds.OrganizationContact);
    }

    [Fact]
    public void AddOrganizationContact_IsRefusedForAPerson()
    {
        var ex = Assert.Throws<DomainException>(() => Add(Person(), Guid.NewGuid(), OrganizationContactRoles.KeyHolder));

        Assert.Equal("name.profile.organization-only", ex.Code);
    }

    [Fact]
    public void AddOrganizationContact_IsRefused_ForTheOrganizationItself_AnUnknownRole_OrDatesTheWrongWayRound()
    {
        var organization = Organization();

        Assert.Equal(NameOrganizationContact.SelfCode,
            Assert.Throws<DomainException>(() => Add(organization, organization.Id, OrganizationContactRoles.Owner)).Code);
        Assert.Equal(NameOrganizationContact.UnknownRoleCode,
            Assert.Throws<DomainException>(() => Add(organization, Guid.NewGuid(), "Member")).Code);
        Assert.Throws<DomainException>(() =>
            Add(organization, Guid.NewGuid(), OrganizationContactRoles.Owner, new DateTime(2024, 1, 2), new DateTime(2023, 1, 2)));
        Assert.Empty(organization.OrganizationContacts);
    }

    [Fact]
    public void TheSameNameInTheSameRole_IsOneRow()
    {
        var organization = Organization();
        var person = Guid.NewGuid();
        var row = Add(organization, person, OrganizationContactRoles.KeyHolder, new DateTime(2021, 3, 1));

        // The same row again answers that row; the same name and role with other dates is refused.
        Assert.Same(row, Add(organization, person, OrganizationContactRoles.KeyHolder, new DateTime(2021, 3, 1)));
        Assert.Equal("name.profile.duplicate", Assert.Throws<DomainException>(() =>
            Add(organization, person, OrganizationContactRoles.KeyHolder, new DateTime(2022, 3, 1))).Code);
        // Another role is another row.
        Add(organization, person, OrganizationContactRoles.Manager);

        Assert.Equal(2, organization.OrganizationContacts.Count);
    }

    [Fact]
    public void UpdateOrganizationContact_CannotMakeASecondRowForTheSameNameAndRole()
    {
        var organization = Organization();
        var person = Guid.NewGuid();
        Add(organization, person, OrganizationContactRoles.KeyHolder);
        var other = Add(organization, Guid.NewGuid(), OrganizationContactRoles.KeyHolder);

        Assert.Equal("name.profile.duplicate", Assert.Throws<DomainException>(() =>
            organization.UpdateOrganizationContact(other.Id, person, OrganizationContactRoles.KeyHolder, null, null, null, null, new AgencyCalendar(Today.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc), TimeZoneInfo.Utc), Context)).Code);
    }

    [Fact]
    public void RemovingAContact_KeepsTheRow_AndFreesItsNameAndRole()
    {
        var organization = Organization();
        var person = Guid.NewGuid();
        var row = Add(organization, person, OrganizationContactRoles.KeyHolder);

        organization.RemoveProfileItem(NameProfileItemKinds.OrganizationContact, row.Id, Context);

        Assert.True(Assert.Single(organization.OrganizationContacts).IsRemoved);
        var again = Add(organization, person, OrganizationContactRoles.KeyHolder);
        Assert.NotEqual(row.Id, again.Id);
    }

    // ── Roles by type (D12) ─────────────────────────────────────────────────

    [Theory]
    [InlineData(OrganizationTypes.Religious)]
    [InlineData(OrganizationTypes.Nonprofit)]
    [InlineData(OrganizationTypes.School)]
    [InlineData(OrganizationTypes.Other)]
    [InlineData(null)]
    public void AGroupOfBeliefOrAssociation_TakesBuildingContactsOnly(string? type)
    {
        var organization = Organization("Grace Fellowship Church", type);

        foreach (var role in OrganizationContactRoles.BuildingContacts)
            Add(organization, Guid.NewGuid(), role);
        foreach (var role in new[] { OrganizationContactRoles.Owner, OrganizationContactRoles.Officer, OrganizationContactRoles.Manager, OrganizationContactRoles.Employee })
            Assert.Equal(Name.ContactRoleNotAllowedCode,
                Assert.Throws<DomainException>(() => Add(organization, Guid.NewGuid(), role)).Code);
        Assert.False(OrganizationContactRoles.ListsEmployees(type));
    }

    [Theory]
    [InlineData(OrganizationTypes.Business)]
    [InlineData(OrganizationTypes.FinancialInstitution)]
    [InlineData(OrganizationTypes.Government)]
    [InlineData(OrganizationTypes.LawEnforcementAgency)]
    [InlineData(OrganizationTypes.HealthCare)]
    public void AnOperatingOrganization_TakesEveryRole_AndListsEmployees(string type)
    {
        var organization = Organization("Plano Clinic", type);

        foreach (var role in OrganizationContactRoles.All)
            Add(organization, Guid.NewGuid(), role);

        Assert.Equal(OrganizationContactRoles.All.Count, organization.OrganizationContacts.Count);
        Assert.True(OrganizationContactRoles.ListsEmployees(type));
    }

    [Fact]
    public void ChangingToATypeThatTakesBuildingContactsOnly_IsRefused_WhileAnotherRoleIsHeld()
    {
        var organization = Organization();
        var owner = Add(organization, Guid.NewGuid(), OrganizationContactRoles.Owner);

        Assert.Equal(Name.ContactRoleNotAllowedCode, Assert.Throws<DomainException>(() =>
            organization.SetOrganizationDetails(OrganizationTypes.Religious, null, Today, Context)).Code);

        organization.RemoveProfileItem(NameProfileItemKinds.OrganizationContact, owner.Id, Context);
        Assert.True(organization.SetOrganizationDetails(OrganizationTypes.Religious, null, Today, Context));
    }

    [Fact]
    public void AnOrganizationWithAContact_CannotBecomeAPerson()
    {
        var organization = Organization(type: null);
        var row = Add(organization, Guid.NewGuid(), OrganizationContactRoles.KeyHolder);

        var ex = Assert.Throws<DomainException>(() => ChangeToPerson(organization));
        Assert.Equal("name.type.organization-detail", ex.Code);

        organization.RemoveProfileItem(NameProfileItemKinds.OrganizationContact, row.Id, Context);
        ChangeToPerson(organization);
        Assert.Equal(NameTypes.Person, organization.NameType);
    }

    private static void ChangeToPerson(Name name) =>
        name.UpdateDetails(NameTypes.Person, name.LastOrBusinessName, "Pat", name.MiddleName,
            name.SexId, name.RaceId, name.DateOfBirth, name.DriversLicenseNumber, name.DriversLicenseStateId,
            name.HeightInches, name.WeightLbs, name.HairColorId, name.EyeColorId, name.SuffixId, name.PlaceOfBirth, name.FbiNumber,
            name.LocalNumber, name.SocialSecurityNumber, name.IsCitizen, name.DeceasedDate, TestCalendar.Utc, Context);

    // ── Review (D13) ────────────────────────────────────────────────────────

    [Fact]
    public void ReviewOrganizationContact_SetsToday_OnceADay()
    {
        var organization = Organization();
        var row = Add(organization, Guid.NewGuid(), OrganizationContactRoles.EmergencyContact);

        Assert.True(organization.ReviewOrganizationContact(row.Id, Today, Context));
        Assert.False(organization.ReviewOrganizationContact(row.Id, Today, Context));

        Assert.Equal(Today, row.ReviewedOn);
    }

    [Fact]
    public void DueForReview_CountsFromTheLastReview_OrTheRecordingWhenNeverReviewed()
    {
        var recorded = new DateOnly(2025, 9, 20);

        Assert.Equal(new DateOnly(2026, 9, 20), OrganizationContactRoles.DueForReviewSince(null, recorded, 12, Today));
        Assert.Null(OrganizationContactRoles.DueForReviewSince(new DateOnly(2026, 1, 5), recorded, 12, Today));
        Assert.Equal(new DateOnly(2026, 7, 5), OrganizationContactRoles.DueForReviewSince(new DateOnly(2026, 1, 5), recorded, 6, Today));
        // 0 months: never due.
        Assert.Null(OrganizationContactRoles.DueForReviewSince(null, recorded, 0, Today));
    }

    [Fact]
    public void CorrectingAContactToAnotherPerson_SetsTheReviewToToday_AndOtherCorrectionsKeepIt()
    {
        var organization = Organization();
        var row = Add(organization, Guid.NewGuid(), OrganizationContactRoles.KeyHolder);
        organization.ReviewOrganizationContact(row.Id, new DateOnly(2025, 1, 10), Context);

        organization.UpdateOrganizationContact(row.Id, row.ContactNameId, OrganizationContactRoles.KeyHolder,
            new DateTime(2021, 3, 1), null, "972-555-0191", null, new AgencyCalendar(Today.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc), TimeZoneInfo.Utc), Context);
        Assert.Equal(new DateOnly(2025, 1, 10), row.ReviewedOn);

        organization.UpdateOrganizationContact(row.Id, Guid.NewGuid(), OrganizationContactRoles.KeyHolder,
            new DateTime(2021, 3, 1), null, "972-555-0191", null, new AgencyCalendar(Today.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc), TimeZoneInfo.Utc), Context);
        Assert.Equal(Today, row.ReviewedOn);
    }

    // ── Merge, unmerge and relink (D14) ─────────────────────────────────────

    [Fact]
    public void Merge_TakesTheRetiredOrganizationsContacts()
    {
        var survivor = Organization("Walgreens");
        var retired = Organization("Walgreens #4412");
        var person = Guid.NewGuid();
        var row = Add(retired, person, OrganizationContactRoles.KeyHolder);

        var merge = Merge(survivor, retired);

        Assert.Same(row, Assert.Single(survivor.OrganizationContacts));
        Assert.Equal(survivor.Id, row.NameId);
        Assert.Empty(retired.OrganizationContacts);
        Assert.Contains(merge.EntriesOf(NameMergeEntryKinds.ProfileItem), e => e.ItemId == row.Id);
    }

    [Fact]
    public void Merge_KeepsTheSameNameInTheSameRoleOnce_WithTheEarlierStartAndTheLaterReview()
    {
        var survivor = Organization("Walgreens");
        var retired = Organization("Walgreens #4412");
        var person = Guid.NewGuid();
        var mine = Add(survivor, person, OrganizationContactRoles.KeyHolder, new DateTime(2022, 5, 1));
        survivor.ReviewOrganizationContact(mine.Id, new DateOnly(2025, 1, 10), Context);
        var theirs = Add(retired, person, OrganizationContactRoles.KeyHolder, new DateTime(2020, 2, 1));
        retired.ReviewOrganizationContact(theirs.Id, new DateOnly(2026, 6, 1), Context);

        var merge = Merge(survivor, retired);

        Assert.Same(mine, Assert.Single(survivor.OrganizationContacts));
        Assert.Equal(new DateTime(2020, 2, 1), mine.FromDate);
        Assert.Equal(new DateOnly(2026, 6, 1), mine.ReviewedOn);
        Assert.Same(theirs, Assert.Single(retired.OrganizationContacts));
        var kept = Assert.Single(merge.EntriesOf(NameMergeEntryKinds.KeptContact));
        Assert.Equal(mine.Id, kept.ItemId);

        survivor.Unmerge(retired, merge, "Two stores", TestCalendar.Utc, Context, Timeout);

        Assert.Equal(new DateTime(2022, 5, 1), mine.FromDate);
        Assert.Equal(new DateOnly(2025, 1, 10), mine.ReviewedOn);
        Assert.Same(theirs, Assert.Single(retired.OrganizationContacts));
    }

    [Fact]
    public void Merge_KeepsTheLaterEnd_ARoleStillHeldOutlastingAnEndedOne_AndUnmergeRestoresIt()
    {
        var survivor = Organization("Walgreens");
        var retired = Organization("Walgreens #4412");
        var person = Guid.NewGuid();
        var mine = Add(survivor, person, OrganizationContactRoles.Manager, new DateTime(2019, 1, 1), new DateTime(2023, 4, 30));
        Add(retired, person, OrganizationContactRoles.Manager, new DateTime(2023, 5, 1));

        var merge = Merge(survivor, retired);

        Assert.Equal(new DateTime(2019, 1, 1), mine.FromDate);
        Assert.Null(mine.ToDate);
        Assert.True(mine.IsCurrentOn(Today));

        survivor.Unmerge(retired, merge, "Two stores", TestCalendar.Utc, Context, Timeout);

        Assert.Equal(new DateTime(2023, 4, 30), mine.ToDate);
    }

    [Fact]
    public void Merge_OfTwoEndedRows_KeepsTheLaterEnd()
    {
        var survivor = Organization("Walgreens");
        var retired = Organization("Walgreens #4412");
        var person = Guid.NewGuid();
        var mine = Add(survivor, person, OrganizationContactRoles.Manager, new DateTime(2019, 1, 1), new DateTime(2020, 6, 30));
        Add(retired, person, OrganizationContactRoles.Manager, new DateTime(2020, 7, 1), new DateTime(2022, 2, 28));

        Merge(survivor, retired);

        Assert.Equal(new DateTime(2022, 2, 28), mine.ToDate);
    }

    [Fact]
    public void Unmerge_IsRefused_WhenTheTypeItRestoresCannotHoldARoleAddedSince()
    {
        var survivor = Organization("Grace Fellowship", OrganizationTypes.Religious);
        var retired = Organization("Grace Fellowship Bookstore", OrganizationTypes.Business);
        var merge = Merge(survivor, retired, NameMergeFields.OrganizationTypeCode);
        // Since the merge, the survivor (now a business) took an owner, which a religious organization does not hold.
        Add(survivor, Guid.NewGuid(), OrganizationContactRoles.Owner);

        var ex = Assert.Throws<DomainException>(() => survivor.Unmerge(retired, merge, "Two places", TestCalendar.Utc, Context, Timeout));

        Assert.Equal("name.merge.contact-role", ex.Code);
        Assert.False(merge.IsUndone);
        Assert.Equal(survivor.Id, retired.MergedIntoNameId);
    }

    [Fact]
    public void Unmerge_IsRefused_WhenARowGivenBackWasCorrectedToARoleTheRetiredTypeCannotHold()
    {
        var survivor = Organization("Walgreens", OrganizationTypes.Business);
        var retired = Organization("Walgreens Community Room", OrganizationTypes.Other);
        var row = Add(retired, Guid.NewGuid(), OrganizationContactRoles.KeyHolder);
        var merge = Merge(survivor, retired);
        survivor.UpdateOrganizationContact(row.Id, row.ContactNameId, OrganizationContactRoles.Manager, null, null, null, null, new AgencyCalendar(Today.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc), TimeZoneInfo.Utc), Context);

        Assert.Equal("name.merge.contact-role", Assert.Throws<DomainException>(() =>
            survivor.Unmerge(retired, merge, "Two places", TestCalendar.Utc, Context, Timeout)).Code);
    }

    [Fact]
    public void Merge_RemovesAContactNamingTheSurvivor_AndUnmergeRestoresIt()
    {
        var survivor = Organization("Acme Security");
        var retired = Organization("Acme Alarm Co");
        var row = Add(retired, survivor.Id, OrganizationContactRoles.SecurityOrAlarm);

        var merge = Merge(survivor, retired);

        Assert.True(row.IsRemoved);
        Assert.Empty(survivor.OrganizationContacts);
        Assert.Contains(merge.EntriesOf(NameMergeEntryKinds.RemovedContact), e => e.ItemId == row.Id);

        survivor.Unmerge(retired, merge, "Two companies", TestCalendar.Utc, Context, Timeout);

        Assert.False(row.IsRemoved);
        Assert.Same(row, Assert.Single(retired.OrganizationContacts));
    }

    [Fact]
    public void Unmerge_GivesTheMovedContactsBack()
    {
        var survivor = Organization("Walgreens");
        var retired = Organization("Walgreens #4412");
        var row = Add(retired, Guid.NewGuid(), OrganizationContactRoles.EmergencyContact);
        var merge = Merge(survivor, retired);

        survivor.Unmerge(retired, merge, "Two stores", TestCalendar.Utc, Context, Timeout);

        Assert.Empty(survivor.OrganizationContacts);
        Assert.Same(row, Assert.Single(retired.OrganizationContacts));
        Assert.Equal(retired.Id, row.NameId);
    }

    [Fact]
    public void Merge_IsRefused_WhenTheChosenTypeCannotHoldAContactRole()
    {
        var survivor = Organization("Grace Fellowship", OrganizationTypes.Religious);
        var retired = Organization("Grace Fellowship Bookstore", OrganizationTypes.Business);
        Add(retired, Guid.NewGuid(), OrganizationContactRoles.Manager);

        var ex = Assert.Throws<DomainException>(() => Merge(survivor, retired));

        Assert.Equal("name.merge.contact-role", ex.Code);
        Assert.False(retired.IsRetired);
        // Taking the retired record's type lets the manager come along.
        Merge(survivor, retired, NameMergeFields.OrganizationTypeCode);
        Assert.Equal(OrganizationTypes.Business, survivor.OrganizationTypeCode);
        Assert.Single(survivor.OrganizationContacts);
    }

    [Fact]
    public void MoveOrganizationContactLink_PointsTheRowAtTheSurvivor_UnlessThatWouldDuplicateOrBeItself()
    {
        var organization = Organization();
        var retiredPerson = Guid.NewGuid();
        var survivorPerson = Guid.NewGuid();
        var row = Add(organization, retiredPerson, OrganizationContactRoles.KeyHolder);

        organization.MoveOrganizationContactLink(row.Id, retiredPerson, survivorPerson, Guid.NewGuid(), UserId);

        Assert.Equal(survivorPerson, row.ContactNameId);
        Assert.Contains(organization.DomainEvents, e => e is NameLinkMovedDomainEvent moved
                                                       && moved.RecordType == NameLinkRecordTypes.OrganizationContact
                                                       && moved.RecordId == row.Id);

        var other = Add(organization, retiredPerson, OrganizationContactRoles.KeyHolder);
        Assert.Equal("name.profile.duplicate", Assert.Throws<DomainException>(() =>
            organization.MoveOrganizationContactLink(other.Id, retiredPerson, survivorPerson, null, UserId)).Code);
        Assert.Equal(NameOrganizationContact.SelfCode, Assert.Throws<DomainException>(() =>
            organization.MoveOrganizationContactLink(other.Id, retiredPerson, organization.Id, null, UserId)).Code);
    }

    private sealed record Ctx(Guid UserId) : IModificationContext
    {
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
