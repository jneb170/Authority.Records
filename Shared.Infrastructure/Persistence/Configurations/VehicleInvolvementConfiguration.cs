using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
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
        builder.OwnsOne(x => x.Snapshot, s => s.ConfigureColumns());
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
