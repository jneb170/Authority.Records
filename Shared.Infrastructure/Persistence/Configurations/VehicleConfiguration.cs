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
               .UseIdentityByDefaultColumn()
               .HasIdentityOptions(startValue: 50000);
        builder.HasIndex(x => x.RecordNumber).IsUnique();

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

        builder.HasMany(x => x.PersonLinks).WithOne().HasForeignKey(x => x.VehicleId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(nameof(Vehicle.PersonLinks)).UsePropertyAccessMode(PropertyAccessMode.Field);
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

        // Roadmap 1.14 (D11): a plate fragment typed into the search box is a contains on the stored form.
        builder.HasIndex(x => x.Number).HasMethod("gin").HasOperators("gin_trgm_ops");
    }
}

/// <summary>
/// The people linked to a vehicle (roadmap 1.9, D5). A child of the shared vehicle with no filters of its own
/// beyond the jurisdiction's: read it through the vehicle, or joined to the vehicle read model, whose filters
/// then apply. Indexed for a name's vehicles and for name merge.
/// </summary>
internal sealed class VehiclePersonLinkConfiguration : IEntityTypeConfiguration<VehiclePersonLink>
{
    public void Configure(EntityTypeBuilder<VehiclePersonLink> builder)
    {
        builder.ToTable("VehiclePersonLinks");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Role).HasMaxLength(VehiclePersonLink.CodeMaxLength).IsRequired();
        builder.Property(x => x.Basis).HasMaxLength(VehiclePersonLink.CodeMaxLength).IsRequired();
        builder.Property(x => x.SourceOwnerType).HasMaxLength(20);

        builder.HasIndex(x => new { x.JurisdictionId, x.NameId });
    }
}

/// <summary>
/// One agency's vehicle status history (roadmap 1.9, D6). An agency-owned aggregate: the jurisdiction, agency and
/// soft-delete filters apply to it as to every such aggregate. Indexed for a vehicle's history and for the checks
/// that look across agencies (delete, the last identifier, the notice).
/// </summary>
internal sealed class VehicleStatusEntryConfiguration : IEntityTypeConfiguration<VehicleStatusEntry>
{
    public void Configure(EntityTypeBuilder<VehicleStatusEntry> builder)
    {
        builder.ToTable("VehicleStatusEntries");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.SourceOwnerType).HasMaxLength(20);
        builder.Property(x => x.Remarks).HasMaxLength(VehicleStatusEntry.RemarksMaxLength);
        builder.Property(x => x.RemovedReason).HasMaxLength(VehicleStatusEntry.RemovedReasonMaxLength);

        builder.HasIndex(x => new { x.VehicleId, x.AgencyId });
        builder.HasIndex(x => new { x.JurisdictionId, x.AgencyId });

        // A status names a vehicle of the index; the vehicle is soft deleted, never removed, while it has any.
        builder.HasOne<Vehicle>().WithMany().HasForeignKey(x => x.VehicleId).OnDelete(DeleteBehavior.Restrict);
    }
}
