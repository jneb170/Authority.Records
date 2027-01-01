using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// Persons on reports (phase 2d): the report's copy of the person, the age at the time, and
/// what the report says about them (statement taken, estimated age, description at the time).
/// </summary>
public sealed class ReportPersonTests
{
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid IncidentId = Guid.NewGuid();
    private static readonly Guid VictimRoleId = Guid.NewGuid();
    private static readonly Guid WitnessRoleId = Guid.NewGuid();
    private static readonly Guid SexId = Guid.NewGuid();
    private static readonly Guid HairId = Guid.NewGuid();
    private static readonly Guid EthnicityId = Guid.NewGuid();

    private static Name Person(DateTime? dob = null, string? ssn = "123-45-6789", bool unidentified = false) =>
        new(JurisdictionId, AgencyId, NameTypes.Person, "Smith", "John", "Q",
            SexId, null, dob, "D1234567", null, 70, 180, HairId, null, null, "Austin", "FBI123", "L1", ssn, true, null,
            primaryPhone: "512-555-0100", primaryPhoneExtension: "12", ethnicityId: EthnicityId, isUnidentified: unidentified);

    private static Name Business() =>
        new(JurisdictionId, AgencyId, NameTypes.Business, "Acme Hardware", null, null,
            null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null,
            primaryPhone: "512-555-0199");

    private static NameInvolvement Involve(Name name, DateTime? involvedOn = null, string? address = "100 Main St, Austin") =>
        new(JurisdictionId, AgencyId, InvolvementOwnerTypes.Incident, IncidentId, name.Id, VictimRoleId,
            involvedOn, sequenceNumber: 1, UserId, ReportPersonSnapshot.Of(name, address, UserId));

    // ── The report's copy ─────────────────────────────────────────────────

    [Fact]
    public void Snapshot_CopiesHowTheNameRecordDescribesThePerson()
    {
        var name = Person(new DateTime(1990, 5, 20));

        var s = ReportPersonSnapshot.Of(name, "  100 Main St, Austin ", UserId);

        Assert.Equal(NameTypes.Person, s.NameType);
        Assert.Equal("Smith", s.LastOrBusinessName);
        Assert.Equal("John", s.FirstName);
        Assert.Equal("Q", s.MiddleName);
        Assert.Equal(SexId, s.SexId);
        Assert.Equal(EthnicityId, s.EthnicityId);
        Assert.Equal(new DateTime(1990, 5, 20), s.DateOfBirth);
        Assert.Equal(70, s.HeightInches);
        Assert.Equal(180, s.WeightLbs);
        Assert.Equal(HairId, s.HairColorId);
        Assert.Equal("100 Main St, Austin", s.Address);
        Assert.Equal("512-555-0100", s.Phone);
        Assert.Equal("12", s.PhoneExtension);
        Assert.Equal(name.RecordNumber, s.SourceNameRecordNumber);
        Assert.Equal(UserId, s.CapturedByUserId);
    }

