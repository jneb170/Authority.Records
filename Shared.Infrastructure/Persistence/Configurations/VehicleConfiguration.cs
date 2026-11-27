using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>The Master Vehicle Index (roadmap 1.9). Lookups are by the read model and the plates; this table is the record.</summary>
internal sealed class VehicleConfiguration : IEntityTypeConfiguration<Vehicle>
{
    public void Configure(EntityTypeBuilder<Vehicle> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.RecordNumber)
               .ValueGeneratedOnAdd()
               .UseIdentityColumn(seed: 50000, increment: 1);
        builder.HasIndex(x => x.RecordNumber).IsUnique();

        // A concurrency token the application fills (AppDbContext.UpdateRowVersions) on every provider, as on a case.
        // SQLite and PostgreSQL make every RowVersion one; on SQL Server it is set here, so a property item's hold on the
        // vehicle (roadmap 1.9 D24, IApplicationDbContext.TouchConcurrencyToken) and the vehicle's own saves are checked
        // there too. No column changes: it was already varbinary(max).
        builder.Property(x => x.RowVersion)
               .IsConcurrencyToken()
               .ValueGeneratedNever();

        builder.Property(x => x.CreatedFromOwnerType).HasMaxLength(20);
        builder.Property(x => x.VinState).HasMaxLength(10).IsRequired();
        builder.Property(x => x.Vin).HasMaxLength(VehicleNumbers.VinMaxLength);
        builder.Property(x => x.VinWarnings).HasMaxLength(Vehicle.VinWarningsMaxLength);
        builder.Property(x => x.MakeCode).HasMaxLength(Vehicle.CodeMaxLength);
        builder.Property(x => x.ModelCode).HasMaxLength(Vehicle.ModelCodeMaxLength);
        builder.Property(x => x.Model).HasMaxLength(Vehicle.ModelMaxLength);
        builder.Property(x => x.StyleCode).HasMaxLength(Vehicle.CodeMaxLength);
        builder.Property(x => x.PrimaryColorCode).HasMaxLength(Vehicle.CodeMaxLength);
        builder.Property(x => x.SecondaryColorCode).HasMaxLength(Vehicle.CodeMaxLength);
        builder.Property(x => x.VehicleTypeCode).HasMaxLength(50);
        builder.Property(x => x.OwnerAppliedNumber).HasMaxLength(Vehicle.OwnerAppliedNumberMaxLength);
        builder.Property(x => x.OwnerAppliedNumberAsMarked).HasMaxLength(Vehicle.OwnerAppliedNumberAsMarkedMaxLength);
        builder.Property(x => x.Features).HasMaxLength(Vehicle.FeaturesMaxLength);

        builder.HasIndex(x => new { x.JurisdictionId, x.Vin });
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });

        builder.HasMany(x => x.Plates).WithOne().HasForeignKey(x => x.VehicleId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(nameof(Vehicle.Plates)).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

/// <summary>
/// Every plate a vehicle has had (roadmap 1.9, D4). A child of the shared vehicle with no filters of
/// its own: read it through the vehicle, or by jurisdiction joined to the vehicle read model, whose
/// filters then apply. Indexed on what plate search narrows on.
/// </summary>
internal sealed class VehiclePlateConfiguration : IEntityTypeConfiguration<VehiclePlate>
{
    public void Configure(EntityTypeBuilder<VehiclePlate> builder)
    {
        builder.ToTable("VehiclePlates");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Number).HasMaxLength(VehicleNumbers.PlateMaxLength).IsRequired();
        builder.Property(x => x.LookAlikeKey).HasMaxLength(VehicleNumbers.PlateMaxLength).IsRequired();
        builder.Property(x => x.StateCode).HasMaxLength(VehiclePlate.CodeMaxLength);
        builder.Property(x => x.PlateTypeCode).HasMaxLength(VehiclePlate.CodeMaxLength);
        builder.Property(x => x.SourceOwnerType).HasMaxLength(20);

        builder.HasIndex(x => new { x.JurisdictionId, x.Number });
        builder.HasIndex(x => new { x.JurisdictionId, x.LookAlikeKey });
    }
}
