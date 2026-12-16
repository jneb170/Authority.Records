using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.Persistence.Configurations;

/// <summary>
/// The vehicle list and search table (roadmap 1.9). Indexed on what matching and search narrow on:
/// the normalised VIN, its look-alike key and the owner-applied number, each within the jurisdiction.
/// </summary>
internal sealed class VehicleReadModelConfiguration : IEntityTypeConfiguration<VehicleReadModel>
{
    public void Configure(EntityTypeBuilder<VehicleReadModel> builder)
    {
        builder.ToTable("VehicleReadModels");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.VinState).HasMaxLength(10).IsRequired();
        builder.Property(x => x.Vin).HasMaxLength(VehicleNumbers.VinMaxLength);
        builder.Property(x => x.VinLookAlikeKey).HasMaxLength(VehicleNumbers.VinMaxLength);
        builder.Property(x => x.VinWarnings).HasMaxLength(Vehicle.VinWarningsMaxLength);
        builder.Property(x => x.MakeCode).HasMaxLength(Vehicle.CodeMaxLength);
        builder.Property(x => x.ModelCode).HasMaxLength(Vehicle.ModelCodeMaxLength);
        builder.Property(x => x.Model).HasMaxLength(Vehicle.ModelMaxLength);
        builder.Property(x => x.StyleCode).HasMaxLength(Vehicle.CodeMaxLength);
        builder.Property(x => x.PrimaryColorCode).HasMaxLength(Vehicle.CodeMaxLength);
        builder.Property(x => x.SecondaryColorCode).HasMaxLength(Vehicle.CodeMaxLength);
        builder.Property(x => x.VehicleTypeCode).HasMaxLength(50);
        builder.Property(x => x.OwnerAppliedNumber).HasMaxLength(Vehicle.OwnerAppliedNumberMaxLength);
        builder.Property(x => x.CurrentPlateNumber).HasMaxLength(VehicleNumbers.PlateMaxLength);
        builder.Property(x => x.CurrentPlateStateCode).HasMaxLength(VehiclePlate.CodeMaxLength);

        builder.HasIndex(x => x.RecordNumber);
        builder.HasIndex(x => new { x.JurisdictionId, x.Vin });
        builder.HasIndex(x => new { x.JurisdictionId, x.VinLookAlikeKey });
        builder.HasIndex(x => new { x.JurisdictionId, x.OwnerAppliedNumber });
        builder.HasIndex(x => new { x.JurisdictionId, x.MakeCode, x.ModelYear });

        // Roadmap 1.14 (D11): a VIN suffix and an owner-applied number fragment are contains on the stored forms.
        builder.HasIndex(x => x.Vin).HasMethod("gin").HasOperators("gin_trgm_ops");
        builder.HasIndex(x => x.OwnerAppliedNumber).HasMethod("gin").HasOperators("gin_trgm_ops");
    }
}
