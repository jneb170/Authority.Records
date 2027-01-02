using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// Merging, unmerging and relinking master names (LEITSC section 2, phase 2c): per-field choices,
/// detail rows moving with a record of where they came from, losing values kept as aliases and
/// dates of birth, the retired record kept read only, and links on reports moving without their
/// snapshots changing.
/// </summary>
public sealed class NameMergeTests
{
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly IModificationContext Context = new Ctx(UserId);
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(15);

    private static Name Person(string last, string first, DateTime? dob = null, string? ssn = null, int? height = null, string? dl = null) =>
        new(JurisdictionId, AgencyId, NameTypes.Person, last, first, null,
            null, null, dob, dl, null, height, null, null, null, null, null, null, null, ssn, false, null);

    private static Name Business(string name) =>
        new(JurisdictionId, AgencyId, NameTypes.Business, name, null, null,
            null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null);

    private static NameMerge Merge(Name survivor, Name retired, params string[] fieldsFromRetired) =>
        survivor.Merge(retired, fieldsFromRetired, "Same SID and date of birth", "SAME_SID", null, TestCalendar.Utc, Context, Timeout);

    // ── Merge ───────────────────────────────────────────────────────────────

    [Fact]
    public void Merge_RetiresTheOtherRecord_AndKeepsItsValues()
    {
        var survivor = Person("Smith", "John", new DateTime(1980, 1, 2));
        var retired = Person("Smyth", "Jon", new DateTime(1980, 2, 1), ssn: "123-45-6789");

        var merge = Merge(survivor, retired);

        Assert.True(retired.IsRetired);
        Assert.Equal(survivor.Id, retired.MergedIntoNameId);
        Assert.NotNull(retired.MergedAtUtc);
        Assert.Equal("Smyth", retired.LastOrBusinessName);
        Assert.Equal("123-45-6789", retired.SocialSecurityNumber);
        Assert.Equal(survivor.Id, merge.SurvivorNameId);
        Assert.Equal(retired.Id, merge.RetiredNameId);
        Assert.Equal("SAME_SID", merge.EvidenceCodes);

        // A court order removed a detail one of the names had (roadmap 1.20): why they were merged is kept in the reviewer's words alone.
        var events = merge.DomainEvents.Count;
        merge.ForgetEvidence();
        Assert.Equal((string.Empty, "Same SID and date of birth", events), (merge.EvidenceCodes, merge.Reason, merge.DomainEvents.Count));
    }

    [Fact]
    public void Merge_KeepsTheSurvivorsFields_UnlessChosenFromTheRetiredRecord()
    {
        var survivor = Person("Smith", "John", new DateTime(1980, 1, 2), height: 70);
        var retired = Person("Smith", "Johnny", new DateTime(1980, 1, 2), ssn: "123-45-6789", height: 72, dl: "D1234567");

        var merge = Merge(survivor, retired, NameMergeFields.SocialSecurityNumber, NameMergeFields.HeightInches);

        Assert.Equal("John", survivor.FirstName);
        Assert.Null(survivor.DriversLicenseNumber);
        Assert.Equal("123-45-6789", survivor.SocialSecurityNumber);
        Assert.Equal(72, survivor.HeightInches);

        var fields = merge.EntriesOf(NameMergeEntryKinds.Field).ToList();
        Assert.Equal(2, fields.Count);
        var height = Assert.Single(fields, f => f.FieldKey == NameMergeFields.HeightInches);
        Assert.Equal("70", height.PreviousValue);
        Assert.Equal("72", height.MergedValue);
    }

    [Fact]
    public void Merge_SaysThatTheDescriptionChanged()
    {
        var survivor = Person("Smith", "John", height: 70);
        var retired = Person("Smith", "John", height: 72);

        Merge(survivor, retired, NameMergeFields.HeightInches);

        Assert.Equal(72, survivor.HeightInches);
        Assert.Contains(survivor.DomainEvents, e => e is NameDescriptorsRecordedDomainEvent);
    }

