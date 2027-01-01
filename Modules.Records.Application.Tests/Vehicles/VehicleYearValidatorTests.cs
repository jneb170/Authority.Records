using Modules.Records.Application.DTOs;
using Modules.Records.Application.Tests.Common;
using Modules.Records.Application.Vehicles;

namespace Modules.Records.Application.Tests.Vehicles;

/// <summary>The year limits of a vehicle and its plate run on the agency's calendar, not the UTC one.</summary>
public sealed class VehicleYearValidatorTests
{
    // 03:00 UTC on 1 January 2027 is still 2026 in Central time; 07:00 UTC is 2027 there.
    [Theory]
    [InlineData(3, false)]
    [InlineData(7, true)]
    public void TheLatestYears_AreTheAgencys(int utcHour, bool accepted)
    {
        var clock = TestAgencyClocks.Central(new DateTime(2027, 1, 1, utcHour, 0, 0, DateTimeKind.Utc));

        Assert.Equal(accepted, new VehicleDetailsValidator(clock, isNew: true)
            .Validate(new VehicleDetailsInput { VinState = "Unknown", ModelYear = 2028 }).IsValid);
        Assert.Equal(accepted, new VehiclePlateInputValidator(clock)
            .Validate(new VehiclePlateInput("ABC123", "TX", false, 2027 + Domain.Entities.VehiclePlate.ExpiryYearsAhead, false, null, null, null, null, null)).IsValid);
    }

    /// <summary>A save of a vehicle on file leaves the latest year to the aggregate, which holds the stored one.</summary>
    [Fact]
    public void ASave_LeavesTheLatestModelYearToTheAggregate()
    {
        var clock = TestAgencyClocks.Central(new DateTime(2027, 1, 1, 3, 0, 0, DateTimeKind.Utc));

        Assert.True(new VehicleDetailsValidator(clock, isNew: false)
            .Validate(new VehicleDetailsInput { VinState = "Unknown", ModelYear = 2028 }).IsValid);
    }
}
