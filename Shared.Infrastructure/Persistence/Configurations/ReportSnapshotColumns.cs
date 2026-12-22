using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// The column lengths of a report's copy of a person or a vehicle, kept in the row of whatever holds the copy
/// (<c>Snapshot_*</c> columns): a report's involvements and a field contact's lines, so the same copy fits in each.
/// </summary>
internal static class ReportSnapshotColumns
{
    public static void ConfigureColumns<TOwner>(this OwnedNavigationBuilder<TOwner, ReportPersonSnapshot> s)
        where TOwner : class
    {
        s.Property(p => p.NameType).HasMaxLength(20);
        s.Property(p => p.LastOrBusinessName).HasMaxLength(250);
        s.Property(p => p.FirstName).HasMaxLength(100);
        s.Property(p => p.MiddleName).HasMaxLength(100);
        s.Property(p => p.Address).HasMaxLength(500);
        s.Property(p => p.Phone).HasMaxLength(25);
        s.Property(p => p.PhoneExtension).HasMaxLength(10);
        s.Ignore(p => p.IsBusiness);
    }

    public static void ConfigureColumns<TOwner>(this OwnedNavigationBuilder<TOwner, ReportVehicleSnapshot> s)
        where TOwner : class
    {
        s.Property(p => p.VinState).HasMaxLength(10);
        s.Property(p => p.Vin).HasMaxLength(VehicleNumbers.VinMaxLength);
        s.Property(p => p.VinWarnings).HasMaxLength(Vehicle.VinWarningsMaxLength);
        s.Property(p => p.MakeCode).HasMaxLength(Vehicle.CodeMaxLength);
        s.Property(p => p.ModelCode).HasMaxLength(Vehicle.ModelCodeMaxLength);
        s.Property(p => p.Model).HasMaxLength(Vehicle.ModelMaxLength);
        s.Property(p => p.StyleCode).HasMaxLength(Vehicle.CodeMaxLength);
        s.Property(p => p.PrimaryColorCode).HasMaxLength(Vehicle.CodeMaxLength);
        s.Property(p => p.SecondaryColorCode).HasMaxLength(Vehicle.CodeMaxLength);
        s.Property(p => p.VehicleTypeCode).HasMaxLength(Vehicle.CodeMaxLength);
        s.Property(p => p.OwnerAppliedNumber).HasMaxLength(Vehicle.OwnerAppliedNumberMaxLength);
        s.Property(p => p.OwnerAppliedNumberAsMarked).HasMaxLength(Vehicle.OwnerAppliedNumberAsMarkedMaxLength);
        s.Property(p => p.Features).HasMaxLength(Vehicle.FeaturesMaxLength);
        s.Property(p => p.PlateNumber).HasMaxLength(VehicleNumbers.PlateMaxLength);
        s.Property(p => p.PlateStateCode).HasMaxLength(VehiclePlate.CodeMaxLength);
        s.Property(p => p.PlateTypeCode).HasMaxLength(VehiclePlate.CodeMaxLength);
    }
}
