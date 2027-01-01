using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// "Not in the future" and "next year" are judged by the acting agency's date, and a date already on a shared record is
/// never refused or reordered for another agency.
/// </summary>
public sealed class AgencyDateCheckTests
{
    private static readonly TimeZoneInfo Central = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();

    // 03:00 UTC on 2 March is 9 pm on 1 March in Central time; 07:00 UTC is 1 am on 2 March there.
    private static readonly AgencyCalendar Evening = new(new DateTime(2026, 3, 2, 3, 0, 0, DateTimeKind.Utc), Central);
    private static readonly AgencyCalendar AfterMidnight = new(new DateTime(2026, 3, 2, 7, 0, 0, DateTimeKind.Utc), Central);
    private static readonly DateTime March2 = new(2026, 3, 2);

    private static IModificationContext Context() => new Ctx(Guid.NewGuid());

    private static Name Person() => new(Jurisdiction, Agency, NameTypes.Person, "Doe", "Jane", null,
        null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null);

    [Fact]
    public void ADateThatIsTomorrowForTheAgency_IsRefused_ThoughItIsAlreadyTodayInUtc()
    {
        var name = Person();
        var location = Guid.NewGuid();

        Assert.Equal("name.dob.future", Assert.Throws<DomainException>(
            () => name.AddAdditionalDateOfBirth(March2, null, Evening, Context())).Code);
        Assert.Equal("name.profile.date.future", Assert.Throws<DomainException>(
            () => name.AddAddress(location, null, March2, null, null, Evening, Context())).Code);
        Assert.Equal("name.profile.date.future", Assert.Throws<DomainException>(
            () => name.AddEmployer("Acme", null, null, null, March2, null, Evening, Context())).Code);
        Assert.Equal("name.profile.date.future", Assert.Throws<DomainException>(
            () => name.AddAlias(null, "Roe", null, null, null, Evening, Context(), (March2, null))).Code);

        name.AddAdditionalDateOfBirth(March2, null, AfterMidnight, Context());
        name.AddAddress(location, null, March2, null, null, AfterMidnight, Context());
        name.AddEmployer("Acme", null, null, null, March2, null, AfterMidnight, Context());
        name.AddAlias(null, "Roe", null, null, null, AfterMidnight, Context(), (March2, null));
    }

    /// <summary>An agency where 2 March has come saved it; one where it has not corrects or repeats the row.</summary>
    [Fact]
    public void ADateAnotherAgencySaved_IsKept_WhenAnAgencyStillOnTheDayBeforeSavesTheRow()
    {
        var name = Person();
        var location = Guid.NewGuid();
        var birth = name.AddAdditionalDateOfBirth(March2, null, AfterMidnight, Context());
        var address = name.AddAddress(location, null, March2, null, null, AfterMidnight, Context());
        var employer = name.AddEmployer("Acme", null, null, null, March2, null, AfterMidnight, Context());
        var alias = name.AddAlias(null, "Roe", null, null, null, AfterMidnight, Context(), (March2, March2));

        name.UpdateAdditionalDateOfBirth(birth.Id, March2, null, Evening, Context());
        name.UpdateAddress(address.Id, location, null, March2, null, null, Evening, Context());
        name.UpdateEmployer(employer.Id, "Acme Ltd", null, null, null, March2, null, Evening, Context());
        name.UpdateAlias(alias.Id, null, "Rowe", null, null, null, Evening, Context(), (March2, March2));

        Assert.Same(birth, name.AddAdditionalDateOfBirth(March2, null, Evening, Context()));
        Assert.Same(address, name.AddAddress(location, null, March2, null, null, Evening, Context()));
        Assert.Same(alias, name.AddAlias(null, "Rowe", null, null, null, Evening, Context(), (March2, March2)));

        // A different date that has not come is still refused.
        Assert.Throws<DomainException>(
            () => name.UpdateAddress(address.Id, location, null, March2.AddDays(1), null, null, Evening, Context()));
    }