    [Fact]
    public void Merge_KeepsNamesAndDatesOfBirthThatAreNoLongerPrimary()
    {
        var survivor = Person("Smith", "John", new DateTime(1980, 1, 2));
        var retired = Person("Smyth", "Jon", new DateTime(1980, 2, 1));

        var merge = Merge(survivor, retired, NameMergeFields.LastOrBusinessName, NameMergeFields.DateOfBirth);

        Assert.Equal("Smyth", survivor.LastOrBusinessName);
        Assert.Equal(new DateTime(1980, 2, 1), survivor.DateOfBirth);

        // The survivor's old name and the retired record's name, less the new primary.
        var aliases = survivor.Aliases.Where(a => !a.IsRemoved).Select(a => $"{a.LastOrBusinessName} {a.FirstName}").ToList();
        Assert.Contains("Smith John", aliases);
        Assert.Contains("Smyth Jon", aliases);
        var dobs = survivor.AdditionalDatesOfBirth.Where(d => !d.IsRemoved).Select(d => d.DateOfBirth).ToList();
        Assert.Equal([new DateTime(1980, 1, 2)], dobs);

        Assert.Equal(2, merge.EntriesOf(NameMergeEntryKinds.AddedAlias).Count());
        Assert.Single(merge.EntriesOf(NameMergeEntryKinds.AddedDateOfBirth));
    }

    [Fact]
    public void Merge_AddsNoAlias_WhenTheNamesAreTheSame()
    {
        var survivor = Person("Smith", "John", new DateTime(1980, 1, 2));
        var retired = Person("SMITH", "john", new DateTime(1980, 1, 2));

        var merge = Merge(survivor, retired);

        Assert.Empty(survivor.Aliases);
        Assert.Empty(survivor.AdditionalDatesOfBirth);
        Assert.Empty(merge.EntriesOf(NameMergeEntryKinds.AddedAlias));
    }

    [Fact]
    public void Merge_MovesDetailRows_ExceptOnesTheSurvivorAlreadyHas()
    {
        var survivor = Person("Smith", "John");
        var retired = Person("Smith", "John");
        var shared = survivor.AddEmail("john@example.com", null, Context);
        var duplicateEmail = retired.AddEmail("JOHN@example.com", null, Context);
        var newEmail = retired.AddEmail("js@example.com", null, Context);
        var tattoo = retired.AddScarMarkTattoo(null, null, "Rose on left forearm", null, Context);
        var removed = retired.AddAlias(null, "Smitty", null, null, null, TestCalendar.Utc, Context);
        retired.RemoveProfileItem(NameProfileItemKinds.Alias, removed.Id, Context);

        var merge = Merge(survivor, retired);

        Assert.Contains(newEmail, survivor.Emails);
        Assert.Equal(survivor.Id, newEmail.NameId);
        Assert.Contains(tattoo, survivor.ScarsMarksTattoos);
        Assert.Contains(shared, survivor.Emails);
        Assert.Contains(duplicateEmail, retired.Emails); // already on the survivor: stays behind
        Assert.Contains(removed, retired.Aliases);       // removed rows stay with their record

        var moved = merge.EntriesOf(NameMergeEntryKinds.ProfileItem).ToList();
        Assert.Equal(2, moved.Count);
        Assert.Contains(moved, e => e.ItemId == newEmail.Id && e.Detail == NameProfileItemKinds.Email);
        Assert.Contains(moved, e => e.ItemId == tattoo.Id && e.Detail == NameProfileItemKinds.ScarMarkTattoo);
    }

    [Fact]
    public void Merge_RemovesAnOtherDateOfBirth_ThatBecomesThePrimaryOne()
    {
        var survivor = Person("Smith", "John", new DateTime(1980, 1, 2));
        var other = survivor.AddAdditionalDateOfBirth(new DateTime(1980, 2, 1), null, TestCalendar.Utc, Context);
        var retired = Person("Smith", "John", new DateTime(1980, 2, 1));

        var merge = Merge(survivor, retired, NameMergeFields.DateOfBirth);

        Assert.True(other.IsRemoved);
        Assert.Single(merge.EntriesOf(NameMergeEntryKinds.RemovedDateOfBirth));
        Assert.Contains(survivor.AdditionalDatesOfBirth, d => !d.IsRemoved && d.DateOfBirth == new DateTime(1980, 1, 2));
    }

    [Fact]
    public void Merge_RaisesNoFieldValuesInEvents()
    {
        var survivor = Person("Smith", "John");
        var retired = Person("Smith", "John", ssn: "123-45-6789");

        var merge = Merge(survivor, retired, NameMergeFields.SocialSecurityNumber);
        merge.Complete();

        var updated = Assert.Single(survivor.DomainEvents.OfType<NameDetailsUpdatedDomainEvent>());
        Assert.True(updated.SocialSecurityNumberChanged);
        var merged = Assert.Single(merge.DomainEvents.OfType<NameMergedDomainEvent>());
        Assert.DoesNotContain("123-45-6789", merged.ToString());
        Assert.DoesNotContain("123-45-6789", updated.ToString());
    }

