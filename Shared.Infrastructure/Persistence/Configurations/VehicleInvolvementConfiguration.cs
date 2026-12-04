using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>A vehicle on a report (roadmap 1.9, D12): the involvement and the report's copy of the vehicle and the plate seen.</summary>
internal sealed class VehicleInvolvementConfiguration : IEntityTypeConfiguration<VehicleInvolvement>
{
    public void Configure(EntityTypeBuilder<VehicleInvolvement> builder)
    {
        builder.ConfigureInvolvementLink("VehicleInvolvements", nameof(VehicleInvolvement.VehicleId));

        builder.HasOne<Vehicle>()
               .WithMany()
               .HasForeignKey(x => x.VehicleId)
               .OnDelete(DeleteBehavior.Restrict);

        // The plate seen is one of the vehicle's plates, which are never deleted (a wrong one is removed).
        builder.HasOne<VehiclePlate>()
               .WithMany()
               .HasForeignKey(x => x.PlateId)
               .OnDelete(DeleteBehavior.Restrict);

        builder.Property(x => x.Damage).HasMaxLength(VehicleInvolvement.DamageMaxLength);
        builder.Property(x => x.Remarks).HasMaxLength(VehicleInvolvement.RemarksMaxLength);

        // The driver and owner this report records: name links that merges move, found by name.
        builder.HasOne<Name>()
               .WithMany()
               .HasForeignKey(x => x.DriverNameId)
               .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.DriverNameId);
        builder.HasOne<Name>()
               .WithMany()
               .HasForeignKey(x => x.OwnerNameId)
               .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.OwnerNameId);

        // One vehicle number per vehicle per report; looked up when a vehicle gets another role.
        builder.HasIndex(x => new { x.OwnerType, x.OwnerId, x.VehicleId });

        // The report's copy of the vehicle, in the involvement's own row (Snapshot_* columns).
        builder.OwnsOne(x => x.Snapshot, s =>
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
        });
        builder.Navigation(x => x.Snapshot).IsRequired(false);
    }
}

internal sealed class ReportVehicleNumberConfiguration : IEntityTypeConfiguration<ReportVehicleNumber>
{
    public void Configure(EntityTypeBuilder<ReportVehicleNumber> builder)
    {
        builder.ToTable("ReportVehicleNumbers");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.OwnerType).HasMaxLength(20).IsRequired();

        // One number per vehicle on a report, and one vehicle per number.
        builder.HasIndex(x => new { x.OwnerType, x.OwnerId, x.VehicleId }).IsUnique();
        builder.HasIndex(x => new { x.OwnerType, x.OwnerId, x.VehicleNumber }).IsUnique();

        builder.HasOne<Vehicle>()
               .WithMany()
               .HasForeignKey(x => x.VehicleId)
               .OnDelete(DeleteBehavior.Restrict);
    }
}