    // 31 December 9 pm Central is already 2027 in UTC.
    [Fact]
    public void TheLatestModelYear_IsNextYearOnTheAgencysCalendar()
    {
        var newYearsEve = new AgencyCalendar(new DateTime(2027, 1, 1, 3, 0, 0, DateTimeKind.Utc), Central).Today;
        var newYear = new AgencyCalendar(new DateTime(2027, 1, 1, 7, 0, 0, DateTimeKind.Utc), Central).Today;

        Assert.Equal("vehicle.model-year", Assert.Throws<DomainException>(() => Car(2028, newYearsEve)).Code);
        Car(2027, newYearsEve);
        Car(2028, newYear);
    }

    [Fact]
    public void AModelYearAlreadyOnTheVehicle_IsKept_ForAnAgencyStillInTheOldYear()
    {
        var vehicle = Car(2028, new DateTime(2027, 1, 1));
        var behind = new DateTime(2026, 12, 31);

        vehicle.UpdateDetails(Details(2028) with { Model = "Accord" }, Context(), behind);

        Assert.Equal("Accord", vehicle.Model);
        Assert.Throws<DomainException>(() => vehicle.UpdateDetails(Details(2029), Context(), behind));
    }

    /// <summary>
    /// A plate with no from date counts from the day its agency recorded it, not the UTC day: recorded at 9 pm Central on
    /// 1 March, it is older than a plate dated 2 March.
    /// </summary>
    [Fact]
    public void AnUndatedPlate_CountsFromTheRecordingAgencysDay_WhoeverReadsIt()
    {
        var vehicle = Car(2020, March2);
        var undated = vehicle.RecordPlate(Plate("UNDATED1", null), Context(), Agency, March2);
        var dated = vehicle.RecordPlate(Plate("DATED2", March2), Context(), Agency, March2);
        RecordedAt(undated, Evening.UtcNow);
        RecordedAt(dated, Evening.UtcNow.AddMinutes(-1));

        Assert.Equal(new[] { dated.Id, undated.Id }, vehicle.GetCurrentPlates(_ => Central).Select(p => p.Id));

        // Recorded after that agency's midnight, it is the same day as the dated plate and the later of the two.
        RecordedAt(undated, AfterMidnight.UtcNow);
        RecordedAt(dated, AfterMidnight.UtcNow.AddMinutes(-1));
        Assert.Equal(new[] { undated.Id, dated.Id }, vehicle.GetCurrentPlates(_ => Central).Select(p => p.Id));
    }

    private sealed record Ctx(Guid UserId) : IModificationContext
    {
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }

    /// <summary>Each undated plate counts from its own recording agency's day, not one zone's for all.</summary>
    [Fact]
    public void EachUndatedPlate_TakesItsOwnRecordingAgencysZone()
    {
        var west = Guid.NewGuid();
        var vehicle = Car(2020, March2);
        var here = vehicle.RecordPlate(Plate("HERE1", null), Context(), Agency, March2);
        var there = vehicle.RecordPlate(Plate("THERE2", null), Context(), west, March2);
        // 07:00 UTC on 2 March is 2 March in Central time and still 1 March in Los Angeles.
        RecordedAt(here, AfterMidnight.UtcNow.AddMinutes(-1));
        RecordedAt(there, AfterMidnight.UtcNow);
        var pacific = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");

        Assert.Equal(new[] { here.Id, there.Id },
            vehicle.GetCurrentPlates(agency => agency == west ? pacific : Central).Select(p => p.Id));
    }

    private static VehicleDetails Details(int year) => new() { ModelYear = year, MakeCode = "HOND" };

    private static Vehicle Car(int year, DateTime today) => new(Jurisdiction, Agency, Details(year), today);

    private static VehiclePlateDetails Plate(string number, DateTime? from) => new() { Number = number, StateCode = "TX", FromDate = from };

    private static void RecordedAt(VehiclePlate plate, DateTime utc) =>
        typeof(VehiclePlate).GetProperty(nameof(VehiclePlate.RecordedAtUtc))!.SetValue(plate, utc);
}