    [Fact]
    public void Merge_RefusesAPersonAndABusiness()
    {
        var ex = Assert.Throws<DomainException>(() => Merge(Person("Acme", "Bob"), Business("Acme")));
        Assert.Equal("name.merge.type", ex.Code);
    }

    [Fact]
    public void Merge_RefusesTheSameRecord_AndARetiredOne()
    {
        var survivor = Person("Smith", "John");
        Assert.Equal("name.merge.same", Assert.Throws<DomainException>(() => Merge(survivor, survivor)).Code);

        var retired = Person("Smith", "John");
        Merge(survivor, retired);
        var third = Person("Smith", "John");
        Assert.Equal("name.merge.retired", Assert.Throws<DomainException>(() => Merge(third, retired)).Code);
    }

    [Fact]
    public void Merge_RefusesAPersonOnlyFieldOnABusiness()
    {
        var ex = Assert.Throws<DomainException>(() => Merge(Business("Acme"), Business("Acme Inc"), NameMergeFields.DateOfBirth));
        Assert.Equal("name.merge.field", ex.Code);
    }

    // Roadmap 1.11, D17: whoever merges is never told that another agency has evidence to give back to the person.
    [Fact]
    public void WhomEvidenceGoesBackTo_IsRecordedAndNeverCounted()
    {
        Assert.True(NameMergeEntryKinds.IsSupported(NameMergeEntryKinds.EvidenceRecipient));
        Assert.False(NameMergeEntryKinds.IsCounted(NameMergeEntryKinds.EvidenceRecipient));
        Assert.DoesNotContain(NameMergeEntryKinds.EvidenceRecipient, NameMergeEntryKinds.ReportLinks);
    }

    // Roadmap 1.13, D14: an organization's type and closed date are merge fields of an organization only.
    [Fact]
    public void OrganizationFields_AreAnOrganizationsOnly()
    {
        Assert.All(new[] { NameMergeFields.OrganizationTypeCode, NameMergeFields.ClosedOn }, key =>
        {
            Assert.True(NameMergeFields.Find(key)!.OrganizationOnly);
            Assert.Contains(NameMergeFields.For(NameTypes.Business), f => f.Key == key);
            Assert.DoesNotContain(NameMergeFields.For(NameTypes.Person), f => f.Key == key);
        });
        Assert.DoesNotContain(NameMergeFields.All, f => f.PersonOnly && f.OrganizationOnly);

        var ex = Assert.Throws<DomainException>(() => Merge(Person("Doe", "John"), Person("Doe", "Jon"), NameMergeFields.OrganizationTypeCode));
        Assert.Equal("name.merge.field", ex.Code);
    }

    [Fact]
    public void Merge_TakesAnOrganizationsTypeAndClosedDate_WhenChosen_AndUnmergeGivesThemBack()
    {
        var survivor = Business("Walgreens");
        var retired = new Name(JurisdictionId, AgencyId, NameTypes.Business, "Walgreens #4412", null, null,
            null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null,
            organizationTypeCode: OrganizationTypes.HealthCare);
        retired.SetOrganizationDetails(OrganizationTypes.HealthCare, new DateOnly(2025, 6, 30), new DateOnly(2026, 12, 1), Context);

        var merge = Merge(survivor, retired, NameMergeFields.OrganizationTypeCode, NameMergeFields.ClosedOn);

        Assert.Equal(OrganizationTypes.HealthCare, survivor.OrganizationTypeCode);
        Assert.Equal(new DateOnly(2025, 6, 30), survivor.ClosedOn);
        Assert.Equal("HealthCare", survivor.MergeValue(NameMergeFields.OrganizationTypeCode));
        Assert.Equal("2025-06-30", survivor.MergeValue(NameMergeFields.ClosedOn));

        survivor.Unmerge(retired, merge, "Two stores", TestCalendar.Utc, Context, Timeout);
        Assert.Null(survivor.OrganizationTypeCode);
        Assert.Null(survivor.ClosedOn);
        Assert.Equal(OrganizationTypes.HealthCare, retired.OrganizationTypeCode);
    }