    [Fact]
    public void Snapshot_HasNoPlaceForTheSsnLicenceOrOtherIdentifiers()
    {
        var properties = typeof(ReportPersonSnapshot).GetProperties().Select(p => p.Name).ToList();

        Assert.DoesNotContain(properties, p => p.Contains("Social", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(properties, p => p.Contains("License", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(properties, p => p.Contains("FbiNumber", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(properties, p => p.Contains("LocalNumber", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Snapshot_OfABusiness_HoldsNoPersonDescriptors()
    {
        var s = ReportPersonSnapshot.Of(Business(), null, UserId);

        Assert.True(s.IsBusiness);
        Assert.Equal("Acme Hardware", s.LastOrBusinessName);
        Assert.Null(s.FirstName);
        Assert.Null(s.DateOfBirth);
        Assert.Null(s.SexId);
        Assert.Equal("512-555-0199", s.Phone);
        Assert.Null(s.Address);
    }

    [Fact]
    public void Snapshot_SameValues_IgnoresWhenAndByWhomItWasTaken()
    {
        var name = Person(new DateTime(1990, 5, 20));
        var first = ReportPersonSnapshot.Of(name, "100 Main St", UserId);
        var second = ReportPersonSnapshot.Of(name, "100 Main St", Guid.NewGuid());

        Assert.True(first.HasSameValuesAs(second));
        Assert.False(first.HasSameValuesAs(ReportPersonSnapshot.Of(name, "200 Oak Ave", UserId)));
    }

    [Fact]
    public void Linking_KeepsTheCopy_AndRaisesOnlyTheLinkedEvent()
    {
        var involvement = Involve(Person(new DateTime(1990, 5, 20)));

        Assert.NotNull(involvement.Snapshot);
        Assert.IsType<InvolvementLinkedDomainEvent>(Assert.Single(involvement.DomainEvents));
    }

    // ── Age at the time ───────────────────────────────────────────────────

    [Theory]
    [InlineData("1990-05-20", "2026-05-19", 35)]
    [InlineData("1990-05-20", "2026-05-20", 36)]
    // A leap-day birthday falls on 28 February in other years, as in the filing packet's juvenile check.
    [InlineData("2000-02-29", "2026-02-27", 25)]
    [InlineData("2000-02-29", "2026-02-28", 26)]
    [InlineData("2026-01-01", "2026-01-01", 0)]
    public void PersonAge_CountsWholeYears_WithTheBirthdayItself(string dob, string on, int expected)
    {
        Assert.Equal(expected, PersonAge.On(DateTime.Parse(dob), DateTime.Parse(on)));
    }

    [Fact]
    public void PersonAge_IsUnknown_WithoutBothDates_OrBeforeTheBirth()
    {
        Assert.Null(PersonAge.On(null, new DateTime(2026, 1, 1)));
        Assert.Null(PersonAge.On(new DateTime(2000, 1, 1), null));
        Assert.Null(PersonAge.On(new DateTime(2000, 1, 1), new DateTime(1999, 12, 31)));
    }

    [Fact]
    public void AgeOn_UsesTheInvolvedDate_WhenOneWasGiven()
    {
        var involvement = Involve(Person(new DateTime(1990, 5, 20)), involvedOn: new DateTime(2026, 5, 19, 23, 30, 0));

        Assert.Equal(35, involvement.AgeOn(new DateTime(2026, 6, 1)));
    }

    [Fact]
    public void AgeOn_FollowsTheReportsDate_WhenNoInvolvedDateWasGiven()
    {
        var involvement = Involve(Person(new DateTime(1990, 5, 20)));

        Assert.Null(involvement.AgeOn(null)); // a draft with no date yet
        Assert.Equal(35, involvement.AgeOn(new DateTime(2026, 5, 19)));
        Assert.Equal(36, involvement.AgeOn(new DateTime(2026, 5, 20))); // the date corrected later
    }

    // ── What the report says about the person ─────────────────────────────

    [Fact]
    public void UpdatePersonDetails_RecordsThem_AndTheEventCarriesNoDescriptionText()
    {
        var involvement = Involve(Person());
        involvement.ClearDomainEvents();

        involvement.UpdatePersonDetails(true, 20, 30, "  Red hoodie, dark jeans  ", UserId);

        Assert.True(involvement.StatementTaken);
        Assert.Equal(20, involvement.EstimatedAgeLow);
        Assert.Equal(30, involvement.EstimatedAgeHigh);
        Assert.Equal("Red hoodie, dark jeans", involvement.DescriptionAtTime);

        var updated = Assert.IsType<ReportPersonDetailsUpdatedDomainEvent>(Assert.Single(involvement.DomainEvents));
        Assert.True(updated.DescriptionChanged);
        Assert.Equal(20, updated.EstimatedAgeLow);
        Assert.DoesNotContain(typeof(ReportPersonDetailsUpdatedDomainEvent).GetProperties(), p => p.PropertyType == typeof(string)
            && p.Name.Contains("Description", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void UpdatePersonDetails_OneNumber_IsAnExactEstimate()
    {
        var involvement = Involve(Person());

        involvement.UpdatePersonDetails(null, null, 25, null, UserId);

        Assert.Equal(25, involvement.EstimatedAgeLow);
        Assert.Equal(25, involvement.EstimatedAgeHigh);
    }

    [Fact]
    public void UpdatePersonDetails_NothingChanged_RaisesNothing()
    {
        var involvement = Involve(Person());
        involvement.UpdatePersonDetails(false, 20, 30, "Tall", UserId);
        involvement.ClearDomainEvents();

        involvement.UpdatePersonDetails(false, 20, 30, " Tall ", UserId);

        Assert.Empty(involvement.DomainEvents);
    }

    [Theory]
    [InlineData(30, 20)]
    [InlineData(-1, 5)]
    [InlineData(20, PersonAge.Maximum + 1)]
    public void UpdatePersonDetails_RefusesAnImpossibleAgeRange(int low, int high)
    {
        var involvement = Involve(Person());

        var ex = Assert.Throws<DomainException>(() => involvement.UpdatePersonDetails(null, low, high, null, UserId));
        Assert.Equal("report.person.age", ex.Code);
    }

    [Fact]
    public void UpdatePersonDetails_ABusinessHasNoAge_ButCanHaveAStatement()
    {
        var involvement = Involve(Business());

        Assert.Throws<DomainException>(() => involvement.UpdatePersonDetails(null, 30, 40, null, UserId));
        involvement.UpdatePersonDetails(true, null, null, "Manager on duty spoke for the store", UserId);
        Assert.True(involvement.StatementTaken);
    }

    [Fact]
    public void UpdatePersonDetails_RefusesAnEstimate_WhenTheReportHasTheDateOfBirth()
    {
        var involvement = Involve(Person(new DateTime(1990, 5, 20)));

        var ex = Assert.Throws<DomainException>(() => involvement.UpdatePersonDetails(null, 30, 35, null, UserId));
        Assert.Equal("report.person.age", ex.Code);
    }

    [Fact]
    public void RefreshSnapshot_BringingADateOfBirth_ClearsTheEstimate()
    {
        var unknown = Person(dob: null);
        var involvement = Involve(unknown);
        involvement.UpdatePersonDetails(null, 20, 30, null, UserId);
        unknown.UpdateDetails(NameTypes.Person, "Smith", "John", "Q", SexId, null, new DateTime(1995, 1, 1), null, null,
            70, 180, HairId, null, null, "Austin", "FBI123", "L1", "123-45-6789", true, null, TestCalendar.Utc, new Ctx(UserId));

        involvement.RefreshSnapshot(unknown, null, UserId);

        Assert.Equal(new DateTime(1995, 1, 1), involvement.Snapshot!.DateOfBirth);
        Assert.Null(involvement.EstimatedAgeLow);
        Assert.Null(involvement.EstimatedAgeHigh);
    }

    [Fact]
    public void UpdatePersonDetails_RefusesATooLongDescription()
    {
        var involvement = Involve(Person());

        Assert.Throws<DomainException>(() => involvement.UpdatePersonDetails(
            null, null, null, new string('x', NameInvolvement.DescriptionMaxLength + 1), UserId));
    }

    [Fact]
    public void UpdatePersonDetails_RefusedOnceUnlinked()
    {
        var involvement = Involve(Person());
        involvement.Unlink(UserId);

        Assert.Throws<InvalidOperationException>(() => involvement.UpdatePersonDetails(true, null, null, null, UserId));
    }

    // ── Refreshing the copy ───────────────────────────────────────────────

    [Fact]
    public void RefreshSnapshot_ReplacesTheCopy_WithTheRecordAsItIsNow()
    {
        var name = Person(new DateTime(1990, 5, 20));
        var involvement = Involve(name, address: "100 Main St");
        involvement.ClearDomainEvents();

        involvement.RefreshSnapshot(name, "200 Oak Ave", UserId);

        Assert.Equal("200 Oak Ave", involvement.Snapshot!.Address);
        var refreshed = Assert.IsType<ReportPersonSnapshotRefreshedDomainEvent>(Assert.Single(involvement.DomainEvents));
        Assert.Equal(involvement.Id, refreshed.InvolvementId);
        Assert.Equal(name.Id, refreshed.NameId);
    }

    [Fact]
    public void RefreshSnapshot_RefusesAnotherName_OrARetiredOne()
    {
        var name = Person();
        var involvement = Involve(name);

        Assert.Throws<DomainException>(() => involvement.RefreshSnapshot(Person(), null, UserId));

        var survivor = Person();
        survivor.Merge(name, [], "Same person", "SAME_SID", null, TestCalendar.Utc, new Ctx(UserId), TimeSpan.FromMinutes(15));
        var ex = Assert.Throws<DomainException>(() => involvement.RefreshSnapshot(name, null, UserId));
        Assert.Equal("name.merged", ex.Code);
    }

    [Fact]
    public void RefreshSnapshot_FillsTheCopy_ForAnInvolvementLinkedWithoutOne()
    {
        var name = Person();
        var involvement = new NameInvolvement(JurisdictionId, AgencyId, InvolvementOwnerTypes.Incident, IncidentId,
            name.Id, VictimRoleId, null, 1, UserId);
        Assert.Null(involvement.Snapshot);

        involvement.RefreshSnapshot(name, null, UserId);

        Assert.Equal("Smith", involvement.Snapshot!.LastOrBusinessName);
    }

    // ── The copy stays with the report ────────────────────────────────────

    [Fact]
    public void MoveToRole_TakesTheCopyAndTheDetailsAlong()
    {
        var involvement = Involve(Person(new DateTime(1990, 5, 20)), involvedOn: new DateTime(2026, 6, 1));
        involvement.UpdatePersonDetails(true, null, null, "Blue jacket", UserId);

        var moved = (NameInvolvement)involvement.MoveToRole(WitnessRoleId, 1, involvement.InvolvedOn, UserId);

        Assert.Equal(WitnessRoleId, moved.RoleId);
        Assert.True(moved.Snapshot!.HasSameValuesAs(involvement.Snapshot!));
        Assert.NotSame(involvement.Snapshot, moved.Snapshot);
        Assert.True(moved.StatementTaken);
        Assert.Equal("Blue jacket", moved.DescriptionAtTime);
        Assert.Equal(36, moved.AgeOn(null));
    }

    [Fact]
    public void MoveToName_LeavesTheReportsCopyAsItWas()
    {
        var name = Person(new DateTime(1990, 5, 20));
        var involvement = Involve(name);
        var other = Guid.NewGuid();

        involvement.MoveToName(name.Id, other, null, "Wrong person chosen", UserId);

        Assert.Equal(other, involvement.NameId);
        Assert.Equal("Smith", involvement.Snapshot!.LastOrBusinessName);
        Assert.Equal(new DateTime(1990, 5, 20), involvement.Snapshot.DateOfBirth);
    }

    private sealed record Ctx(Guid UserId) : IModificationContext
    {
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