    [Fact]
    public void Merge_RefusesANameLockedByAnotherUser()
    {
        var survivor = Person("Smith", "John");
        var retired = Person("Smith", "John");
        retired.AcquireLock(new Ctx(Guid.NewGuid()), TimeSpan.FromMinutes(10));

        var ex = Assert.Throws<DomainException>(() => Merge(survivor, retired));
        Assert.Equal("record.locked", ex.Code);
    }

    [Fact]
    public void Merge_TreatsAnExpiredLockAsFree()
    {
        var survivor = Person("Smith", "John");
        var retired = Person("Smith", "John");
        retired.AcquireLock(new Ctx(Guid.NewGuid()), TimeSpan.FromMinutes(10));

        // The other user's lock has outlived the timeout, as when a browser was closed mid-edit.
        survivor.Merge(retired, [], "Same person", null, null, TestCalendar.Utc, Context, lockTimeout: TimeSpan.Zero);

        Assert.True(retired.IsRetired);
        Assert.False(retired.IsLocked);
    }

    [Fact]
    public void Merge_RequiresAReason()
    {
        var ex = Assert.Throws<DomainException>(() =>
            Person("Smith", "John").Merge(Person("Smith", "John"), [], "  ", null, null, TestCalendar.Utc, Context, Timeout));
        Assert.Equal("name.merge.reason", ex.Code);
    }

    [Fact]
    public void RetiredName_IsReadOnly()
    {
        var survivor = Person("Smith", "John");
        var retired = Person("Smith", "John");
        Merge(survivor, retired);

        Assert.Equal("name.merged", Assert.Throws<DomainException>(() => retired.AddEmail("a@b.c", null, Context)).Code);
        Assert.Equal("name.merged", Assert.Throws<DomainException>(() => retired.AcquireLock(Context, TimeSpan.FromMinutes(5))).Code);
        Assert.Equal("name.merged", Assert.Throws<DomainException>(() => retired.SoftDelete(UserId)).Code);
        Assert.Equal("name.merged", Assert.Throws<DomainException>(() => retired.SetLocations(null, null, Context)).Code);
        // Its photos too (1.25 PR 12b): the upload, primary and remove commands ask this before they change any.
        Assert.Equal("name.merged", Assert.Throws<DomainException>(() => retired.EnsureCanChangePhotos(Context)).Code);
    }

    // ── Unmerge ─────────────────────────────────────────────────────────────

    [Fact]
    public void Unmerge_PutsBackFieldsAndRows_AndRestoresTheRetiredRecord()
    {
        var survivor = Person("Smith", "John", new DateTime(1980, 1, 2), height: 70);
        var retired = Person("Smyth", "Jon", new DateTime(1980, 2, 1), ssn: "123-45-6789", height: 72);
        var email = retired.AddEmail("js@example.com", null, Context);

        var merge = Merge(survivor, retired,
            NameMergeFields.LastOrBusinessName, NameMergeFields.SocialSecurityNumber, NameMergeFields.HeightInches);
        var result = survivor.Unmerge(retired, merge, "Different people: fingerprints differ", TestCalendar.Utc, Context, Timeout);

        Assert.False(retired.IsRetired);
        Assert.Null(retired.MergedAtUtc);
        Assert.Equal("Smith", survivor.LastOrBusinessName);
        Assert.Null(survivor.SocialSecurityNumber);
        Assert.Equal(70, survivor.HeightInches);
        Assert.Contains(email, retired.Emails);
        Assert.Equal(retired.Id, email.NameId);
        Assert.DoesNotContain(survivor.Aliases, a => !a.IsRemoved);
        Assert.DoesNotContain(survivor.AdditionalDatesOfBirth, d => !d.IsRemoved);
        Assert.True(merge.IsUndone);
        Assert.Equal(3, result.FieldsRestored);
        Assert.Equal(0, result.FieldsKept);
        Assert.Single(merge.DomainEvents.OfType<NameUnmergedDomainEvent>());
    }

    [Fact]
    public void Unmerge_LeavesAFieldChangedSinceTheMerge()
    {
        var survivor = Person("Smith", "John", height: 70);
        var retired = Person("Smith", "John", height: 72);
        var merge = Merge(survivor, retired, NameMergeFields.HeightInches);

        survivor.RecordDescriptors(DateTime.UtcNow.Date, new NameDescriptors(74, null, null, null, null), null,
            new NameDescriptorPast(DateOnly.FromDateTime(DateTime.UtcNow.Date), new Dictionary<string, IReadOnlyList<NameDescriptorPast.Said>>()), TestCalendar.Utc, Context);
        var result = survivor.Unmerge(retired, merge, "Wrong merge", TestCalendar.Utc, Context, Timeout);

        Assert.Equal(74, survivor.HeightInches);
        Assert.Equal(1, result.FieldsKept);
        Assert.Equal(0, result.FieldsRestored);
    }

    [Fact]
    public void Unmerge_PutsBackAnOtherDateOfBirthTheMergeRemoved()
    {
        var survivor = Person("Smith", "John", new DateTime(1980, 1, 2));
        var other = survivor.AddAdditionalDateOfBirth(new DateTime(1980, 2, 1), null, TestCalendar.Utc, Context);
        var retired = Person("Smith", "John", new DateTime(1980, 2, 1));
        var merge = Merge(survivor, retired, NameMergeFields.DateOfBirth);

        survivor.Unmerge(retired, merge, "Wrong merge", TestCalendar.Utc, Context, Timeout);

        Assert.Equal(new DateTime(1980, 1, 2), survivor.DateOfBirth);
        Assert.False(other.IsRemoved);
    }

    [Fact]
    public void Unmerge_RefusesWhileTheSurvivorIsItselfMergedOn()
    {
        var a = Person("Smith", "John");
        var b = Person("Smith", "John");
        var c = Person("Smith", "John");
        var first = Merge(a, b);
        Merge(c, a);

        var ex = Assert.Throws<DomainException>(() => a.Unmerge(b, first, "Wrong merge", TestCalendar.Utc, Context, Timeout));
        Assert.Equal("name.unmerge.chained", ex.Code);
    }

    [Fact]
    public void Unmerge_RefusesTwice()
    {
        var survivor = Person("Smith", "John");
        var retired = Person("Smith", "John");
        var merge = Merge(survivor, retired);
        survivor.Unmerge(retired, merge, "Wrong merge", TestCalendar.Utc, Context, Timeout);

        Assert.Throws<DomainException>(() => survivor.Unmerge(retired, merge, "Again", TestCalendar.Utc, Context, Timeout));
    }

    // ── Moving links ────────────────────────────────────────────────────────

    [Fact]
    public void Arrest_MoveNameLink_ChangesTheLinkAndRaisesAnEvent()
    {
        var from = Guid.NewGuid();
        var to = Guid.NewGuid();
        var arrest = new Arrest(JurisdictionId, AgencyId, from, DateTime.UtcNow.AddDays(-1), "AR-2026-000001", null);
        arrest.ClearDomainEvents();

        arrest.MoveNameLink(from, to, null, "Wrong person chosen", UserId, Timeout);

        Assert.Equal(to, arrest.NameId);
        var moved = Assert.Single(arrest.DomainEvents.OfType<NameLinkMovedDomainEvent>());
        Assert.Equal(NameLinkRecordTypes.Arrest, moved.RecordType);
        Assert.Equal(from, moved.FromNameId);
        Assert.Equal(to, moved.ToNameId);
    }

    [Fact]
    public void Arrest_MoveNameLink_RefusesAStaleSource_AndARecordLockedByAnother()
    {
        var from = Guid.NewGuid();
        var arrest = new Arrest(JurisdictionId, AgencyId, from, DateTime.UtcNow.AddDays(-1), "AR-2026-000002", null);

        Assert.Equal("name.link.stale", Assert.Throws<DomainException>(() =>
            arrest.MoveNameLink(Guid.NewGuid(), Guid.NewGuid(), null, null, UserId, Timeout)).Code);

        arrest.AcquireLock(new Ctx(Guid.NewGuid()), TimeSpan.FromMinutes(10));
        Assert.Equal("record.locked", Assert.Throws<DomainException>(() =>
            arrest.MoveNameLink(from, Guid.NewGuid(), null, null, UserId, Timeout)).Code);
    }

    [Fact]
    public void Arrest_MoveNameLink_IgnoresAnExpiredLock()
    {
        var from = Guid.NewGuid();
        var to = Guid.NewGuid();
        var arrest = new Arrest(JurisdictionId, AgencyId, from, DateTime.UtcNow.AddDays(-1), "AR-2026-000003", null);
        arrest.AcquireLock(new Ctx(Guid.NewGuid()), TimeSpan.FromMinutes(10));

        arrest.MoveNameLink(from, to, null, null, UserId, TimeSpan.Zero);

        Assert.Equal(to, arrest.NameId);
    }

    [Fact]
    public void Citation_MoveDefendantLink_ChangesTheLink()
    {
        var from = Guid.NewGuid();
        var to = Guid.NewGuid();
        var citation = new Citation(JurisdictionId, AgencyId, "Speeding", DateTime.UtcNow.AddDays(-1), "C-1");
        citation.UpdateDetails("Speeding", citation.IssueDate, null, "C-1", from, Context);

        citation.MoveDefendantLink(from, to, null, null, UserId, Timeout);

        Assert.Equal(to, citation.DefendantNameId);
    }

    [Fact]
    public void NameInvolvement_MoveToName_KeepsRoleAndSequence()
    {
        var from = Guid.NewGuid();
        var to = Guid.NewGuid();
        var role = Guid.NewGuid();
        var involvement = new NameInvolvement(JurisdictionId, AgencyId, InvolvementOwnerTypes.Incident, Guid.NewGuid(),
            from, role, null, 2, UserId);

        involvement.MoveToName(from, to, Guid.NewGuid(), null, UserId);

        Assert.Equal(to, involvement.NameId);
        Assert.Equal(role, involvement.RoleId);
        Assert.Equal(2, involvement.SequenceNumber);
        Assert.Contains(involvement.DomainEvents, e => e is NameLinkMovedDomainEvent { RecordType: NameLinkRecordTypes.Involvement });
    }

    [Fact]
    public void NameInvolvement_MoveToName_RefusesAnUnlinkedInvolvement()
    {
        var from = Guid.NewGuid();
        var involvement = new NameInvolvement(JurisdictionId, AgencyId, InvolvementOwnerTypes.Incident, Guid.NewGuid(),
            from, Guid.NewGuid(), null, 1, UserId);
        involvement.Unlink(UserId);

        Assert.Throws<InvalidOperationException>(() => involvement.MoveToName(from, Guid.NewGuid(), null, null, UserId));
    }

    [Fact]
    public void MugshotLink_MoveToOwner_UnlinksFromTheOldOwnerAndLinksToTheNew()
    {
        var oldOwner = Guid.NewGuid();
        var newOwner = Guid.NewGuid();
        var link = new MugshotLink(JurisdictionId, Guid.NewGuid(), MugshotOwnerTypes.Name, oldOwner, UserId, isPrimary: true, displayOrder: 0);
        link.ClearDomainEvents();

        link.MoveToOwner(newOwner, isPrimary: false, displayOrder: 3, UserId);

        Assert.Equal(newOwner, link.OwnerId);
        Assert.False(link.IsPrimary);
        Assert.Equal(3, link.DisplayOrder);
        Assert.IsType<MugshotUnlinkedFromOwnerDomainEvent>(link.DomainEvents.First());
        Assert.Equal(oldOwner, ((MugshotUnlinkedFromOwnerDomainEvent)link.DomainEvents.First()).OwnerId);
        Assert.IsType<MugshotLinkedToOwnerDomainEvent>(link.DomainEvents.Last());
    }

    [Fact]
    public void MoveEmployerLink_PointsAnEmployeesRowAtTheSurvivingBusiness()
    {
        var oldBusiness = Guid.NewGuid();
        var newBusiness = Guid.NewGuid();
        var employee = Person("Smith", "John");
        var row = employee.AddEmployer("Acme", oldBusiness, "Clerk", null, null, null, TestCalendar.Utc, Context);

        employee.MoveEmployerLink(row.Id, oldBusiness, newBusiness, Guid.NewGuid(), UserId);

        Assert.Equal(newBusiness, row.EmployerNameId);
        Assert.Equal("Acme", row.EmployerName);
    }

    // ── Duplicate queue ─────────────────────────────────────────────────────

    [Fact]
    public void DuplicatePair_MarkMerged_ThenReturnsToTheQueueAfterAnUnmerge()
    {
        var pair = NameDuplicateCandidate.Found(JurisdictionId, Guid.NewGuid(), Guid.NewGuid(),
            new Modules.Records.Domain.Matching.NameMatchResult(80, Modules.Records.Domain.Matching.MatchStrength.Strong, []), DateTime.UtcNow);

        pair.MarkMerged(UserId, DateTime.UtcNow);
        Assert.Equal(NameDuplicateStatuses.Merged, pair.Status);

        pair.ReturnAfterUnmerge(UserId, DateTime.UtcNow);
        Assert.Equal(NameDuplicateStatuses.Open, pair.Status);
    }

    private sealed record Ctx(Guid UserId) : IModificationContext
    {
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
